using System.Globalization;
using System.Text.Json;

namespace Umbrella.Wallet.Infrastructure.Network;

/// <summary>
/// How many transactions one history read asks each source for.
///
/// These were 25–30 everywhere: an address with two hundred transfers showed the newest couple of dozen
/// and nothing older, ever. Each is now what its source hands out for the price of ONE request — no
/// more calls, no more addresses told to anybody, just a longer answer. What is read is kept and added
/// to (HistoryStore), so older pages still accumulate behind these.
/// </summary>
public static class HistoryPage
{
    /// <summary>TronGrid: 200 a page is its maximum.</summary>
    public const int Tron = 200;
    /// <summary>Etherscan-style explorers (Routescan, Blockscout).</summary>
    public const int Evm = 100;
    /// <summary>toncenter: 100 a call.</summary>
    public const int Ton = 100;
    /// <summary>The XRP Ledger's account_tx.</summary>
    public const int Xrp = 100;
    /// <summary>Horizon: 200 a page is its maximum.</summary>
    public const int Stellar = 200;
    /// <summary>Statescan.</summary>
    public const int Polkadot = 100;
    /// <summary>A Cosmos archive node answers slowly and limits hard: a modest page.</summary>
    public const int Cosmos = 50;
    /// <summary>BlockCypher's maximum.</summary>
    public const int BlockCypher = 50;
}

/// <summary>One normalized on-chain transaction, ready to show in the Transactions list.</summary>
public sealed record ChainTx(
    string Kind,          // "Sent" | "Received"
    string Asset,         // "BTC", "USDT", "TRX"…
    string Amount,        // human amount, already signed-friendly (no sign; Kind carries direction)
    string Counterparty,  // the other address (truncated by the caller if desired)
    long UnixMs,          // for sorting / relative time
    string Explorer,      // full explorer URL for the tx
    string Hash);         // tx id, for de-duplication

/// <summary>
/// Reads real transaction history straight from public explorers for the user's OWN addresses, so
/// transactions made before the wallet was ever opened still show up. Keyless endpoints only, and it
/// rides the shared HTTP client — so it goes through Tor / the custom proxy exactly like balances.
///
/// First chains: TRON (TRC-20, e.g. USDT) and Bitcoin. Others (ETH/SOL/…) follow the same shape.
/// </summary>
public sealed partial class OnChainHistoryClient
{
    private readonly HttpClient? _http;
    private readonly OlderPages _older;

    /// <summary>The wallet's own route (Tor, proxy, kill-switch), unless one was given.</summary>
    private HttpClient Http => _http ?? PublicHttp.For(PublicHttp.NetworkPurpose.ChainData);

    /// <summary>A reader on its own. A wallet's readers share their pages: see <see cref="WalletHistory"/>.</summary>
    public OnChainHistoryClient() : this(null, new OlderPages())
    {
    }

    internal OnChainHistoryClient(HttpClient? http, OlderPages older)
    {
        _http = http;
        _older = older;
    }

    /// <summary>TRC-20 token transfers (USDT and friends) for a TRON base58 address.</summary>
    public Task<HistoryRead> GetTronTrc20Async(
        string address, int limit = HistoryPage.Tron, CancellationToken ct = default)
    {
        // A transaction can be several transfers, and a page can end between them.
        return TronPagesAsync("TRC20:" + address, $"{TronRoot}/v1/accounts/{Uri.EscapeDataString(address)}" +
                              $"/transactions/trc20?limit={limit}&only_confirmed=true",
            json => ParseTronTrc20(json, address), severalRows: true, ct);
    }

    /// <summary>TronGrid, or the server the user chose for TRON.</summary>
    private static string TronRoot =>
        Umbrella.Wallet.Core.Safety.ChainEndpoints.Resolve("TRX", "https://api.trongrid.io").TrimEnd('/');

    private Task<HistoryRead> TronPagesAsync(
        string source, string url, Func<string, List<ChainTx>> parse, bool severalRows, CancellationToken ct) =>
        _older.PageAsync(source, async (cursor, c) =>
        {
            var json = await BodyAsync(cursor is null ? url : $"{url}&fingerprint={Uri.EscapeDataString(cursor)}", c);
            return json is null || ListLength(json, "data") is null ? null : new SourcePage(parse(json), TronNext(json));
        }, ct, severalRows);

    /// <summary>Any Esplora-style explorer (Blockstream for BTC, litecoinspace for LTC…).</summary>
    public Task<HistoryRead> GetEsploraAsync(
        string apiBase, string address, string symbol, string explorerTxBase, CancellationToken ct = default) =>
        GetEsploraAsync(apiBase, address, new HashSet<string>(StringComparer.Ordinal) { address }, symbol, explorerTxBase, ct);

    /// <summary>
    /// The transactions touching <paramref name="address"/>, each judged against EVERY address in
    /// <paramref name="own"/> — see <see cref="ParseEsplora(string, IReadOnlySet{string}, string, string)"/>.
    /// </summary>
    public Task<HistoryRead> GetEsploraAsync(
        string apiBase, string address, IReadOnlySet<string> own, string symbol, string explorerTxBase,
        CancellationToken ct = default) =>
        EsploraPagesAsync([apiBase], symbol, address, own, explorerTxBase, ct);

    /// <summary>
    /// The same read across every server the balance scan would ask (<see cref="EsploraUtxoExplorer.BasesFor"/>),
    /// the ones refusing right now last. Bitcoin history read one server only: over Tor mempool.space
    /// often refuses, and the Activity screen showed no Bitcoin at all while the balance — which falls
    /// back — was read fine. A cursor is a transaction id, which every such server understands, so the
    /// pages behind fall back too.
    /// </summary>
    private Task<HistoryRead> EsploraPagesAsync(
        IReadOnlyList<string> servers, string symbol, string address, IReadOnlySet<string> own, string explorerTxBase,
        CancellationToken ct) =>
        _older.PageAsync($"{symbol}:{address}", async (after, c) =>
        {
            foreach (var server in ExplorerHttp.HealthyFirst(servers))
            {
                if (await EsploraBodyAsync(server, address, after, c, bench: servers.Count > 1) is { } json)
                    return new SourcePage(ParseEsplora(json, own, symbol, explorerTxBase), EsploraNext(json));
            }

            return null;
        }, ct);

