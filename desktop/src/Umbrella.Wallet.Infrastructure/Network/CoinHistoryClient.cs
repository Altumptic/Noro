using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Numerics;
using System.Text.Json;
using Umbrella.Wallet.Core.Safety;

namespace Umbrella.Wallet.Infrastructure.Network;

/// <summary>
/// Transaction history for the coins that had none: Nano, Decred, Dogecoin and transparent Zcash.
///
/// Each is read from the server its balance already comes from (the user's chosen one where the wallet
/// lets them choose), so the history adds no new party that learns the address — except Dogecoin and Litecoin,
/// see below. A server that does not answer is said to have not answered (<see cref="HistoryRead"/>): an
/// empty list means nothing happened, and only that.
///
/// The UTXO coins are judged as a whole wallet, not address by address: a transaction's effect is what
/// it paid to the wallet's addresses minus what it spent from them, so change coming back is netted out
/// of "sent" — the same rule as Bitcoin's history.
/// </summary>
public sealed class CoinHistoryClient
{
    private readonly HttpClient? _http;
    private readonly OlderPages _older;

    private HttpClient Http => _http ?? PublicHttp.For(PublicHttp.NetworkPurpose.ChainData);

    /// <summary>A reader on its own. A wallet's readers share their pages: see <see cref="WalletHistory"/>.</summary>
    public CoinHistoryClient() : this(null, new OlderPages())
    {
    }

    internal CoinHistoryClient(HttpClient? http, OlderPages older)
    {
        _http = http;
        _older = older;
    }

    // --- Nano ----------------------------------------------------------------------------------------

    /// <summary>The account's pocketed blocks, newest first, from the listed nodes in turn (the user's
    /// choice, when there is one, alone).</summary>
    public Task<HistoryRead> GetNanoAsync(string address, int count = 25, CancellationToken ct = default)
    {
        var account = address.ToLowerInvariant();
        var servers = ChainEndpoints.Candidates("XNO", "https://rpc.nano.to");
        // A block's hash is the same at every node, so the pages behind can come from any of them.
        return _older.PageAsync("XNO:" + account, (head, c) =>
            OlderPages.FirstAnswerAsync(servers, (server, token) => NanoPageAsync(server, account, count, head, token), c), ct);
    }

    private async Task<SourcePage?> NanoPageAsync(string server, string account, int count, string? head, CancellationToken ct)
    {
        var request = new Dictionary<string, string>
        {
            ["action"] = "account_history", ["account"] = account, ["count"] = count.ToString(CultureInfo.InvariantCulture),
        };
        if (head is not null) request["head"] = head;
        using var res = await Http.PostAsJsonAsync(server, request, ct);
        if (!res.IsSuccessStatusCode) return null;
        var json = await res.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (Str(root, "error") == "Account not found") return new SourcePage([], null);
        // An account with no blocks is answered with "" where the list would be.
        if (!root.TryGetProperty("history", out var history) ||
            !(history.ValueKind == JsonValueKind.Array || history.ValueKind == JsonValueKind.String && history.GetString() == ""))
            return null;
        var previous = Str(root, "previous");
        return new SourcePage(ParseNano(json), previous.Length > 0 ? previous : null);
    }

    /// <summary>
    /// The sends and receives in an <c>account_history</c> answer. Amounts are raw (10^30 per XNO).
    /// Only confirmed blocks are listed; an unconfirmed one is not money that moved yet.
    /// </summary>
    public static List<ChainTx> ParseNano(string json)
    {
        var list = new List<ChainTx>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("history", out var history) || history.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var block in history.EnumerateArray())
        {
            var type = Str(block, "type");
            if (type is not ("send" or "receive")) continue;
            if (Str(block, "confirmed") == "false") continue;
            var amount = OnChainHistoryClient.ScaleDown(Str(block, "amount"), 30);
            if (amount == "0") continue;
            var hash = Str(block, "hash");
            var seconds = Long(block, "local_timestamp");
            list.Add(new ChainTx(
                type == "receive" ? "Received" : "Sent", "XNO", amount, Str(block, "account"),
                seconds * 1000, $"https://nanolooker.com/block/{hash}", hash));
        }

