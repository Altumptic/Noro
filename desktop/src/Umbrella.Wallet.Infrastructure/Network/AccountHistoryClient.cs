using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Numerics;
using System.Text.Json;
using Umbrella.Wallet.Core.Safety;

namespace Umbrella.Wallet.Infrastructure.Network;

/// <summary>
/// Transaction history for account-based chains: XRP, Stellar, NEAR, Cosmos Hub and Polkadot.
///
/// XRP and Stellar are read from the SAME server the balance comes from — the one the user chose, or
/// the default — so showing history adds no new party that learns the address. A node of NEAR, Cosmos
/// or Polkadot keeps no complete per-account index, so those need an indexer, each declared on the
/// counterparty list. A server that does not answer is said to have not answered (<see cref="HistoryRead"/>):
/// an empty list means nothing happened, and only that.
///
/// The explorer links are exactly the ones the Send screen stores for a transaction, so a payment made
/// in this wallet and the same payment read back from the chain collapse into one row.
///
/// Cosmos Hub's ordinary public REST servers prune their transaction index: the same search for an
/// account with known sends answered with them once in nine tries across three servers, and "0" the
/// other eight. Its history therefore comes from an ARCHIVE node (CryptoCrew's, with the index from the
/// chain's start), never from a pruned one that would show "no transactions" for a reason nobody sees.
/// </summary>
public sealed class AccountHistoryClient
{
    private readonly HttpClient? _http;
    private readonly OlderPages _older;

    private HttpClient Http => _http ?? PublicHttp.For(PublicHttp.NetworkPurpose.ChainData);

    /// <summary>A reader on its own. A wallet's readers share their pages: see <see cref="WalletHistory"/>.</summary>
    public AccountHistoryClient() : this(null, new OlderPages())
    {
    }

    internal AccountHistoryClient(HttpClient? http, OlderPages older)
    {
        _http = http;
        _older = older;
    }

    /// <summary>Seconds between the Unix epoch and the XRP Ledger's (2000-01-01T00:00:00Z).</summary>
    private const long RippleEpoch = 946_684_800;

    // --- XRP -----------------------------------------------------------------------------------------

    /// <summary>
    /// XRP payments to and from an account, newest first, from the listed servers in turn (the user's choice,
    /// when there is one, alone). Only the default was asked, so a day it did not answer showed no history.
    /// </summary>
    public Task<HistoryRead> GetXrpAsync(string address, int limit = HistoryPage.Xrp, CancellationToken ct = default)
    {
        // s1 keeps recent ledgers only, so it is asked after the server with all of them.
        var servers = ChainEndpoints.Candidates("XRP", "https://xrplcluster.com")
            .OrderBy(s => s.Contains("//s1.ripple.com", StringComparison.OrdinalIgnoreCase))
            .ToList();
        return _older.PageAsync("XRP:" + address, (cursor, c) =>
        {
            // The marker is a place in ONE server's ledger: the pages behind are asked of the one that gave it.
            if (cursor?.Split('\n', 2) is [var server, var marker]) return XrpPageAsync(server, address, limit, marker, c);
            return OlderPages.FirstAnswerAsync(servers, (server, token) => XrpPageAsync(server, address, limit, null, token), c);
        }, ct);
    }

