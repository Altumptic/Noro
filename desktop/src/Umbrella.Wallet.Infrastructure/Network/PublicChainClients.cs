using System.Globalization;
using System.Numerics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Umbrella.Wallet.Core.Amounts;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Safety;

namespace Umbrella.Wallet.Infrastructure.Network;

public sealed record ChainBalance(ChainId Chain, string Address, decimal NativeAmount, string Symbol);

/// <summary>24-hour market stats for a coin, in USD (Binance quote).</summary>
public sealed record MarketStats(decimal High, decimal Low, decimal QuoteVolume);

/// <summary>Richer token market data (USD) from the optional CoinGecko connector.</summary>
public sealed record TokenMarketData(decimal MarketCap, decimal Fdv, decimal Volume24h);

/// <summary>
/// Shared, reconfigurable HTTP client for every public endpoint. All balance/price traffic goes
/// through <see cref="Shared"/>, so enabling Tor swaps one client and routes everything at once.
/// </summary>
public static class PublicHttp
{
    /// <summary>
    /// HttpClient sends no User-Agent by default, and CoinGecko answers such requests with
    /// 403 "Please add a descriptive User-Agent to your request." That turned every price
    /// lookup into an empty result, which surfaced as $0.00 balances and a dead market list.
    /// </summary>
    public const string UserAgent = "UmbrellaWallet/1.0 (desktop; non-custodial)";

    /// <summary>Which IP family outbound connections may use when going direct (no proxy).</summary>
    public enum IpMode { Auto, V4Only, V6Only }

    private static IpMode _ipMode = IpMode.Auto;
    private static bool _requireProxy;
    private static HttpClient _shared = Build(null, _requireProxy);

    public static HttpClient Shared => _shared;

    /// <summary>
    /// What a request is for. Over Tor, each purpose gets its own circuit.
    ///
    /// Tor keys a circuit on the SOCKS5 username/password pair, so handing a different pair per
    /// purpose is all it takes. Without a proxy every purpose shares one client, because isolation
    /// buys nothing there and extra connections cost something.
    ///
    /// The separation that matters most is <see cref="Broadcast"/>. On one circuit, a single exit
    /// relay sees the wallet ask an explorer about an address AND, minutes later, hand over a
    /// transaction spending it - and can tie the two together by timing. On separate circuits the
    /// relay that saw the address is not the relay that saw the broadcast.
    /// </summary>
    public enum NetworkPurpose
    {
        /// <summary>Balances, unspent outputs, history. These carry the user's addresses.</summary>
        ChainData,
        /// <summary>Coin prices and fiat rates. No addresses, but they reveal what is held.</summary>
        Prices,
        /// <summary>Handing a signed transaction to the network.</summary>
        Broadcast,
        /// <summary>Swap quotes and routing.</summary>
        Swaps,
        /// <summary>Update checks and the Tor self-test.</summary>
        Maintenance,
        /// <summary>An exchange account the user connected. This carries their own API credentials -
        /// the most identity-linked traffic the wallet makes, and the last thing that should share a
        /// circuit with address lookups.</summary>
        ExchangeAccount,
        /// <summary>A PayJoin receiver's endpoint (BIP-78). It is handed a signed payment naming every
        /// input, so it gets a circuit of its own rather than the one the explorer sees broadcasts on.</summary>
        Payjoin,
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<NetworkPurpose, HttpClient>
        Isolated = new();

    /// <summary>
    /// The client for a purpose. Over Tor this is a separate circuit; without a proxy it is the
    /// shared client.
    ///
    /// Every client handed out here is built from the SAME proxy and kill-switch state as the shared
    /// one, and all of them are torn down whenever that state changes. A cached client that outlived
    /// a kill-switch being armed would keep connecting - a hole in the exact mechanism the kill-switch
    /// exists to be, and worse than not isolating at all.
    /// </summary>
    public static HttpClient For(NetworkPurpose purpose)
    {
        var proxy = ActiveProxy;
        if (string.IsNullOrWhiteSpace(proxy)) return _shared;

        return Isolated.GetOrAdd(purpose, p => Build(proxy, _requireProxy, p.ToString().ToLowerInvariant()));
    }

    /// <summary>
    /// The proxy for one purpose: the SOCKS server, and a username Tor will see for this purpose alone.
    ///
    /// Tor puts streams on separate circuits only when their SOCKS username/password differ
    /// (IsolateSOCKSAuth, on by default). The first version wrote the label into the proxy URI's
    /// user-info, which .NET's SOCKS client never reads — it takes credentials only from
    /// <see cref="System.Net.IWebProxy.Credentials"/> — so every purpose reached Tor with no credentials
    /// and shared one circuit. The handshake tests read the username off the wire so that cannot recur.
    ///
    /// Per purpose, not per server: a circuit for every explorer (as Tor Browser does per site) was tried
    /// and measured — a fresh wallet asks some thirty servers at once, and with a circuit to build for
    /// each, Tor left the Bitcoin-family balance scans unfinished after four minutes where one circuit per
    /// purpose read them all. The labels are not secrets; they only travel the loopback link to Tor.
    /// </summary>
    private static System.Net.IWebProxy PurposeProxy(Uri proxy, string label) =>
        new ProxyBeyondThisMachine(new(new UriBuilder(proxy) { UserName = "", Password = "" }.Uri)
        {
            Credentials = PurposeIdentity(label),
        });

    /// <summary>
    /// Everything through the proxy except this computer itself. A node the user runs here is not reached
    /// over any network, and Tor refuses loopback addresses, so with Tor on it could not be used at all.
    /// </summary>
    private sealed class ProxyBeyondThisMachine(System.Net.WebProxy proxy) : System.Net.IWebProxy
    {
        public System.Net.ICredentials? Credentials { get => proxy.Credentials; set => proxy.Credentials = value; }
        public Uri? GetProxy(Uri destination) => proxy.GetProxy(destination);
        public bool IsBypassed(Uri host) => IsThisMachine(host.Host);
    }

    private static System.Net.NetworkCredential PurposeIdentity(string label) => new($"phobia-{label}", label);

    /// <summary>Disposes every per-purpose client. Called whenever the routing changes, so no client
    /// can outlive the settings it was built from.</summary>
    private static void DiscardIsolated()
    {
        foreach (var key in Isolated.Keys.ToList())
        {
            if (Isolated.TryRemove(key, out var client))
            {
                try { client.Dispose(); } catch { /* ignore */ }
            }
        }
    }

    /// <summary>The active SOCKS5 proxy URI (Tor or a user proxy), or null when going direct.</summary>
    public static string? ActiveProxy { get; private set; }

    /// <summary>The active IP-family preference for direct connections.</summary>
    public static IpMode IpPreference => _ipMode;

    /// <summary>
    /// Tor-only kill-switch. When true, any outbound request that would go direct (no proxy) is
    /// refused at the transport layer instead of leaking to clearnet — so if Tor drops or is turned
    /// off, the wallet fails closed rather than silently de-anonymising. Covers every request on the
    /// shared client (balances, prices, history, swap quotes, broadcasts).
    /// </summary>
    public static bool RequireProxy => _requireProxy;

    /// <summary>True while the kill-switch refuses every request: Tor-only is on and nothing is connected.
    /// Queues that pace requests to a server have nothing to protect then, and only delay the refusal.</summary>
    public static bool RefusesEverything => _requireProxy && string.IsNullOrWhiteSpace(ActiveProxy);

    /// <summary>
    /// Raised after the route changes: a new proxy (or none), or the kill-switch turned on or off. The
    /// shared client follows at once, but a program the wallet started with the old route does not:
    /// monero-wallet-rpc keeps the <c>--proxy</c> it was launched with, so it listens here and stops
    /// rather than go on talking to its node over a route the user has just left.
    /// </summary>
    public static event Action? RouteChanged;

    /// <summary>What a request refused by the kill-switch reports.</summary>
    public const string KillSwitchRefusal = "Tor-only mode is on but Tor is not connected — clearnet request blocked.";

    /// <summary>Clients built with the kill-switch armed and no proxy: they refuse every connection.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<HttpClient, object> Refusing = new();

    /// <summary>
    /// True when <paramref name="http"/> is a client built with the kill-switch armed and no proxy, so
    /// every request on it is refused on this machine before anything is sent. A caller that would
    /// otherwise wait its turn for a rate-limited server (see <see cref="ExplorerHttp"/>) can fail at
    /// once: the wait would only delay an answer that is already known.
    /// </summary>
    public static bool RefusesEveryConnection(HttpClient http) => Refusing.TryGetValue(http, out _);

    /// <summary>Turns the Tor-only kill-switch on/off and rebuilds the shared client.</summary>
    public static void SetRequireProxy(bool require)
    {
        if (_requireProxy == require) return;
        _requireProxy = require;
        var old = _shared;
        _shared = Build(ActiveProxy, _requireProxy);
        DiscardIsolated();
        try { old.Dispose(); } catch { /* ignore */ }
        RouteChanged?.Invoke();
    }

    /// <summary>
    /// Route all public requests through a SOCKS5 proxy (e.g. Tor at socks5://127.0.0.1:9050),
    /// or pass null/empty to go direct. Rebuilds the shared client.
    /// </summary>
    public static void SetProxy(string? socks5Uri)
    {
        var normalized = string.IsNullOrWhiteSpace(socks5Uri) ? null : socks5Uri.Trim();
        var old = _shared;
        _shared = Build(normalized, _requireProxy);
        ActiveProxy = normalized;
        DiscardIsolated();
        try { old.Dispose(); } catch { /* ignore */ }
        RouteChanged?.Invoke();
    }

    /// <summary>
    /// Force outbound connections onto IPv4 or IPv6 only (or Auto). Only takes effect on direct
    /// connections — when a proxy is active the proxy decides addressing. Rebuilds the client.
    /// </summary>
    public static void SetIpPreference(IpMode mode)
    {
        _ipMode = mode;
        var old = _shared;
        _shared = Build(ActiveProxy, _requireProxy);
        DiscardIsolated();
        try { old.Dispose(); } catch { /* ignore */ }
    }

    /// <summary>
    /// True when this machine has an address of the family the IP mode pins direct connections to — a
    /// public IPv6 address (2000::/3) or any IPv4 address that is not loopback or link-local. Read from
    /// the local network interfaces only: nothing is sent anywhere to find out. "IPv6 only" on a machine
    /// without IPv6 made every request fail with nothing on screen saying why.
    /// </summary>
    public static bool CanUse(IpMode mode)
    {
        if (mode == IpMode.Auto) return true;
        try
        {
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    var a = unicast.Address;
                    if (mode == IpMode.V6Only && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
                        && !a.IsIPv6LinkLocal && !a.IsIPv6SiteLocal && (a.GetAddressBytes()[0] & 0xE0) == 0x20)
                        return true;
                    if (mode == IpMode.V4Only && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                        && !System.Net.IPAddress.IsLoopback(a) && !(a.GetAddressBytes() is [169, 254, ..]))
                        return true;
                }
            }
            return false;
        }
        catch
        {
            return true;   // cannot tell: do not cry wolf
        }
    }

    /// <summary>
    /// A SOCKS proxy as the user typed it ("127.0.0.1:9050", "socks5h://…"), made into one the handler
    /// can use WITHOUT resolving names on this machine — or null when it is not a SOCKS proxy at all.
    ///
    /// Two spellings needed changing, both for the same reason. "socks5h" (curl's and Tor's way of
    /// saying "the proxy resolves the name") is not a scheme .NET knows, so every request failed; its
    /// socks5 already sends the name, so the two are one. Plain "socks4" cannot carry a name, and .NET
    /// answers that by looking the explorer up in this machine's DNS first — a query in clear naming
    /// every server the wallet uses. SOCKS4a carries the name, and Tor speaks it.
    /// </summary>
    public static string? NormalizeProxy(string? raw)
    {
        var s = (raw ?? string.Empty).Trim();
        if (s.Length == 0) return null;
        if (!s.Contains("://", StringComparison.Ordinal)) s = "socks5://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return null;
        var scheme = uri.Scheme.ToLowerInvariant() switch
        {
            "socks5" or "socks5h" => "socks5",
            "socks4" or "socks4a" => "socks4a",
            _ => null,
        };
        if (scheme is null || uri.IsDefaultPort || uri.Port <= 0 || string.IsNullOrEmpty(uri.Host)) return null;
        return $"{scheme}://{uri.Host.ToLowerInvariant()}:{uri.Port}";
    }

    /// <summary>Parses "auto" / "ipv4" / "ipv6" (case-insensitive) into an <see cref="IpMode"/>.</summary>
    public static IpMode ParseIpMode(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "ipv4" or "v4" or "4" => IpMode.V4Only,
        "ipv6" or "v6" or "6" => IpMode.V6Only,
        _ => IpMode.Auto,
    };

    /// <summary>Quick TCP reachability check for a proxy host:port (does not prove it is Tor).</summary>
    public static async Task<bool> IsProxyReachableAsync(string host, int port, CancellationToken ct = default)
    {
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            var connect = client.ConnectAsync(host, port);
            var done = await Task.WhenAny(connect, Task.Delay(2500, ct));
            return done == connect && client.Connected;
        }
        catch
        {
            return false;
        }
    }

    public static HttpClient Create(int timeoutSeconds) => Shared;

    /// <summary>
    /// A plain connection for a protocol that is not HTTP, under the rules <see cref="Build"/> gives its
    /// handler: through the proxy with the purpose's own SOCKS identity, refused when Tor-only has no proxy,
    /// otherwise direct in the chosen IP family.
    /// </summary>
    private static async Task<System.IO.Stream> ConnectRawAsync(
        ElectrumEndpoint server, string? socks5Uri, bool requireProxy, string label, CancellationToken ct)
    {
        var target = new System.Net.DnsEndPoint(server.Host, server.Port);
        if (string.IsNullOrWhiteSpace(socks5Uri))
            return requireProxy ? throw new HttpRequestException(KillSwitchRefusal) : await ConnectDirectAsync(target, ct);

        if (!Uri.TryCreate(socks5Uri, UriKind.Absolute, out var proxy) || proxy.Scheme != "socks5")
            throw new HttpRequestException("An Electrum server can be reached through a SOCKS5 proxy only.");

        var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
        try
        {
            // A server on this computer is not on the network at all, and Tor would refuse to reach it.
            if (IsThisMachine(server.Host)) await socket.ConnectAsync(target, ct);
            else
            {
                await socket.ConnectAsync(proxy.Host, proxy.Port, ct);
                await NBitcoin.Socks.SocksHelper.Handshake(socket, target, PurposeIdentity(label), ct);
            }
            return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static bool IsThisMachine(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var ip) && System.Net.IPAddress.IsLoopback(ip));

    /// <summary>A direct connection, in the IP family the user pinned.</summary>
    private static async Task<System.IO.Stream> ConnectDirectAsync(System.Net.DnsEndPoint target, CancellationToken ct)
    {
        var family = _ipMode switch
        {
            IpMode.V4Only => System.Net.Sockets.AddressFamily.InterNetwork,
            IpMode.V6Only => System.Net.Sockets.AddressFamily.InterNetworkV6,
            _ => System.Net.Sockets.AddressFamily.Unspecified,
        };
        var entries = await System.Net.Dns.GetHostAddressesAsync(target.Host, family, ct);
        if (entries.Length == 0)
            throw new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.HostNotFound);
        var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(entries, target.Port, ct);
            return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Builds an ISOLATED client wired exactly like <see cref="Build"/> would wire the shared client
    /// for the given proxy + kill-switch state — for a self-test that proves, on the real transport,
    /// that Tor-only mode with no proxy refuses a direct clearnet connection rather than leaking it.
    /// Touches no shared or global state, so it's safe to run anytime (including from tests) without
    /// disturbing live traffic. This runs the SAME production wiring the shared client uses.
    /// </summary>
    public static HttpClient CreateProbeClient(string? proxy, bool requireProxy) => Build(proxy, requireProxy);

    /// <summary>
    /// The TLS versions an HTTPS connection may use: 1.2 or 1.3, never SSL or TLS 1.0/1.1, whatever the
    /// operating system would still allow (Altumptic PSB §2.1). A phone older than Android 10 has no
    /// TLS 1.3, so there it is 1.2 alone. Certificates are validated by the system as always: nothing in
    /// this wallet turns that off.
    /// </summary>
    public static System.Security.Authentication.SslProtocols AllowedTls =>
        OperatingSystem.IsAndroid() && !OperatingSystem.IsAndroidVersionAtLeast(29)
            ? System.Security.Authentication.SslProtocols.Tls12
            : System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13;

    private static HttpClient Build(string? socks5Uri, bool requireProxy, string label = "shared")
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            SslOptions = new System.Net.Security.SslClientAuthenticationOptions { EnabledSslProtocols = AllowedTls },
        };
        if (!string.IsNullOrWhiteSpace(socks5Uri))
        {
            // .NET 6+ SocketsHttpHandler speaks SOCKS itself, sending the destination as a NAME for
            // socks5 and socks4a. A proxy string that cannot be parsed is still used as-is rather than
            // dropped: losing the proxy would send the request direct, the one outcome never allowed here.
            handler.Proxy = Uri.TryCreate(socks5Uri, UriKind.Absolute, out var proxyUri)
                ? PurposeProxy(proxyUri, label)
                : new System.Net.WebProxy(socks5Uri);
            handler.UseProxy = true;
        }
        else if (requireProxy)
        {
            // Tor-only mode with no proxy active → refuse every connection (fail closed). This is the
            // kill-switch: a dropped or disabled Tor can never silently fall back to clearnet.
            handler.ConnectCallback = (_, _) => ValueTask.FromException<System.IO.Stream>(
                new HttpRequestException(
                    KillSwitchRefusal));
        }
        else if (_ipMode != IpMode.Auto)
        {
            // Pin the IP family for direct connections only. With a proxy in play the proxy owns
            // addressing, so we leave the default resolver alone there.
            handler.ConnectCallback = async (context, ct) => await ConnectDirectAsync(context.DnsEndPoint, ct);
        }

        // An Electrum server (ssl://, tcp://) is reached under the same rules, over the same purpose's circuit.
        var http = new HttpClient(new ElectrumHandler(handler, (server, ct) => ConnectRawAsync(server, socks5Uri, requireProxy, label, ct))) { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.Add("User-Agent", UserAgent);
        if (string.IsNullOrWhiteSpace(socks5Uri) && requireProxy) Refusing.Add(http, new object());
        return http;
    }
}

