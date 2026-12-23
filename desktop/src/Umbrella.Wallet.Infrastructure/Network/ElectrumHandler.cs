using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NBitcoin;
using NBitcoin.Altcoins;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Core.Utxo;

namespace Umbrella.Wallet.Infrastructure.Network;

/// <summary>The server's certificate is neither trusted by the system nor the one pinned in its address.</summary>
public sealed class ElectrumCertificateException(string sha256)
    : HttpRequestException($"This device does not trust the server's certificate (SHA-256 {sha256}).")
{
    public string Sha256 { get; } = sha256;
}

/// <summary>
/// Lets the user point Bitcoin or Litecoin at an Electrum server (roadmap P1.5). A request for
/// <c>ssl://host:50002/address/…</c> is answered here from the Electrum protocol, in the shape an Esplora
/// server gives; every other request goes on untouched. So the balance scan, coins, history, fee,
/// broadcast and server test work on such a server with the code they already have, and the route — Tor,
/// proxy, kill-switch, one circuit per purpose — is decided in one place for both.
///
/// What a server says is checked where it can be: it must hold the first block of Bitcoin or Litecoin and
/// be asked only for addresses of that network, and a transaction must hash to the id it was asked for.
/// Amounts of unspent coins are taken on trust, as from any explorer. Anything unreadable is an error,
/// never an empty wallet.
/// </summary>
internal sealed class ElectrumHandler(HttpMessageHandler inner, Func<ElectrumEndpoint, CancellationToken, Task<Stream>> connect)
    : DelegatingHandler(inner)
{
    private readonly ConcurrentDictionary<ElectrumEndpoint, Server> _servers = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri is not { } uri || !ElectrumEndpoint.IsElectrum(uri)) return await base.SendAsync(request, ct);
        if (!ElectrumEndpoint.TryParse(uri, out var endpoint, out var path)) throw new HttpRequestException("That is not an Electrum server address.");

        var server = _servers.GetOrAdd(endpoint, e => new Server(e, connect));
        try
        {
            var (status, body) = await AnswerAsync(server, request, path, ct);
            return new HttpResponseMessage(status) { Content = new StringContent(body), RequestMessage = request };
        }
        catch (ElectrumErrorException ex)
        {
            // The server understood and said no: for a broadcast that is the node's own reason.
            return new HttpResponseMessage(request.Method == HttpMethod.Post ? HttpStatusCode.BadRequest : HttpStatusCode.BadGateway)
            {
                Content = new StringContent(ex.Message), RequestMessage = request,
            };
        }
        catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or NBitcoin.Socks.SocksException or ObjectDisposedException)
        {
            throw new HttpRequestException($"The Electrum server did not answer: {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            throw new HttpRequestException($"The Electrum server's answer could not be read: {ex.Message}", ex);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            foreach (var server in _servers.Values) server.Dispose();
        base.Dispose(disposing);
    }

    private static async Task<(HttpStatusCode, string)> AnswerAsync(Server server, HttpRequestMessage request, string path, CancellationToken ct)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        var link = await server.OpenAsync(ct);

        if (request.Method == HttpMethod.Post)
        {
            if (parts is not ["tx"] || request.Content is null) return (HttpStatusCode.NotFound, string.Empty);
            var hex = (await request.Content.ReadAsStringAsync(ct)).Trim();
            return (HttpStatusCode.OK, (await link.CallAsync("blockchain.transaction.broadcast", [hex], ct)).GetString()!);
        }

        switch (parts)
        {
            case ["blocks", "tip", "height"]:
                var tip = await link.CallAsync("blockchain.headers.subscribe", [], ct);
                return (HttpStatusCode.OK, tip.GetProperty("height").GetInt64().ToString(CultureInfo.InvariantCulture));

            case ["block-height", "0"]:
                return (HttpStatusCode.OK, link.Network.GenesisHash.ToString());

            case ["fee-estimates"]:
                // BTC per kB; -1 when the node has no estimate yet, and then none is given.
                var fee = (await link.CallAsync("blockchain.estimatefee", [6], ct)).GetDouble();
                return (HttpStatusCode.OK, JsonSerializer.Serialize(fee > 0 ? new Dictionary<string, double> { ["6"] = fee * 100_000 } : []));

            case ["tx", var id]:
                await link.TransactionAsync(id, ct);
                return (HttpStatusCode.OK, JsonSerializer.Serialize(new { txid = id }));

            case ["tx", var id, "hex"]:
                return (HttpStatusCode.OK, (await link.CallAsync("blockchain.transaction.get", [id], ct)).GetString()!);

            case ["address", var address, .. var rest]:
                if (ScriptHash(address, link.Network) is not { } script)
                    return (HttpStatusCode.BadRequest, $"The server is on {link.Network.NetworkSet.CryptoCode}, and this address is not.");
                return rest switch
                {
                    [] => (HttpStatusCode.OK, await SummaryAsync(link, script, ct)),
                    ["utxo"] => (HttpStatusCode.OK, await CoinsAsync(link, script, ct)),
                    ["txs"] => (HttpStatusCode.OK, await HistoryAsync(link, script, null, ct)),
                    ["txs", "chain", var after] => (HttpStatusCode.OK, await HistoryAsync(link, script, after, ct)),
                    _ => (HttpStatusCode.NotFound, string.Empty),
                };

            default:
                return (HttpStatusCode.NotFound, string.Empty);
        }
    }

    /// <summary>The SHA-256 of the address's output script, byte-reversed: how the protocol names an address.</summary>
    internal static string? ScriptHash(string address, NBitcoin.Network network)
    {
        try
        {
            var hash = SHA256.HashData(BitcoinAddress.Create(address, network).ScriptPubKey.ToBytes());
            Array.Reverse(hash);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static async Task<string> SummaryAsync(Link link, string script, CancellationToken ct)
    {
        var balance = link.CallAsync("blockchain.scripthash.get_balance", [script], ct);
        var history = HistoryOfAsync(link, script, ct);
        await Task.WhenAll(balance, history);
        // The protocol gives the balance, not what came in and went out: the difference is what is read.
        return JsonSerializer.Serialize(new
        {
            chain_stats = new { funded_txo_sum = balance.Result.GetProperty("confirmed").GetInt64(), spent_txo_sum = 0L, tx_count = history.Result.Count(h => h.Height > 0) },
            mempool_stats = new { tx_count = history.Result.Count(h => h.Height <= 0) },
        });
    }

    private static async Task<string> CoinsAsync(Link link, string script, CancellationToken ct)
    {
        var coins = await link.CallAsync("blockchain.scripthash.listunspent", [script], ct);
        return JsonSerializer.Serialize(coins.EnumerateArray().Select(c => new
        {
            txid = c.GetProperty("tx_hash").GetString(),
            vout = c.GetProperty("tx_pos").GetInt32(),
            value = c.GetProperty("value").GetInt64(),
            status = new { confirmed = c.GetProperty("height").GetInt64() > 0 },
        }));
    }

    private static async Task<IReadOnlyList<(string TxId, long Height)>> HistoryOfAsync(Link link, string script, CancellationToken ct) =>
        (await link.CallAsync("blockchain.scripthash.get_history", [script], ct)).EnumerateArray()
            .Select(h => (h.GetProperty("tx_hash").GetString()!, h.GetProperty("height").GetInt64())).ToList();

    /// <summary>Esplora's pages: newest first, the mempool on the first one, 25 confirmed on each.</summary>
    private static async Task<string> HistoryAsync(Link link, string script, string? after, CancellationToken ct)
    {
        const int page = OnChainHistoryClient.EsploraPage;
        var all = await HistoryOfAsync(link, script, ct);
        var confirmed = all.Where(h => h.Height > 0).Reverse().ToList();   // the protocol lists oldest first
        var wanted = after is null
            ? all.Where(h => h.Height <= 0).Take(50).Concat(confirmed.Take(page))
            : confirmed.SkipWhile(h => h.TxId != after).Skip(1).Take(page);
        return JsonSerializer.Serialize(await Task.WhenAll(wanted.Select(h => DescribeAsync(link, h.TxId, h.Height, ct))));
    }

    private static async Task<object> DescribeAsync(Link link, string txId, long height, CancellationToken ct)
    {
        var time = height > 0 ? link.BlockTimeAsync(height, ct) : Task.FromResult(0L);
        var tx = await link.TransactionAsync(txId, ct);
        var spent = await Task.WhenAll(tx.Inputs.Where(i => !i.IsCoinbase).Select(async i =>
        {
            var from = await link.TransactionAsync(i.TxId, ct);
            return i.Vout < from.Outputs.Count ? from.Outputs[(int)i.Vout] : throw new FormatException("A spent output does not exist.");
        }));
        return new
        {
            txid = txId,
            vin = spent.Select(o => new { prevout = Output(o) }),
            vout = tx.Outputs.Select(Output),
            status = height > 0 ? (object)new { confirmed = true, block_time = await time } : new { confirmed = false },
        };

        object Output(RawOutput o) => new
        {
            scriptpubkey_address = Script.FromBytesUnsafe(o.Script).GetDestinationAddress(link.Network)?.ToString() ?? string.Empty,
            value = o.Value,
        };
    }

    /// <summary>One server: its connection, opened when first needed and again after it drops.</summary>
    private sealed class Server(ElectrumEndpoint endpoint, Func<ElectrumEndpoint, CancellationToken, Task<Stream>> connect) : IDisposable
    {
        private readonly SemaphoreSlim _opening = new(1, 1);
        private Link? _link;
        private bool _disposed;

        public async Task<Link> OpenAsync(CancellationToken ct)
        {
            await _opening.WaitAsync(ct);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_link is { IsOpen: true } open) return open;
                _link?.Dispose();
                _link = null;

                var stream = await connect(endpoint, ct);
                var link = new Link(endpoint.Tls ? await SecureAsync(stream, ct) : stream);
                try
                {
                    await link.IdentifyAsync(ct);
                }
                catch
                {
                    link.Dispose();
                    throw;
                }
                if (_disposed) { link.Dispose(); throw new ObjectDisposedException(nameof(Server)); }
                return _link = link;
            }
            finally
            {
                _opening.Release();
            }
        }

        private async Task<Stream> SecureAsync(Stream stream, CancellationToken ct)
        {
            string? seen = null;
            var tls = new SslStream(stream, leaveInnerStreamOpen: false);
            try
            {
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = endpoint.Host,
                    EnabledSslProtocols = PublicHttp.AllowedTls,
                    RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                    {
                        if (certificate is null) return false;
                        seen = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
                        return endpoint.CertificateSha256 is { } pin ? seen == pin : errors == SslPolicyErrors.None;
                    },
                }, ct);
                return tls;
            }
            catch (AuthenticationException) when (seen is not null && seen != endpoint.CertificateSha256)
            {
                tls.Dispose();
                throw new ElectrumCertificateException(seen);
            }
            catch
            {
                tls.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _link?.Dispose();
        }
    }

    /// <summary>The server's own error answer.</summary>
    private sealed class ElectrumErrorException(string message) : Exception(message);

    /// <summary>An open connection: JSON-RPC, one message a line, answers matched to questions by id.</summary>
    private sealed class Link : IDisposable
    {
        /// <summary>The largest answer read: a full block's worth of one transaction is 8 MB of hex.</summary>
        private const int MaxLine = 16 * 1024 * 1024;

        private const int MaxCached = 500;

        private readonly Stream _stream;
        private readonly CancellationTokenSource _closed = new();
        private readonly SemaphoreSlim _writing = new(1, 1);
        private readonly SemaphoreSlim _slots = new(32, 32);   // questions in flight: a server drops a client that floods it
        private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _waiting = new();
        private readonly ConcurrentDictionary<string, RawTransaction> _transactions = new();
        private readonly ConcurrentDictionary<long, long> _blockTimes = new();
        private int _lastId;

        public Link(Stream stream)
        {
            _stream = stream;
            _ = ReadAsync();
        }

        public bool IsOpen => !_closed.IsCancellationRequested;

        /// <summary>The network whose first block the server holds.</summary>
        public NBitcoin.Network Network { get; private set; } = NBitcoin.Network.Main;

        public async Task IdentifyAsync(CancellationToken ct)
        {
            await CallAsync("server.version", [PublicHttp.UserAgent, "1.4"], ct);
            var header = await HeaderAsync(0, ct);
            var genesis = new uint256(SHA256.HashData(SHA256.HashData(header)));
            Network = new[] { NBitcoin.Network.Main, Litecoin.Instance.Mainnet }.FirstOrDefault(n => n.GenesisHash == genesis)
                      ?? throw new FormatException("the server is on neither the Bitcoin nor the Litecoin main network");
        }

        public async Task<RawTransaction> TransactionAsync(string txId, CancellationToken ct)
        {
            if (_transactions.TryGetValue(txId, out var known)) return known;
            var hex = (await CallAsync("blockchain.transaction.get", [txId], ct)).GetString()!;
            var tx = RawTransaction.Parse(Convert.FromHexString(hex));
            if (tx.TxId != txId) throw new FormatException("the server sent a different transaction from the one asked for");
            if (_transactions.Count >= MaxCached) _transactions.Clear();
            return _transactions[txId] = tx;
        }

        public async Task<long> BlockTimeAsync(long height, CancellationToken ct)
        {
            if (_blockTimes.TryGetValue(height, out var known)) return known;
            return _blockTimes[height] = BitConverter.ToUInt32(await HeaderAsync(height, ct), 68);
        }

        private async Task<byte[]> HeaderAsync(long height, CancellationToken ct)
        {
            var header = Convert.FromHexString((await CallAsync("blockchain.block.header", [height], ct)).GetString()!);
            return header.Length == 80 ? header : throw new FormatException("a block header is 80 bytes");
        }

        public async Task<JsonElement> CallAsync(string method, object[] parameters, CancellationToken ct)
        {
            await _slots.WaitAsync(ct);
            var id = Interlocked.Increment(ref _lastId);
            var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiting[id] = answer;
            try
            {
                if (!IsOpen) throw new IOException("the connection is closed");
                var line = JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id, method, @params = parameters });
                await _writing.WaitAsync(ct);
                try
                {
                    // A line cut short would garble every question after it, so once begun it is not cancelled.
                    await _stream.WriteAsync((byte[])[.. line, (byte)'\n'], _closed.Token);
                    await _stream.FlushAsync(_closed.Token);
                }
                catch
                {
                    Close(new IOException("the connection was lost"));
                    throw;
                }
                finally
                {
                    _writing.Release();
                }
                return await answer.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new IOException("the connection was closed");
            }
            finally
            {
                _waiting.TryRemove(id, out _);
                _slots.Release();
            }
        }

        private async Task ReadAsync()
        {
            Exception reason = new IOException("the server closed the connection");
            try
            {
                var buffer = new byte[64 * 1024];
                using var line = new MemoryStream();
                int read;
                while ((read = await _stream.ReadAsync(buffer, _closed.Token)) > 0)
                {
                    var rest = buffer.AsMemory(0, read);
                    for (int end; (end = rest.Span.IndexOf((byte)'\n')) >= 0; rest = rest[(end + 1)..])
                    {
                        line.Write(rest.Span[..end]);
                        Accept(line.GetBuffer().AsMemory(0, (int)line.Length));
                        line.SetLength(0);
                    }
                    line.Write(rest.Span);
                    if (line.Length > MaxLine) throw new IOException("an answer was too long");
                }
            }
            catch (Exception ex)
            {
                reason = ex as IOException ?? new IOException(ex.Message, ex);
            }
            Close(reason);
        }

        private void Accept(ReadOnlyMemory<byte> line)
        {
            if (line.Span.Trim((byte)'\r').IsEmpty) return;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            // A line with no id of ours is a notice of a new block, which nothing here waits for.
            if (!root.TryGetProperty("id", out var idValue) || idValue.ValueKind != JsonValueKind.Number ||
                !idValue.TryGetInt32(out var id) || !_waiting.TryGetValue(id, out var waiting)) return;

            if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
            {
                var text = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var message) ? message.ToString() : error.ToString();
                waiting.TrySetException(new ElectrumErrorException(text));
            }
            else if (root.TryGetProperty("result", out var result)) waiting.TrySetResult(result.Clone());
            else waiting.TrySetException(new FormatException("an answer without a result"));
        }

        private void Close(Exception reason)
        {
            _closed.Cancel();
            _stream.Dispose();
            foreach (var waiting in _waiting.Values) waiting.TrySetException(reason);
        }

        public void Dispose() => Close(new IOException("the connection was closed"));
    }
}