    private async Task<SourcePage?> XrpPageAsync(string server, string address, int limit, string? marker, CancellationToken ct)
    {
        var query = new Dictionary<string, object>
        {
            ["account"] = address, ["limit"] = limit, ["ledger_index_min"] = -1, ["ledger_index_max"] = -1, ["forward"] = false,
        };
        if (marker is not null) query["marker"] = JsonSerializer.Deserialize<JsonElement>(marker);

        using var res = await Http.PostAsJsonAsync(server, new { method = "account_tx", @params = new object[] { query } }, ct);
        if (!res.IsSuccessStatusCode) return null;
        var json = await res.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object) return null;
        // An account the ledger has never seen has no history: that is an answer. Any other error is not.
        if (Str(result, "error") == "actNotFound") return new SourcePage([], null);
        if (!result.TryGetProperty("transactions", out var txs) || txs.ValueKind != JsonValueKind.Array) return null;
        var next = result.TryGetProperty("marker", out var m) && m.ValueKind != JsonValueKind.Null ? server + "\n" + m.GetRawText() : null;
        return new SourcePage(ParseXrp(json, address), next);
    }

    /// <summary>
    /// The XRP payments in an <c>account_tx</c> answer.
    ///
    /// The amount shown is <c>delivered_amount</c> from the metadata, never the transaction's
    /// <c>Amount</c>. A "partial payment" can name a large Amount and deliver almost nothing; reading
    /// Amount is the classic way a wallet or exchange is fooled into crediting money that never arrived.
    /// Only validated, successful payments in XRP itself are listed; issued-currency payments and every
    /// other transaction type are left out rather than shown with an XRP figure they do not have.
    /// </summary>
    public static List<ChainTx> ParseXrp(string json, string me)
    {
        var list = new List<ChainTx>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var result) ||
            !result.TryGetProperty("transactions", out var txs) || txs.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var entry in txs.EnumerateArray())
        {
            if (entry.TryGetProperty("validated", out var v) && v.ValueKind == JsonValueKind.False) continue;

            // Newer servers call it tx_json (with the hash beside it); older ones call it tx.
            var tx = entry.TryGetProperty("tx_json", out var tj) ? tj : entry.TryGetProperty("tx", out var t) ? t : default;
            if (tx.ValueKind != JsonValueKind.Object || Str(tx, "TransactionType") != "Payment") continue;
            if (!entry.TryGetProperty("meta", out var meta) || Str(meta, "TransactionResult") != "tesSUCCESS") continue;

            // XRP is a string of drops; an issued currency is an object and is not this coin.
            if (!meta.TryGetProperty("delivered_amount", out var delivered) || delivered.ValueKind != JsonValueKind.String)
                continue;

            var from = Str(tx, "Account");
            var to = Str(tx, "Destination");
            var incoming = to == me;
            if (!incoming && from != me) continue;

            var hash = Str(entry, "hash");
            if (hash.Length == 0) hash = Str(tx, "hash");

            var ts = XrpCloseTime(entry, tx);

            list.Add(new ChainTx(
                incoming ? "Received" : "Sent", "XRP", OnChainHistoryClient.ScaleDown(delivered.GetString()!, 6),
                incoming ? from : to, ts, $"https://livenet.xrpl.org/transactions/{hash}", hash));
        }

        return list;
    }

    /// <summary>
    /// When the ledger holding the transaction closed, in Unix milliseconds, or 0 when the answer does not
    /// say. API v1 puts <c>date</c> (seconds since 2000) inside <c>tx</c>; API v2 and Clio put it — or
    /// <c>close_time_iso</c> — on the entry beside <c>tx_json</c>. All three are read, so a row never
    /// loses its time because the chosen server speaks the newer API.
    /// </summary>
    private static long XrpCloseTime(JsonElement entry, JsonElement tx)
    {
        var seconds = Long(tx, "date");
        if (seconds <= 0) seconds = Long(entry, "date");
        if (seconds > 0) return (seconds + RippleEpoch) * 1000;

        return DateTimeOffset.TryParse(Str(entry, "close_time_iso"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var at) ? at.ToUnixTimeMilliseconds() : 0;
    }

    // --- Stellar -------------------------------------------------------------------------------------

    /// <summary>Native XLM payments (and the account's creation) for a G… address, newest first, from the
    /// listed Horizon servers in turn (the user's choice, when there is one, alone).</summary>
    public Task<HistoryRead> GetStellarAsync(string address, int limit = HistoryPage.Stellar, CancellationToken ct = default)
    {
        var servers = ChainEndpoints.Candidates("XLM", "https://horizon.stellar.org");
        // A paging token is a place in the ledger, the same at every Horizon server. It lists operations,
        // so one transaction can be several rows.
        return _older.PageAsync("XLM:" + address, (cursor, c) =>
            OlderPages.FirstAnswerAsync(servers, (server, token) => StellarPageAsync(server, address, limit, cursor, token), c),
            ct, severalRows: true);
    }

    private async Task<SourcePage?> StellarPageAsync(string server, string address, int limit, string? cursor, CancellationToken ct)
    {
        using var res = await Http.GetAsync(
            $"{server}/accounts/{Uri.EscapeDataString(address)}/payments?order=desc&limit={limit}" +
            (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)), ct);
        var json = await res.Content.ReadAsStringAsync(ct);
        // 404: an address the ledger does not know yet — no account, so no history. Only Horizon's own
        // "not found" says that; a web server's 404 page says nothing about the account.
        if (res.StatusCode == HttpStatusCode.NotFound) return IsHorizonNotFound(json) ? new SourcePage([], null) : null;
        if (!res.IsSuccessStatusCode) return null;

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("_embedded", out var embedded) ||
            !embedded.TryGetProperty("records", out var records) || records.ValueKind != JsonValueKind.Array)
            return null;
        var count = records.GetArrayLength();
        var next = count >= limit && Str(records[count - 1], "paging_token") is { Length: > 0 } last ? last : null;
        return new SourcePage(ParseStellar(json, address), next);
    }

    private static bool IsHorizonNotFound(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Long(doc.RootElement, "status") == 404;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// The native XLM movements in a Horizon <c>/payments</c> page: payments and account creations.
    /// Other assets, path payments and failed transactions are left out.
    /// </summary>
    public static List<ChainTx> ParseStellar(string json, string me)
    {
        var list = new List<ChainTx>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("_embedded", out var embedded) ||
            !embedded.TryGetProperty("records", out var records) || records.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var r in records.EnumerateArray())
        {
            if (r.TryGetProperty("transaction_successful", out var ok) && ok.ValueKind == JsonValueKind.False) continue;

            string from, to, amount;
            switch (Str(r, "type"))
            {
                case "payment" when Str(r, "asset_type") == "native":
                    from = Str(r, "from");
                    to = Str(r, "to");
                    amount = Str(r, "amount");
                    break;
                case "create_account":
                    from = Str(r, "funder");
                    to = Str(r, "account");
                    amount = Str(r, "starting_balance");
                    break;
                default:
                    continue;
            }

            var incoming = to == me;
            if (!incoming && from != me) continue;

            var hash = Str(r, "transaction_hash");
            var ts = DateTimeOffset.TryParse(Str(r, "created_at"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var at) ? at.ToUnixTimeMilliseconds() : 0;

            list.Add(new ChainTx(
                incoming ? "Received" : "Sent", "XLM", TrimAmount(amount),
                incoming ? from : to, ts, $"https://stellar.expert/explorer/public/tx/{hash}", hash));
        }

        return list;
    }

    // --- NEAR ----------------------------------------------------------------------------------------

    /// <summary>FastNEAR's transaction history service: the second indexer, behind NearBlocks.</summary>
    public const string FastNearHistory = "https://tx.main.fastnear.com";

    /// <summary>How many transactions one FastNEAR page reads in full: it gives their details 20 at a time.</summary>
    private const int FastNearPage = 40;

    /// <summary>
    /// NEAR transfers to and from an implicit account, from the NearBlocks indexer. A NEAR node keeps no
    /// per-account index, so history needs one; NearBlocks is also where the Send screen already links a
    /// transaction (declared on the counterparty list, contacted only while the history is being read).
    /// When it does not answer — its keyless allowance is small — FastNEAR's history is asked instead,
    /// unless the user chose their own NEAR server: that choice is also a choice of who learns the account.
    /// </summary>
    public Task<HistoryRead> GetNearAsync(string account, int limit = 25, CancellationToken ct = default) =>
        _older.PageAsync("NEAR:" + account, async (cursor, c) =>
        {
            // A cursor says which indexer gave it: theirs are not interchangeable.
            if (cursor?.Split('|', 3) is ["f", var resume, var skip])
                return await FastNearPageAsync(account, resume, int.Parse(skip, CultureInfo.InvariantCulture), c);
            if (cursor?.Split('|', 2) is ["n", var next]) return await NearBlocksPageAsync(account, limit, next, c);

            if (await OlderPages.AnswerAsync(t => NearBlocksPageAsync(account, limit, null, t), c) is { } page) return page;
            return ChainEndpoints.OverrideFor("NEAR") is null ? await FastNearPageAsync(account, "", 0, c) : null;
        }, ct);

    private async Task<SourcePage?> NearBlocksPageAsync(string account, int limit, string? cursor, CancellationToken ct)
    {
        using var res = await Http.GetAsync(
            $"https://api.nearblocks.io/v1/account/{Uri.EscapeDataString(account)}/txns-only?per_page={limit}" +
            (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)), ct);
        if (!res.IsSuccessStatusCode) return null;
        var json = await res.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("txns", out var txns) || txns.ValueKind != JsonValueKind.Array) return null;
        var next = txns.GetArrayLength() >= limit && Text(doc.RootElement, "cursor") is { Length: > 0 } more ? "n|" + more : null;
        return new SourcePage(ParseNear(json, account), next);
    }

    private async Task<SourcePage?> FastNearPageAsync(string account, string resume, int skip, CancellationToken ct)
    {
        var query = new Dictionary<string, object> { ["account_id"] = account };
        if (resume.Length > 0) query["resume_token"] = resume;
        using var res = await Http.PostAsJsonAsync(FastNearHistory + "/v0/account", query, ct);
        if (!res.IsSuccessStatusCode) return null;
        using var list = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        if (!list.RootElement.TryGetProperty("account_txs", out var txs) || txs.ValueKind != JsonValueKind.Array) return null;

        // It lists every transaction that so much as names the account. Only one it signed or received
        // can be a transfer of its own.
        var own = txs.EnumerateArray()
            .Where(t => (True(t, "is_signer") || True(t, "is_receiver")) && !False(t, "is_success"))
            .Select(t => Str(t, "transaction_hash"))
            .Where(h => h.Length > 0)
            .ToList();
        var wanted = own.Skip(skip).Take(FastNearPage).ToList();

        var rows = new List<ChainTx>();
        foreach (var batch in wanted.Chunk(20))
        {
            using var details = await Http.PostAsJsonAsync(FastNearHistory + "/v0/transactions", new { tx_hashes = batch }, ct);
            if (!details.IsSuccessStatusCode ||
                ParseFastNear(await details.Content.ReadAsStringAsync(ct), account) is not { } parsed) return null;
            rows.AddRange(parsed);
        }

        var next = skip + wanted.Count < own.Count ? $"f|{resume}|{skip + wanted.Count}"
            : Text(list.RootElement, "resume_token") is { Length: > 0 } token ? $"f|{token}|0"
            : null;
        return new SourcePage(rows.OrderByDescending(r => r.UnixMs).ToList(), next);
    }

    /// <summary>
    /// The NEAR transfers in a FastNEAR <c>/v0/transactions</c> answer: Transfer actions of transactions that
    /// went through. A transfer the receiver's side refused is refunded, so it is no row. Null when the answer
    /// holds no list of transactions.
    /// </summary>
    public static List<ChainTx>? ParseFastNear(string json, string me)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("transactions", out var txs) || txs.ValueKind != JsonValueKind.Array) return null;

        var list = new List<ChainTx>();
        foreach (var entry in txs.EnumerateArray())
        {
            if (!entry.TryGetProperty("transaction", out var tx) ||
                !entry.TryGetProperty("execution_outcome", out var executed) ||
                !executed.TryGetProperty("outcome", out var outcome) || !Succeeded(outcome)) continue;
            if (entry.TryGetProperty("receipts", out var receipts) && receipts.ValueKind == JsonValueKind.Array &&
                receipts.GetArrayLength() > 0 &&
                receipts[0].TryGetProperty("execution_outcome", out var first) &&
                first.TryGetProperty("outcome", out var applied) && !Succeeded(applied)) continue;

            var from = Str(tx, "signer_id");
            var to = Str(tx, "receiver_id");
            var incoming = to == me && from != me;
            if (!incoming && from != me) continue;
            if (!tx.TryGetProperty("actions", out var actions) || actions.ValueKind != JsonValueKind.Array) continue;

            decimal near = 0;
            foreach (var action in actions.EnumerateArray())
            {
                if (action.ValueKind == JsonValueKind.Object && action.TryGetProperty("Transfer", out var transfer) &&
                    transfer.TryGetProperty("deposit", out var deposit)) near += NearAmount(deposit);
            }

            if (near <= 0) continue;

            var hash = Str(tx, "hash");
            var ts = decimal.TryParse(Text(executed, "block_timestamp"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var nanos)
                ? (long)(nanos / 1_000_000m)
                : 0;
            list.Add(new ChainTx(
                incoming ? "Received" : "Sent", "NEAR", near.ToString("0.########################", CultureInfo.InvariantCulture),
                incoming ? from : to, ts, $"https://nearblocks.io/txns/{hash}", hash));
        }

        return list;

        static bool Succeeded(JsonElement outcome) =>
            outcome.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Object &&
            !status.TryGetProperty("Failure", out _);
    }

    private const decimal YoctoPerNear = 1_000_000_000_000_000_000_000_000m;

    /// <summary>
    /// The NEAR transfers in a NearBlocks <c>txns-only</c> page: TRANSFER actions of successful
    /// transactions this account signed or received. Function calls (tokens, contracts) are left out
    /// rather than shown with a NEAR amount they did not move.
    ///
    /// <para>What this does NOT list: NEAR a CONTRACT sends to the account (some exchange withdrawals,
    /// unwrapping wNEAR). Those arrive as receipts inside someone else's transaction, not as transactions
    /// of this account. The receipt-level listing would catch them, but it is dominated by gas refunds from
    /// "system"; the cleaner source is used and the gap is stated here and in the changelog.</para>
    ///
    /// <para>NearBlocks prints yoctoNEAR as JSON numbers, sometimes in exponent form. They are read from the
    /// raw text as decimals; only an amount too large for a decimal in yocto (~79,000 NEAR and up) goes
    /// through a double, which rounds it far below anything a history row shows.</para>
    /// </summary>
    /// <summary>A yoctoNEAR figure (number or text, possibly in exponent form) as NEAR; 0 if absent.</summary>
    private static decimal NearAmount(JsonElement value)
    {
        var raw = value.GetRawText().Trim('"');
        if (decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var yocto) && yocto > 0)
            return yocto / YoctoPerNear;
        // Past ~79,000 NEAR the yocto figure no longer fits a decimal: scale it as a double instead
        // of dropping the row — a rounded figure in history beats a transfer that is not there.
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var big) && big > 0
            ? (decimal)(big / 1e24)
            : 0;
    }

    public static List<ChainTx> ParseNear(string json, string me)
    {
        var list = new List<ChainTx>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("txns", out var txns) || txns.ValueKind != JsonValueKind.Array) return list;

        foreach (var tx in txns.EnumerateArray())
        {
            if (!tx.TryGetProperty("outcomes", out var outcomes) ||
                !outcomes.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.True)
                continue;

            var from = Str(tx, "signer_account_id");
            var to = Str(tx, "receiver_account_id");
            var incoming = to == me && from != me;
            if (!incoming && from != me) continue;

            if (!tx.TryGetProperty("actions", out var actions) || actions.ValueKind != JsonValueKind.Array) continue;
            decimal near = 0;
            var transfers = false;
            foreach (var action in actions.EnumerateArray())
            {
                if (Str(action, "action") != "TRANSFER") continue;
                transfers = true;
                if (action.TryGetProperty("deposit", out var deposit)) near += NearAmount(deposit);
            }

            // Since late 2026 the server leaves each action's deposit empty and gives only the sum of
            // the transaction. Without this every row was dropped and the history looked empty.
            if (near == 0 && transfers && tx.TryGetProperty("actions_agg", out var sum) &&
                sum.ValueKind == JsonValueKind.Object && sum.TryGetProperty("deposit", out var total))
                near = NearAmount(total);

            if (near <= 0) continue;

            var hash = Str(tx, "transaction_hash");
            var ns = Str(tx, "block_timestamp");
            var ts = decimal.TryParse(ns, NumberStyles.Integer, CultureInfo.InvariantCulture, out var nanos)
                ? (long)(nanos / 1_000_000m)
                : 0;

            list.Add(new ChainTx(
                incoming ? "Received" : "Sent", "NEAR", near.ToString("0.########################", CultureInfo.InvariantCulture),
                incoming ? from : to, ts, $"https://nearblocks.io/txns/{hash}", hash));
        }

        return list;
    }

    // --- Cosmos Hub ----------------------------------------------------------------------------------

    /// <summary>
    /// CryptoCrew's Cosmos Hub archive node (a community-funded grant): REST with the transaction index
    /// kept from the chain's start. Ordinary public servers prune it, which reads as "no transactions".
    /// </summary>
    public const string CosmosArchive = "https://rest.cosmoshub-main.ccvalidators.com";

    /// <summary>The archive node answers about one request a second; a second one sooner gets 429.</summary>
    private static readonly TimeSpan CosmosArchiveSpacing = TimeSpan.FromMilliseconds(1_200);

    /// <summary>
    /// ATOM movements of an address, newest first: what it sent and what it received. From the server the
    /// user chose for Cosmos if there is one (their choice of who learns the address), else the archive
    /// node, and behind it the ordinary servers the balance is read from. Those keep only recent
    /// transactions; the archive switched its search off (HTTP 403, December 2026), and without a fallback
    /// an address with transfers showed none at all. A server that refused to search is asked last for a
    /// while, not first every time.
    /// </summary>
    public async Task<HistoryRead> GetCosmosAsync(string address, int limit = HistoryPage.Cosmos, CancellationToken ct = default)
    {
        IReadOnlyList<string> roots = ChainEndpoints.OverrideFor("ATOM") is { } chosen
            ? [chosen]
            : [CosmosArchive, .. ChainEndpoints.Known["ATOM"].Select(o => o.BaseUrl)];

        var sent = await CosmosSearchAsync(roots, "message.sender", address, limit, ct);
        var received = await CosmosSearchAsync(roots, "transfer.recipient", address, limit, ct);
        return OneRowADirection(new HistoryRead([.. sent.Rows, .. received.Rows], sent.Complete && received.Complete));
    }

    /// <summary>A transaction found by both searches is one row per direction.</summary>
    private static HistoryRead OneRowADirection(HistoryRead read) =>
        read with { Rows = read.Rows.DistinctBy(r => (r.Hash, r.Kind)).OrderByDescending(r => r.UnixMs).ToList() };

    /// <summary>One direction's pages. The two are separate lists to the server, each with its own place.</summary>
    private Task<HistoryRead> CosmosSearchAsync(
        IReadOnlyList<string> roots, string field, string address, int limit, CancellationToken ct) =>
        _older.PageAsync($"ATOM:{field}:{address}", async (cursor, c) =>
        {
            var query = $"{field}='{address}'";
            // A page number means something only to the server that counted: the pages behind are asked of it.
            if (cursor?.Split('|', 2) is [var number, var server])
                return await CosmosPageAsync(server, query, address, limit, int.Parse(number, CultureInfo.InvariantCulture), c);

            foreach (var root in ExplorerHttp.HealthyFirst(roots))
            {
                if (await OlderPages.AnswerAsync(t => CosmosPageAsync(root.TrimEnd('/'), query, address, limit, 1, t), c) is { } page)
                    return page;
            }

            return null;
        }, ct);

    private async Task<SourcePage?> CosmosPageAsync(
        string root, string query, string me, int limit, int page, CancellationToken ct)
    {
        // "limit" and "page" are what current servers page by; "pagination.limit" is what older ones read.
        var url = $"{root}/cosmos/tx/v1beta1/txs?query={Uri.EscapeDataString(query)}" +
                  $"&pagination.limit={limit}&limit={limit}&page={page}&order_by=2";
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var res = await CosmosGetAsync(url, ct);
            if (res.IsSuccessStatusCode)
            {
                var json = await res.Content.ReadAsStringAsync(ct);
                if (CosmosTotal(json) is not { } total) return null;
                return new SourcePage(ParseCosmos(json, me), (long)page * limit < total ? $"{page + 1}|{root}" : null);
            }

            if (res.StatusCode != HttpStatusCode.TooManyRequests)
            {
                // "tx search is disabled" stays so for a while.
                if (res.StatusCode == HttpStatusCode.Forbidden) ExplorerHttp.Bench(root, TimeSpan.FromMinutes(59));
                return null;
            }
        }

        ExplorerHttp.Bench(root);
        return null;
    }

    private readonly SemaphoreSlim _cosmosTurn = new(1, 1);
    private DateTimeOffset _cosmosAsked;

    /// <summary>One Cosmos request at a time, apart: the searches and their pages all go to the same node.</summary>
    private async Task<HttpResponseMessage> CosmosGetAsync(string url, CancellationToken ct)
    {
        await _cosmosTurn.WaitAsync(ct);
        try
        {
            var wait = _cosmosAsked + CosmosArchiveSpacing - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            return await Http.GetAsync(url, ct);
        }
        finally
        {
            _cosmosAsked = DateTimeOffset.UtcNow;
            _cosmosTurn.Release();
        }
    }

    /// <summary>How many transactions a search found in all; null when the answer is not a search result.</summary>
    private static long? CosmosTotal(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object &&
               doc.RootElement.TryGetProperty("tx_responses", out var responses) && responses.ValueKind == JsonValueKind.Array
            ? Long(doc.RootElement, "total")
            : null;
    }

    /// <summary>A transfer of under 0.0001 ATOM ...</summary>
    private const long CosmosSpamDustUatom = 100;

    /// <summary>... in a transaction paying more than this many addresses is a mass "airdrop".</summary>
    private const int CosmosSpamRecipients = 10;

    /// <summary>
    /// The ATOM movements in a <c>/cosmos/tx/v1beta1/txs</c> answer, one row per transaction and
    /// direction: bank sends and multi-sends (to or from this address) and IBC transfers of ATOM out of
    /// it. Failed transactions are left out, and so is one kind of spam: a few micro-ATOM sent with a
    /// thousand others in one transaction, whose memo advertises a "claim" site — on 2026-10-08 that was
    /// most of what a real account had received. A single small transfer to this address still shows.
    /// </summary>
    public static List<ChainTx> ParseCosmos(string json, string me)
    {
        var list = new List<ChainTx>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("txs", out var txs) || txs.ValueKind != JsonValueKind.Array ||
            !doc.RootElement.TryGetProperty("tx_responses", out var responses) || responses.ValueKind != JsonValueKind.Array)
            return list;

        var count = Math.Min(txs.GetArrayLength(), responses.GetArrayLength());
        for (var i = 0; i < count; i++)
        {
            var response = responses[i];
            if (Long(response, "code") != 0) continue;
            if (!txs[i].TryGetProperty("body", out var body) ||
                !body.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array) continue;

            long inUatom = 0, outUatom = 0;
            string inFrom = "", outTo = "";
            var recipients = new HashSet<string>(StringComparer.Ordinal);

            foreach (var m in messages.EnumerateArray())
            {
                switch (Str(m, "@type"))
                {
                    case "/cosmos.bank.v1beta1.MsgSend":
                    {
                        var from = Str(m, "from_address");
                        var to = Str(m, "to_address");
                        recipients.Add(to);
                        var uatom = Uatom(m, "amount");
                        if (to == me && from != me) { inUatom += uatom; if (inFrom.Length == 0) inFrom = from; }
                        else if (from == me && to != me) { outUatom += uatom; if (outTo.Length == 0) outTo = to; }
                        break;
                    }

                    case "/cosmos.bank.v1beta1.MsgMultiSend":
                    {
                        var payer = m.TryGetProperty("inputs", out var ins) && ins.ValueKind == JsonValueKind.Array && ins.GetArrayLength() > 0
                            ? Str(ins[0], "address") : "";
                        if (m.TryGetProperty("outputs", out var outs) && outs.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var o in outs.EnumerateArray())
                            {
                                var to = Str(o, "address");
                                recipients.Add(to);
                                if (to == me && payer != me) { inUatom += Uatom(o, "coins"); if (inFrom.Length == 0) inFrom = payer; }
                                else if (payer == me && to != me) { outUatom += Uatom(o, "coins"); if (outTo.Length == 0) outTo = to; }
                            }
                        }

                        break;
                    }

                    case "/ibc.applications.transfer.v1.MsgTransfer":
                    {
                        if (Str(m, "sender") != me || !m.TryGetProperty("token", out var token) || Str(token, "denom") != "uatom") break;
                        if (long.TryParse(Str(token, "amount"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ibc) && ibc > 0)
                        {
                            outUatom += ibc;
                            if (outTo.Length == 0) outTo = Str(m, "receiver");
                        }

                        break;
                    }
                }
            }

            if (inUatom > 0 && inUatom < CosmosSpamDustUatom && recipients.Count > CosmosSpamRecipients) inUatom = 0;

            var hash = Str(response, "txhash");
            var ts = DateTimeOffset.TryParse(Str(response, "timestamp"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var at) ? at.ToUnixTimeMilliseconds() : 0;
            var explorer = $"https://www.mintscan.io/cosmos/tx/{hash}";   // what the Send screen stores

            if (outUatom > 0) list.Add(new ChainTx("Sent", "ATOM", Atom(outUatom), outTo, ts, explorer, hash));
            if (inUatom > 0) list.Add(new ChainTx("Received", "ATOM", Atom(inUatom), inFrom, ts, explorer, hash));
        }

        return list;
    }

    private static long Uatom(JsonElement holder, string coinsProperty)
    {
        if (!holder.TryGetProperty(coinsProperty, out var coins) || coins.ValueKind != JsonValueKind.Array) return 0;
        long sum = 0;
        foreach (var c in coins.EnumerateArray())
        {
            if (Str(c, "denom") == "uatom" &&
                long.TryParse(Str(c, "amount"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0)
                sum += n;
        }

        return sum;
    }

    private static string Atom(long uatom) =>
        (uatom / 1_000_000m).ToString("0.######", CultureInfo.InvariantCulture);

    // --- Polkadot ------------------------------------------------------------------------------------

    /// <summary>Statescan (OpenSquare): keyless per-account transfer indexes for Asset Hub and the relay chain.</summary>
    public const string StatescanAssetHub = "https://ahp-api.statescan.io";
    public const string StatescanRelay = "https://polkadot-api.statescan.io";

    /// <summary>
    /// DOT transfers of an account, newest first: on Asset Hub, where balances live since 2025, and on the
    /// relay chain before that. Subscan, which most wallets use, now refuses requests without an API key;
    /// a node keeps no per-account index.
    /// </summary>
    public async Task<HistoryRead> GetPolkadotAsync(string address, int limit = HistoryPage.Polkadot, CancellationToken ct = default)
    {
        var assetHub = StatescanPagesAsync("DOT:hub:" + address, StatescanAssetHub, address, limit,
            "https://assethub-polkadot.subscan.io", withHashes: true, ct);
        var relay = StatescanPagesAsync("DOT:relay:" + address, StatescanRelay, address, limit,
            "https://polkadot.subscan.io", withHashes: false, ct);
        var read = HistoryRead.Together(await Task.WhenAll(assetHub, relay));
        return read with { Rows = read.Rows.OrderByDescending(r => r.UnixMs).ToList() };
    }

    /// <summary>One chain's transfers. A batch is several transfers in one extrinsic, so they are added up.</summary>
    private Task<HistoryRead> StatescanPagesAsync(
        string source, string host, string address, int limit, string explorerHost, bool withHashes, CancellationToken ct) =>
        _older.MovementsAsync(source, async (page, c) =>
        {
            var who = Uri.EscapeDataString(address);
            using var res = await Http.GetAsync($"{host}/accounts/{who}/transfers?page={page}&page_size={limit}", c);
            if (!res.IsSuccessStatusCode) return null;
            var json = await res.Content.ReadAsStringAsync(c);
            if (PolkadotBlocks(json) is not { } blocks) return null;
            // The account's own extrinsics carry the hashes its sends were submitted under — what the Send
            // screen links to — so a payment made here and read back from the chain is one row.
            if (withHashes) await ReadStatescanHashesAsync(host, who, limit, blocks.Count == 0 ? 0 : blocks.Min(), page == 0, c);
            var movements = ParsePolkadotMovements(json, address, withHashes ? _dotHashes : NoHashes);
            var oldest = blocks.Count == 0 ? MovementLedger.Unconfirmed : blocks.Min();
            return new MovementPage(movements, oldest, blocks.Count >= limit);
        }, moved => PolkadotRow(moved, explorerHost), ct);

    private static readonly IReadOnlyDictionary<(long, long), string> NoHashes = new Dictionary<(long, long), string>();
    private readonly ConcurrentDictionary<(long, long), string> _dotHashes = new();
    private int _dotExtrinsicPages;
    private long _dotExtrinsicsDownTo = long.MaxValue;

    /// <summary>Reads extrinsic pages until they reach as far back as the transfers they are to name.</summary>
    private async Task ReadStatescanHashesAsync(
        string host, string who, int limit, long back, bool newest, CancellationToken ct)
    {
        try
        {
            for (var i = 0; i < 5; i++)
            {
                // The newest page at every refresh, for what was sent since; after that only what is missing.
                var page = newest && i == 0 ? 0 : _dotExtrinsicPages;
                if (!(newest && i == 0) && _dotExtrinsicsDownTo <= back) return;
                using var res = await Http.GetAsync($"{host}/accounts/{who}/extrinsics?page={page}&page_size={limit}", ct);
                if (!res.IsSuccessStatusCode) return;
                var json = await res.Content.ReadAsStringAsync(ct);
                foreach (var (key, hash) in ParseStatescanHashes(json)) _dotHashes[key] = hash;
                if (PolkadotBlocks(json) is not { } blocks) return;
                if (page == _dotExtrinsicPages) _dotExtrinsicPages++;
                _dotExtrinsicsDownTo = blocks.Count < limit ? 0 : Math.Min(_dotExtrinsicsDownTo, blocks.Min());
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Without hashes the rows still show, linked by block and position.
        }
    }

    /// <summary>The block of every entry of a Statescan page; null when the answer holds no list.</summary>
    private static List<long>? PolkadotBlocks(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return null;
        return items.EnumerateArray()
            .Select(t => t.TryGetProperty("indexer", out var indexer) ? Long(indexer, "blockHeight") : 0)
            .ToList();
    }

    private const decimal PlanckPerDot = 10_000_000_000m;

    /// <summary>
    /// The DOT movements in a Statescan <c>/accounts/{address}/transfers</c> page. Other assets on Asset
    /// Hub (USDT and the rest) are left out rather than shown as DOT, and so are transfers of nothing.
    /// A row links to Subscan by the extrinsic's hash when this account signed it, else by block-index.
    /// </summary>
    public static List<ChainTx> ParsePolkadot(string json, string me,
        IReadOnlyDictionary<(long Block, long Index), string> hashes, string explorerHost) =>
        ParsePolkadotMovements(json, me, hashes)
            .Select(m => PolkadotRow(new NetMovement(m.Hash, m.Asset, m.Value, m.UnixMs, m.Counterparty), explorerHost))
            .ToList();

    private static List<Movement> ParsePolkadotMovements(
        string json, string me, IReadOnlyDictionary<(long, long), string> hashes)
    {
        var list = new List<Movement>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return list;

        foreach (var t in items.EnumerateArray())
        {
            if (!t.TryGetProperty("isNativeAsset", out var native) || native.ValueKind != JsonValueKind.True) continue;
            var from = Str(t, "from");
            var to = Str(t, "to");
            var incoming = to == me && from != me;
            if (!incoming && !(from == me && to != me)) continue;

            if (!BigInteger.TryParse(Str(t, "balance"), NumberStyles.None, CultureInfo.InvariantCulture, out var planck) || planck <= 0)
                continue;

            if (!t.TryGetProperty("indexer", out var indexer)) continue;
            var block = Long(indexer, "blockHeight");
            var index = Long(indexer, "extrinsicIndex");

            var id = hashes.TryGetValue((block, index), out var hash) ? hash : $"{block}-{index}";
            // Which transfer this is, so that reading a page twice counts it once.
            var key = $"{block}-{index}-{Long(indexer, "eventIndex")}-{from}-{to}-{planck}";
            list.Add(new Movement(id, "DOT", key, incoming ? planck : -planck, block, Long(indexer, "blockTime"), incoming ? from : to));
        }

        return list;
    }

    private static ChainTx PolkadotRow(NetMovement moved, string explorerHost) => new(
        moved.Moved.Sign > 0 ? "Received" : "Sent", "DOT",
        ((decimal)BigInteger.Abs(moved.Moved) / PlanckPerDot).ToString("0.##########", CultureInfo.InvariantCulture),
        moved.Counterparty, moved.UnixMs, $"{explorerHost}/extrinsic/{moved.Hash}", moved.Hash);

    /// <summary>(block, extrinsic index) → hash, from a Statescan <c>/accounts/{address}/extrinsics</c> page.</summary>
    public static IReadOnlyDictionary<(long, long), string> ParseStatescanHashes(string json)
    {
        var map = new Dictionary<(long, long), string>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return map;
        foreach (var e in items.EnumerateArray())
        {
            if (Str(e, "hash") is not { Length: > 0 } hash || !e.TryGetProperty("indexer", out var indexer)) continue;
            map[(Long(indexer, "blockHeight"), Long(indexer, "extrinsicIndex"))] = hash;
        }

        return map;
    }

    // --- helpers -------------------------------------------------------------------------------------

    /// <summary>"12.5000000" → "12.5": Horizon prints seven decimals whatever the amount.</summary>
    private static string TrimAmount(string amount) =>
        amount.Contains('.') ? amount.TrimEnd('0').TrimEnd('.') : amount;

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString() ?? ""
            : "";

    /// <summary>A figure or a word, whichever the server wrote it as.</summary>
    private static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p)
            ? p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : p.ValueKind == JsonValueKind.Number ? p.GetRawText() : ""
            : "";

    private static bool True(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;

    private static bool False(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.False;

    private static long Long(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var p)) return 0;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out var n)) return n;
        if (p.ValueKind == JsonValueKind.String &&
            long.TryParse(p.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)) return s;
        return 0;
    }
}