    /// <summary>One server's list, or null when it gave none (refused, failed, timed out, a web page).</summary>
    private async Task<string?> EsploraBodyAsync(string server, string address, string? after, CancellationToken ct, bool bench)
    {
        try
        {
            var url = $"{server}/address/{Uri.EscapeDataString(address)}/txs{(after is null ? "" : "/chain/" + Uri.EscapeDataString(after))}";
            // The explorers' own deadline: a server holding the request open costs eight seconds, not twenty.
            using var res = await ExplorerHttp.GetAsync(Http, url, ct, attempts: 1);
            if (res.IsSuccessStatusCode)
            {
                var json = await res.Content.ReadAsStringAsync(ct);
                if (ListLength(json) is not null) return json;
            }
            else if ((int)res.StatusCode != 429 && (int)res.StatusCode < 500)
            {
                return null;
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // not an answer
        }

        if (bench) ExplorerHttp.Bench(server);
        return null;
    }

    /// <summary>Native TRX transfers for a TRON base58 (T…) address, via Trongrid.</summary>
    public Task<HistoryRead> GetTronNativeAsync(
        string address, int limit = HistoryPage.Tron, CancellationToken ct = default)
    {
        string meHex;
        try { meHex = TronBase58ToHex(address); } catch { return Task.FromResult(HistoryRead.Of([])); }   // nothing to ask about
        return TronPagesAsync("TRX:" + address, $"{TronRoot}/v1/accounts/{Uri.EscapeDataString(address)}" +
                              $"/transactions?limit={limit}&only_confirmed=true",
            json => ParseTronNative(json, meHex), severalRows: false, ct);
    }

    /// <summary>Confirmed Bitcoin transactions, from the same Esplora server the balance is read from (the
    /// user's choice, or mempool.space).</summary>
    public Task<HistoryRead> GetBitcoinAsync(string address, CancellationToken ct = default) =>
        GetBitcoinAsync(address, new HashSet<string>(StringComparer.Ordinal) { address }, ct);

    public Task<HistoryRead> GetBitcoinAsync(string address, IReadOnlySet<string> own, CancellationToken ct = default) =>
        EsploraPagesAsync(EsploraUtxoExplorer.BasesFor("BTC"), "BTC", address, own, "https://mempool.space/tx/", ct);

    /// <summary>Confirmed Litecoin transactions, via litecoinspace (same Esplora API).</summary>
    public Task<HistoryRead> GetLitecoinAsync(string address, CancellationToken ct = default) =>
        GetLitecoinAsync(address, new HashSet<string>(StringComparer.Ordinal) { address }, ct);

    public Task<HistoryRead> GetLitecoinAsync(string address, IReadOnlySet<string> own, CancellationToken ct = default) =>
        EsploraPagesAsync(EsploraUtxoExplorer.BasesFor("LTC"), "LTC", address, own, "https://litecoinspace.org/tx/", ct);

    /// <summary>
    /// Bitcoin Cash transactions, via Haskoin's keyless <c>transactions/full</c> API — the same explorer
    /// the wallet already uses for BCH balances and UTXOs (Blockchair's free tier IP-blacklists a busy
    /// caller). Haskoin takes the bare CashAddr, so the "bitcoincash:" scheme is stripped from the query;
    /// addresses in the response carry the scheme, and the parser compares on the scheme-stripped form.
    /// </summary>
    public Task<HistoryRead> GetBitcoinCashAsync(
        string address, int limit = 50, CancellationToken ct = default) =>
        GetBitcoinCashAsync(address, new HashSet<string>(StringComparer.Ordinal) { address }, limit, ct);

    public Task<HistoryRead> GetBitcoinCashAsync(
        string address, IReadOnlySet<string> own, int limit = 50, CancellationToken ct = default)
    {
        var bare = StripCashScheme(address);
        var root = Umbrella.Wallet.Core.Safety.ChainEndpoints.Resolve("BCH", "https://api.haskoin.com").TrimEnd('/');
        return _older.PageAsync("BCH:" + bare, async (cursor, c) =>
        {
            var offset = Number(cursor, 0);
            var json = await BodyAsync($"{root}/bch/address/{Uri.EscapeDataString(bare)}/transactions/full?limit={limit}" +
                                       (offset > 0 ? $"&offset={offset}" : ""), c);
            if (json is null || ListLength(json) is not { } count) return null;
            return new SourcePage(ParseHaskoinFull(json, own, "BCH", "https://blockchair.com/bitcoin-cash/transaction/"),
                count >= limit ? Text(offset + count) : null);
        }, ct);
    }

    /// <summary>
    /// Native ETH transfers, via Blockscout's keyless API (Etherscan-compatible shape) — and, when
    /// Blockscout does not answer with a list at all (down, a challenge page, "rate limit reached"),
    /// from 3xpl. An answered, empty list is an answer: nothing else is asked.
    /// </summary>
    public async Task<HistoryRead> GetEthereumAsync(string address, CancellationToken ct = default)
    {
        var read = await TxlistPagesAsync("ETH:" + address, "https://eth.blockscout.com/api", address, "ETH", "https://etherscan.io/tx/", ct);
        return read.Complete ? read : await GetEvmEventsAsync(address, "ethereum", "ETH", "https://etherscan.io/tx/", ct);
    }

    /// <summary>The pages of an Etherscan-shaped <c>txlist</c>, numbered from 1, one transaction an entry.</summary>
    private Task<HistoryRead> TxlistPagesAsync(
        string source, string api, string address, string asset, string explorer, CancellationToken ct) =>
        _older.PageAsync(source, async (cursor, c) =>
        {
            var page = Number(cursor, 1);
            var json = await BodyAsync($"{api}?module=account&action=txlist&address={Uri.EscapeDataString(address)}" +
                                       $"&sort=desc&page={page}&offset={HistoryPage.Evm}", c);
            if (json is null || ListLength(json, "result") is not { } count) return null;
            return new SourcePage(ParseEvmTxlist(json, address, asset, explorer, 18),
                count >= HistoryPage.Evm ? Text(page + 1) : null);
        }, ct);

    /// <summary>
    /// True when an Etherscan-shaped answer carries a LIST of transactions, even an empty one. A refusal
    /// comes in the same envelope with a sentence where the list should be.
    /// </summary>
    public static bool IsTxlist(string json) => ListLength(json, "result") is not null;

    /// <summary>
    /// The other EVM networks with a keyless, Etherscan-shaped history API, and the explorer each one's
    /// sends are linked to (what the Send screen stores, so a payment made here is one row). Checked
    /// 2026-10-08: Blockscout's Base, Arbitrum and Polygon instances answer with a Cloudflare challenge,
    /// Routescan serves only Ethereum and Avalanche, and the Etherscan family and Ankr need an API key —
    /// those networks are read from 3xpl instead (<see cref="EvmSideEvents"/>).
    /// </summary>
    public static readonly IReadOnlyList<(string Network, string Api, string Asset, string Explorer)> EvmSideHistory =
    [
        // optimism.blockscout.com answers 301 to explorer.optimism.io since October 2026: asked directly,
        // so the request is not made twice and the privacy page names the host that really answers.
        ("Optimism", "https://explorer.optimism.io/api", "ETH", "https://optimistic.etherscan.io/tx/"),
        ("zkSync Era", "https://zksync.blockscout.com/api", "ETH", "https://explorer.zksync.io/tx/"),
        ("Avalanche", "https://api.routescan.io/v2/network/mainnet/evm/43114/etherscan/api", "AVAX", "https://snowtrace.io/tx/"),
    ];

    /// <summary>Native transfers on one of <see cref="EvmSideHistory"/>'s networks.</summary>
    public Task<HistoryRead> GetEvmAsync(
        string address, string api, string asset, string explorer, CancellationToken ct = default) =>
        TxlistPagesAsync($"EVM:{api}:{address}", api, address, asset, explorer, ct);

    /// <summary>
    /// The EVM networks no Etherscan-shaped indexer serves without a key, read from 3xpl's keyless API
    /// instead — the source Zcash's history already falls back to. Checked 2026-10-10 against a public
    /// address: Base, Arbitrum One, Linea, BNB Chain and Polygon answer with real transfers. Fantom
    /// answers with nothing for an address that is busy there, and Cronos is not a chain it knows —
    /// those two stay without history, and the Activity screen says so.
    ///
    /// The second column is 3xpl's own name for the chain; the explorer is the one a send made here is
    /// linked to, so the two are one row.
    /// </summary>
    public static readonly IReadOnlyList<(string Network, string Chain, string Asset, string Explorer)> EvmSideEvents =
    [
        ("Base", "base", "ETH", "https://basescan.org/tx/"),
        ("Arbitrum", "arbitrum-one", "ETH", "https://arbiscan.io/tx/"),
        ("Linea", "linea", "ETH", "https://lineascan.build/tx/"),
        ("BSC", "bnb", "BNB", "https://bscscan.com/tx/"),
        ("Polygon", "polygon", "MATIC", "https://polygonscan.com/tx/"),
    ];

    /// <summary>True when a network read at the Ethereum address has a history source of either kind.</summary>
    public static bool HasEvmSideHistory(string network) =>
        EvmSideHistory.Any(s => s.Network.Equals(network, StringComparison.OrdinalIgnoreCase)) ||
        EvmSideEvents.Any(s => s.Network.Equals(network, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// How many events one 3xpl read asks for. It answers 1, 10, 100 or 1000 for the same single
    /// request; a send is three events (the amount, the fee, the burn), so a thousand is some hundreds
    /// of transfers — a wallet's whole history on a rollup, in one call.
    /// </summary>
    public const int EvmEventsPage = 1000;

    /// <summary>Native transfers on one of <see cref="EvmSideEvents"/>'s networks.</summary>
    public Task<HistoryRead> GetEvmEventsAsync(
        string address, string chain, string asset, string explorer, CancellationToken ct = default)
    {
        var module = chain + "-main";
        return _older.MovementsAsync($"{module}:{address}",
            (page, c) => ThreeXpl.EventsAsync(Http, chain, module, address, EvmEventsPage, page, e => NativeMovement(e, asset), c),
            moved => NativeRow(moved, explorer), ct);
    }

    /// <summary>A change to the balance in the network's own coin. Fees, the burnt part and rewards are marked
    /// (<c>f</c>, <c>b</c>, …) and left out: rows show what MOVED, as every other chain's do.</summary>
    private static Movement? NativeMovement(JsonElement e, string asset) =>
        e.TryGetProperty("extra", out var extra) && extra.ValueKind != JsonValueKind.Null ? null : ThreeXpl.Movement(e, asset);

    private static ChainTx NativeRow(NetMovement moved, string explorerTxBase) => new(
        moved.Moved.Sign > 0 ? "Received" : "Sent", moved.Asset,
        ScaleDown(System.Numerics.BigInteger.Abs(moved.Moved).ToString(CultureInfo.InvariantCulture), 18),
        "", moved.UnixMs, explorerTxBase + moved.Hash, moved.Hash);

    /// <summary>
    /// 3xpl's events for an address on an EVM chain: every change to the address's balance, signed, in
    /// wei. A transfer in is one event; a transfer out is the amount and, apart from it, what the
    /// network took. What is left after the marked events is added up per transaction, and a transaction
    /// that moved nothing (a contract call, somebody's zero-value "dusting" of the address) is no row.
    ///
    /// The events name the transaction, not who was on the other side of it — the row's counterparty is
    /// left empty rather than guessed.
    /// </summary>
    public static List<ChainTx> ParseEvmEvents(string json, string module, string asset, string explorerTxBase) =>
        ThreeXpl.ParseEvents(json, module, EvmEventsPage, e => NativeMovement(e, asset)) is { } page
            ? MovementLedger.Net(page.Movements).Select(m => NativeRow(m, explorerTxBase)).ToList()
            : [];

    // ---- the user's own explorer key (roadmap N.15) ---------------------------------------------------

    /// <summary>Etherscan's multichain API: one key for every chain it serves, picked by chain id.</summary>
    public const string EtherscanV2 = "https://api.etherscan.io/v2/api";

    /// <summary>
    /// The networks read through the user's own Etherscan key — only the ones nothing answers for
    /// without one, because the key ties every request it makes to the user's account at Etherscan:
    /// native history on Fantom and Cronos, token history on BNB Chain.
    /// </summary>
    public static readonly IReadOnlyList<(string Network, int ChainId, string Asset, string Explorer)> KeyedNetworks =
    [
        ("Fantom", 250, "FTM", "https://ftmscan.com/tx/"),
        ("Cronos", 25, "CRO", "https://cronoscan.com/tx/"),
        ("BSC", 56, "BNB", "https://bscscan.com/tx/"),
    ];

    /// <summary>What the pages read with the user's key are filed under, so removing the key can drop them.</summary>
    internal const string Keyed = "keyed:";

    /// <summary>
    /// Native transfers on a keyed network. Not complete when Etherscan refused (a chain its free tier does
    /// not serve, a key it does not know) — which is not the same as an answer with nothing in it.
    /// </summary>
    public Task<HistoryRead> GetKeyedNativeAsync(string apiKey, string network, string address, CancellationToken ct = default)
    {
        var source = KeyedNetworks.FirstOrDefault(n => n.Network.Equals(network, StringComparison.OrdinalIgnoreCase));
        if (source.Network is null) return Task.FromResult(HistoryRead.NoAnswer);
        var url = KeyedUrl(apiKey, source.ChainId, "txlist", address);
        return _older.PageAsync($"{Keyed}{network}:{address}", async (cursor, c) =>
        {
            var page = Number(cursor, 1);
            var json = await BodyAsync($"{url}&page={page}&offset={HistoryPage.Evm}", c);
            if (json is null || ListLength(json, "result") is not { } count) return null;
            return new SourcePage(ParseEvmTxlist(json, address, source.Asset, source.Explorer, 18),
                count >= HistoryPage.Evm ? Text(page + 1) : null);
        }, ct);
    }

    /// <summary>Token transfers on a keyed network, for the given contracts only.</summary>
    public Task<HistoryRead> GetKeyedTokensAsync(
        string apiKey, string network, string address, IReadOnlyList<HeldToken> tokens, CancellationToken ct = default)
    {
        var source = KeyedNetworks.FirstOrDefault(n => n.Network.Equals(network, StringComparison.OrdinalIgnoreCase));
        if (source.Network is null || tokens.Count == 0) return Task.FromResult(HistoryRead.NoAnswer);
        return TokenTxPagesAsync(TokenSource($"{Keyed}tokens:{network}:{address}", tokens),
            KeyedUrl(apiKey, source.ChainId, "tokentx", address), address, tokens, source.Explorer, ct);
    }

    private static string KeyedUrl(string apiKey, int chainId, string action, string address) =>
        $"{EtherscanV2}?chainid={chainId}&module=account&action={action}" +
        $"&address={Uri.EscapeDataString(address)}&sort=desc&apikey={Uri.EscapeDataString(apiKey.Trim())}";

    /// <summary>
    /// What Etherscan answers a key with: null when it works, otherwise its own words ("Invalid API
    /// Key", or that its free tier does not serve a chain). Asks for the newest block number — no address.
    /// </summary>
    public async Task<string?> CheckEtherscanKeyAsync(string apiKey, int chainId, CancellationToken ct = default)
    {
        try
        {
            var url = $"{EtherscanV2}?chainid={chainId}&module=proxy&action=eth_blockNumber&apikey={Uri.EscapeDataString(apiKey.Trim())}";
            using var res = await Http.GetAsync(url, ct);
            var json = await res.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.String &&
                result.GetString() is { } r && r.StartsWith("0x", StringComparison.Ordinal))
                return null;
            return root.TryGetProperty("result", out var why) && why.ValueKind == JsonValueKind.String
                ? why.GetString()
                : "No answer";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>A token this wallet shows, as its history is read: only these contracts' transfers become rows.</summary>
    public sealed record HeldToken(string Contract, string Symbol, int Decimals);

    /// <summary>
    /// Where each EVM network's token transfers are read (roadmap N.15), by the network name the Holdings
    /// rows carry: an Etherscan-shaped <c>tokentx</c> API where one answers without a key, otherwise
    /// 3xpl's ERC-20 module — Ethereum has both, 3xpl as the fallback. Checked 2026-10-16: BNB Chain has
    /// neither (3xpl keeps no BEP-20 module for it, BscScan wants a key), so the Activity screen names its
    /// tokens as not read rather than showing them with no history.
    /// </summary>
    public static readonly IReadOnlyList<(string Network, string? Api, string? Chain, string Explorer)> EvmTokenHistory =
    [
        ("Ethereum", "https://eth.blockscout.com/api", "ethereum", "https://etherscan.io/tx/"),
        ("Optimism", "https://explorer.optimism.io/api", null, "https://optimistic.etherscan.io/tx/"),
        ("Avalanche", "https://api.routescan.io/v2/network/mainnet/evm/43114/etherscan/api", null, "https://snowtrace.io/tx/"),
        ("Arbitrum One", null, "arbitrum-one", "https://arbiscan.io/tx/"),
        ("Base", null, "base", "https://basescan.org/tx/"),
        ("Polygon", null, "polygon", "https://polygonscan.com/tx/"),
    ];

    /// <summary>True when a network's token transfers have a source.</summary>
    public static bool HasEvmTokenHistory(string network) =>
        EvmTokenHistory.Any(s => s.Network.Equals(network, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Transfers of <paramref name="tokens"/> at <paramref name="address"/> on one network. Only the
    /// contracts given count: an airdropped "USDT" on another contract — the look-alike that address
    /// poisoning sends — never becomes a row, whatever it calls itself.
    /// </summary>
    public async Task<HistoryRead> GetEvmTokenHistoryAsync(
        string address, string network, IReadOnlyList<HeldToken> tokens, CancellationToken ct = default)
    {
        var source = EvmTokenHistory.FirstOrDefault(s => s.Network.Equals(network, StringComparison.OrdinalIgnoreCase));
        if (source.Network is null || tokens.Count == 0) return HistoryRead.Of([]);

        var read = HistoryRead.NoAnswer;
        if (source.Api is not null)
        {
            var url = $"{source.Api}?module=account&action=tokentx&address={Uri.EscapeDataString(address)}&sort=desc";
            read = await TokenTxPagesAsync(TokenSource($"tokens:{network}:{address}", tokens), url, address, tokens, source.Explorer, ct);
        }

        if (read.Complete || source.Chain is null) return read;

        var module = source.Chain + "-erc-20";
        var known = Known(tokens);
        return await _older.MovementsAsync(TokenSource($"{module}:{address}", tokens),
            (page, c) => ThreeXpl.EventsAsync(Http, source.Chain, module, address, EvmEventsPage, page, e => TokenMovement(e, module, known), c),
            moved => TokenRow(moved, known, source.Explorer), ct);
    }

    /// <summary>
    /// The name a token list's pages are filed under: the source and the contracts asked about. A token
    /// received since the last read makes it another list, and the old one's place is dropped — its pages
    /// were read without that token and would go on without it.
    /// </summary>
    private string TokenSource(string source, IReadOnlyList<HeldToken> tokens)
    {
        var name = $"{source}|{string.Join(',', Known(tokens).Keys.Order(StringComparer.Ordinal))}";
        _older.Forget(source + "|", except: name);
        return name;
    }

    /// <summary>
    /// The pages of an Etherscan-shaped <c>tokentx</c>. It lists transfers, several to a transaction, so it is
    /// not read by page number: a page can end inside a transaction, and the pages shift when something new
    /// arrives. A full page gives what lies above its oldest block, and the next one is asked for everything
    /// from that block down — which brings the whole of it.
    /// </summary>
    private Task<HistoryRead> TokenTxPagesAsync(
        string source, string url, string me, IReadOnlyList<HeldToken> tokens, string explorer, CancellationToken ct) =>
        _older.PageAsync(source, async (endBlock, c) =>
        {
            var json = await BodyAsync($"{url}&page=1&offset={HistoryPage.Evm}" + (endBlock is null ? "" : "&endblock=" + endBlock), c);
            if (json is null || Blocks(json) is not { } blocks) return null;

            string? next = null;
            var above = -1L;
            if (blocks.Count >= HistoryPage.Evm)
            {
                var oldest = blocks.Min();
                if (oldest < blocks.Max()) (above, next) = (oldest, Text(oldest));
                else next = Text(oldest - 1);   // one block fills the page: it cannot be cut inside
            }

            return new SourcePage(ParseEvmTokenTx(json, me, tokens, explorer, above), next);
        }, ct);

    /// <summary>The block of every entry of a <c>tokentx</c> list; null when the answer is not a list.</summary>
    private static List<long>? Blocks(string json)
    {
        if (ListLength(json, "result") is null) return null;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("result").EnumerateArray().Select(tx => Long(tx, "blockNumber")).ToList();
    }

    /// <summary>
    /// An Etherscan-shaped <c>tokentx</c> list: one entry per token transfer, with its contract, both
    /// sides and the raw amount. The decimals come from the wallet's own row, not the answer — a wrong
    /// decimals value is an amount wrong by powers of ten. A transfer to oneself moves nothing and is no row.
    /// </summary>
    public static List<ChainTx> ParseEvmTokenTx(string json, string me, IReadOnlyList<HeldToken> tokens, string explorerTxBase) =>
        ParseEvmTokenTx(json, me, tokens, explorerTxBase, above: -1);

    /// <param name="above">Only the blocks above this one: the rest of it is on the next page.</param>
    private static List<ChainTx> ParseEvmTokenTx(
        string json, string me, IReadOnlyList<HeldToken> tokens, string explorerTxBase, long above)
    {
        var known = Known(tokens);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array) return [];

        var moves = new Dictionary<(string Hash, string Contract), (System.Numerics.BigInteger Moved, long UnixMs, string Counter)>();
        var order = new List<(string, string)>();
        foreach (var tx in result.EnumerateArray())
        {
            if (above >= 0 && Long(tx, "blockNumber") <= above) continue;
            var contract = Str(tx, "contractAddress").ToLowerInvariant();
            if (!known.ContainsKey(contract)) continue;
            var hash = Str(tx, "hash");
            if (hash.Length == 0 ||
                !System.Numerics.BigInteger.TryParse(Str(tx, "value"), NumberStyles.None, CultureInfo.InvariantCulture, out var value)) continue;
            var incoming = Str(tx, "to").Equals(me, StringComparison.OrdinalIgnoreCase);
            var outgoing = Str(tx, "from").Equals(me, StringComparison.OrdinalIgnoreCase);
            if (incoming == outgoing) continue;   // to oneself, or not this address at all
            var signed = incoming ? value : -value;
            var key = (hash, contract);
            if (!moves.TryGetValue(key, out var m))
            {
                order.Add(key);
                m = (System.Numerics.BigInteger.Zero, Long(tx, "timeStamp") * 1000, incoming ? Str(tx, "from") : Str(tx, "to"));
            }
            moves[key] = (m.Moved + signed, m.UnixMs, m.Counter);
        }

        return order
            .Where(k => !moves[k].Moved.IsZero)
            .Select(k => TokenRow(new NetMovement(k.Item1, k.Item2, moves[k].Moved, moves[k].UnixMs, moves[k].Counter), known, explorerTxBase))
            .ToList();
    }

    /// <summary>
    /// 3xpl's ERC-20 events for an address: each a signed change in one token (its contract in
    /// <c>currency</c>, after the module's name), summed per transaction and token. The events name no
    /// other side, so the row's counterparty is left empty rather than guessed.
    /// </summary>
    public static List<ChainTx> ParseEvmTokenEvents(string json, string module, IReadOnlyList<HeldToken> tokens, string explorerTxBase)
    {
        var known = Known(tokens);
        return ThreeXpl.ParseEvents(json, module, EvmEventsPage, e => TokenMovement(e, module, known)) is { } page
            ? MovementLedger.Net(page.Movements).Select(m => TokenRow(m, known, explorerTxBase)).ToList()
            : [];
    }

    /// <summary>A change in one of the wallet's tokens, filed under its contract; null for any other.</summary>
    private static Movement? TokenMovement(JsonElement e, string module, Dictionary<string, HeldToken> known)
    {
        var currency = Str(e, "currency");
        var prefix = module + "/";
        if (!currency.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var contract = currency[prefix.Length..].ToLowerInvariant();
        return known.ContainsKey(contract) ? ThreeXpl.Movement(e, contract) : null;
    }

    private static ChainTx TokenRow(NetMovement moved, Dictionary<string, HeldToken> known, string explorerTxBase)
    {
        var token = known[moved.Asset];
        return new ChainTx(
            moved.Moved.Sign > 0 ? "Received" : "Sent", token.Symbol,
            ScaleDown(System.Numerics.BigInteger.Abs(moved.Moved).ToString(CultureInfo.InvariantCulture), token.Decimals),
            moved.Counterparty, moved.UnixMs, explorerTxBase + moved.Hash, moved.Hash);
    }

    private static Dictionary<string, HeldToken> Known(IReadOnlyList<HeldToken> tokens) =>
        tokens.Where(t => t.Contract.Length > 0)
            .GroupBy(t => t.Contract.ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.First());

    /// <summary>Native TON transfers for a user-friendly (UQ/EQ) address, via toncenter's keyless API.</summary>
    public Task<HistoryRead> GetTonAsync(string address, int limit = HistoryPage.Ton, CancellationToken ct = default) =>
        _older.PageAsync("TON:" + address, async (cursor, c) =>
        {
            var url = $"{TonTransactionSender.Base}/getTransactions?address={Uri.EscapeDataString(address)}" +
                      $"&limit={limit}&archival=true";
            // "lt|hash" of the oldest transaction read. The answer starts WITH that one, so it is left out.
            var after = "";
            if (cursor?.Split('|', 2) is [var lt, var hash])
            {
                after = hash;
                url += $"&lt={lt}&hash={Uri.EscapeDataString(hash)}";
            }

            var json = await BodyAsync(url, c);
            if (json is null || ListLength(json, "result") is not { } count) return null;
            var rows = OlderPages.OnePerTransaction(ParseTon(json, address).Where(r => r.Hash != after));
            return new SourcePage(rows, count >= limit ? TonCursor(json) : null);
        }, ct);

    /// <summary>Where toncenter's next page starts: the last transaction of this one.</summary>
    private static string? TonCursor(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var result = doc.RootElement.GetProperty("result");
        if (result.GetArrayLength() == 0 || !result[result.GetArrayLength() - 1].TryGetProperty("transaction_id", out var id)) return null;
        return Str(id, "lt") is { Length: > 0 } lt && Str(id, "hash") is { Length: > 0 } hash ? $"{lt}|{hash}" : null;
    }

    /// <summary>Native ADA transfers for a bech32 (addr1…) address, via Koios's keyless API (two calls:
    /// recent tx hashes, newest first, then their full input/output sets).</summary>
    public Task<HistoryRead> GetCardanoAsync(string address, int limit = 25, CancellationToken ct = default) =>
        _older.PageAsync("ADA:" + address, async (cursor, c) =>
        {
            var offset = Number(cursor, 0);
            var listed = await PostJsonAsync($"{CardanoTransactionSender.Koios}/address_txs?limit={limit}&offset={offset}",
                JsonSerializer.Serialize(new { _addresses = new[] { address } }), c);
            if (listed is null || ListLength(listed) is not { } count) return null;

            var hashes = new List<string>();
            using (var doc = JsonDocument.Parse(listed))
                hashes.AddRange(doc.RootElement.EnumerateArray().Select(t => Str(t, "tx_hash")).Where(h => h.Length > 0));
            if (hashes.Count == 0) return new SourcePage([], null);

            // Koios leaves the inputs out unless asked: without them nothing was ever spent from the address,
            // and a payment made showed as money received.
            var details = await PostJsonAsync($"{CardanoTransactionSender.Koios}/tx_info",
                JsonSerializer.Serialize(new { _tx_hashes = hashes, _inputs = true }), c);
            if (details is null || ListLength(details) is null) return null;
            return new SourcePage(ParseCardanoTxInfo(details, address), count >= limit ? Text(offset + count) : null);
        }, ct);

    /// <summary>How many signatures of an address are listed in one call (the node's own maximum is 1000).</summary>
    public const int SolanaSignaturePage = 200;

    /// <summary>How far an older page looks past transactions the wallet already has.</summary>
    private const int SolanaListsPerPage = 5;

    /// <summary>
    /// SOL history for an address: its signatures, newest first, and the transactions behind those that
    /// are not in <paramref name="known"/> — up to <paramref name="maxNew"/> of them in one go.
    ///
    /// It read the twelve newest from one server and nothing else, ever: an account with a hundred
    /// transfers showed twelve, and none at all whenever that one server refused the batch. Now the
    /// listed servers are tried in turn, what the wallet has already read is not fetched again, and the
    /// pages behind are listed from the last signature read (<c>before</c>).
    /// </summary>
    public Task<HistoryRead> GetSolanaAsync(
        string address, IReadOnlySet<string>? known = null, int maxNew = 40, CancellationToken ct = default) =>
        _older.PageAsync("SOL:" + address, async (before, c) =>
        {
            foreach (var server in Umbrella.Wallet.Core.Safety.ChainEndpoints.Candidates("SOL", "https://api.mainnet-beta.solana.com"))
            {
                if (await TrySolanaAsync(server, address, before, known, maxNew, c) is { } page) return page;
            }

            return null;
        }, ct);

    /// <summary>Null when this server gave nothing — the next one is asked.</summary>
    private async Task<SourcePage?> TrySolanaAsync(
        string server, string address, string? before, IReadOnlySet<string>? known, int maxNew, CancellationToken ct)
    {
        var wanted = new List<string>();
        var last = before;
        var more = true;
        try
        {
            // The first page is one list, as before. An older one walks on until it meets something unread.
            var lists = before is null ? 1 : SolanaListsPerPage;
            for (var i = 0; i < lists && more && wanted.Count == 0; i++)
            {
                var from = last is null ? "" : ",\"before\":\"" + last + "\"";
                var json = await PostJsonAsync(server,
                    "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"getSignaturesForAddress\",\"params\":[\"" +
                    address + "\",{\"limit\":" + SolanaSignaturePage + from + "}]}", ct);
                if (json is null || SolanaSignatures(json) is not { } listed) return null;

                more = listed.Count >= SolanaSignaturePage;
                foreach (var (signature, failed) in listed)
                {
                    if (wanted.Count >= maxNew)
                    {
                        more = true;
                        break;
                    }

                    last = signature;
                    // A transaction that failed moved nothing but the fee; it is not a transfer to list.
                    if (!failed && known?.Contains(signature) != true) wanted.Add(signature);
                }
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }

        // Ten at a time: public nodes turn away a large batch whole, and a small one that fails costs
        // only its own ten. What was read before a failure is kept, and the next page starts after it.
        var rows = new List<ChainTx>();
        string? fetched = null;
        var complete = true;
        foreach (var chunk in wanted.Chunk(10))
        {
            try
            {
                var requests = string.Join(",", chunk.Select((sg, i) =>
                    "{\"jsonrpc\":\"2.0\",\"id\":" + i + ",\"method\":\"getTransaction\",\"params\":[\"" + sg +
                    "\",{\"encoding\":\"json\",\"maxSupportedTransactionVersion\":0}]}"));
                var json = await PostJsonAsync(server, "[" + requests + "]", ct);
                if (json is not null)
                {
                    rows.AddRange(ParseSolanaTransactions(json, address));
                    fetched = chunk[^1];
                    continue;
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // the same as a refusal
            }

            complete = false;
            break;
        }

        if (!complete) return fetched is null ? null : new SourcePage(rows, fetched, Complete: false);
        return new SourcePage(rows, more ? last : null);
    }

    /// <summary>A <c>getSignaturesForAddress</c> answer; null when it is not a signature list.</summary>
    private static List<(string Signature, bool Failed)>? SolanaSignatures(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array)
            return null;

        return result.EnumerateArray()
            .Select(e => (Signature: Str(e, "signature"), Failed: e.TryGetProperty("err", out var err) && err.ValueKind != JsonValueKind.Null))
            .Where(e => e.Signature.Length > 0)
            .ToList();
    }

    /// <summary>
    /// From a <c>getSignaturesForAddress</c> answer: the signatures worth fetching — successful ones the
    /// wallet has not read yet, newest first, at most <paramref name="maxNew"/>. Null when the answer is
    /// not a signature list (an error, a rate-limit page), which is not the same as an empty history.
    /// </summary>
    public static List<string>? SolanaSignaturesToRead(string json, IReadOnlySet<string>? known, int maxNew) =>
        SolanaSignatures(json)?
            .Where(e => !e.Failed && known?.Contains(e.Signature) != true)
            .Select(e => e.Signature)
            .Take(maxNew)
            .ToList();

    // ---- Parsers (static + string-in, so they can be unit-tested without the network) ----

    /// <summary>
    /// Parses a batched Solana <c>getTransaction</c> response into normalized SOL rows by the net change
    /// to the address's own lamport balance (pre → post). For the fee-payer (index 0) the network fee is
    /// backed out of a send so the shown amount is what actually left. Lamports are 1e9.
    /// </summary>
    public static List<ChainTx> ParseSolanaTransactions(string json, string me)
    {
        var outList = new List<ChainTx>();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var items = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToArray() : new[] { root };

        foreach (var item in items)
        {
            if (!item.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object) continue;
            if (!result.TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object) continue;
            if (meta.TryGetProperty("err", out var errEl) && errEl.ValueKind != JsonValueKind.Null) continue; // failed tx

            if (!result.TryGetProperty("transaction", out var txn) ||
                !txn.TryGetProperty("message", out var msg) ||
                !msg.TryGetProperty("accountKeys", out var keys) || keys.ValueKind != JsonValueKind.Array) continue;

            var idx = -1;
            var k = 0;
            foreach (var key in keys.EnumerateArray())
            {
                if (key.ValueKind == JsonValueKind.String && key.GetString() == me) { idx = k; break; }
                k++;
            }
            if (idx < 0) continue;

            var pre = meta.TryGetProperty("preBalances", out var pb) ? LamportsAt(pb, idx) : 0;
            var post = meta.TryGetProperty("postBalances", out var pob) ? LamportsAt(pob, idx) : 0;
            var fee = Long(meta, "fee");
            var delta = post - pre;
            if (delta == 0) continue;

            var incoming = delta > 0;
            var lamports = incoming ? delta : (-delta - (idx == 0 ? fee : 0));
            if (lamports <= 0) continue;

            var amount = ScaleDown(lamports.ToString(CultureInfo.InvariantCulture), 9);
            var ts = Long(result, "blockTime") * 1000;
            var sig = txn.TryGetProperty("signatures", out var sgs) && sgs.ValueKind == JsonValueKind.Array &&
                      sgs.GetArrayLength() > 0 ? sgs[0].GetString() ?? "" : "";

            // The other side: the account whose balance moved the most the opposite way — whoever was
            // paid by a send, whoever paid for a receipt. (The row used to name nobody.)
            var other = "";
            long otherMove = 0;
            var at = 0;
            foreach (var key in keys.EnumerateArray())
            {
                var move = (meta.TryGetProperty("postBalances", out var pob2) ? LamportsAt(pob2, at) : 0) -
                           (meta.TryGetProperty("preBalances", out var pb2) ? LamportsAt(pb2, at) : 0);
                var opposite = incoming ? -move : move;
                if (at != idx && opposite > otherMove && key.ValueKind == JsonValueKind.String)
                {
                    otherMove = opposite;
                    other = key.GetString() ?? "";
                }
                at++;
            }

            outList.Add(new ChainTx(incoming ? "Received" : "Sent", "SOL", amount, other, ts,
                $"https://solscan.io/tx/{sig}", sig));
        }
        return outList;
    }

    private static long LamportsAt(JsonElement arr, int idx)
    {
        if (arr.ValueKind != JsonValueKind.Array) return 0;
        var i = 0;
        foreach (var e in arr.EnumerateArray())
        {
            if (i == idx) return e.TryGetInt64(out var v) ? v : 0;
            i++;
        }
        return 0;
    }

    /// <summary>
    /// Parses a Koios <c>tx_info</c> payload into normalized ADA rows, using the same net-effect logic as
    /// Bitcoin: sum the address's own inputs vs outputs (lovelace, 1e6) to tell a send from a receive.
    /// </summary>
    public static List<ChainTx> ParseCardanoTxInfo(string json, string me)
    {
        var outList = new List<ChainTx>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return outList;

        foreach (var tx in doc.RootElement.EnumerateArray())
        {
            var hash = Str(tx, "tx_hash");
            long inMine = 0, outMine = 0, outToOthers = 0;
            string firstOther = "";

            if (tx.TryGetProperty("inputs", out var ins) && ins.ValueKind == JsonValueKind.Array)
                foreach (var i in ins.EnumerateArray())
                    if (AdaAddr(i) == me) inMine += Long(i, "value");

            if (tx.TryGetProperty("outputs", out var outs) && outs.ValueKind == JsonValueKind.Array)
                foreach (var o in outs.EnumerateArray())
                {
                    var addr = AdaAddr(o);
                    var val = Long(o, "value");
                    if (addr == me) outMine += val;
                    else { outToOthers += val; if (firstOther.Length == 0) firstOther = addr; }
                }

            var ts = Long(tx, "tx_timestamp") * 1000;
            var incoming = outMine - inMine >= 0;
            var shown = incoming ? outMine : outToOthers;
            var amount = ScaleDown(shown.ToString(CultureInfo.InvariantCulture), 6);
            if (amount == "0") continue;
            var counter = incoming ? "" : firstOther;
            outList.Add(new ChainTx(incoming ? "Received" : "Sent", "ADA", amount, counter, ts,
                $"https://cardanoscan.io/transaction/{hash}", hash));
        }
        return outList;
    }

    private static string AdaAddr(JsonElement e) =>
        e.TryGetProperty("payment_addr", out var pa) && pa.TryGetProperty("bech32", out var b) &&
        b.ValueKind == JsonValueKind.String ? b.GetString() ?? "" : "";

    /// <summary>
    /// Parses a toncenter <c>getTransactions</c> payload into normalized rows. TON semantics: an
    /// incoming transfer carries the value on <c>in_msg</c> (with a real source); an outgoing one has an
    /// empty in_msg source and the transfers sit in <c>out_msgs</c>. Amounts are nanoTON (1e9).
    /// </summary>
    public static List<ChainTx> ParseTon(string json, string me)
    {
        var outList = new List<ChainTx>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array)
            return outList;

        foreach (var tx in result.EnumerateArray())
        {
            var ts = Long(tx, "utime") * 1000;
            var hash = tx.TryGetProperty("transaction_id", out var tid) ? Str(tid, "hash") : "";
            var explorer = $"https://tonviewer.com/transaction/{Uri.EscapeDataString(hash)}";

            // Incoming: in_msg has a non-empty source and a positive value.
            if (tx.TryGetProperty("in_msg", out var inMsg))
            {
                var src = Str(inMsg, "source");
                var val = Long(inMsg, "value");
                if (src.Length > 0 && val > 0)
                {
                    outList.Add(new ChainTx("Received", "TON", ScaleDown(val.ToString(CultureInfo.InvariantCulture), 9),
                        src, ts, explorer, hash));
                    continue; // a plain incoming tx doesn't also count as a send
                }
            }

            // Outgoing: the wallet's own external message fans out to out_msgs.
            if (tx.TryGetProperty("out_msgs", out var outs) && outs.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in outs.EnumerateArray())
                {
                    var dst = Str(m, "destination");
                    var val = Long(m, "value");
                    if (dst.Length == 0 || val <= 0) continue;
                    outList.Add(new ChainTx("Sent", "TON", ScaleDown(val.ToString(CultureInfo.InvariantCulture), 9),
                        dst, ts, explorer, hash));
                }
            }
        }
        return outList;
    }

    public static List<ChainTx> ParseTronTrc20(string json, string me)
    {
        var outList = new List<ChainTx>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return outList;

        foreach (var row in data.EnumerateArray())
        {
            var from = Str(row, "from");
            var to = Str(row, "to");
            if (from.Length == 0 && to.Length == 0) continue;

            var incoming = string.Equals(to, me, StringComparison.OrdinalIgnoreCase);
            var symbol = "TOKEN";
            var decimals = 6;
            if (row.TryGetProperty("token_info", out var ti))
            {
                symbol = Str(ti, "symbol") is { Length: > 0 } s ? s : symbol;
                if (ti.TryGetProperty("decimals", out var d) && d.TryGetInt32(out var dec)) decimals = dec;
            }

            var raw = Str(row, "value");
            var amount = ScaleDown(raw, decimals);
            var ts = Long(row, "block_timestamp");
            var hash = Str(row, "transaction_id");
            var counter = incoming ? from : to;
            outList.Add(new ChainTx(
                incoming ? "Received" : "Sent", symbol, amount, counter, ts,
                $"https://tronscan.org/#/transaction/{hash}", hash));
        }
        return outList;
    }

    public static List<ChainTx> ParseBitcoin(string json, string me) =>
        ParseEsplora(json, me, "BTC", "https://blockstream.info/tx/");

    /// <summary>Parses any Esplora /address/{a}/txs payload (BTC, LTC…) into normalized rows.</summary>
    public static List<ChainTx> ParseEsplora(string json, string me, string symbol, string explorerTxBase) =>
        ParseEsplora(json, new HashSet<string>(StringComparer.Ordinal) { me }, symbol, explorerTxBase);

    /// <summary>
    /// The same, judged against the wallet's WHOLE set of addresses (roadmap P0.1, §3.2.4).
    ///
    /// Judged per address, a send from receive #0 with change back to an internal address counted the
    /// change as "sent to others" — a 0.001 BTC payment showed as 0.00999 sent — and a spend funded
    /// only by change never appeared at all. With the set, change back to the wallet is netted out and
    /// "sent" is exactly what left it.
    /// </summary>
    public static List<ChainTx> ParseEsplora(string json, IReadOnlySet<string> own, string symbol, string explorerTxBase)
    {
        var outList = new List<ChainTx>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return outList;

        foreach (var tx in doc.RootElement.EnumerateArray())
        {
            var hash = Str(tx, "txid");

            // Sum of inputs that are mine, and outputs that are mine (in satoshis).
            long inMine = 0, outMine = 0, outTotalToOthers = 0;
            string firstOtherOut = "";
            if (tx.TryGetProperty("vin", out var vin) && vin.ValueKind == JsonValueKind.Array)
                foreach (var v in vin.EnumerateArray())
                    if (v.TryGetProperty("prevout", out var po) && own.Contains(Str(po, "scriptpubkey_address")))
                        inMine += Long(po, "value");

            if (tx.TryGetProperty("vout", out var vout) && vout.ValueKind == JsonValueKind.Array)
                foreach (var o in vout.EnumerateArray())
                {
                    var addr = Str(o, "scriptpubkey_address");
                    var val = Long(o, "value");
                    if (own.Contains(addr)) outMine += val;
                    else { outTotalToOthers += val; if (firstOtherOut.Length == 0) firstOtherOut = addr; }
                }

            var ts = 0L;
            if (tx.TryGetProperty("status", out var st) && st.TryGetProperty("block_time", out var bt) &&
                bt.TryGetInt64(out var secs)) ts = secs * 1000;

            // Net effect on us: inputs we funded are "spent"; outputs to us are "received".
            var net = outMine - inMine; // sats
            bool incoming = net >= 0;
            long shownSats = incoming ? outMine : (inMine - outMine); // received-to-us, or sent-to-others
            if (!incoming && outTotalToOthers > 0) shownSats = outTotalToOthers;
            var amount = ScaleDown(shownSats.ToString(CultureInfo.InvariantCulture), 8);
            var counter = incoming ? "" : firstOtherOut;
            outList.Add(new ChainTx(
                incoming ? "Received" : "Sent", symbol, amount, counter, ts,
                explorerTxBase + hash, hash));
        }
        return outList;
    }

    /// <summary>
    /// Parses a Haskoin <c>transactions/full</c> payload into normalized rows, using the same net-effect
    /// logic as Bitcoin: sum the address's own inputs vs outputs (satoshis, 1e8) to tell a send from a
    /// receive, and for a send show the amount that actually left to others (change back to us and the fee
    /// excluded). CashAddr comparison ignores the "bitcoincash:" scheme so a scheme-carrying "me" — the
    /// form the wallet derives — still matches Haskoin's scheme-carrying addresses. A coinbase input has
    /// no address, which reads as empty and simply never matches "me".
    /// </summary>
    public static List<ChainTx> ParseHaskoinFull(string json, string me, string symbol, string explorerTxBase) =>
        ParseHaskoinFull(json, new HashSet<string>(StringComparer.Ordinal) { me }, symbol, explorerTxBase);

    /// <summary>The same, judged against the wallet's whole address set (see ParseEsplora).</summary>
    public static List<ChainTx> ParseHaskoinFull(string json, IReadOnlySet<string> own, string symbol, string explorerTxBase)
    {
        var outList = new List<ChainTx>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return outList;

        var ownBare = own.Select(StripCashScheme).ToHashSet(StringComparer.Ordinal);
        foreach (var tx in doc.RootElement.EnumerateArray())
        {
            var hash = Str(tx, "txid");

            long inMine = 0, outMine = 0, outTotalToOthers = 0;
            string firstOtherOut = "";
            if (tx.TryGetProperty("inputs", out var ins) && ins.ValueKind == JsonValueKind.Array)
                foreach (var i in ins.EnumerateArray())
                    if (ownBare.Contains(StripCashScheme(Str(i, "address"))))
                        inMine += Long(i, "value");

            if (tx.TryGetProperty("outputs", out var outs) && outs.ValueKind == JsonValueKind.Array)
                foreach (var o in outs.EnumerateArray())
                {
                    var addr = Str(o, "address");
                    var val = Long(o, "value");
                    if (ownBare.Contains(StripCashScheme(addr))) outMine += val;
                    else { outTotalToOthers += val; if (firstOtherOut.Length == 0) firstOtherOut = addr; }
                }

            var ts = Long(tx, "time") * 1000; // Haskoin's "time" is unix seconds (mempool: first-seen)
            var net = outMine - inMine; // sats
            bool incoming = net >= 0;
            long shownSats = incoming ? outMine : (inMine - outMine); // received-to-us, or sent-out incl. fee
            if (!incoming && outTotalToOthers > 0) shownSats = outTotalToOthers; // prefer the recipient amount
            var amount = ScaleDown(shownSats.ToString(CultureInfo.InvariantCulture), 8);
            if (amount == "0") continue;
            var counter = incoming ? "" : firstOtherOut;
            outList.Add(new ChainTx(
                incoming ? "Received" : "Sent", symbol, amount, counter, ts,
                explorerTxBase + hash, hash));
        }
        return outList;
    }

    /// <summary>Drops the "bitcoincash:" scheme from a CashAddr; leaves other strings unchanged.</summary>
    private static string StripCashScheme(string a) =>
        a.StartsWith("bitcoincash:", StringComparison.OrdinalIgnoreCase) ? a["bitcoincash:".Length..] : a;

    /// <summary>Decodes a TRON base58check (T…) address to its 21-byte hex form (41 + 20 bytes),
    /// as used inside raw transaction data. Throws on an invalid address.</summary>
    public static string TronBase58ToHex(string base58) =>
        Convert.ToHexString(NBitcoin.DataEncoders.Encoders.Base58Check.DecodeData(base58));

    /// <summary>Parses a Trongrid native /transactions payload into TRX transfer rows. <paramref name="meHex"/>
    /// is the user's own address in hex (41…), used to tell sends from receives.</summary>
    public static List<ChainTx> ParseTronNative(string json, string meHex)
    {
        var outList = new List<ChainTx>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return outList;

        foreach (var row in data.EnumerateArray())
        {
            if (!row.TryGetProperty("raw_data", out var raw) ||
                !raw.TryGetProperty("contract", out var contracts) ||
                contracts.ValueKind != JsonValueKind.Array) continue;

            foreach (var c in contracts.EnumerateArray())
            {
                if (Str(c, "type") != "TransferContract") continue;             // native TRX only
                if (!c.TryGetProperty("parameter", out var param) ||
                    !param.TryGetProperty("value", out var val)) continue;

                var owner = Str(val, "owner_address");
                var to = Str(val, "to_address");
                if (owner.Length == 0 && to.Length == 0) continue;

                var incoming = string.Equals(to, meHex, StringComparison.OrdinalIgnoreCase);
                var amount = ScaleDown(Long(val, "amount").ToString(CultureInfo.InvariantCulture), 6); // SUN→TRX
                if (amount == "0") continue;
                var ts = Long(row, "block_timestamp");
                var hash = Str(row, "txID");
                var counterHex = incoming ? owner : to;
                var counter = TryHexToTronBase58(counterHex);
                outList.Add(new ChainTx(
                    incoming ? "Received" : "Sent", "TRX", amount, counter, ts,
                    $"https://tronscan.org/#/transaction/{hash}", hash));
            }
        }
        return outList;
    }

    /// <summary>Best-effort hex(41…) → base58 (T…) for display; returns the hex unchanged on failure.</summary>
    private static string TryHexToTronBase58(string hex)
    {
        try
        {
            if (hex.Length == 0) return "";
            var bytes = Convert.FromHexString(hex);
            return NBitcoin.DataEncoders.Encoders.Base58Check.EncodeData(bytes);
        }
        catch
        {
            return hex;
        }
    }

    /// <summary>Parses an Etherscan/Blockscout <c>txlist</c> payload (native EVM transfers).</summary>
    public static List<ChainTx> ParseEvmTxlist(
        string json, string me, string symbol, string explorerTxBase, int decimals)
    {
        var outList = new List<ChainTx>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array)
            return outList;

        foreach (var tx in result.EnumerateArray())
        {
            if (Str(tx, "isError") == "1") continue;              // failed tx
            var from = Str(tx, "from");
            var to = Str(tx, "to");
            if (from.Length == 0 && to.Length == 0) continue;

            var amount = ScaleDown(Str(tx, "value"), decimals);
            if (amount == "0") continue;                          // contract call, no value moved

            var incoming = string.Equals(to, me, StringComparison.OrdinalIgnoreCase);
            var ts = Long(tx, "timeStamp") * 1000;                // seconds → ms
            var hash = Str(tx, "hash");
            var counter = incoming ? from : to;
            outList.Add(new ChainTx(
                incoming ? "Received" : "Sent", symbol, amount, counter, ts, explorerTxBase + hash, hash));
        }
        return outList;
    }

    // ---- helpers ----
    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

    private static long Long(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var p)) return 0;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out var n)) return n;
        if (p.ValueKind == JsonValueKind.String &&
            long.TryParse(p.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var s)) return s;
        return 0;
    }

    /// <summary>Divides an integer string by 10^decimals and trims trailing zeros, culture-invariant.</summary>
    public static string ScaleDown(string raw, int decimals)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "0";
        if (!System.Numerics.BigInteger.TryParse(raw, out var value)) return "0";
        if (decimals <= 0) return value.ToString(CultureInfo.InvariantCulture);

        var divisor = System.Numerics.BigInteger.Pow(10, decimals);
        var whole = System.Numerics.BigInteger.DivRem(value, divisor, out var frac);
        if (frac.IsZero) return whole.ToString(CultureInfo.InvariantCulture);

        var fracStr = frac.ToString(CultureInfo.InvariantCulture).PadLeft(decimals, '0').TrimEnd('0');
        return $"{whole.ToString(CultureInfo.InvariantCulture)}.{fracStr}";
    }
}