/// <summary>
/// Public-RPC / explorer balances — no API keys required.
/// </summary>
public sealed class PublicChainBalanceClient
{
    private static HttpClient Http => PublicHttp.For(PublicHttp.NetworkPurpose.ChainData);

    /// <summary>
    /// The Ethereum RPCs to try, with the user's chosen server first when they have picked one.
    ///
    /// The shipped fallbacks stay BEHIND it rather than being replaced: a chosen server that stops
    /// answering should leave the wallet reading balances, not blank. What must never happen is the
    /// default quietly becoming first choice again, so the override is prepended and then filtered out
    /// of the rest.
    /// </summary>
    private static IEnumerable<string> EffectiveEthRpcs
    {
        get
        {
            var chosen = ChainEndpoints.OverrideFor("ETH");
            if (chosen is not null) yield return chosen;
            foreach (var fallback in EthRpcs)
            {
                if (!string.Equals(fallback, chosen, StringComparison.OrdinalIgnoreCase)) yield return fallback;
            }
        }
    }

    private static readonly string[] EthRpcs =
    [
        // Checked October 2026: Cloudflare's gateway was answering "Internal error" to every balance
        // read and Ankr now requires an API key, which left Ethereum one server deep. Cloudflare stays
        // last in case it recovers.
        "https://ethereum-rpc.publicnode.com",
        "https://eth.drpc.org",
        "https://1rpc.io/eth",
        "https://cloudflare-eth.com",
    ];