        return list;
    }

    // --- Decred --------------------------------------------------------------------------------------

    /// <summary>
    /// Decred transactions touching any of the wallet's addresses, from dcrdata — or, when it does not
    /// answer in time, from the next dcrdata server (the user's choice stays the only one asked).
    /// </summary>
    public Task<HistoryRead> GetDecredAsync(
        IReadOnlyCollection<string> addresses, int count = 25, CancellationToken ct = default)
    {
        if (addresses.Count == 0) return Task.FromResult(HistoryRead.Of([]));
        var own = addresses.ToList();
        var servers = ChainEndpoints.Candidates("DCR", "https://dcrdata.decred.org");
        return _older.PageAsync("DCR:" + own[0], (cursor, c) =>
            OlderPages.FirstAnswerAsync(servers, (server, token) => DecredPageAsync(server, own, cursor, count, token), c), ct);
    }

    private async Task<SourcePage?> DecredPageAsync(
        string server, IReadOnlyList<string> own, string? cursor, int count, CancellationToken ct)
    {
        var from = cursor is null ? 0 : int.Parse(cursor, CultureInfo.InvariantCulture);
        var joined = string.Join(",", own.Select(Uri.EscapeDataString));
        using var res = await Http.GetAsync($"{server}/insight/api/addrs/{joined}/txs?from={from}&to={from + count}", ct);
        if (!res.IsSuccessStatusCode) return null;
        var json = await res.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return null;

        var listed = items.GetArrayLength();
        var read = from + listed;
        var more = listed > 0 &&
                   (doc.RootElement.TryGetProperty("totalItems", out var total) && total.TryGetInt64(out var all) ? read < all : listed >= count);
        // Linked to the Decred project's explorer whichever server answered: the same link the Send
        // screen stores, so a payment made here is one row.
        return new SourcePage(ParseInsight(json, own, "DCR", hash => $"https://dcrdata.decred.org/tx/{hash}"),
            more ? read.ToString(CultureInfo.InvariantCulture) : null);
    }

    /// <summary>
    /// An Insight <c>addrs/…/txs</c> page as wallet transactions: what the transaction paid to the
    /// wallet's addresses minus what it spent from them. Positive is a receive; negative is a send, its
    /// amount including the fee (what left the wallet); zero (moving coins between its own addresses
    /// for nothing) is left out.
    /// </summary>
    public static List<ChainTx> ParseInsight(
        string json, IReadOnlyCollection<string> own, string symbol, Func<string, string> explorer)
    {
        var list = new List<ChainTx>();
        var mine = new HashSet<string>(own, StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return list;

        foreach (var tx in items.EnumerateArray())
        {
            decimal paidIn = 0, spent = 0;
            string? from = null, to = null;
            if (tx.TryGetProperty("vin", out var vin) && vin.ValueKind == JsonValueKind.Array)
            {
                foreach (var input in vin.EnumerateArray())
                {
                    var addr = Str(input, "addr");
                    if (mine.Contains(addr)) spent += Dec(input, "value");
                    else if (addr.Length > 0) from ??= addr;
                }
            }

            if (tx.TryGetProperty("vout", out var vout) && vout.ValueKind == JsonValueKind.Array)
            {
                foreach (var output in vout.EnumerateArray())
                {
                    var value = Dec(output, "value");
                    var addresses = output.TryGetProperty("scriptPubKey", out var spk) &&
                                    spk.TryGetProperty("addresses", out var a) && a.ValueKind == JsonValueKind.Array
                        ? a.EnumerateArray().Select(x => x.GetString() ?? "").ToList()
                        : [];
                    if (addresses.Any(mine.Contains)) paidIn += value;
                    else if (addresses.Count > 0) to ??= addresses[0];
                }
            }

            var net = paidIn - spent;
            if (net == 0) continue;
            var hash = Str(tx, "txid");
            var seconds = Long(tx, "time");
            if (seconds == 0) seconds = Long(tx, "blocktime");
            list.Add(new ChainTx(
                net > 0 ? "Received" : "Sent", symbol, Amount(Math.Abs(net)),
                (net > 0 ? from : to) ?? "", seconds * 1000, explorer(hash), hash));
        }

        return list;
    }

    // --- Dogecoin and Litecoin -----------------------------------------------------------------------

    /// <summary>
    /// A coin read from two explorers. BlockCypher, where its balance, fees and sending come from, allows a
    /// hundred keyless calls an hour, and history spent them: a send could then find no fee. So 3xpl is asked
    /// first and BlockCypher only for what 3xpl did not answer — and not at all once it has refused.
    /// </summary>
    private sealed record UtxoCoin(string Symbol, string Chain, string Module, string Blockcypher);

    private static readonly UtxoCoin Dogecoin = new("DOGE", "dogecoin", "dogecoin-main", "doge");
    private static readonly UtxoCoin Litecoin = new("LTC", "litecoin", "litecoin-main", "ltc");

    private const string BlockcypherRoot = "https://api.blockcypher.com";
    private const string FromThreeXpl = "3xpl";
    private const string FromBlockcypher = "blockcypher";

    /// <summary>How many events one 3xpl read asks for.</summary>
    private const int UtxoEvents = 100;

    /// <summary>Dogecoin transactions across the wallet's addresses, from the user's server when they chose one.</summary>
    public Task<HistoryRead> GetDogecoinAsync(
        IReadOnlyCollection<string> addresses, int limit = HistoryPage.BlockCypher, CancellationToken ct = default) =>
        UtxoAsync(Dogecoin, addresses, limit, ct);

    /// <summary>Litecoin transactions across the wallet's addresses — litecoinspace, the old source, stopped
    /// answering address lookups.</summary>
    public Task<HistoryRead> GetLitecoinAsync(
        IReadOnlyCollection<string> addresses, int limit = HistoryPage.BlockCypher, CancellationToken ct = default) =>
        // A Litecoin server the user chose speaks Esplora and is read by OnChainHistoryClient: nobody else is asked.
        ChainEndpoints.OverrideFor("LTC") is null ? UtxoAsync(Litecoin, addresses, limit, ct) : Task.FromResult(HistoryRead.NoAnswer);

    /// <summary>
    /// The wallet's addresses read one by one and added up together (<see cref="MovementLedger"/>): change
    /// that comes back to another of its addresses must not make a payment look larger than it was.
    /// </summary>
    private async Task<HistoryRead> UtxoAsync(
        UtxoCoin coin, IReadOnlyCollection<string> addresses, int limit, CancellationToken ct)
    {
        if (addresses.Count == 0) return HistoryRead.Of([]);
        var own = addresses.Distinct(StringComparer.Ordinal).ToList();
        var ledger = _older.LedgerFor(coin.Symbol);

        var unread = own;
        // A server the user chose is the only one asked.
        if (ChainEndpoints.OverrideFor(coin.Symbol) is null)
        {
            var missed = new List<string>();
            var failures = 0;
            foreach (var address in own)
            {
                // Two failures in a row and 3xpl is left alone for the rest: each one costs its full wait.
                var page = failures < 2 ? await OlderPages.AnswerAsync(c => EventsAsync(coin, address, 0, c), ct) : null;
                if (page is null)
                {
                    failures++;
                    missed.Add(address);
                }
                else
                {
                    failures = 0;
                    ledger.Add(address, FromThreeXpl, page, first: true);
                }
            }

            unread = missed;
        }

        var left = unread.Count;
        foreach (var address in unread)
        {
            var (page, refused) = await BlockcypherPageAsync(coin, address, limit, before: null, ct);
            if (refused) break;
            if (page is null) continue;
            ledger.Add(address, FromBlockcypher, page, first: true);
            left--;
        }

        var key = $"{coin.Symbol}:{own[0]}";
        OfferOlder(coin, key, own, limit);
        return Listed(coin, ledger, own, allReadNow: left == 0, complete: left == 0);
    }

    private void OfferOlder(UtxoCoin coin, string key, IReadOnlyList<string> own, int limit) =>
        _older.Remember(key, _older.LedgerFor(coin.Symbol).HasOlder(own) ? c => OlderUtxoAsync(coin, key, own, limit, c) : null);

    /// <summary>One more page of only the addresses whose unread pages hold the list back.</summary>
    private async Task<HistoryRead> OlderUtxoAsync(
        UtxoCoin coin, string key, IReadOnlyList<string> own, int limit, CancellationToken ct)
    {
        var ledger = _older.LedgerFor(coin.Symbol);
        var complete = true;
        var moved = false;
        foreach (var (address, from) in ledger.HeldBackBy(own))
        {
            var downTo = ledger.DownTo(address, from);
            var page = from == FromThreeXpl
                ? await OlderPages.AnswerAsync(c => EventsAsync(coin, address, ledger.PagesOf(address, from), c), ct)
                : (await BlockcypherPageAsync(coin, address, limit, downTo < MovementLedger.Unconfirmed ? downTo + 1 : null, ct)).Page;
            if (page is null)
            {
                complete = false;
                continue;
            }

            ledger.Add(address, from, page, first: false);
            // BlockCypher is asked from the lowest block read: one holding more than a page would be asked for ever.
            moved |= from == FromThreeXpl || !page.More || page.Oldest < downTo;
        }

        if (moved || !complete) OfferOlder(coin, key, own, limit);
        else _older.Remember(key, null);
        // Not every address was read just now: what is newer than the last full read is left as it is.
        return Listed(coin, ledger, own, allReadNow: false, complete);
    }

    private static HistoryRead Listed(
        UtxoCoin coin, MovementLedger ledger, IReadOnlyList<string> own, bool allReadNow, bool complete) =>
        new(ledger.Settled(own, allReadNow)
            .Select(m => UtxoRow(coin.Symbol, m.Moved, m.UnixMs, $"https://live.blockcypher.com/{coin.Blockcypher}/tx/{m.Hash}", m.Hash))
            .ToList(), complete);

    private Task<MovementPage?> EventsAsync(UtxoCoin coin, string address, int page, CancellationToken ct) =>
        ThreeXpl.EventsAsync(Http, coin.Chain, coin.Module, address, UtxoEvents, page, e => ThreeXpl.Movement(e, coin.Symbol), ct);

    /// <summary>One BlockCypher page. <c>Refused</c> when it says "too many requests", now or a little while ago.</summary>
    private async Task<(MovementPage? Page, bool Refused)> BlockcypherPageAsync(
        UtxoCoin coin, string address, int limit, long? before, CancellationToken ct)
    {
        var root = ChainEndpoints.Resolve(coin.Symbol, BlockcypherRoot).TrimEnd('/');
        if (ExplorerHttp.IsBenched(root)) return (null, true);
        try
        {
            var url = $"{root}/v1/{coin.Blockcypher}/main/addrs/{Uri.EscapeDataString(address)}?limit={limit}" +
                      (before is null ? "" : "&before=" + before.Value.ToString(CultureInfo.InvariantCulture));
            // Through the explorers' own gate, which spaces BlockCypher's requests apart.
            using var res = await ExplorerHttp.GetAsync(Http, url, ct, attempts: 1);
            if (res.StatusCode == HttpStatusCode.TooManyRequests)
            {
                ExplorerHttp.Bench(root, res.Headers.RetryAfter?.Delta);
                return (null, true);
            }

            return res.IsSuccessStatusCode
                ? (ParseBlockcypherPage(await res.Content.ReadAsStringAsync(ct), coin.Symbol), false)
                : (null, false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return (null, false);
        }
    }

    /// <summary>One address's answer as changes; null when it is not an answer about an address.</summary>
    private static MovementPage? ParseBlockcypherPage(string json, string symbol)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("address", out _)) return null;
        var movements = BlockcypherMovements(root, symbol).ToList();
        var oldest = movements.Count == 0 ? MovementLedger.Unconfirmed : movements.Min(m => m.Block);
        return new MovementPage(movements, oldest, root.TryGetProperty("hasMore", out var more) && more.ValueKind == JsonValueKind.True);
    }

    private static IEnumerable<Movement> BlockcypherMovements(JsonElement root, string symbol)
    {
        foreach (var name in new[] { "txrefs", "unconfirmed_txrefs" })
        {
            if (!root.TryGetProperty(name, out var refs) || refs.ValueKind != JsonValueKind.Array) continue;
            foreach (var r in refs.EnumerateArray())
            {
                var hash = Str(r, "tx_hash");
                if (hash.Length == 0) continue;
                var value = Long(r, "value");
                var signed = Long(r, "tx_input_n") == -1 ? value : -value;
                var at = DateTimeOffset.TryParse(Str(r, "confirmed"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var t) ? t.ToUnixTimeMilliseconds()
                    : DateTimeOffset.TryParse(Str(r, "received"), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out var u) ? u.ToUnixTimeMilliseconds() : 0;
                var height = r.TryGetProperty("block_height", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetInt64() : -1;
                yield return new Movement(hash, symbol, $"{hash}/{Long(r, "tx_input_n")}/{Long(r, "tx_output_n")}",
                    signed, height > 0 ? height : MovementLedger.Unconfirmed, at);
            }
        }
    }

    private static ChainTx UtxoRow(string symbol, BigInteger moved, long unixMs, string explorer, string hash) => new(
        moved.Sign > 0 ? "Received" : "Sent", symbol, Amount((decimal)BigInteger.Abs(moved) / 100_000_000m), "", unixMs, explorer, hash);

    /// <summary>
    /// BlockCypher <c>txrefs</c> from one or more of the wallet's addresses, netted per transaction: an
    /// output to the wallet (<c>tx_input_n</c> −1) adds, an input spent from it (<c>tx_output_n</c> −1)
    /// subtracts. Values are in the coin's smallest unit (10^-8).
    /// </summary>
    public static List<ChainTx> ParseBlockcypherRefs(IEnumerable<string> pages, string symbol, Func<string, string> explorer)
    {
        var all = new List<Movement>();
        foreach (var page in pages)
        {
            using var doc = JsonDocument.Parse(page);
            all.AddRange(BlockcypherMovements(doc.RootElement, symbol));
        }

        return MovementLedger.Net(all)
            .OrderByDescending(m => m.UnixMs)
            .Select(m => UtxoRow(symbol, m.Moved, m.UnixMs, explorer(m.Hash), m.Hash))
            .ToList();
    }

    // --- Zcash (transparent) -------------------------------------------------------------------------

    /// <summary>How many transactions Blockchair is asked for.</summary>
    private const int ZcashListed = 25;

    /// <summary>Transparent ZEC transactions for a t-address: Blockchair, then 3xpl — the same two sources,
    /// in the same order, as its balance. What lies behind the newest is read from 3xpl.</summary>
    public async Task<HistoryRead> GetZcashAsync(string address, CancellationToken ct = default)
    {
        var source = "ZEC:" + address;
        var listed = await OlderPages.AnswerAsync(c => BlockchairZcashAsync(address, c), ct);
        if (listed is { Rows.Count: > 0 })
        {
            // From 3xpl's newest page on: the two count differently, and what is met twice is listed once.
            if (listed.Next is not null) _older.RememberFirst(source, c => ZcashEventsAsync(source, address, c));
            return HistoryRead.Of(listed.Rows);
        }

        // Blockchair turns busy IPs (Tor exits among them) away, and can say nothing about an address it has
        // not indexed: 3xpl has the last word, unless only Blockchair answered.
        var events = await ZcashEventsAsync(source, address, ct);
        return events.Complete || listed is null ? events : HistoryRead.Of(listed.Rows);
    }

    private async Task<SourcePage?> BlockchairZcashAsync(string address, CancellationToken ct)
    {
        using var res = await Http.GetAsync(
            $"https://api.blockchair.com/zcash/dashboards/address/{Uri.EscapeDataString(address)}?transaction_details=true&limit={ZcashListed}", ct);
        if (!res.IsSuccessStatusCode) return null;
        var json = await res.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
        var full = data.EnumerateObject().Any(e =>
            e.Value.TryGetProperty("transactions", out var txs) && txs.ValueKind == JsonValueKind.Array && txs.GetArrayLength() >= ZcashListed);
        return new SourcePage(ParseBlockchairZcash(json, address), full ? "3xpl" : null);
    }

    private Task<HistoryRead> ZcashEventsAsync(string source, string address, CancellationToken ct) =>
        _older.MovementsAsync(source,
            (page, c) => ThreeXpl.EventsAsync(Http, "zcash", "zcash-main", address, 100, page, e => ThreeXpl.Movement(e, "ZEC"), c),
            moved => ZcashRow(moved), ct);

    private static ChainTx ZcashRow(NetMovement moved) => new(
        moved.Moved.Sign > 0 ? "Received" : "Sent", "ZEC", Amount((decimal)BigInteger.Abs(moved.Moved) / 100_000_000m), "",
        moved.UnixMs, ZcashExplorer(moved.Hash), moved.Hash);

    /// <summary>Blockchair's address dashboard: each transaction's <c>balance_change</c> in zatoshi and
    /// its UTC time.</summary>
    public static List<ChainTx> ParseBlockchairZcash(string json, string address)
    {
        var list = new List<ChainTx>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return list;
        foreach (var entry in data.EnumerateObject())
        {
            if (!entry.Value.TryGetProperty("transactions", out var txs) || txs.ValueKind != JsonValueKind.Array) continue;
            foreach (var tx in txs.EnumerateArray())
            {
                var change = Long(tx, "balance_change");
                if (change == 0) continue;
                var hash = Str(tx, "hash");
                var at = DateTime.TryParseExact(Str(tx, "time"), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t)
                    ? new DateTimeOffset(t, TimeSpan.Zero).ToUnixTimeMilliseconds() : 0;
                list.Add(new ChainTx(
                    change > 0 ? "Received" : "Sent", "ZEC", Amount(Math.Abs(change) / 100_000_000m), "",
                    at, ZcashExplorer(hash), hash));
            }
        }

        return list;
    }

    /// <summary>3xpl's events for a Zcash address: one or more signed <c>effect</c>s (zatoshi) per
    /// transaction, summed per transaction.</summary>
    public static List<ChainTx> Parse3xplZcash(string json) =>
        ThreeXpl.ParseEvents(json, "zcash-main", int.MaxValue, e => ThreeXpl.Movement(e, "ZEC")) is { } page
            ? MovementLedger.Net(page.Movements).Select(ZcashRow).ToList()
            : [];

    /// <summary>The link a ZEC send made here stores, scheme added — so the two collapse into one row.</summary>
    private static string ZcashExplorer(string hash) => $"https://blockchair.com/zcash/transaction/{hash}";

    // --- helpers -------------------------------------------------------------------------------------

    private static string Amount(decimal value) => value.ToString("0.########", CultureInfo.InvariantCulture);

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p)
            ? p.ValueKind switch
            {
                JsonValueKind.String => p.GetString() ?? "",
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Number => p.GetRawText(),
                _ => "",
            }
            : "";

    private static long Long(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var p)) return 0;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out var n)) return n;
        if (p.ValueKind == JsonValueKind.String &&
            long.TryParse(p.GetString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var s)) return s;
        return 0;
    }

    private static decimal Dec(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var p)) return 0;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetDecimal(out var d)) return d;
        return p.ValueKind == JsonValueKind.String &&
               decimal.TryParse(p.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : 0;
    }
}
