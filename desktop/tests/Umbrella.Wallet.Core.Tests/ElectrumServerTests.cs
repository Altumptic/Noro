using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using NBitcoin;
using NBitcoin.Altcoins;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Core.Utxo;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// Bitcoin and Litecoin read from the user's own Electrum server (roadmap P1.5), through the same calls the
/// wallet makes to an Esplora one. The server here speaks the protocol on loopback, with real scripts and
/// transactions whose ids are checked.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class ElectrumServerTests : IDisposable
{
    private static readonly NBitcoin.Network Ltc = Litecoin.Instance.Mainnet;

    public ElectrumServerTests() => Reset();

    public void Dispose()
    {
        Reset();
        TestDataIsolation.GoOffline();
    }

    private static void Reset()
    {
        ChainEndpoints.ClearAll();
        PublicHttp.SetRequireProxy(false);
        PublicHttp.SetProxy(null);
    }

    [Theory]
    [InlineData("BTC", "ssl://electrum.example.org:50002", "ssl://electrum.example.org:50002")]
    [InlineData("LTC", " SSL://Electrum.Example.org:50002/ ", "ssl://electrum.example.org:50002")]
    [InlineData("BTC", "tcp://127.0.0.1:50001", "tcp://127.0.0.1:50001")]
    [InlineData("BTC", "tcp://abcdef.onion:50001", "tcp://abcdef.onion:50001")]
    [InlineData("BTC", "tcp://[::1]:50001", "tcp://[::1]:50001")]
    public void An_electrum_address_is_accepted(string symbol, string typed, string kept)
    {
        Assert.Equal(EndpointRejection.None, ChainEndpoints.Validate(symbol, typed, out var normalised));
        Assert.Equal(kept, normalised);
        Assert.Equal(EndpointRejection.None, ChainEndpoints.Validate(symbol, normalised, out var again));   // survives a restart
        Assert.Equal(normalised, again);
    }

    [Theory]
    [InlineData("BTC", "tcp://electrum.example.org:50001", EndpointRejection.InsecureScheme)]
    [InlineData("BTC", "ssl://electrum.example.org", EndpointRejection.BadElectrum)]                 // no port
    [InlineData("BTC", "ssl://electrum.example.org:50002/api", EndpointRejection.BadElectrum)]
    [InlineData("BTC", "ssl://electrum.example.org:50002/sha256:1234", EndpointRejection.BadElectrum)]
    [InlineData("ETH", "ssl://electrum.example.org:50002", EndpointRejection.BadElectrum)]
    public void An_electrum_address_that_would_not_be_safe_or_work_is_refused(string symbol, string typed, EndpointRejection expected)
    {
        Assert.Equal(expected, ChainEndpoints.Validate(symbol, typed, out _));
    }

    [Theory]
    [InlineData("BTC")]
    [InlineData("LTC")]
    public async Task Balance_coins_and_history_are_read(string symbol)
    {
        var network = symbol == "BTC" ? NBitcoin.Network.Main : Ltc;
        var wallet = new Wallet(network);
        using var server = new FakeElectrum(network, wallet);
        ChainEndpoints.SetOverride(symbol, server.Url);
        var explorer = EsploraUtxoExplorer.For(symbol);

        Assert.Equal(new AddressActivity(true, 2), await explorer.GetActivityAsync(wallet.Address, default));
        Assert.Equal(new AddressActivity(false, 0), await explorer.GetActivityAsync(new Key().PubKey.GetAddress(ScriptPubKeyType.Segwit, network).ToString(), default));

        var coin = Assert.Single(await explorer.GetUtxosAsync(wallet.Address, default));
        Assert.Equal(new ExplorerUtxo(wallet.Change.TxId, 1, 60_000, true), coin);

        var own = new HashSet<string> { wallet.Address };
        var history = (await new OnChainHistoryClient().GetEsploraAsync(server.Url, wallet.Address, own, symbol, "https://x/", default)).Rows;
        Assert.Equal(2, history.Count);
        Assert.Equal(("Sent", "0.0003"), (history[0].Kind, history[0].Amount));        // newest first; what left the wallet, not the change
        Assert.Equal(("Received", "0.001"), (history[1].Kind, history[1].Amount));
        Assert.Equal(1_700_000_000_000, history[1].UnixMs);
    }

    [Fact]
    public async Task A_payment_goes_out_and_a_refusal_keeps_the_nodes_reason()
    {
        var wallet = new Wallet(NBitcoin.Network.Main);
        using var server = new FakeElectrum(NBitcoin.Network.Main, wallet);
        var http = PublicHttp.For(PublicHttp.NetworkPurpose.Broadcast);

        using var sent = await http.PostAsync($"{server.Url}/tx", new StringContent(wallet.Change.Hex));
        Assert.True(sent.IsSuccessStatusCode);
        Assert.Equal(wallet.Change.TxId, await sent.Content.ReadAsStringAsync());

        using var refused = await http.PostAsync($"{server.Url}/tx", new StringContent("00"));
        var body = await refused.Content.ReadAsStringAsync();
        Assert.Equal(UtxoBroadcastAnswer.Rejected, UtxoBroadcast.Classify(refused.IsSuccessStatusCode, body));

        Assert.Equal(wallet.Funding.Hex, Convert.ToHexString(
            await new EsploraUtxoExplorer(server.Url).GetTransactionBytesAsync(wallet.Funding.TxId, default)).ToLowerInvariant());

        using var fees = JsonDocument.Parse(await http.GetStringAsync($"{server.Url}/fee-estimates"));
        Assert.Equal(12.0, fees.RootElement.GetProperty("6").GetDouble(), 6);
    }

    [Fact]
    public async Task The_test_button_names_the_wrong_network_and_an_unknown_certificate()
    {
        using var litecoin = new FakeElectrum(Ltc, new Wallet(Ltc));
        Assert.Equal(900_000, (await EndpointProbe.CheckAsync("LTC", litecoin.Url)).BlockHeight);
        Assert.True((await EndpointProbe.CheckAsync("BTC", litecoin.Url)) is { Ok: false, OtherNetwork: true });

        using var secure = new FakeElectrum(NBitcoin.Network.Main, new Wallet(NBitcoin.Network.Main), tls: true);
        var check = await EndpointProbe.CheckAsync("BTC", secure.Url);
        Assert.False(check.Ok);
        Assert.Equal(secure.CertificateSha256, check.CertificateSha256);

        // The fingerprint the wallet showed is what makes it accept that certificate, and only that one.
        Assert.True((await EndpointProbe.CheckAsync("BTC", $"{secure.Url}/sha256:{check.CertificateSha256}")).Ok);
        Assert.False((await EndpointProbe.CheckAsync("BTC", $"{secure.Url}/sha256:{new string('0', 64)}")).Ok);
    }

    [Fact]
    public async Task An_address_of_another_network_is_an_error_not_an_empty_wallet()
    {
        using var server = new FakeElectrum(NBitcoin.Network.Main, new Wallet(NBitcoin.Network.Main));
        var explorer = new EsploraUtxoExplorer(server.Url);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => explorer.GetActivityAsync(new Wallet(Ltc).Address, default));
    }

    [Fact]
    public async Task A_transaction_that_does_not_hash_to_its_id_is_refused()
    {
        var wallet = new Wallet(NBitcoin.Network.Main);
        using var server = new FakeElectrum(NBitcoin.Network.Main, wallet) { SwapTransactions = true };
        var http = PublicHttp.For(PublicHttp.NetworkPurpose.ChainData);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetAsync($"{server.Url}/address/{wallet.Address}/txs"));
    }

    [Fact]
    public async Task A_dropped_connection_is_opened_again()
    {
        var wallet = new Wallet(NBitcoin.Network.Main);
        using var server = new FakeElectrum(NBitcoin.Network.Main, wallet);
        var explorer = new EsploraUtxoExplorer(server.Url);
        Assert.True((await explorer.GetActivityAsync(wallet.Address, default)).Used);
        server.DropAll();
        Assert.True((await explorer.GetActivityAsync(wallet.Address, default)).Used);
        Assert.Equal(2, server.Connections);
    }

    [Fact]
    public async Task Tor_only_without_tor_refuses_an_electrum_server_too()
    {
        using var server = new FakeElectrum(NBitcoin.Network.Main, new Wallet(NBitcoin.Network.Main));
        PublicHttp.SetRequireProxy(true);
        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => PublicHttp.Shared.GetAsync($"{server.Url}/blocks/tip/height"));
        Assert.Contains(PublicHttp.KillSwitchRefusal, refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, server.Connections);
    }

    [Fact]
    public void Litecoin_mweb_data_is_passed_over()
    {
        var plain = new Wallet(Ltc).Funding;
        var bytes = Convert.FromHexString(plain.Hex);
        // Flag 8: extension data between the outputs and the lock time, here the empty marker HogEx carries.
        byte[] withMweb = [.. bytes[..4], 0, 8, .. bytes[4..^4], 0, .. bytes[^4..]];
        Assert.Equal(plain.TxId, RawTransaction.Parse(withMweb).TxId);
        Assert.Throws<FormatException>(() => RawTransaction.Parse(bytes.AsSpan(0, bytes.Length - 5)));
        Assert.Throws<FormatException>(() => RawTransaction.Parse([1, 0, 0, 0, 0xff, 255, 255, 255, 255, 255, 255, 255, 255, 0]));
    }

    private sealed record Tx(string TxId, string Hex);

    /// <summary>An address that received 0.001 and then paid 0.0003 with 0.0006 of change.</summary>
    private sealed class Wallet
    {
        public Wallet(NBitcoin.Network network)
        {
            var key = new Key();
            Address = key.PubKey.GetAddress(ScriptPubKeyType.Segwit, network).ToString();
            var script = BitcoinAddress.Create(Address, network).ScriptPubKey;
            ScriptHash = ElectrumHash(script);

            var funding = network.CreateTransaction();
            funding.Inputs.Add(new OutPoint(uint256.Zero, uint.MaxValue), new Script(Op.GetPushOp([1, 2, 3])));
            funding.Outputs.Add(Money.Satoshis(100_000), script);
            Funding = new(funding.GetHash().ToString(), funding.ToHex());

            var change = network.CreateTransaction();
            change.Inputs.Add(new OutPoint(funding, 0));
            change.Inputs[0].WitScript = new WitScript(Op.GetPushOp(new byte[64]));
            change.Outputs.Add(Money.Satoshis(30_000), new Key().PubKey.GetScriptPubKey(ScriptPubKeyType.Segwit));
            change.Outputs.Add(Money.Satoshis(60_000), script);
            Change = new(change.GetHash().ToString(), change.ToHex());
        }

        public string Address { get; }
        public string ScriptHash { get; }
        public Tx Funding { get; }
        public Tx Change { get; }

        private static string ElectrumHash(Script script) =>
            Convert.ToHexString(SHA256.HashData(script.ToBytes()).Reverse().ToArray()).ToLowerInvariant();
    }

    /// <summary>The part of the Electrum protocol (1.4) the wallet uses, for one address.</summary>
    private sealed class FakeElectrum : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly ConcurrentBag<TcpClient> _clients = [];
        private readonly NBitcoin.Network _network;
        private readonly Wallet _wallet;
        private readonly X509Certificate2? _certificate;

        public FakeElectrum(NBitcoin.Network network, Wallet wallet, bool tls = false)
        {
            (_network, _wallet) = (network, wallet);
            if (tls)
            {
                using var key = RSA.Create(2048);
                var request = new CertificateRequest("CN=home", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
                _certificate = new X509Certificate2(made.Export(X509ContentType.Pfx));
            }
            _listener.Start();
            _ = AcceptAsync();
        }

        public string Url => $"{(_certificate is null ? "tcp" : "ssl")}://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
        public string CertificateSha256 => Convert.ToHexString(SHA256.HashData(_certificate!.RawData));
        public int Connections => _clients.Count;
        public bool SwapTransactions { get; init; }

        public void DropAll()
        {
            foreach (var client in _clients) client.Client.Shutdown(SocketShutdown.Both);
            Thread.Sleep(200);   // until the wallet's side has seen it
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    var client = await _listener.AcceptTcpClientAsync();
                    _clients.Add(client);
                    _ = ServeAsync(client);
                }
            }
            catch { /* stopped */ }
        }

        private async Task ServeAsync(TcpClient client)
        {
            try
            {
                Stream stream = client.GetStream();
                if (_certificate is not null)
                {
                    var secure = new SslStream(stream);
                    await secure.AuthenticateAsServerAsync(_certificate);
                    stream = secure;
                }
                using var reader = new StreamReader(stream, Encoding.UTF8);
                while (await reader.ReadLineAsync() is { } line)
                {
                    using var doc = JsonDocument.Parse(line);
                    var id = doc.RootElement.GetProperty("id").GetInt32();
                    var p = doc.RootElement.GetProperty("params").EnumerateArray().Select(e => e.ToString()).ToArray();
                    string answer;
                    try { answer = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result = Answer(doc.RootElement.GetProperty("method").GetString()!, p) }); }
                    catch (InvalidOperationException ex) { answer = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error = new { code = 1, message = ex.Message } }); }
                    // A notice nobody asked for, as a server sends for every new block.
                    await stream.WriteAsync(Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"method\":\"blockchain.headers.subscribe\",\"params\":[]}\n" + answer + "\n"));
                }
            }
            catch { /* the client left */ }
        }

        private object Answer(string method, string[] p)
        {
            var mine = p.Length > 0 && p[0] == _wallet.ScriptHash;
            switch (method)
            {
                case "server.version": return new[] { "Fake 1.0", "1.4" };
                case "blockchain.headers.subscribe": return new { height = 900_000, hex = "" };
                case "blockchain.estimatefee": return 0.00012;
                case "blockchain.block.header":
                    var header = _network.GetGenesis().Header.ToBytes();
                    if (p[0] != "0") BitConverter.GetBytes(1_700_000_000u).CopyTo(header, 68);
                    return Convert.ToHexString(header);
                case "blockchain.scripthash.get_balance": return new { confirmed = mine ? 60_000 : 0, unconfirmed = 0 };
                case "blockchain.scripthash.get_history":
                    return mine ? new object[] { new { tx_hash = _wallet.Funding.TxId, height = 100 }, new { tx_hash = _wallet.Change.TxId, height = 200 } } : [];
                case "blockchain.scripthash.listunspent":
                    return mine ? new object[] { new { tx_hash = _wallet.Change.TxId, tx_pos = 1, value = 60_000, height = 200 } } : [];
                case "blockchain.transaction.get":
                    return p[0] == _wallet.Funding.TxId != SwapTransactions ? _wallet.Funding.Hex : _wallet.Change.Hex;
                case "blockchain.transaction.broadcast":
                    return p[0] == _wallet.Change.Hex ? _wallet.Change.TxId
                        : throw new InvalidOperationException("the transaction was rejected by network rules.\n\nTX decode failed");
                default: throw new InvalidOperationException("unknown method");
            }
        }

        public void Dispose()
        {
            _listener.Stop();
            foreach (var client in _clients) client.Dispose();
            _certificate?.Dispose();
        }
    }
}