    public async Task<ChainBalance?> GetBalanceAsync(
        ChainId chain,
        string address,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(address) ||
            address.StartsWith("Unlock", StringComparison.Ordinal) ||
            address.StartsWith("Adapter", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            return chain switch
            {
                ChainId.Btc => await GetBtcAsync(address, cancellationToken),
                ChainId.Ltc => await GetLtcAsync(address, cancellationToken),
                ChainId.Doge => await GetDogeAsync(address, cancellationToken),
                ChainId.Bch => await GetBchAsync(address, cancellationToken),
                ChainId.Zec => await GetZecAsync(address, cancellationToken),
                ChainId.Eth => await GetEthAsync(address, cancellationToken),
                ChainId.Tron => await GetTronAsync(address, cancellationToken),
                ChainId.Sol => await GetSolAsync(address, cancellationToken),
                ChainId.Ton => await GetTonAsync(address, cancellationToken),
                ChainId.Ada => await GetAdaAsync(address, cancellationToken),
                ChainId.Xrp => await GetXrpAsync(address, cancellationToken),
                ChainId.Xlm => await GetXlmAsync(address, cancellationToken),
                ChainId.Atom => await GetAtomAsync(address, cancellationToken),
                ChainId.Near => await GetNearAsync(address, cancellationToken),
                ChainId.Nano => await GetNanoAsync(address, cancellationToken),
                ChainId.Dcr => await GetDecredAsync(address, cancellationToken),
                ChainId.Dot => await GetDotAsync(address, cancellationToken),
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The XRP Ledger JSON-RPC root: the user's chosen server, or the XRPL Labs cluster.</summary>
    private static string XrpRoot => ChainEndpoints.Resolve("XRP", "https://xrplcluster.com");

    /// <summary>
    /// XRP balance from <c>account_info</c> at the last validated ledger (roadmap N.4). An address the
    /// ledger does not know yet is a real zero; any other failure is unknown — see
    /// <see cref="XrpLedger.ParseAccountInfo"/>.
    /// </summary>
    private static Task<ChainBalance?> GetXrpAsync(string address, CancellationToken ct) =>
        FirstAnswerAsync("XRP", XrpRoot, (root, token) => ReadXrpAsync(root, address, token), ct);

    private static async Task<ChainBalance?> ReadXrpAsync(string root, string address, CancellationToken ct)
    {
        using var res = await Http.PostAsJsonAsync(root, XrpLedger.AccountInfoRequest(address), ct);
        if (!res.IsSuccessStatusCode) return null;
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (!doc.RootElement.TryGetProperty("result", out var result)) return null;

        return XrpLedger.ParseAccountInfo(result) is { } xrp
            ? new ChainBalance(ChainId.Xrp, address, xrp, "XRP")
            : null;
    }

    private static string DotAssetHubRoot => ChainEndpoints.Resolve("DOT", "https://polkadot-asset-hub-rpc.polkadot.io");
    private static string DotRelayRoot => ChainEndpoints.Resolve("DOT-RELAY", "https://rpc.polkadot.io");

    /// <summary>
    /// DOT on the account, Asset Hub and relay chain together (roadmap N.8). Both must answer: half a
    /// balance is not a balance, so one failed read makes the whole thing unknown.
    /// </summary>
    private static async Task<ChainBalance?> GetDotAsync(string address, CancellationToken ct)
    {
        if (!Umbrella.Wallet.Core.Polkadot.Ss58.TryDecode(address, out var prefix, out var accountId) ||
            prefix != Umbrella.Wallet.Core.Polkadot.Ss58.PolkadotPrefix)
            return null;

        var key = Umbrella.Wallet.Core.Polkadot.PolkadotAccounts.SystemAccountKey(accountId);
        // Two different chains, read together: one after the other was the sum of both waits.
        var hubRead = FirstAnswerAsync("DOT", DotAssetHubRoot, (root, token) => BoxAsync(ReadDotAccountAsync(root, key, token)), ct);
        var relayRead = FirstAnswerAsync("DOT-RELAY", DotRelayRoot, (root, token) => BoxAsync(ReadDotAccountAsync(root, key, token)), ct);
        await Task.WhenAll(hubRead, relayRead);
        if (await hubRead is not { } hub || await relayRead is not { } relay) return null;

        return new ChainBalance(ChainId.Dot, address, hub.Value + relay.Value, "DOT");
    }

    private static async Task<Box<decimal>?> BoxAsync(Task<decimal?> read) =>
        await read is { } value ? new Box<decimal>(value) : null;

    private sealed record Box<T>(T Value) where T : struct;

    /// <summary>
    /// The first server that answers, among <see cref="ChainEndpoints.Candidates"/>. A server that
    /// fails or times out hands over to the next; only when all have failed is the balance unknown.
    /// Each server gets <see cref="ExplorerHttp.AttemptDeadline"/>: dcrdata once hung for 21 seconds a
    /// request while its fallback answered in 0.3, and the balance waited the whole time.
    /// Cancellation by the caller is never swallowed.
    /// </summary>
    private static async Task<T?> FirstAnswerAsync<T>(
        string symbol, string defaultRoot, Func<string, CancellationToken, Task<T?>> read, CancellationToken ct) where T : class
    {
        foreach (var root in ChainEndpoints.Candidates(symbol, defaultRoot))
        {
            try
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attempt.CancelAfter(ExplorerHttp.AttemptDeadline);
                if (await read(root, attempt.Token) is { } answer) return answer;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // This server failed; the next one is asked.
            }
        }

        return null;
    }

    /// <summary>
    /// One request of a balance read to one server, with the explorer's deadline: the client's own limit is
    /// twenty seconds, and a server that hangs held the balance back that long before the next was asked.
    /// A server that answers "not now" or nothing in time is benched — for as long as it asked, when it said —
    /// so the next read asks another first. Null when it gave no usable answer.
    /// </summary>
    private static async Task<decimal?> AskAsync(
        string server, Func<CancellationToken, Task<HttpResponseMessage>> send, Func<JsonElement, decimal?> parse,
        CancellationToken ct)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(ExplorerHttp.AttemptDeadline);
            using var res = await send(deadline.Token);
            if (!res.IsSuccessStatusCode)
            {
                BenchIfBusy(server, res);
                return null;
            }

            using var doc = await JsonDocument.ParseAsync(
                await res.Content.ReadAsStreamAsync(deadline.Token), cancellationToken: deadline.Token);
            return parse(doc.RootElement);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException || ExplorerHttp.IsTransient(ex)) ExplorerHttp.Bench(server);
            return null;
        }
    }

    /// <summary>The first of these sources with an answer: those not refusing right now first, otherwise in
    /// the order given. Null when none of them had one.</summary>
    private static async Task<decimal?> FirstBalanceAsync(IEnumerable<(string Url, Func<Task<decimal?>> Read)> sources)
    {
        foreach (var (_, read) in sources.OrderBy(s => ExplorerHttp.IsBenched(s.Url)).ToList())
            if (await read() is { } answer) return answer;
        return null;
    }

    private static void BenchIfBusy(string server, HttpResponseMessage res)
    {
        if (ExplorerHttp.IsTransient(res.StatusCode))
            ExplorerHttp.Bench(server, ExplorerHttp.AskedWait(res.Headers.RetryAfter));
    }

    /// <summary>A JSON-RPC <c>eth_getBalance</c> answer, in ETH (or the network's own coin); null when it is none.</summary>
    private static decimal? WeiResult(JsonElement root) =>
        root.TryGetProperty("result", out var result) ? RawAmount.FromHex(result.GetString(), 18) : null;

    private static object EthBalanceRequest(string address) => new
    {
        jsonrpc = "2.0",
        id = 1,
        method = "eth_getBalance",
        @params = new object[] { address, "latest" },
    };

    /// <summary>System.Account at the FINALIZED head of one chain — never a block that can still be
    /// reorganised away.</summary>
    private static async Task<decimal?> ReadDotAccountAsync(string root, string storageKey, CancellationToken ct)
    {
        using var headRes = await Http.PostAsJsonAsync(root,
            new { id = 1, jsonrpc = "2.0", method = "chain_getFinalizedHead", @params = Array.Empty<string>() }, ct);
        if (!headRes.IsSuccessStatusCode) return null;
        using var headDoc = await JsonDocument.ParseAsync(await headRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (!headDoc.RootElement.TryGetProperty("result", out var h) || h.ValueKind != JsonValueKind.String) return null;

        using var res = await Http.PostAsJsonAsync(root,
            new { id = 2, jsonrpc = "2.0", method = "state_getStorage", @params = new[] { storageKey, h.GetString()! } }, ct);
        if (!res.IsSuccessStatusCode) return null;
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);

        // An "error" member instead of "result" is a failed read, not an empty account.
        if (!doc.RootElement.TryGetProperty("result", out var r)) return null;
        return r.ValueKind switch
        {
            JsonValueKind.Null => Umbrella.Wallet.Core.Polkadot.PolkadotAccounts.ParseAccountInfo(null, entryMissing: true),
            JsonValueKind.String => Umbrella.Wallet.Core.Polkadot.PolkadotAccounts.ParseAccountInfo(r.GetString(), entryMissing: false),
            _ => null,
        };
    }

    /// <summary>The NEAR JSON-RPC root: the user's chosen server, or the NEAR Foundation's.</summary>
    private static string NearRoot => ChainEndpoints.Resolve("NEAR", "https://free.rpc.fastnear.com");

    /// <summary>NEAR balance of the implicit account at final finality (roadmap N.7).</summary>
    private static Task<ChainBalance?> GetNearAsync(string address, CancellationToken ct) =>
        NearAccounts.IsImplicitAccountId(address)
            ? FirstAnswerAsync("NEAR", NearRoot, (root, token) => ReadNearAsync(root, address, token), ct)
            : Task.FromResult<ChainBalance?>(null);

    private static async Task<ChainBalance?> ReadNearAsync(string root, string address, CancellationToken ct)
    {
        using var res = await Http.PostAsJsonAsync(root, NearAccounts.ViewAccountRequest(address), ct);
        if (!res.IsSuccessStatusCode) return null;
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);

        return NearAccounts.ParseViewAccount(doc.RootElement) is { } near
            ? new ChainBalance(ChainId.Near, address, near, "NEAR")
            : null;
    }

    /// <summary>The Nano node RPC root: the user's chosen server, or Nano.to.</summary>
    private static string NanoRoot => ChainEndpoints.Resolve("XNO", "https://rpc.nano.to");

    /// <summary>
    /// XNO held by a Nano account: pocketed plus receivable, since receivable XNO is the account's money
    /// even before a receive block pockets it. Any failure is unknown, never zero.
    /// </summary>
    private static Task<ChainBalance?> GetNanoAsync(string address, CancellationToken ct) =>
        NanoAccounts.IsValid(address)
            ? FirstAnswerAsync("XNO", NanoRoot, (root, token) => ReadNanoAsync(root, address, token), ct)
            : Task.FromResult<ChainBalance?>(null);

    private static async Task<ChainBalance?> ReadNanoAsync(string root, string address, CancellationToken ct)
    {
        // The node reads the lower-case nano_ form only; a pasted address may be in another case.
        using var res = await Http.PostAsJsonAsync(root, NanoAccounts.AccountBalanceRequest(NanoAccounts.Normalize(address)!), ct);
        if (!res.IsSuccessStatusCode) return null;
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);

        return NanoAccounts.ParseAccountBalance(doc.RootElement) is { } nano
            ? new ChainBalance(ChainId.Nano, address, nano.Total, "XNO")
            : null;
    }

    /// <summary>The dcrdata root: the user's chosen server, or the Decred project's.</summary>
    private static string DcrRoot => ChainEndpoints.Resolve("DCR", "https://dcrdata.decred.org");

    /// <summary>Unspent DCR at an address, from dcrdata's totals. Any failure is unknown, never zero.</summary>
    private static Task<ChainBalance?> GetDecredAsync(string address, CancellationToken ct) =>
        DecredAddress.IsValid(address)
            ? FirstAnswerAsync("DCR", DcrRoot, (root, token) => ReadDecredAsync(root, address, token), ct)
            : Task.FromResult<ChainBalance?>(null);

    private static async Task<ChainBalance?> ReadDecredAsync(string root, string address, CancellationToken ct)
    {
        using var res = await Http.GetAsync($"{root.TrimEnd('/')}/api/address/{Uri.EscapeDataString(address)}/totals", ct);
        if (!res.IsSuccessStatusCode) return null;
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);

        return DecredAddress.ParseTotals(doc.RootElement) is { } dcr
            ? new ChainBalance(ChainId.Dcr, address, dcr, "DCR")
            : null;
    }

    /// <summary>The Cosmos Hub REST root: the user's chosen server, or PublicNode.</summary>
    private static string AtomRoot => ChainEndpoints.Resolve("ATOM", "https://cosmos-rest.publicnode.com");

    /// <summary>Available (not staked) ATOM from the bank module (roadmap N.6).</summary>
    private static Task<ChainBalance?> GetAtomAsync(string address, CancellationToken ct) =>
        CosmosHub.IsValidAddress(address)
            ? FirstAnswerAsync("ATOM", AtomRoot, (root, token) => ReadAtomAsync(root, address, token), ct)
            : Task.FromResult<ChainBalance?>(null);

    private static async Task<ChainBalance?> ReadAtomAsync(string root, string address, CancellationToken ct)
    {
        using var res = await Http.GetAsync(
            $"{root}/cosmos/bank/v1beta1/balances/{address}/by_denom?denom={CosmosHub.Denom}", ct);
        JsonDocument? doc = null;
        try
        {
            if (res.IsSuccessStatusCode)
                doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);

            return CosmosHub.ParseBalance((int)res.StatusCode, doc?.RootElement) is { } atom
                ? new ChainBalance(ChainId.Atom, address, atom, "ATOM")
                : null;
        }
        finally
        {
            doc?.Dispose();
        }
    }

    /// <summary>Stellar's Horizon root: the user's chosen server, or the SDF's.</summary>
    private static string XlmRoot => ChainEndpoints.Resolve("XLM", "https://horizon.stellar.org");

    /// <summary>
    /// Native XLM balance from Horizon (roadmap N.5). A 404 is an address nobody has funded yet — a
    /// real zero; any other failure is unknown. See <see cref="StellarHorizon.ParseAccount"/>.
    /// </summary>
    private static Task<ChainBalance?> GetXlmAsync(string address, CancellationToken ct) =>
        StellarKeys.IsValidAccountId(address)
            ? FirstAnswerAsync("XLM", XlmRoot, (root, token) => ReadXlmAsync(root, address, token), ct)
            : Task.FromResult<ChainBalance?>(null);

    private static async Task<ChainBalance?> ReadXlmAsync(string root, string address, CancellationToken ct)
    {
        using var res = await Http.GetAsync($"{root}/accounts/{address}", ct);
        JsonDocument? doc = null;
        try
        {
            if (res.IsSuccessStatusCode)
                doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);

            return StellarHorizon.ParseAccount((int)res.StatusCode, doc?.RootElement) is { } xlm
                ? new ChainBalance(ChainId.Xlm, address, xlm, "XLM")
                : null;
        }
        finally
        {
            doc?.Dispose();
        }
    }

    /// <summary>The TON index root: the user's chosen server, or toncenter.</summary>
    private static string TonRoot => ChainEndpoints.Resolve("TON", "https://toncenter.com");

    /// <summary>TON native balance: toncenter (nanoTON as a string), then tonapi when the user chose no server.</summary>
    private static async Task<ChainBalance?> GetTonAsync(string address, CancellationToken ct)
    {
        var center = $"{TonRoot}/api/v2/getAddressBalance?address={Uri.EscapeDataString(address)}";
        var sources = new List<(string Url, Func<Task<decimal?>> Read)>
        {
            (center, () => AskAsync(center, token => Http.GetAsync(center, token), root =>
            {
                if (!root.TryGetProperty("result", out var r)) return null;
                var nano = r.ValueKind == JsonValueKind.String ? r.GetString() : r.GetRawText();
                return decimal.TryParse(nano, NumberStyles.Any, CultureInfo.InvariantCulture, out var raw)
                    ? raw / 1_000_000_000m
                    : null;
            }, ct)),
        };
        if (ChainEndpoints.OverrideFor("TON") is null)
        {
            var tonApi = $"https://tonapi.io/v2/accounts/{Uri.EscapeDataString(address)}";
            sources.Add((tonApi, () => AskAsync(tonApi, token => Http.GetAsync(tonApi, token), root =>
                root.TryGetProperty("balance", out var b) && b.TryGetInt64(out var nano) ? nano / 1_000_000_000m : null, ct)));
        }

        var ton = await FirstBalanceAsync(sources);
        return ton is { } amount ? new ChainBalance(ChainId.Ton, address, amount, "TON") : null;
    }

    /// <summary>Cardano native (ADA) balance: Koios (lovelace as a string), then 3xpl when the user chose no
    /// server.</summary>
    private static async Task<ChainBalance?> GetAdaAsync(string address, CancellationToken ct)
    {
        var koios = $"{ChainEndpoints.Resolve("ADA", "https://api.koios.rest")}/api/v1/address_info";
        var sources = new List<(string Url, Func<Task<decimal?>> Read)>
        {
            (koios, () => AskAsync(koios, async token =>
            {
                using var body = new StringContent(
                    $"{{\"_addresses\":[\"{address}\"]}}", Encoding.UTF8, "application/json");
                return await Http.PostAsync(koios, body, token);
            }, ParseKoiosBalance, ct)),
        };
        if (ChainEndpoints.OverrideFor("ADA") is null)
            sources.Add((ThreeXpl.Root, () => Get3xplAdaAsync(address, ct)));

        var ada = await FirstBalanceAsync(sources);
        return ada is { } amount ? new ChainBalance(ChainId.Ada, address, amount, "ADA") : null;
    }

    private static async Task<decimal?> Get3xplAdaAsync(string address, CancellationToken ct)
    {
        try
        {
            var json = await ThreeXpl.GetAsync(
                Http, $"{ThreeXpl.Root}/cardano/address/{Uri.EscapeDataString(address)}?data=address,balances", ct);
            if (json is null) return null;
            using var doc = JsonDocument.Parse(json);
            return Parse3xplAda(doc.RootElement);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            return null;
        }
    }

    /// <summary>3xpl's Cardano answer, in ADA: <c>data.balances["cardano-main"].cardano.balance</c> in
    /// lovelace; an address it has never seen answers <c>"cardano-main": []</c>. Anything else is no answer.</summary>
    public static decimal? Parse3xplAda(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("balances", out var balances) || balances.ValueKind != JsonValueKind.Object ||
            !balances.TryGetProperty("cardano-main", out var main))
            return null;
        if (main.ValueKind == JsonValueKind.Array) return main.GetArrayLength() == 0 ? 0m : null;
        if (main.ValueKind != JsonValueKind.Object ||
            !main.TryGetProperty("cardano", out var coin) || coin.ValueKind != JsonValueKind.Object ||
            !coin.TryGetProperty("balance", out var balance))
            return null;

        return decimal.TryParse(balance.ValueKind == JsonValueKind.String ? balance.GetString() : balance.GetRawText(),
            NumberStyles.None, CultureInfo.InvariantCulture, out var lovelace)
            ? lovelace / 1_000_000m
            : null;
    }

    /// <summary>
    /// Reads Koios's <c>address_info</c> answer. Koios answers <c>[]</c> — with a 200 — for an address
    /// that has never appeared on chain, and that is a real zero: every new Cardano wallet read as
    /// "balance unavailable" because this empty list was taken for "no answer". Anything that is not
    /// an array, or a row without a readable balance, is still unknown.
    /// </summary>
    public static decimal? ParseKoiosBalance(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array) return null;
        if (root.GetArrayLength() == 0) return 0m;

        var row = root[0];
        if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("balance", out var b)) return null;
        var lovelace = b.ValueKind switch
        {
            JsonValueKind.String => b.GetString(),
            JsonValueKind.Number => b.GetRawText(),
            _ => null,
        };

        return decimal.TryParse(lovelace, NumberStyles.None, CultureInfo.InvariantCulture, out var raw)
            ? raw / 1_000_000m
            : null;
    }

    /// <summary>
    /// One address's Bitcoin balance, from the first of the wallet's Esplora servers that answers — the
    /// same list, the same deadline and the same bench as the address scan (only the user's own server
    /// when they chose one). It asked mempool.space alone: once that server starts refusing and then
    /// holding requests open, each read waited twenty seconds and came back "unavailable" while the
    /// next server would have answered in under a second.
    /// </summary>
    private static async Task<ChainBalance?> GetBtcAsync(string address, CancellationToken ct)
    {
        var bases = EsploraUtxoExplorer.BasesFor("BTC");
        foreach (var apiBase in ExplorerHttp.HealthyFirst(bases))
        {
            try
            {
                using var res = await ExplorerHttp.GetAsync(
                    Http, $"{apiBase}/address/{Uri.EscapeDataString(address)}", ct, attempts: 1);
                if (res.IsSuccessStatusCode)
                {
                    using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                    var stats = doc.RootElement.GetProperty("chain_stats");
                    var sats = stats.GetProperty("funded_txo_sum").GetInt64() - stats.GetProperty("spent_txo_sum").GetInt64();
                    return new ChainBalance(ChainId.Btc, address, sats / 100_000_000m, "BTC");
                }

                if (!ExplorerHttp.IsTransient(res.StatusCode)) return null;   // a definite "no"
                if (bases.Count > 1) ExplorerHttp.Bench(apiBase, ExplorerHttp.AskedWait(res.Headers.RetryAfter));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ExplorerHttp.IsTransient(ex) || ex is HttpRequestException or JsonException)
            {
                if (bases.Count > 1) ExplorerHttp.Bench(apiBase);
            }
        }

        return null;
    }

    private static async Task<ChainBalance?> GetEsploraAsync(
        string apiBase, ChainId chain, string address, string symbol, int decimals, CancellationToken ct)
    {
        using var res = await Http.GetAsync($"{apiBase}/address/{Uri.EscapeDataString(address)}", ct);
        if (!res.IsSuccessStatusCode) return null;
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var funded = doc.RootElement.GetProperty("chain_stats").GetProperty("funded_txo_sum").GetInt64();
        var spent = doc.RootElement.GetProperty("chain_stats").GetProperty("spent_txo_sum").GetInt64();
        var raw = funded - spent;
        var amount = raw / (decimal)Math.Pow(10, decimals);
        return new ChainBalance(chain, address, amount, symbol);
    }

    /// <summary>
    /// Native balance for a Haskoin-served UTXO chain (BCH). Keyless and reliable — Blockchair's free
    /// tier IP-blacklists a busy caller (HTTP 430) and demands a key, so BCH balance and UTXOs go through
    /// Haskoin instead. Haskoin takes a CashAddr with or without the "bitcoincash:" prefix; we strip it so
    /// the ':' never has to be URL-encoded into the path. Returns the CONFIRMED balance in satoshi.
    /// </summary>
    /// <summary>One Bitcoin Cash address: Haskoin (or the user's own server), then Bitcore when they chose none.</summary>
    private static async Task<ChainBalance?> GetBchAsync(string address, CancellationToken ct)
    {
        var bare = Uri.EscapeDataString(address.StartsWith("bitcoincash:", StringComparison.OrdinalIgnoreCase)
            ? address["bitcoincash:".Length..]
            : address);
        var haskoin = $"{ChainEndpoints.Resolve("BCH", HaskoinUtxoExplorer.DefaultRoot)}/bch/address/{bare}/balance";
        var sources = new List<(string Url, Func<Task<decimal?>> Read)>
        {
            (haskoin, () => AskAsync(haskoin, token => Http.GetAsync(haskoin, token), ConfirmedUnits, ct)),
        };
        if (ChainEndpoints.OverrideFor("BCH") is null)
        {
            var bitcore = $"{BitcoreUtxoExplorer.BaseFor("BCH")}/address/{bare}/balance";
            sources.Add((bitcore, () => AskAsync(bitcore, token => Http.GetAsync(bitcore, token), ConfirmedUnits, ct)));
        }

        return await FirstBalanceAsync(sources) is { } units
            ? new ChainBalance(ChainId.Bch, address, units / 100_000_000m, "BCH")
            : null;

        // Both answer {"confirmed": satoshi, ...}.
        static decimal? ConfirmedUnits(JsonElement root) =>
            root.TryGetProperty("confirmed", out var c) && c.TryGetInt64(out var units) ? units : null;
    }

    /// <summary>
    /// Zcash transparent balance, from Blockchair's keyless API — the only keyless ZEC source left:
    /// Haskoin has no ZEC, and Trezor's Blockbook now refuses everything but Trezor Suite (403).
    ///
    /// Blockchair's free tier blacklists an IP that asks too often (HTTP 430), and the wallet itself
    /// earned that by reading ZEC on every sixty-second refresh — about 1,400 requests a day for one
    /// address. A successful answer is now reused for <see cref="SlowSourceReuse"/>; unreachable still
    /// reads as unknown (null), never as 0.
    /// </summary>
    private static async Task<ChainBalance?> GetZecAsync(string address, CancellationToken ct)
    {
        var key = $"ZEC:{address}";
        if (SlowSourceCache.TryGetValue(key, out var cached) && DateTimeOffset.UtcNow - cached.At < SlowSourceReuse)
            return cached.Balance;

        // Blockchair blacklists a busy IP (430) — and Tor exits, which many people share, are busy IPs:
        // a Tor-only wallet could not read ZEC at all. 3xpl answers the same question as a fallback.
        ChainBalance? fresh = null;
        try { fresh = await GetBlockchairAsync("zcash", ChainId.Zec, "ZEC", address, address, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* try the fallback */ }
        fresh ??= await Get3xplZecAsync(address, ct);
        if (fresh is not null) SlowSourceCache[key] = (DateTimeOffset.UtcNow, fresh);
        return fresh;
    }

    /// <summary>A transparent ZEC balance from 3xpl's keyless API: <c>data.balances["zcash-main"].zcash.balance</c>,
    /// in zatoshi as a string.</summary>
    private static async Task<ChainBalance?> Get3xplZecAsync(string address, CancellationToken ct)
    {
        try
        {
            var json = await ThreeXpl.GetAsync(
                Http, $"{ThreeXpl.Root}/zcash/address/{Uri.EscapeDataString(address)}?data=address,balances", ct);
            if (json is null) return null;
            using var doc = JsonDocument.Parse(json);
            return Parse3xplZec(doc.RootElement, address);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            return null;
        }
    }

    /// <summary>Parses 3xpl's address answer. An address it has never seen answers <c>"zcash-main": []</c>,
    /// which is a real zero; a missing "data" (an error, a rate limit) is no answer at all.</summary>
    public static ChainBalance? Parse3xplZec(JsonElement root, string address)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("balances", out var balances))
            return null;
        if (balances.ValueKind == JsonValueKind.Object &&
            balances.TryGetProperty("zcash-main", out var main) && main.ValueKind == JsonValueKind.Object &&
            main.TryGetProperty("zcash", out var zec) && zec.ValueKind == JsonValueKind.Object &&
            zec.TryGetProperty("balance", out var bal) &&
            decimal.TryParse(bal.ValueKind == JsonValueKind.String ? bal.GetString() : bal.GetRawText(),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out var zatoshi))
            return new ChainBalance(ChainId.Zec, address, zatoshi / 100_000_000m, "ZEC");
        return new ChainBalance(ChainId.Zec, address, 0m, "ZEC");
    }

    /// <summary>How long an answer from a strictly rate-limited free source is reused before asking again.</summary>
    public static readonly TimeSpan SlowSourceReuse = TimeSpan.FromMinutes(10);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTimeOffset At, ChainBalance Balance)> SlowSourceCache = new();

    /// <summary>
    /// Native balance from Blockchair's keyless dashboards endpoint. Kept only as a FALLBACK (for ZEC):
    /// Blockchair's free tier IP-blacklists a busy caller (HTTP 430), so it is never a primary source.
    /// It keys the "data" object by the exact address queried, so we read the single returned entry.
    /// </summary>
    private static async Task<ChainBalance?> GetBlockchairAsync(
        string blockchairChain, ChainId chain, string symbol,
        string queryAddress, string reportAddress, CancellationToken ct)
    {
        using var res = await Http.GetAsync(
            $"https://api.blockchair.com/{blockchairChain}/dashboards/address/{Uri.EscapeDataString(queryAddress)}", ct);
        if (!res.IsSuccessStatusCode) return null;
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var entry in data.EnumerateObject())
        {
            if (!entry.Value.TryGetProperty("address", out var addr)) continue;
            if (!addr.TryGetProperty("balance", out var bal)) continue;
            var sats = bal.ValueKind == JsonValueKind.Number && bal.TryGetInt64(out var s) ? s : 0L;
            return new ChainBalance(chain, reportAddress, sats / 100_000_000m, symbol);
        }
        return null;
    }

    /// <summary>
    /// USDT and USDC on the EVM networks besides Ethereum, at the wallet's one 0x address. Ethereum's own
    /// tokens come from the token indexer; these networks have none keyless, so each balance is a
    /// <c>balanceOf</c> call to the contract. Every contract and its decimals were checked on its own
    /// chain (symbol() and decimals()) when it was added — a wrong decimals value is an amount wrong by
    /// powers of ten. <see cref="ChainKey"/> is the network's key in <see cref="EthTransactionSender.Chains"/>,
    /// which is how a send reaches the right network.
    /// </summary>
    public sealed record EvmToken(string Symbol, string Name, string ChainKey, string Contract, int Decimals)
    {
        /// <summary>The network's name as every other row says it ("Polygon", "BSC", "Arbitrum One").</summary>
        public string Network => EthTransactionSender.Chains[ChainKey].Name;
    }

    public static IReadOnlyList<EvmToken> EvmStablecoins { get; } =
    [
        new("USDT", "Tether USD", "BNB", "0x55d398326f99059fF775485246999027B3197955", 18),
        new("USDT", "Tether USD", "MATIC", "0xc2132D05D31c914a87C6611C10748AEb04B58e8F", 6),
        new("USDT", "Tether USD", "ARB", "0xFd086bC7CD5C481DCC9C85ebE478A1C0b69FCbb9", 6),
        new("USDT", "Tether USD", "OP", "0x94b008aA00579c1307B0EF2c499aD98a8ce58e58", 6),
        new("USDT", "Tether USD", "AVAX", "0x9702230A8Ea53601f5cD2dc00fDBc13d4dF4A8c7", 6),
        new("USDC", "USD Coin", "BNB", "0x8AC76a51cc950d9822D68b83fE1Ad97B32Cd580d", 18),
        new("USDC", "USD Coin", "MATIC", "0x3c499c542cEF5E3811e1192ce70d8cC03d5c3359", 6),
        new("USDC", "USD Coin", "ARB", "0xaf88d065e77c8cC2239327C5EDb3A432268e5831", 6),
        new("USDC", "USD Coin", "OP", "0x0b2C639c533813f4Aa9D7837CAf62653d097Ff85", 6),
        new("USDC", "USD Coin", "BASE", "0x833589fCD6eDb6E08f4c7C32D4f71b54bdA02913", 6),
        new("USDC", "USD Coin", "AVAX", "0xB97EF9Ef8734C71904D8002F8b6Bc66Dd9c48a6E", 6),
    ];

    /// <summary>Further servers for reading only, after the sender's own list: on a network whose DNS filter
    /// blocks some of them, Polygon and Base were down to one that answered.</summary>
    private static readonly Dictionary<string, string[]> StablecoinReadSpares = new()
    {
        ["MATIC"] = ["https://polygon.gateway.tenderly.co"],
        ["BASE"] = ["https://base.drpc.org"],
    };

    /// <summary>Each token's balance at <paramref name="address"/>; null where the network gave no answer
    /// (which the caller must not read as zero).</summary>
    public async Task<IReadOnlyList<(EvmToken Token, decimal? Amount)>> GetEvmStablecoinsAsync(
        string address, CancellationToken ct = default)
    {
        if (address.Length != 42 || !address.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return [];
        var data = "0x70a08231" + address[2..].ToLowerInvariant().PadLeft(64, '0');
        var reads = await Task.WhenAll(EvmStablecoins.Select(async token =>
        {
            IReadOnlyList<string> servers =
                [.. EthTransactionSender.Chains[token.ChainKey].Rpcs, .. StablecoinReadSpares.GetValueOrDefault(token.ChainKey) ?? []];
            foreach (var rpc in ExplorerHttp.HealthyFirst(servers))
            {
                var payload = new
                {
                    jsonrpc = "2.0", id = 1, method = "eth_call",
                    @params = new object[] { new { to = token.Contract, data }, "latest" },
                };
                if (await AskAsync(rpc, cancel => Http.PostAsJsonAsync(rpc, payload, cancel), root =>
                        root.TryGetProperty("result", out var r) ? RawAmount.FromHex(r.GetString(), token.Decimals) : null, ct)
                    is { } amount)
                    return (token, (decimal?)amount);
            }
            return (token, (decimal?)null);
        }));
        return reads;
    }

    /// <summary>Dogecoin: BlockCypher (200 requests an hour), then Bitcore when it has had enough.</summary>
    private static async Task<ChainBalance?> GetDogeAsync(string address, CancellationToken ct)
    {
        ChainBalance? balance = null;
        try { balance = await GetBlockcypherAsync("doge", ChainId.Doge, address, "DOGE", 8, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* the fallback below */ }
        if (balance is not null) return balance;

        try
        {
            using var res = await Http.GetAsync(
                $"{BitcoreUtxoExplorer.BaseFor("DOGE")}/address/{Uri.EscapeDataString(address)}/balance", ct);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            // "balance" is confirmed + unconfirmed, in koinu (1e-8 DOGE) — what BlockCypher's "balance" is too.
            return doc.RootElement.TryGetProperty("balance", out var b) && b.TryGetInt64(out var koinu)
                ? new ChainBalance(ChainId.Doge, address, koinu / 100_000_000m, "DOGE")
                : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// One Litecoin address: the user's own Esplora when they chose one; otherwise Bitcore, BlockCypher, then
    /// litecoinspace - the order the address scan uses (<see cref="FailoverUtxoExplorer.ForLitecoin"/>).
    /// </summary>
    private static async Task<ChainBalance?> GetLtcAsync(string address, CancellationToken ct)
    {
        if (ChainEndpoints.OverrideFor("LTC") is not null)
            return await GetEsploraAsync(EsploraUtxoExplorer.BaseUrlFor("LTC"), ChainId.Ltc, address, "LTC", 8, ct);

        try
        {
            using var res = await Http.GetAsync(
                $"{BitcoreUtxoExplorer.BaseFor("LTC")}/address/{Uri.EscapeDataString(address)}/balance", ct);
            if (res.IsSuccessStatusCode)
            {
                using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                // "balance" is confirmed + unconfirmed, in litoshi (1e-8 LTC).
                if (doc.RootElement.TryGetProperty("balance", out var b) && b.TryGetInt64(out var litoshi))
                    return new ChainBalance(ChainId.Ltc, address, litoshi / 100_000_000m, "LTC");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* the next source */ }

        try
        {
            if (await GetBlockcypherAsync("ltc", ChainId.Ltc, address, "LTC", 8, ct) is { } viaBlockcypher)
                return viaBlockcypher;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* the next source */ }

        return await GetEsploraAsync(EsploraUtxoExplorer.DefaultBaseUrlFor("LTC"), ChainId.Ltc, address, "LTC", 8, ct);
    }

    private static async Task<ChainBalance?> GetBlockcypherAsync(
        string coin, ChainId chain, string address, string symbol, int decimals, CancellationToken ct)
    {
        using var res = await Http.GetAsync(
            $"https://api.blockcypher.com/v1/{coin}/main/addrs/{Uri.EscapeDataString(address)}/balance", ct);
        if (!res.IsSuccessStatusCode) return null;
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var bal = doc.RootElement.GetProperty("balance").GetInt64();
        return new ChainBalance(chain, address, bal / (decimal)Math.Pow(10, decimals), symbol);
    }

    private static async Task<ChainBalance?> GetEthAsync(string address, CancellationToken ct)
    {
        // The user's own server is asked first, whatever it said last time; the shipped ones in the order of
        // who is answering.
        var servers = ChainEndpoints.OverrideFor("ETH") is null
            ? ExplorerHttp.HealthyFirst(EthRpcs)
            : EffectiveEthRpcs.ToList();
        foreach (var rpc in servers)
        {
            if (await AskAsync(rpc, token => Http.PostAsJsonAsync(rpc, EthBalanceRequest(address), token), WeiResult, ct)
                is { } eth)
                return new ChainBalance(ChainId.Eth, address, eth, "ETH");
        }

        return null;
    }

    // Every EVM network that shares the same 0x address as Ethereum, with public RPC fallbacks. The
    // L2s (Arbitrum / Optimism / Base / Linea / zkSync Era) use ETH as their native coin, shown
    // per-network.
    //
    // CanSend says whether this build can actually broadcast on that network, and it is NOT decoration:
    // a balance the wallet can read but not spend has to say so, or the holdings list quietly promises
    // a send that the Send screen will not offer. Reading a balance is a GET; spending needs a signer
    // whose fee model matches the chain, which is a much higher bar.
    private static readonly (string Symbol, string Network, bool CanSend, string[] Rpcs)[] EvmSideChains =
    [
        ("BNB",   "BSC",        true,  ["https://bsc-dataseed.binance.org", "https://bsc-dataseed1.defibit.io", "https://bsc-rpc.publicnode.com"]),
        ("MATIC", "Polygon",    true,  ["https://polygon.drpc.org", "https://1rpc.io/matic", "https://polygon-bor-rpc.publicnode.com", "https://polygon.gateway.tenderly.co"]),
        ("AVAX",  "Avalanche",  true,  ["https://api.avax.network/ext/bc/C/rpc", "https://avalanche-c-chain-rpc.publicnode.com"]),
        ("FTM",   "Fantom",     true,  ["https://rpcapi.fantom.network", "https://fantom.drpc.org", "https://1rpc.io/ftm"]),
        ("CRO",   "Cronos",     true,  ["https://evm.cronos.org", "https://cronos-evm-rpc.publicnode.com"]),
        ("ETH",   "Arbitrum",   true,  ["https://arb1.arbitrum.io/rpc", "https://arbitrum-one-rpc.publicnode.com"]),
        ("ETH",   "Optimism",   true,  ["https://mainnet.optimism.io", "https://optimism-rpc.publicnode.com"]),
        ("ETH",   "Base",       true,  ["https://mainnet.base.org", "https://base.publicnode.com", "https://base.drpc.org"]),
        // Linea is EVM-equivalent: EIP-155 signing and the same 21,000 intrinsic gas as mainnet, so
        // the existing signer covers it unchanged and sending is enabled alongside the balance.
        ("ETH",   "Linea",      true,  ["https://rpc.linea.build", "https://linea.drpc.org"]),
        // zkSync Era sends too since the gas limit comes from the chain's own estimate rather than a
        // constant 21,000 — which is what kept it read-only before.
        ("ETH",   "zkSync Era", true,  ["https://mainnet.era.zksync.io", "https://zksync.drpc.org"]),
    ];

    /// <summary>
    /// Native balances of every major EVM network (BNB/MATIC/AVAX/FTM/CRO, plus ETH on the Arbitrum,
    /// Optimism, Base, Linea and zkSync Era L2s) at the SAME 0x address, so a MetaMask-imported wallet
    /// shows all of them — not just Ethereum mainnet. Queried in parallel; only non-zero balances are
    /// returned, each carrying whether this build can spend it as well as read it.
    /// </summary>
    public async Task<IReadOnlyList<(string Symbol, decimal Amount, string Network, bool CanSend)>> GetEvmSideBalancesAsync(
        string address, CancellationToken cancellationToken = default)
    {
        var reads = await GetEvmSideReadsAsync(address, cancellationToken);
        return reads.Where(r => r.Amount > 0m).Select(r => (r.Symbol, r.Amount!.Value, r.Network, r.CanSend)).ToList();
    }

    /// <summary>
    /// Every EVM network's native balance at the address, INCLUDING the ones that did not answer, whose
    /// amount is null. "Holds nothing" and "could not be asked" are different answers, and a wallet that
    /// shows the second as a zero is telling the user their money is gone (roadmap P0.6).
    /// </summary>
    public async Task<IReadOnlyList<(string Symbol, decimal? Amount, string Network, bool CanSend)>> GetEvmSideReadsAsync(
        string address, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(address) || !address.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return [];

        var tasks = EvmSideChains.Select(async chain =>
        {
            var amount = await EvmNativeBalanceAsync(chain.Rpcs, address, cancellationToken);
            return (chain.Symbol, Amount: amount, chain.Network, chain.CanSend);
        });

        return await Task.WhenAll(tasks);
    }

    /// <summary>The EVM networks this build reads a native balance for, and whether it can spend each.
    /// Exposed so the UI and the tests read the same list the balance fetch does.</summary>
    public static IReadOnlyList<(string Symbol, string Network, bool CanSend)> EvmSideNetworks =>
        EvmSideChains.Select(c => (c.Symbol, c.Network, c.CanSend)).ToList();

    private static async Task<decimal?> EvmNativeBalanceAsync(string[] rpcs, string address, CancellationToken ct)
    {
        foreach (var rpc in ExplorerHttp.HealthyFirst(rpcs))
        {
            if (await AskAsync(rpc, token => Http.PostAsJsonAsync(rpc, EthBalanceRequest(address), token), WeiResult, ct)
                is { } amount)
                return amount;
        }

        return null;
    }

    private static async Task<ChainBalance?> GetSolAsync(string address, CancellationToken ct)
    {
        // Solana public JSON-RPC: getBalance returns lamports (1 SOL = 1e9 lamports).
        var payload = new
        {
            jsonrpc = "2.0",
            id = 1,
            method = "getBalance",
            @params = new object[] { address },
        };
        var servers = ChainEndpoints.OverrideFor("SOL") is { } chosen
            ? new[] { chosen }
            : ["https://api.mainnet-beta.solana.com", "https://solana-rpc.publicnode.com"];
        var sol = await FirstBalanceAsync(servers.Select(server => (server, new Func<Task<decimal?>>(() =>
            AskAsync(server, token => Http.PostAsJsonAsync(server, payload, token), root =>
                root.TryGetProperty("result", out var result) && result.TryGetProperty("value", out var value)
                    ? value.GetInt64() / 1_000_000_000m
                    : null, ct)))));
        return sol is { } amount ? new ChainBalance(ChainId.Sol, address, amount, "SOL") : null;
    }

    private static async Task<ChainBalance?> GetTronAsync(string address, CancellationToken ct)
    {
        var scan = $"https://apilist.tronscanapi.com/api/account?address={Uri.EscapeDataString(address)}";
        var sources = new List<(string Url, Func<Task<decimal?>> Read)>
        {
            (scan, () => AskAsync(scan, token => Http.GetAsync(scan, token), root =>
                root.TryGetProperty("balance", out var balance) ? balance.GetInt64() / 1_000_000m : null, ct)),
        };
        if (ChainEndpoints.OverrideFor("TRX") is null)
        {
            var grid = $"https://api.trongrid.io/v1/accounts/{Uri.EscapeDataString(address)}";
            sources.Add((grid, () => AskAsync(grid, token => Http.GetAsync(grid, token), ParseTronGridAccount, ct)));
        }

        var trx = await FirstBalanceAsync(sources);
        return trx is { } amount ? new ChainBalance(ChainId.Tron, address, amount, "TRX") : null;
    }

    /// <summary>
    /// TronGrid's account answer, in TRX. An account that was never activated is an empty list with
    /// <c>success</c> — it can hold no TRX — and a zero balance is left out of the record altogether.
    /// </summary>
    public static decimal? ParseTronGridAccount(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True ||
            !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return null;
        if (data.GetArrayLength() == 0) return 0m;

        var account = data[0];
        if (account.ValueKind != JsonValueKind.Object || !account.TryGetProperty("address", out _)) return null;
        if (!account.TryGetProperty("balance", out var balance)) return 0m;
        return balance.TryGetInt64(out var sun) ? sun / 1_000_000m : null;
    }

    /// <summary>
    /// USDT-TRC20 balance for a TRON address (the "TRC20" a user usually means — Tether on TRON).
    /// Reads the token list from tronscan; returns null if it can't be determined.
    /// </summary>
    public async Task<decimal?> GetTronUsdtAsync(string address, CancellationToken cancellationToken = default)
    {
        const string usdtContract = "TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t";
        if (string.IsNullOrWhiteSpace(address) || !address.StartsWith('T')) return null;

        try
        {
            using var res = await Http.GetAsync(
                $"https://apilist.tronscanapi.com/api/account?address={Uri.EscapeDataString(address)}",
                cancellationToken);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = await JsonDocument.ParseAsync(
                await res.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);

            // tronscan returns "trc20token_balances": [{ tokenId, balance, tokenDecimal, tokenAbbr }]
            if (!doc.RootElement.TryGetProperty("trc20token_balances", out var tokens) ||
                tokens.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var token in tokens.EnumerateArray())
            {
                var id = token.TryGetProperty("tokenId", out var tid) ? tid.GetString() : null;
                var abbr = token.TryGetProperty("tokenAbbr", out var ta) ? ta.GetString() : null;
                var isUsdt = string.Equals(id, usdtContract, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(abbr, "USDT", StringComparison.OrdinalIgnoreCase);
                if (!isUsdt) continue;

                var decimals = token.TryGetProperty("tokenDecimal", out var td) ? td.GetInt32() : 6;
                var rawStr = token.TryGetProperty("balance", out var b) ? b.GetString() : null;
                if (!System.Numerics.BigInteger.TryParse(rawStr, out var raw)) continue;
                return (decimal)raw / (decimal)Math.Pow(10, decimals);
            }

            return 0m; // address exists but holds no USDT
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Every TRC-20 token held at a TRON address (not just USDT), so reward tokens, other stablecoins
    /// and any TRC-20 asset show up — this is what most "my balance is missing" cases on TRON are.
    /// Null when neither source answered: "nobody said" must never read as "no tokens".
    /// </summary>
    public async Task<TokenRead?> GetTronTokensAsync(
        string address, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(address) || !address.StartsWith('T')) return new([]);

        // Tronscan names every token; when it rate-limits (it does, keyless), TronGrid still says what
        // the money tokens hold. Before, a refused Tronscan read made USDT vanish from the total.
        return await TryTronscanTokensAsync(address, cancellationToken)
               ?? await TryTronGridTokensAsync(address, cancellationToken);
    }

    /// <summary>How many tokens besides the known ones a list keeps: some addresses carry thousands of
    /// airdropped spam tokens.</summary>
    private const int TokenListLimit = 40;

    /// <summary>TRC-20 tokens TronGrid's account answer is read for, by contract: the stablecoins people
    /// actually hold. TronGrid gives contract and raw amount only, so anything not listed here waits for
    /// Tronscan, which names it.</summary>
    private static readonly Dictionary<string, (string Symbol, string Name, int Decimals)> KnownTrc20 = new(StringComparer.Ordinal)
    {
        ["TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t"] = ("USDT", "Tether USD", 6),
        ["TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8"] = ("USDC", "USD Coin", 6),
    };

    private static async Task<TokenRead?> TryTronGridTokensAsync(string address, CancellationToken ct)
    {
        try
        {
            using var res = await Http.GetAsync($"https://api.trongrid.io/v1/accounts/{Uri.EscapeDataString(address)}", ct);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (ParseTronGridTokens(doc.RootElement) is not { } tokens) return null;

            // No record of the account is not proof it was never sent a token: TronGrid has none for an
            // account that was never activated. Nothing is learned from that here.
            if (doc.RootElement.GetProperty("data").GetArrayLength() == 0) return null;

            // Read for the known stablecoins only, so it speaks for those and nothing else.
            return new TokenRead(tokens, Complete: false, Settled: KnownTrc20.Keys);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// The known TRC-20 balances in TronGrid's <c>/v1/accounts/{address}</c> answer:
    /// <c>data[0].trc20</c> is a list of one-entry objects, contract → raw amount. An account that was
    /// never activated answers <c>"data": []</c> — a real "no tokens". No <c>data</c> at all is no answer.
    /// </summary>
    public static IReadOnlyList<TokenBalance>? ParseTronGridTokens(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Array)
            return null;

        var result = new List<TokenBalance>();
        foreach (var account in data.EnumerateArray())
        {
            if (!account.TryGetProperty("trc20", out var trc20) || trc20.ValueKind != JsonValueKind.Array) continue;
            foreach (var entry in trc20.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                foreach (var pair in entry.EnumerateObject())
                {
                    if (!KnownTrc20.TryGetValue(pair.Name, out var token)) continue;
                    if (pair.Value.ValueKind != JsonValueKind.String ||
                        !System.Numerics.BigInteger.TryParse(pair.Value.GetString(), out var raw) || raw <= 0) continue;
                    var amount = (decimal)raw / (decimal)Math.Pow(10, token.Decimals);
                    result.Add(new TokenBalance(token.Symbol, token.Name, amount, pair.Name, token.Decimals));
                }
            }
        }

        return result;
    }

    /// <summary>Every TRC-20 token Tronscan lists for the address, or null when Tronscan gave no answer.</summary>
    private static async Task<TokenRead?> TryTronscanTokensAsync(string address, CancellationToken cancellationToken)
    {
        var result = new List<TokenBalance>();
        var unnamed = new List<string>();
        var others = 0;
        var cut = false;
        try
        {
            using var res = await Http.GetAsync(
                $"https://apilist.tronscanapi.com/api/account?address={Uri.EscapeDataString(address)}",
                cancellationToken);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = await JsonDocument.ParseAsync(
                await res.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);

            if (!doc.RootElement.TryGetProperty("trc20token_balances", out var tokens) ||
                tokens.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var token in tokens.EnumerateArray())
            {
                var abbr = token.TryGetProperty("tokenAbbr", out var ta) ? ta.GetString() : null;
                var name = token.TryGetProperty("tokenName", out var tn) ? tn.GetString() : abbr;
                var contract = token.TryGetProperty("tokenId", out var tid) ? tid.GetString() : null;
                var decimals = token.TryGetProperty("tokenDecimal", out var td) ? td.GetInt32() : 6;
                var rawStr = token.TryGetProperty("balance", out var b) ? b.GetString() : null;
                if (string.IsNullOrWhiteSpace(contract)) continue;
                if (!System.Numerics.BigInteger.TryParse(rawStr, out var raw) || raw <= 0) continue;

                // Held, but not something a row can be made of: an earlier row for it is left as it was.
                if (string.IsNullOrWhiteSpace(abbr) || RawAmount.Scale(raw, Math.Clamp(decimals, 0, 28)) is not { } amount)
                {
                    unnamed.Add(contract!);
                    continue;
                }

                // The known tokens are never crowded out by a list full of airdrops.
                if (!KnownTrc20.ContainsKey(contract!) && others++ >= TokenListLimit)
                {
                    cut = true;
                    continue;
                }

                result.Add(new TokenBalance(abbr!.ToUpperInvariant(), name ?? abbr!, amount, contract!, decimals));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch
        {
            return null;   // TronGrid next
        }

        return new TokenRead(result, Complete: !cut, Unread: unnamed);
    }

    /// <summary>
    /// The Ethereum tokens whose contracts the wallet can vouch for, read from the chain itself so they
    /// never depend on an indexer. Each contract's symbol() and decimals() were checked on chain on
    /// 2026-12-23; a wrong decimals value is an amount wrong by powers of ten.
    /// </summary>
    public static IReadOnlyList<(string Symbol, string Name, string Contract, int Decimals)> VerifiedEthTokens { get; } =
    [
        ("USDT", "Tether USD", "0xdAC17F958D2ee523a2206206994597C13D831ec7", 6),
        ("USDC", "USD Coin", "0xA0b86991c6218b36c1d19D4a2e9Eb0cE3606eB48", 6),
        ("DAI", "Dai Stablecoin", "0x6B175474E89094C44Da98b954EedeAC495271d0F", 18),
        ("WETH", "Wrapped Ether", "0xC02aaA39b223FE8D0A0e5C4F27eAD9083C756Cc2", 18),
        ("WBTC", "Wrapped BTC", "0x2260FAC5E5542a773Aa44fBCfeDf7C193bc2C599", 8),
        ("LINK", "Chainlink", "0x514910771AF9Ca656af840dff83E8264EcF986CA", 18),
        ("UNI", "Uniswap", "0x1f9840a85d5aF5bf1D1762F925BDADdC4201F984", 18),
    ];

    /// <summary>
    /// Every ERC-20 token held at an Ethereum address. The verified ones are read by <c>balanceOf</c> from
    /// the Ethereum servers; all others come from a token indexer — Blockscout, or Routescan when
    /// Blockscout does not answer (it began answering some connections with a browser check). Null when
    /// nobody answered anything: "nobody said" must never read as "no tokens".
    /// </summary>
    public async Task<TokenRead?> GetEthTokensAsync(
        string address, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(address) || !address.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return new([]);

        var onChain = ReadVerifiedEthTokensAsync(address, cancellationToken);
        var listed = ReadEthTokenListAsync(address, cancellationToken);
        return MergeEthTokens(await onChain, await listed);
    }

    /// <summary>The chain's own figure wins over an indexer's for a verified token: it is the balance,
    /// the indexer's is a copy that may be behind.</summary>
    private static TokenRead? MergeEthTokens(Dictionary<string, decimal> onChain, TokenRead? listed)
    {
        if (listed is null && onChain.Count == 0) return null;

        var tokens = new List<TokenBalance>();
        foreach (var (symbol, name, contract, decimals) in VerifiedEthTokens)
        {
            if (onChain.TryGetValue(contract, out var amount))
            {
                if (amount > 0) tokens.Add(new TokenBalance(symbol, name, amount, contract, decimals));
            }
            else if (listed?.Tokens.FirstOrDefault(t => IsContract(t, contract)) is { } seen)
            {
                tokens.Add(seen);
            }
        }

        tokens.AddRange(listed?.Tokens.Where(t => VerifiedEthToken(t.Contract) is null) ?? []);
        return listed is { Complete: true }
            ? new TokenRead(tokens, Unread: listed.Unread?.Where(c => !onChain.ContainsKey(c)).ToList())
            : new TokenRead(tokens, Complete: false, Settled: [.. onChain.Keys, .. listed?.Settled ?? []]);

        static bool IsContract(TokenBalance token, string contract) =>
            string.Equals(token.Contract, contract, StringComparison.OrdinalIgnoreCase);
    }

    private static (string Symbol, string Name, string Contract, int Decimals)? VerifiedEthToken(string contract)
    {
        foreach (var token in VerifiedEthTokens)
            if (string.Equals(token.Contract, contract, StringComparison.OrdinalIgnoreCase)) return token;
        return null;
    }

    /// <summary>The servers asked for a token's balance: only the user's own when they chose one — a
    /// chosen server is not replaced by a public one (docs/security-model.md).</summary>
    private static IReadOnlyList<string> EthTokenRpcs =>
        ChainEndpoints.OverrideFor("ETH") is { } chosen ? [chosen] : EthRpcs;

    /// <summary>The verified tokens' balances at the address, for those a server answered.</summary>
    private static async Task<Dictionary<string, decimal>> ReadVerifiedEthTokensAsync(string address, CancellationToken ct)
    {
        var read = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        if (address.Length != 42) return read;
        var data = "0x70a08231" + address[2..].ToLowerInvariant().PadLeft(64, '0');

        foreach (var rpc in ExplorerHttp.HealthyFirst(EthTokenRpcs))
        {
            var missing = VerifiedEthTokens.Where(t => !read.ContainsKey(t.Contract)).ToList();
            if (missing.Count == 0) break;

            // Three calls to a request: the most some free servers take in one.
            var answers = await Task.WhenAll(missing.Chunk(3).Select(batch => CallBalanceOfAsync(rpc, batch, data, ct)));
            foreach (var (contract, amount) in answers.SelectMany(a => a)) read[contract] = amount;
        }

        return read;
    }

    private static async Task<List<(string Contract, decimal Amount)>> CallBalanceOfAsync(
        string rpc, (string Symbol, string Name, string Contract, int Decimals)[] tokens, string data,
        CancellationToken ct)
    {
        var read = new List<(string, decimal)>();
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(ExplorerHttp.AttemptDeadline);
            var batch = tokens.Select((token, i) => new
            {
                jsonrpc = "2.0", id = i, method = "eth_call",
                @params = new object[] { new { to = token.Contract, data }, "latest" },
            }).ToArray();
            using var res = await Http.PostAsJsonAsync(rpc, batch, deadline.Token);
            if (!res.IsSuccessStatusCode)
            {
                BenchIfBusy(rpc, res);
                return read;
            }
            using var doc = await JsonDocument.ParseAsync(
                await res.Content.ReadAsStreamAsync(deadline.Token), cancellationToken: deadline.Token);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return read;

            foreach (var answer in doc.RootElement.EnumerateArray())
            {
                if (!answer.TryGetProperty("id", out var id) || !id.TryGetInt32(out var i) ||
                    i < 0 || i >= tokens.Length) continue;
                if (answer.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.String &&
                    RawAmount.FromHex(result.GetString(), tokens[i].Decimals) is { } amount)
                    read.Add((tokens[i].Contract, amount));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            // the next server
            if (ex is OperationCanceledException || ExplorerHttp.IsTransient(ex)) ExplorerHttp.Bench(rpc);
        }

        return read;
    }

    /// <summary>The tokens an indexer lists. A public indexer is not added to a server the user chose.</summary>
    private static async Task<TokenRead?> ReadEthTokenListAsync(string address, CancellationToken ct) =>
        await TryBlockscoutTokensAsync(address, ct)
        ?? (ChainEndpoints.OverrideFor("ETH") is null ? await TryRoutescanTokensAsync(address, ct) : null);

    private static async Task<TokenRead?> TryBlockscoutTokensAsync(string address, CancellationToken cancellationToken)
    {
        try
        {
            using var res = await Http.GetAsync(
                $"https://eth.blockscout.com/api/v2/addresses/{Uri.EscapeDataString(address)}/token-balances",
                cancellationToken);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = await JsonDocument.ParseAsync(
                await res.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;

            var list = new EthTokenList();
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                if (!entry.TryGetProperty("token", out var token)) continue;
                var type = token.TryGetProperty("type", out var ty) ? ty.GetString() : null;
                if (!string.Equals(type, "ERC-20", StringComparison.OrdinalIgnoreCase)) continue; // skip NFTs

                list.Add(
                    token.TryGetProperty("address_hash", out var ah) ? ah.GetString()
                        : token.TryGetProperty("address", out var ad) ? ad.GetString() : null,
                    token.TryGetProperty("symbol", out var sy) ? sy.GetString() : null,
                    token.TryGetProperty("name", out var nm) ? nm.GetString() : null,
                    token.TryGetProperty("decimals", out var de) && int.TryParse(de.GetString(), out var d) ? d : 18,
                    entry.TryGetProperty("value", out var v) ? v.GetString() : null);
            }

            return list.Read();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch
        {
            return null;
        }
    }

    /// <summary>How many pages of 100 are followed: what is past them is dust on an address buried in
    /// airdrops, and the verified tokens are read from the chain anyway.</summary>
    private const int RoutescanPages = 3;

    /// <summary>
    /// Routescan's keyless holdings list. An entry it has no name or decimals for cannot make a row, so an
    /// earlier row for that contract is left as it was.
    /// </summary>
    private static async Task<TokenRead?> TryRoutescanTokensAsync(string address, CancellationToken ct)
    {
        const string root = "https://api.routescan.io";
        var list = new EthTokenList();
        var next = $"/v2/network/mainnet/evm/1/address/{Uri.EscapeDataString(address)}/erc20-holdings?limit=100";
        try
        {
            for (var page = 0; next is not null; page++)
            {
                if (page == RoutescanPages)
                {
                    list.Cut = true;
                    break;
                }

                using var res = await Http.GetAsync(root + next, ct);
                if (!res.IsSuccessStatusCode) return null;   // half a list is no list
                using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                    return null;

                foreach (var item in items.EnumerateArray())
                {
                    list.Add(
                        item.TryGetProperty("tokenAddress", out var a) ? a.GetString() : null,
                        item.TryGetProperty("tokenSymbol", out var sy) ? sy.GetString() : null,
                        item.TryGetProperty("tokenName", out var nm) ? nm.GetString() : null,
                        item.TryGetProperty("tokenDecimals", out var de) && de.TryGetInt32(out var d) ? d : -1,
                        item.TryGetProperty("tokenQuantity", out var q) ? q.GetString() : null);
                }

                // The next page is a path on the same server; anything else is not followed.
                next = doc.RootElement.TryGetProperty("link", out var link) &&
                       link.TryGetProperty("next", out var n) && n.GetString() is { } path &&
                       path.StartsWith("/v2/", StringComparison.Ordinal)
                    ? path
                    : null;
            }

            return list.Read();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            return null;
        }
    }

    /// <summary>An indexer's entries made into one reading, whatever its field names are.</summary>
    private sealed class EthTokenList
    {
        private readonly List<TokenBalance> _tokens = [];
        private readonly List<string> _unread = [];
        private int _others;

        /// <summary>Set when the list vouches only for what it names.</summary>
        public bool Cut { get; set; }

        public void Add(string? contract, string? symbol, string? name, int decimals, string? rawUnits)
        {
            if (string.IsNullOrWhiteSpace(contract))
            {
                Cut = true;   // an entry that cannot be told apart
                return;
            }

            if (!System.Numerics.BigInteger.TryParse(rawUnits, out var raw) || raw <= 0) return;

            var verified = VerifiedEthToken(contract);
            if (verified is { } known) (symbol, name, decimals) = (known.Symbol, known.Name, known.Decimals);
            if (string.IsNullOrWhiteSpace(symbol) || decimals < 0 ||
                RawAmount.Scale(raw, Math.Min(decimals, 28)) is not { } amount)
            {
                _unread.Add(contract);
                return;
            }

            // A list cut at the limit must not cut the verified tokens off.
            if (verified is null && _others++ >= TokenListLimit)
            {
                Cut = true;
                return;
            }

            _tokens.Add(new TokenBalance(symbol.ToUpperInvariant(), name ?? symbol, amount, contract, decimals));
        }

        public TokenRead Read() => new(_tokens, Complete: !Cut, Unread: _unread);
    }

    /// <summary>
    /// The NFT collections (ERC-721 / ERC-1155) held at an Ethereum address, via Blockscout. Returns
    /// names and counts only — no image URLs are fetched, so viewing NFTs never leaks the user's IP.
    /// </summary>
    public async Task<IReadOnlyList<NftHolding>> GetEthNftsAsync(
        string address, CancellationToken cancellationToken = default)
    {
        var result = new List<NftHolding>();
        if (string.IsNullOrWhiteSpace(address) || !address.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return result;

        try
        {
            using var res = await Http.GetAsync(
                $"https://eth.blockscout.com/api/v2/addresses/{Uri.EscapeDataString(address)}/nft/collections?type=ERC-721%2CERC-1155",
                cancellationToken);
            if (!res.IsSuccessStatusCode) return result;
            using var doc = await JsonDocument.ParseAsync(
                await res.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return result;

            foreach (var item in items.EnumerateArray())
            {
                if (result.Count >= 60) break;
                if (!item.TryGetProperty("token", out var token)) continue;
                var name = token.TryGetProperty("name", out var n) ? n.GetString() : null;
                var symbol = token.TryGetProperty("symbol", out var s) ? s.GetString() : null;
                var type = token.TryGetProperty("type", out var ty) ? ty.GetString() : "NFT";

                var count = item.TryGetProperty("amount", out var am) && int.TryParse(am.GetString(), out var c) ? c
                    : item.TryGetProperty("token_instances", out var ti) && ti.ValueKind == JsonValueKind.Array ? ti.GetArrayLength()
                    : 1;
                if (count <= 0) count = 1;

                result.Add(new NftHolding(name ?? symbol ?? "Unnamed collection", symbol ?? "", count, type ?? "NFT", "Ethereum"));
            }
        }
        catch
        {
            // treated as "no NFTs"
        }

        return result;
    }

    /// <summary>
    /// Every SPL token held at a Solana address, under both token programs (roadmap N.3). An error
    /// reading EITHER program returns nothing rather than half a list — the caller keeps what it
    /// showed before instead of dropping rows that are really there.
    /// </summary>
    public async Task<IReadOnlyList<TokenBalance>?> GetSolTokensAsync(
        string address, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(address)) return [];

        var holdings = new List<(Umbrella.Wallet.Core.Chains.SplHolding Holding, string Program)>();
        foreach (var program in new[] { Umbrella.Wallet.Core.Chains.SolanaTokens.TokenProgram, Umbrella.Wallet.Core.Chains.SolanaTokens.Token2022Program })
        {
            var box = await FirstAnswerAsync("SOL", "https://api.mainnet-beta.solana.com",
                async (root, token) =>
                {
                    using var res = await Http.PostAsJsonAsync(root,
                        Umbrella.Wallet.Core.Chains.SolanaTokens.TokenAccountsRequest(address.Trim(), program), token);
                    if (!res.IsSuccessStatusCode) return null;
                    using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(token), cancellationToken: token);
                    return Umbrella.Wallet.Core.Chains.SolanaTokens.ParseTokenAccounts(doc.RootElement) is { } list
                        ? new SplList(list)
                        : null;
                },
                cancellationToken);

            if (box is null) return null;
            holdings.AddRange(box.Items.Select(h => (h, program)));
        }

        // A Token-2022 mint is only sendable when its extensions cannot change what a plain transfer
        // does; that takes reading the mint, so the answer is remembered per mint. A mint that cannot be
        // read stays "Receive only" — a row must not promise a send the Send screen would refuse.
        var sendable = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var mint in holdings
                     .Where(x => x.Program == Umbrella.Wallet.Core.Chains.SolanaTokens.Token2022Program)
                     .Select(x => x.Holding.Mint)
                     .Distinct(StringComparer.Ordinal))
        {
            sendable[mint] = await Token2022SendableAsync(mint, cancellationToken);
        }

        return holdings.Select(x =>
        {
            var h = x.Holding;
            var known = Umbrella.Wallet.Core.Chains.SolanaTokens.KnownMints.TryGetValue(h.Mint, out var id);
            return new TokenBalance(
                known ? id.Symbol : "SPL",
                known ? id.Name : $"Unverified token {h.Mint[..4]}…{h.Mint[^4..]}",
                h.Amount, h.Mint, h.Decimals, Unverified: !known,
                Sendable: x.Program == Umbrella.Wallet.Core.Chains.SolanaTokens.TokenProgram ||
                          sendable.GetValueOrDefault(h.Mint));
        }).ToList();
    }

    /// <summary>What each Token-2022 mint's extensions allow, asked once per mint per run of the app.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Token2022Sendable = new(StringComparer.Ordinal);

    private async Task<bool> Token2022SendableAsync(string mint, CancellationToken ct)
    {
        if (Token2022Sendable.TryGetValue(mint, out var known)) return known;

        var box = await FirstAnswerAsync("SOL", "https://api.mainnet-beta.solana.com",
            async (root, token) =>
            {
                using var res = await Http.PostAsJsonAsync(root, new
                {
                    jsonrpc = "2.0", id = 1, method = "getAccountInfo",
                    @params = new object[] { mint, new { encoding = "jsonParsed" } },
                }, token);
                if (!res.IsSuccessStatusCode) return null;
                using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(token), cancellationToken: token);
                if (!doc.RootElement.TryGetProperty("result", out var result) ||
                    !result.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Object ||
                    !value.TryGetProperty("data", out var data) || !data.TryGetProperty("parsed", out var parsed) ||
                    !parsed.TryGetProperty("info", out var info))
                    return null;

                var why = Umbrella.Wallet.Core.Chains.SplToken.WhyNotSendable(
                    Umbrella.Wallet.Core.Chains.SolanaTokens.Token2022Program, info.Clone());
                return new Box<bool>(why is null);
            },
            ct);

        if (box is null) return false;   // unreadable: not a claim that it can be sent
        Token2022Sendable[mint] = box.Value;
        return box.Value;
    }

    private sealed record SplList(IReadOnlyList<Umbrella.Wallet.Core.Chains.SplHolding> Items);

    /// <summary>
    /// Every Jetton held at a TON address — USD&#8377; on TON above all, which is how a great many people
    /// actually hold dollars on Telegram's chain. Keyless, via toncenter's v3 index. Null when it did not
    /// answer: "nobody said" must never read as "no jettons".
    /// </summary>
    public async Task<TokenRead?> GetTonJettonsAsync(
        string address, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(address)) return new([]);
        var a = address.Trim();
        if (!a.StartsWith("UQ", StringComparison.Ordinal) && !a.StartsWith("EQ", StringComparison.Ordinal))
            return new([]);

        try
        {
            using var res = await Http.GetAsync(
                $"{TonRoot}/api/v3/jetton/wallets" +
                $"?owner_address={Uri.EscapeDataString(a)}&limit={JettonPage}&offset=0",
                cancellationToken);
            if (!res.IsSuccessStatusCode) return null;

            return ReadTonJettons(await res.Content.ReadAsStringAsync(cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch
        {
            return null;
        }
    }

    private const int JettonPage = 50;

    /// <summary>
    /// The jettons in one page of toncenter's answer, and how far the page can be trusted: a full page may
    /// have more behind it, and a held jetton without metadata cannot be named — then only the jettons
    /// that are listed, or listed as empty, are settled. Null when the answer is no jetton list at all.
    /// </summary>
    private static TokenRead? ReadTonJettons(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("jetton_wallets", out var wallets) || wallets.ValueKind != JsonValueKind.Array)
            return null;

        var tokens = ParseTonJettons(json);
        root.TryGetProperty("address_book", out var addressBook);

        var held = 0;
        var empty = new List<string>();
        foreach (var wallet in wallets.EnumerateArray())
        {
            var master = wallet.TryGetProperty("jetton", out var j) ? j.GetString() : null;
            var raw = wallet.TryGetProperty("balance", out var b) ? b.GetString() : null;
            if (string.IsNullOrWhiteSpace(master) || !BigInteger.TryParse(raw, out var units)) continue;
            if (units > 0) held++;
            else empty.Add(FriendlyAddress(addressBook, master!));
        }

        var complete = wallets.GetArrayLength() < JettonPage && tokens.Count == held;
        return new TokenRead(tokens, complete, Settled: empty);
    }

    /// <summary>The user-friendly EQ… form of a raw address, when the answer's address book gives it.</summary>
    private static string FriendlyAddress(JsonElement addressBook, string raw) =>
        addressBook.ValueKind == JsonValueKind.Object &&
        addressBook.TryGetProperty(raw, out var entry) &&
        entry.TryGetProperty("user_friendly", out var friendly) &&
        friendly.ValueKind == JsonValueKind.String
            ? friendly.GetString() ?? raw
            : raw;

    /// <summary>
    /// Turns a toncenter v3 <c>jetton/wallets</c> payload into token balances. Pure, so the shape of a
    /// real response can be pinned by tests rather than discovered in production.
    ///
    /// Two details in this payload lose money if they are read carelessly:
    ///
    /// The balance and the DECIMALS both arrive as strings, and the decimals live in the jetton
    /// master's metadata rather than on the wallet row — so the amount has to be joined across two
    /// parts of the document. USD&#8377; on TON has 6 decimals while most jettons have 9; reading one as
    /// the other is wrong by a factor of a thousand.
    ///
    /// A jetton whose metadata is missing entirely is SKIPPED rather than guessed at. An unnamed row
    /// with an assumed 9 decimals would be a number the user cannot check against anything.
    /// </summary>
    public static IReadOnlyList<TokenBalance> ParseTonJettons(string json, int max = 40)
    {
        var result = new List<TokenBalance>();
        if (string.IsNullOrWhiteSpace(json)) return result;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("jetton_wallets", out var wallets) ||
                wallets.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            root.TryGetProperty("metadata", out var metadata);
            root.TryGetProperty("address_book", out var addressBook);

            foreach (var wallet in wallets.EnumerateArray())
            {
                if (result.Count >= max) break;

                var master = wallet.TryGetProperty("jetton", out var j) ? j.GetString() : null;
                var rawBalance = wallet.TryGetProperty("balance", out var b) ? b.GetString() : null;
                if (string.IsNullOrWhiteSpace(master) || string.IsNullOrWhiteSpace(rawBalance)) continue;
                if (!BigInteger.TryParse(rawBalance, out var raw) || raw <= 0) continue;

                var info = MasterInfo(metadata, master!);
                if (info is null) continue;   // no metadata = nothing trustworthy to show

                var (symbol, name, decimals) = info.Value;
                if (string.IsNullOrWhiteSpace(symbol)) continue;

                decimal divisor = 1m;
                for (var i = 0; i < Math.Clamp(decimals, 0, 28); i++) divisor *= 10m;

                decimal amount;
                try { amount = (decimal)raw / divisor; }
                catch (OverflowException) { continue; }
                if (amount <= 0) continue;

                // The user-friendly EQ… form of the master is what a TON explorer shows, so it is the
                // contract string a user can actually look up; fall back to the raw form.
                var contract = master!;
                if (addressBook.ValueKind == JsonValueKind.Object &&
                    addressBook.TryGetProperty(master!, out var entry) &&
                    entry.TryGetProperty("user_friendly", out var friendly) &&
                    friendly.ValueKind == JsonValueKind.String)
                {
                    contract = friendly.GetString() ?? master!;
                }

                // The wallet row's own address is this owner's jetton wallet — the contract a
                // transfer is sent to (roadmap N.3). Without it the token is display-only.
                var jettonWallet = wallet.TryGetProperty("address", out var wa) ? wa.GetString() ?? "" : "";
                if (jettonWallet.Length > 0 &&
                    addressBook.ValueKind == JsonValueKind.Object &&
                    addressBook.TryGetProperty(jettonWallet, out var walletEntry) &&
                    walletEntry.TryGetProperty("user_friendly", out var walletFriendly) &&
                    walletFriendly.ValueKind == JsonValueKind.String)
                {
                    jettonWallet = walletFriendly.GetString() ?? jettonWallet;
                }

                result.Add(new TokenBalance(
                    NormaliseJettonSymbol(symbol!), string.IsNullOrWhiteSpace(name) ? symbol! : name!,
                    amount, contract, decimals, jettonWallet));
            }
        }
        catch
        {
            // malformed payload = no jettons
        }

        return result;
    }

    /// <summary>
    /// Tether on TON calls itself "USD₮" — with the tugrik sign standing in for the T, the way the
    /// brand writes it. Left as-is, that is a symbol no price feed has ever heard of, so the balance
    /// would render at $0 and land squarely in the "my USDT is missing" pile the guide already has a
    /// section about. The glyph is folded back to a plain T; the display name keeps whatever the token
    /// actually calls itself.
    /// </summary>
    private static string NormaliseJettonSymbol(string symbol) =>
        symbol.Replace('₮', 'T').Trim().ToUpperInvariant();

    /// <summary>Symbol, name and decimals for a jetton master, from the payload's metadata block.
    /// Null when the master is not described there at all.</summary>
    private static (string? Symbol, string? Name, int Decimals)? MasterInfo(JsonElement metadata, string master)
    {
        if (metadata.ValueKind != JsonValueKind.Object) return null;
        if (!metadata.TryGetProperty(master, out var node)) return null;
        if (!node.TryGetProperty("token_info", out var infos) || infos.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var info in infos.EnumerateArray())
        {
            var type = info.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (!string.Equals(type, "jetton_masters", StringComparison.Ordinal)) continue;

            var symbol = info.TryGetProperty("symbol", out var sy) ? sy.GetString() : null;
            var name = info.TryGetProperty("name", out var nm) ? nm.GetString() : null;

            // Decimals arrive as a STRING inside "extra", and are absent for jettons that use TON's
            // default of 9. Absent is fine; unparseable is not, and is treated as absent rather than
            // silently becoming zero — which would multiply the displayed balance by a billion.
            var decimals = 9;
            if (info.TryGetProperty("extra", out var extra) &&
                extra.ValueKind == JsonValueKind.Object &&
                extra.TryGetProperty("decimals", out var d))
            {
                if (d.ValueKind == JsonValueKind.String && int.TryParse(d.GetString(), out var parsed))
                    decimals = parsed;
                else if (d.ValueKind == JsonValueKind.Number && d.TryGetInt32(out var asNumber))
                    decimals = asNumber;
            }

            if (decimals is < 0 or > 28) continue;   // not a jetton this wallet will put a number on

            return (symbol, name, decimals);
        }

        return null;
    }
}

/// <summary>A fungible token balance (TRC-20 / ERC-20) held at an address.</summary>
public sealed record TokenBalance(
    string Symbol, string Name, decimal Amount, string Contract, int Decimals,
    /// <summary>
    /// For a jetton: the SENDER's own jetton-wallet contract, which is what a transfer message is
    /// addressed to. The master in <see cref="Contract"/> identifies the token; it cannot receive a
    /// transfer, and sending to it would be sending tokens to the issuer.
    /// </summary>
    string TokenWallet = "",
    /// <summary>True when the wallet cannot vouch for the token's identity (an SPL mint it does not
    /// know): shown by its mint, and folded away with suspected spam unless it has a market price.</summary>
    bool Unverified = false,
    /// <summary>For an SPL token: true when this build can send it — a mint of the original token
    /// program. Token-2022 mints can carry transfer fees and hooks and stay receive-only.</summary>
    bool Sendable = false);

/// <summary>
/// What a token reader learned about one address. A null instead of this means nobody answered.
///
/// <paramref name="Tokens"/> are the holdings found. A <paramref name="Complete"/> reading speaks for
/// every token the address has, except the <paramref name="Unread"/> ones it named but could not read.
/// One that is not complete (a list cut at its limit, a fallback that knows only the stablecoins) speaks
/// only for what it lists and for the <paramref name="Settled"/> contracts. A row the reading does not
/// speak for is not gone — it is as it was last seen.
/// </summary>
public sealed record TokenRead(
    IReadOnlyList<TokenBalance> Tokens,
    bool Complete = true,
    IEnumerable<string>? Settled = null,
    IEnumerable<string>? Unread = null)
{
    /// <summary>True when an earlier row for this contract may be replaced, or removed, by this reading.</summary>
    public bool Settles(string contract)
    {
        bool Same(string other) => string.Equals(other, contract, StringComparison.OrdinalIgnoreCase);
        if (Tokens.Any(t => Same(t.Contract))) return true;
        return Complete ? Unread?.Any(Same) != true : Settled?.Any(Same) == true;
    }
}

/// <summary>An NFT collection held at an address (name + count only — no image fetch, for privacy).</summary>
public sealed record NftHolding(string Name, string Symbol, int Count, string Standard, string Network);

/// <summary>
/// USD prices from public endpoints, no API key. CoinGecko first, Binance as a fallback so a
/// single provider being down or rate-limiting does not blank the whole wallet.
/// </summary>
/// <summary>One OHLC candle for the candlestick chart.</summary>
public readonly record struct PriceCandle(double Open, double High, double Low, double Close, double Volume = 0);

public sealed class PublicMarketRatesClient
{
    private static HttpClient Http => PublicHttp.For(PublicHttp.NetworkPurpose.Prices);

    private static readonly Dictionary<string, string> CoinIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BTC"] = "bitcoin",
        ["ETH"] = "ethereum",
        ["LTC"] = "litecoin",
        ["DOGE"] = "dogecoin",
        ["TRX"] = "tron",
        ["SOL"] = "solana",
        ["TON"] = "the-open-network",
        ["XMR"] = "monero",
        ["ADA"] = "cardano",
        ["BNB"] = "binancecoin",
        ["MATIC"] = "matic-network",
        ["AVAX"] = "avalanche-2",
        ["FTM"] = "fantom",
        ["CRO"] = "crypto-com-chain",
        ["USDC"] = "usd-coin",
        ["LINK"] = "chainlink",
        ["UNI"] = "uniswap",
        ["XRP"] = "ripple",
        ["DOT"] = "polkadot",
        ["XLM"] = "stellar",
        ["ATOM"] = "cosmos",
        ["NEAR"] = "near",
        ["XNO"] = "nano",
        ["DCR"] = "decred",
        ["BCH"] = "bitcoin-cash",
        ["ZEC"] = "zcash",
        // Tether trades a cent either side of $1; quoting it beats assuming exactly 1.00.
        ["USDT"] = "tether",
    };

    /// <summary>
    /// Binance USDT pairs, by the name each coin trades under now: Toncoin became GRAM in mid-2026 and MATIC became
    /// POL in 2024, and their old pairs are closed. XMR and FTM are absent — Binance delisted them.
    /// </summary>
    private static readonly Dictionary<string, string> BinancePairs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BTC"] = "BTCUSDT",
        ["ETH"] = "ETHUSDT",
        ["LTC"] = "LTCUSDT",
        ["DOGE"] = "DOGEUSDT",
        ["TRX"] = "TRXUSDT",
        ["SOL"] = "SOLUSDT",
        ["TON"] = "GRAMUSDT",
        ["ADA"] = "ADAUSDT",
        ["BNB"] = "BNBUSDT",
        ["MATIC"] = "POLUSDT",
        ["AVAX"] = "AVAXUSDT",
        ["LINK"] = "LINKUSDT",
        ["UNI"] = "UNIUSDT",
        ["XRP"] = "XRPUSDT",
        ["DOT"] = "DOTUSDT",
        ["XLM"] = "XLMUSDT",
        ["ATOM"] = "ATOMUSDT",
        ["NEAR"] = "NEARUSDT",
        ["XNO"] = "XNOUSDT",
        ["DCR"] = "DCRUSDT",
        ["BCH"] = "BCHUSDT",
        ["ZEC"] = "ZECUSDT",
        ["USDC"] = "USDCUSDT",
        // CRO has no Binance USDT pair — it prices via CoinGecko only.
    };

    /// <summary>True when a coin has somewhere to get a price from. A chain without one shows its
    /// fiat value as $0.00 — the ChainPriceCoverage test keeps a new chain from shipping like that.</summary>
    public static bool HasPriceSource(string symbol) => CoinIds.ContainsKey(symbol) || BinancePairs.ContainsKey(symbol);

    /// <summary>
    /// Every coin this client can price, in a fixed order. The wallet asks for all of them every time, so
    /// a price request is the same from every wallet: asking for the coins ONE wallet holds — its rows,
    /// its tokens — made the list a fingerprint a price API could recognise from one Tor circuit to the
    /// next. A coin outside this list never had a price source anyway, so nothing is lost.
    /// </summary>
    public static IReadOnlyList<string> PricedSymbols { get; } =
        BinancePairs.Keys.Union(CoinIds.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.Ordinal).ToList();

    /// <summary>Chart windows offered in the Market view.</summary>
    public static IReadOnlyList<string> ChartRanges { get; } = ["1H", "24H", "7D", "30D", "1Y"];

    /// <summary>24-hour high, low and quote (USD) volume for a coin, or null when there's no Binance
    /// USDT pair for it. Uses the same public Binance endpoint as the price feed — no new data source
    /// and no extra tracking, and it rides the same Tor/proxy route.</summary>
    public async Task<MarketStats?> GetMarketStatsAsync(string symbol, CancellationToken ct = default)
    {
        var upper = symbol.ToUpperInvariant();
        if (StatsCache.TryGetValue(upper, out var cached) && DateTimeOffset.UtcNow - cached.At < TimeSpan.FromMinutes(2))
            return cached.Stats;
        var stats = await FetchMarketStatsAsync(upper, ct);
        if (stats is not null) StatsCache[upper] = (DateTimeOffset.UtcNow, stats);
        return stats;
    }

    /// <summary>The last 24-hour stats read for a coin, however old — drawn at once while fresh ones load.</summary>
    public static MarketStats? PeekMarketStats(string symbol) =>
        StatsCache.TryGetValue(symbol.ToUpperInvariant(), out var cached) ? cached.Stats : null;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTimeOffset At, MarketStats Stats)> StatsCache = new();

    private async Task<MarketStats?> FetchMarketStatsAsync(string upper, CancellationToken ct)
    {
        var pair = BinancePairs.GetValueOrDefault(upper);
        if (pair is not null)
        {
            try
            {
                var url = $"https://api.binance.com/api/v3/ticker/24hr?symbol={pair}";
                using var res = await Http.GetAsync(url, ct);
                if (res.IsSuccessStatusCode)
                {
                    using var doc = await JsonDocument.ParseAsync(
                        await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                    var root = doc.RootElement;
                    decimal High = Dec(root, "highPrice"), Low = Dec(root, "lowPrice"), Vol = Dec(root, "quoteVolume");
                    if (High > 0) return new MarketStats(High, Low, Vol);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch
            {
                // the fallbacks below
            }
        }

        // Binance refuses many Tor exits: KuCoin's 24h stats, then Bybit's ticker.
        try
        {
            using var res = await Http.GetAsync($"https://api.kucoin.com/api/v1/market/stats?symbol={KuCoinBase(upper)}-USDT", ct);
            if (res.IsSuccessStatusCode)
            {
                using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                if (doc.RootElement.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object &&
                    Dec(d, "high") is > 0 and var high)
                    return new MarketStats(high, Dec(d, "low"), Dec(d, "volValue"));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            // Bybit next
        }

        try
        {
            using var res = await Http.GetAsync(
                $"https://api.bybit.com/v5/market/tickers?category=spot&symbol={Uri.EscapeDataString(pair ?? upper + "USDT")}", ct);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (doc.RootElement.TryGetProperty("result", out var result) && result.TryGetProperty("list", out var rows))
            {
                foreach (var row in rows.EnumerateArray())
                {
                    if (Dec(row, "highPrice24h") is > 0 and var high)
                        return new MarketStats(high, Dec(row, "lowPrice24h"), Dec(row, "turnover24h"));
                }
            }

            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            return null;
        }

        static decimal Dec(JsonElement e, string name) =>
            e.TryGetProperty(name, out var p) && p.GetString() is { } s &&
            decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0m;
    }

    /// <summary>
    /// Richer token stats (market cap, fully-diluted valuation, 24h volume) from CoinGecko. This is
    /// the OPTIONAL market-data connector — only called when the user turns it on, since it's a
    /// third-party the privacy-first default deliberately never contacts. Rides the shared Tor/proxy
    /// client like everything else. Returns null when the coin isn't mapped or the call fails.
    /// </summary>
    public async Task<TokenMarketData?> GetTokenMarketDataAsync(string symbol, CancellationToken ct = default)
    {
        if (!CoinIds.TryGetValue(symbol, out var id)) return null;
        try
        {
            var url = "https://api.coingecko.com/api/v3/coins/markets?vs_currency=usd" +
                      $"&ids={Uri.EscapeDataString(id)}&per_page=1&page=1&sparkline=false";
            using var res = await Http.GetAsync(url, ct);
            if (!res.IsSuccessStatusCode) return null;
            var json = await res.Content.ReadAsStringAsync(ct);
            return ParseTokenMarketData(json);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Parses a CoinGecko /coins/markets array (static + testable).</summary>
    public static TokenMarketData? ParseTokenMarketData(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
        foreach (var row in doc.RootElement.EnumerateArray())
        {
            return new TokenMarketData(
                Num(row, "market_cap"),
                Num(row, "fully_diluted_valuation"),
                Num(row, "total_volume"));
        }
        return null;

        static decimal Num(JsonElement e, string name) =>
            e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number &&
            p.TryGetDecimal(out var v) ? v : 0m;
    }

    /// <summary>
    /// Real price history at a resolution that matches the window.
    ///
    /// Binance klines are the primary source: they go down to one-minute candles, so a 1H chart is
    /// actually 60 real points rather than the handful of daily closes the old sparkline drew.
    /// The closes of <see cref="GetCandlesAsync"/>, so the line and the candles always come from the same source.
    /// </summary>
    public async Task<IReadOnlyList<double>> GetPriceSeriesAsync(
        string symbol, string range, CancellationToken cancellationToken = default)
    {
        var candles = await GetCandlesAsync(symbol, range, cancellationToken);
        return candles.Select(c => c.Close).ToList();
    }

    /// <summary>The candle size and count for a chart window, in each source's own words.</summary>
    private static (string Binance, int Limit, string Days, string KuCoin, int Seconds, string Bybit, int BybitSeconds)
        Resolution(string range) => range.ToUpperInvariant() switch
    {
        "1H" => ("1m", 60, "1", "1min", 60, "1", 60),
        "24H" => ("15m", 96, "1", "15min", 900, "15", 900),
        "7D" => ("2h", 84, "7", "2hour", 7200, "120", 7200),
        // Bybit has no 8-hour candle; 12-hour ones cover the same thirty days.
        "30D" => ("8h", 90, "30", "8hour", 28800, "720", 43200),
        _ => ("1d", 365, "365", "1day", 86400, "D", 86400),
    };

    /// <summary>
    /// Real OHLC candles for a coin and window: Binance, then KuCoin, then Bybit, then CoinGecko's close
    /// series as flat candles. Binance alone refused many Tor exits outright (403) and CoinGecko
    /// rate-limits within a few requests, so a Tor-only wallet opened a coin onto an empty chart.
    /// </summary>
    public async Task<IReadOnlyList<PriceCandle>> GetCandlesAsync(
        string symbol, string range, CancellationToken cancellationToken = default)
    {
        var key = (symbol.ToUpperInvariant(), range.ToUpperInvariant());
        if (CandleCache.TryGetValue(key, out var cached) && DateTimeOffset.UtcNow - cached.At < CandleReuse(range))
            return cached.Candles;

        // One request per coin and window at a time: the market list's sparklines, the open chart and the
        // portfolio chart all ask for the same candles, and used to fetch them three times over.
        var fetch = CandleInFlight.GetOrAdd(key, k => FetchAndKeepAsync(k.Item1, k.Item2));
        try
        {
            return await fetch.WaitAsync(cancellationToken);
        }
        finally
        {
            if (fetch.IsCompleted) CandleInFlight.TryRemove(new KeyValuePair<(string, string), Task<IReadOnlyList<PriceCandle>>>(key, fetch));
        }
    }

    private async Task<IReadOnlyList<PriceCandle>> FetchAndKeepAsync(string symbol, string range)
    {
        try
        {
            var candles = await FetchCandlesAsync(symbol, range, CancellationToken.None);
            if (candles.Count > 1) CandleCache[(symbol, range)] = (DateTimeOffset.UtcNow, candles);
            return candles;
        }
        finally
        {
            // Done, whoever was waiting: the next request asks the network again (or the cache).
            CandleInFlight.TryRemove((symbol, range), out _);
        }
    }

    /// <summary>
    /// The last candles fetched for a coin and window, however old, so a chart opens drawn at once
    /// instead of on a spinner; <paramref name="fresh"/> says whether they are recent enough not to fetch again.
    /// </summary>
    public static bool TryPeekCandles(string symbol, string range, out IReadOnlyList<PriceCandle> candles, out bool fresh)
    {
        if (CandleCache.TryGetValue((symbol.ToUpperInvariant(), range.ToUpperInvariant()), out var cached))
        {
            candles = cached.Candles;
            fresh = DateTimeOffset.UtcNow - cached.At < CandleReuse(range);
            return true;
        }
        candles = [];
        fresh = false;
        return false;
    }

    /// <summary>Remembers candles read from the wallet's own cache on disk, so the first chart of a session
    /// draws before the network answers. Never replaces newer ones.</summary>
    public static void SeedCandles(string symbol, string range, IReadOnlyList<PriceCandle> candles, DateTimeOffset at)
    {
        if (candles.Count < 2) return;
        var key = (symbol.ToUpperInvariant(), range.ToUpperInvariant());
        CandleCache.AddOrUpdate(key, (at, candles), (_, current) => current.At >= at ? current : (at, candles));
    }

    /// <summary>Every coin's candles for a window, with when they were read — for the cache on disk.</summary>
    public static IReadOnlyList<(string Symbol, DateTimeOffset At, IReadOnlyList<PriceCandle> Candles)> CandlesFor(string range) =>
        CandleCache.Where(kv => kv.Key.Item2 == range.ToUpperInvariant())
            .Select(kv => (kv.Key.Item1, kv.Value.At, kv.Value.Candles))
            .ToList();

    /// <summary>How long candles stay good: about one candle of the window.</summary>
    private static TimeSpan CandleReuse(string range) => range.ToUpperInvariant() switch
    {
        "1H" => TimeSpan.FromSeconds(45),
        "24H" => TimeSpan.FromMinutes(3),
        "7D" => TimeSpan.FromMinutes(15),
        "30D" => TimeSpan.FromMinutes(45),
        _ => TimeSpan.FromHours(3),
    };

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string), (DateTimeOffset At, IReadOnlyList<PriceCandle> Candles)> CandleCache = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string), Task<IReadOnlyList<PriceCandle>>> CandleInFlight = new();

    private async Task<IReadOnlyList<PriceCandle>> FetchCandlesAsync(
        string symbol, string range, CancellationToken cancellationToken)
    {
        var r = Resolution(range);
        var upper = symbol.ToUpperInvariant();
        var pair = BinancePairs.GetValueOrDefault(upper);

        if (pair is not null)
        {
            var binance = await TryBinanceCandlesAsync(pair, r.Binance, r.Limit, cancellationToken);
            if (binance.Count > 1) return binance;
        }

        var kucoin = await TryKuCoinCandlesAsync(upper, r.KuCoin, r.Seconds, r.Limit, cancellationToken);
        if (kucoin.Count > 1) return kucoin;

        var bybit = await TryBybitCandlesAsync(pair ?? upper + "USDT", r.Bybit,
            Math.Clamp(r.Limit * r.Seconds / r.BybitSeconds, 2, 1000), cancellationToken);
        if (bybit.Count > 1) return bybit;

        var series = await GetGeckoSeriesAsync(upper, r.Days, cancellationToken);
        return series.Select(c => new PriceCandle(c, c, c, c)).ToList();
    }

    private static async Task<IReadOnlyList<PriceCandle>> TryBinanceCandlesAsync(
        string pair, string interval, int limit, CancellationToken ct)
    {
        try
        {
            var url = $"https://api.binance.com/api/v3/klines?symbol={pair}&interval={interval}&limit={limit}";
            using var res = await Http.GetAsync(url, ct);
            if (!res.IsSuccessStatusCode) return [];
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return ParseBinanceCandles(doc.RootElement);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            return [];
        }
    }

    /// <summary>Binance klines: [openTime, open, high, low, close, volume, closeTime, quoteVolume, ...], oldest first.</summary>
    public static IReadOnlyList<PriceCandle> ParseBinanceCandles(JsonElement root)
    {
        var candles = new List<PriceCandle>();
        if (root.ValueKind != JsonValueKind.Array) return candles;
        foreach (var k in root.EnumerateArray())
        {
            if (k.ValueKind != JsonValueKind.Array || k.GetArrayLength() <= 4) continue;
            if (!D(k[1], out var o) || !D(k[2], out var h) || !D(k[3], out var l) || !D(k[4], out var c)) continue;
            double vol = 0;
            if (k.GetArrayLength() > 7) D(k[7], out vol);
            candles.Add(new PriceCandle(o, h, l, c, vol));
        }

        return candles;
    }

    private static async Task<IReadOnlyList<PriceCandle>> TryKuCoinCandlesAsync(
        string symbol, string type, int seconds, int limit, CancellationToken ct)
    {
        try
        {
            var end = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var start = end - (long)seconds * limit;
            var url = $"https://api.kucoin.com/api/v1/market/candles?type={type}&symbol={KuCoinBase(symbol)}-USDT&startAt={start}&endAt={end}";
            using var res = await Http.GetAsync(url, ct);
            if (!res.IsSuccessStatusCode) return [];
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return doc.RootElement.TryGetProperty("data", out var data) ? ParseKuCoinCandles(data) : [];
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            return [];
        }
    }

    /// <summary>KuCoin candles: [time, open, CLOSE, HIGH, LOW, volume, turnover], newest first.</summary>
    public static IReadOnlyList<PriceCandle> ParseKuCoinCandles(JsonElement data)
    {
        var candles = new List<PriceCandle>();
        if (data.ValueKind != JsonValueKind.Array) return candles;
        foreach (var k in data.EnumerateArray())
        {
            if (k.ValueKind != JsonValueKind.Array || k.GetArrayLength() < 5) continue;
            if (!D(k[1], out var o) || !D(k[2], out var c) || !D(k[3], out var h) || !D(k[4], out var l)) continue;
            double vol = 0;
            if (k.GetArrayLength() > 6) D(k[6], out vol);
            candles.Add(new PriceCandle(o, h, l, c, vol));
        }

        candles.Reverse();
        return candles;
    }

    private static async Task<IReadOnlyList<PriceCandle>> TryBybitCandlesAsync(
        string pair, string interval, int limit, CancellationToken ct)
    {
        try
        {
            var url = $"https://api.bybit.com/v5/market/kline?category=spot&symbol={Uri.EscapeDataString(pair)}&interval={interval}&limit={limit}";
            using var res = await Http.GetAsync(url, ct);
            if (!res.IsSuccessStatusCode) return [];
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return doc.RootElement.TryGetProperty("result", out var result) && result.TryGetProperty("list", out var list)
                ? ParseBybitCandles(list)
                : [];
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            return [];
        }
    }

    /// <summary>Bybit klines: [start, open, high, low, close, volume, turnover], newest first.</summary>
    public static IReadOnlyList<PriceCandle> ParseBybitCandles(JsonElement list)
    {
        var candles = new List<PriceCandle>();
        if (list.ValueKind != JsonValueKind.Array) return candles;
        foreach (var k in list.EnumerateArray())
        {
            if (k.ValueKind != JsonValueKind.Array || k.GetArrayLength() < 5) continue;
            if (!D(k[1], out var o) || !D(k[2], out var h) || !D(k[3], out var l) || !D(k[4], out var c)) continue;
            double vol = 0;
            if (k.GetArrayLength() > 6) D(k[6], out vol);
            candles.Add(new PriceCandle(o, h, l, c, vol));
        }

        candles.Reverse();
        return candles;
    }

    private static bool D(JsonElement e, out double value)
    {
        value = 0;
        return e.ValueKind == JsonValueKind.String
            ? double.TryParse(e.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value)
            : e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out value);
    }

    private async Task<IReadOnlyList<double>> GetGeckoSeriesAsync(
        string symbol, string days, CancellationToken cancellationToken)
    {
        var id = CoinIds.GetValueOrDefault(symbol.ToUpperInvariant());
        if (id is null) return Array.Empty<double>();

        try
        {
            var url = $"https://api.coingecko.com/api/v3/coins/{id}/market_chart?vs_currency=usd&days={days}";
            using var res = await Http.GetAsync(url, cancellationToken);
            if (!res.IsSuccessStatusCode) return Array.Empty<double>();

            using var doc = await JsonDocument.ParseAsync(
                await res.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            if (!doc.RootElement.TryGetProperty("prices", out var prices)) return Array.Empty<double>();

            var series = new List<double>();
            foreach (var point in prices.EnumerateArray())
            {
                if (point.GetArrayLength() >= 2) series.Add(point[1].GetDouble());
            }

            return series;
        }
        catch
        {
            return Array.Empty<double>();
        }
    }

    /// <summary>
    /// 7-day USD price series for one coin (CoinGecko market_chart). Returns an empty list on any
    /// failure so the caller can just show "no chart data" rather than crash.
    /// </summary>
    public async Task<IReadOnlyList<double>> GetSparklineAsync(
        string symbol,
        CancellationToken cancellationToken = default)
    {
        var id = CoinIds.GetValueOrDefault(symbol.ToUpperInvariant());
        if (id is null) return Array.Empty<double>();

        try
        {
            var url =
                $"https://api.coingecko.com/api/v3/coins/{id}/market_chart?vs_currency=usd&days=7&interval=daily";
            using var res = await Http.GetAsync(url, cancellationToken);
            if (!res.IsSuccessStatusCode) return Array.Empty<double>();

            using var doc = await JsonDocument.ParseAsync(
                await res.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            if (!doc.RootElement.TryGetProperty("prices", out var prices)) return Array.Empty<double>();

            var series = new List<double>();
            foreach (var point in prices.EnumerateArray())
            {
                // Each entry is [timestampMs, price].
                if (point.GetArrayLength() >= 2)
                {
                    series.Add(point[1].GetDouble());
                }
            }

            return series;
        }
        catch
        {
            return Array.Empty<double>();
        }
    }

    public async Task<IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)>> GetUsdPricesAsync(
        IEnumerable<string> symbols,
        CancellationToken cancellationToken = default)
    {
        var list = symbols.Select(s => s.ToUpperInvariant()).Distinct().ToList();
        if (list.Count == 0)
        {
            return new Dictionary<string, (decimal, decimal)>();
        }

        // Binance first: it is far less rate-limited than CoinGecko's free tier (which frequently 429s),
        // and covers most coins. CoinGecko then fills only what Binance lacks (XMR, CRO, …). Merging the
        // two — rather than falling back all-or-nothing — is why every listed coin actually gets a price.
        var map = new Dictionary<string, (decimal Usd, decimal Change24h)>(
            await TryBinanceAsync(list, cancellationToken), StringComparer.OrdinalIgnoreCase);

        // Binance refuses many Tor exits outright (403) and some countries. KuCoin answers every coin
        // in one request (it learns nothing about which ones you hold), so it fills the gap first.
        var missing = list.Where(s => !map.ContainsKey(s)).ToList();
        if (missing.Count > 0)
        {
            foreach (var kv in await TryKuCoinAsync(missing, cancellationToken))
                map[kv.Key] = kv.Value;
        }

        missing = list.Where(s => !map.ContainsKey(s)).ToList();
        if (missing.Count > 0)
        {
            foreach (var kv in await TryCoinGeckoAsync(missing, cancellationToken))
                map[kv.Key] = kv.Value;
        }

        // Whatever is still unpriced (a source may be rate-limited), one
        // Bybit ticker each — a handful of requests at most.
        missing = list.Where(s => !map.ContainsKey(s) && BinancePairs.ContainsKey(s)).ToList();
        if (missing.Count > 0 && missing.Count <= 6)
        {
            foreach (var kv in await TryBybitAsync(missing, cancellationToken))
                map[kv.Key] = kv.Value;
        }

        // Stablecoins that still have no quote (e.g. USDT has no Binance USDT pair and CoinGecko was
        // rate-limited) sit at ~$1 rather than showing nothing.
        foreach (var stable in new[] { "USDT", "USDC", "DAI", "TUSD", "USDD" })
            if (list.Contains(stable) && !map.ContainsKey(stable))
                map[stable] = (1m, 0m);

        return map;
    }

    /// <summary>
    /// Every USD → fiat rate (EUR, UAH, CNY, …) in one answer, keyless via open.er-api.com — or null when
    /// it could not be read.
    ///
    /// Null, never 1: the old single-rate call answered a failure with 1.0, and the wallet then drew dollar
    /// figures under the chosen currency's symbol — 104 USDT shown as "¥104,32". The caller keeps what it
    /// had, or shows dollars as dollars, and asks again.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, decimal>?> GetFiatRatesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var res = await Http.GetAsync("https://open.er-api.com/v6/latest/USD", cancellationToken);
            if (!res.IsSuccessStatusCode) return null;
            return ParseFiatRates(await res.Content.ReadAsStringAsync(cancellationToken));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The "rates" object of an open.er-api.com answer: code → units per US dollar, positive
    /// values only. Null when the answer holds none.</summary>
    public static IReadOnlyDictionary<string, decimal>? ParseFiatRates(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("rates", out var rates) || rates.ValueKind != JsonValueKind.Object)
                return null;
            var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in rates.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDecimal(out var rate) && rate > 0m)
                    map[p.Name.ToUpperInvariant()] = rate;
            }
            map["USD"] = 1m;
            return map.Count > 1 ? map : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<Dictionary<string, (decimal, decimal)>> TryCoinGeckoAsync(
        List<string> list,
        CancellationToken ct)
    {
        var empty = new Dictionary<string, (decimal, decimal)>(StringComparer.OrdinalIgnoreCase);
        var ids = list.Select(s => CoinIds.GetValueOrDefault(s)).Where(id => id is not null).Distinct();
        var idParam = string.Join(",", ids!);
        if (string.IsNullOrEmpty(idParam)) return empty;

        try
        {
            var url =
                $"https://api.coingecko.com/api/v3/simple/price?ids={idParam}&vs_currencies=usd&include_24hr_change=true";
            using var res = await Http.GetAsync(url, ct);
            if (!res.IsSuccessStatusCode) return empty;

            using var doc = await JsonDocument.ParseAsync(
                await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var byId = CoinIds.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.OrdinalIgnoreCase);
            var map = new Dictionary<string, (decimal, decimal)>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!byId.TryGetValue(prop.Name, out var symbol)) continue;
                var usd = prop.Value.TryGetProperty("usd", out var u) ? u.GetDecimal() : 0m;
                var ch = prop.Value.TryGetProperty("usd_24h_change", out var c) ? c.GetDecimal() : 0m;
                map[symbol] = (usd, ch);
            }

            return map;
        }
        catch
        {
            return empty;
        }
    }

    /// <summary>KuCoin's every-pair ticker (one request, ~100 KB), read for the USDT pairs asked about.
    /// changeRate is a fraction; the wallet shows percent.</summary>
    private static async Task<Dictionary<string, (decimal, decimal)>> TryKuCoinAsync(
        List<string> list,
        CancellationToken ct)
    {
        var map = new Dictionary<string, (decimal, decimal)>(StringComparer.OrdinalIgnoreCase);
        var wanted = list.Where(s => !s.Equals("USDT", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(s => $"{KuCoinBase(s)}-USDT", s => s, StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0) return map;

        try
        {
            using var res = await Http.GetAsync("https://api.kucoin.com/api/v1/market/allTickers", ct);
            if (!res.IsSuccessStatusCode) return map;
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (!doc.RootElement.TryGetProperty("data", out var data) || !data.TryGetProperty("ticker", out var tickers))
                return map;

            foreach (var t in tickers.EnumerateArray())
            {
                var pair = t.TryGetProperty("symbol", out var s) ? s.GetString() : null;
                if (pair is null || !wanted.TryGetValue(pair, out var symbol)) continue;
                if (!TryDec(t, "last", out var last) || last <= 0) continue;
                TryDec(t, "changeRate", out var rate);
                map[symbol] = (last, rate * 100m);
            }
        }
        catch
        {
            // The next source fills what is still missing.
        }

        return map;
    }

    /// <summary>KuCoin's ticker for a coin where it differs from the wallet's.</summary>
    private static string KuCoinBase(string symbol) => symbol.ToUpperInvariant() switch
    {
        "MATIC" => "POL",
        "TON" => "GRAM",
        _ => symbol.ToUpperInvariant(),
    };

    /// <summary>One Bybit spot ticker per coin; price24hPcnt is a fraction.</summary>
    private static async Task<Dictionary<string, (decimal, decimal)>> TryBybitAsync(
        List<string> list,
        CancellationToken ct)
    {
        var map = new Dictionary<string, (decimal, decimal)>(StringComparer.OrdinalIgnoreCase);
        foreach (var symbol in list)
        {
            if (!BinancePairs.TryGetValue(symbol, out var pair)) continue;
            try
            {
                using var res = await Http.GetAsync(
                    $"https://api.bybit.com/v5/market/tickers?category=spot&symbol={Uri.EscapeDataString(pair)}", ct);
                if (!res.IsSuccessStatusCode) continue;
                using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                if (!doc.RootElement.TryGetProperty("result", out var result) ||
                    !result.TryGetProperty("list", out var rows)) continue;
                foreach (var row in rows.EnumerateArray())
                {
                    if (!TryDec(row, "lastPrice", out var last) || last <= 0) continue;
                    TryDec(row, "price24hPcnt", out var pct);
                    map[symbol] = (last, pct * 100m);
                    break;
                }
            }
            catch
            {
                // Leave it unpriced; the row says so.
            }
        }

        return map;
    }

    private static bool TryDec(JsonElement e, string name, out decimal value)
    {
        value = 0m;
        return e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String &&
               decimal.TryParse(p.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value);
    }

    private static async Task<Dictionary<string, (decimal, decimal)>> TryBinanceAsync(
        List<string> list,
        CancellationToken ct)
    {
        var map = new Dictionary<string, (decimal, decimal)>(StringComparer.OrdinalIgnoreCase);
        var pairs = list
            .Select(s => (Symbol: s, Pair: BinancePairs.GetValueOrDefault(s)))
            .Where(x => x.Pair is not null)
            .ToList();
        if (pairs.Count == 0) return map;

        try
        {
            var quoted = string.Join(",", pairs.Select(p => $"\"{p.Pair}\""));
            var url = "https://api.binance.com/api/v3/ticker/24hr?symbols=" +
                      Uri.EscapeDataString("[" + quoted + "]");

            using var res = await Http.GetAsync(url, ct);
            if (!res.IsSuccessStatusCode) return map;

            using var doc = await JsonDocument.ParseAsync(
                await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var byPair = pairs.ToDictionary(p => p.Pair!, p => p.Symbol, StringComparer.OrdinalIgnoreCase);
            return ParseBinanceTickers(doc.RootElement, byPair, DateTimeOffset.UtcNow);
        }
        catch
        {
            return map;
        }
    }

    /// <summary>
    /// Binance's 24-hour tickers, by the wallet's symbols. A pair Binance has closed is not a price: a row with no
    /// price, or whose 24 hours ended more than an hour ago, is left for the next source.
    /// </summary>
    public static Dictionary<string, (decimal Usd, decimal Change24h)> ParseBinanceTickers(
        JsonElement root, IReadOnlyDictionary<string, string> byPair, DateTimeOffset now)
    {
        var map = new Dictionary<string, (decimal, decimal)>(StringComparer.OrdinalIgnoreCase);
        if (root.ValueKind != JsonValueKind.Array) return map;
        foreach (var row in root.EnumerateArray())
        {
            if (!row.TryGetProperty("symbol", out var name) || name.GetString() is not { } pair ||
                !byPair.TryGetValue(pair, out var symbol)) continue;
            if (!TryDec(row, "lastPrice", out var price) || price <= 0 ||
                !TryDec(row, "priceChangePercent", out var change)) continue;
            if (!row.TryGetProperty("closeTime", out var closed) || !closed.TryGetInt64(out var ms) ||
                now - DateTimeOffset.FromUnixTimeMilliseconds(ms) > TimeSpan.FromHours(1)) continue;
            map[symbol] = (price, change);
        }
        return map;
    }
}

/// <summary>
/// Addresses the user watches (linked from other wallets or explorers) — often their own cold storage,
/// which makes the list worth as much to a thief as a balance.
///
/// Sealed per wallet and secret (<see cref="WalletDataKey"/>), so it belongs to the wallet it was made in:
/// the decoy behind the duress password used to show the real wallet's list. The single plain-text list
/// an earlier version kept (<c>watch-addresses.json</c>) is deleted unread (<see cref="LegacyRecords"/>):
/// nothing can tell which of the wallets behind one entry it belonged to.
/// </summary>
public sealed class WatchAddressStore
{
    private const string Domain = "phobia-watched-addresses-v1";

    private readonly string _folder;
    private readonly string _legacyPath;

    public WatchAddressStore(string? folder = null, string? legacyPath = null)
    {
        _folder = folder ?? WatchedFolder;
        _legacyPath = legacyPath ?? AppPaths.WatchAddressesFile;
    }

    /// <summary>Where each wallet's sealed list lives.</summary>
    public static string WatchedFolder => Path.Combine(AppPaths.DataRoot, "watched");

    public Task<IReadOnlyList<WatchAddress>> LoadAsync(WalletDataKey key, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var path = Path.Combine(_folder, key.FileName);
        if (File.Exists(path))
            return Task.FromResult<IReadOnlyList<WatchAddress>>(key.Read<List<WatchAddress>>(path, Domain) ?? []);
        LegacyRecords.DiscardFile(_legacyPath);
        return Task.FromResult<IReadOnlyList<WatchAddress>>([]);
    }

    public Task SaveAsync(WalletDataKey key, IEnumerable<WatchAddress> rows, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(_folder);
        key.Write(Path.Combine(_folder, key.FileName), rows.ToList(), Domain);
        return Task.CompletedTask;
    }
}

public sealed record WatchAddress(string Chain, string Address, string Label);
