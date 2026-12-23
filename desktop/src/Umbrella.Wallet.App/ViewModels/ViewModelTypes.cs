using Avalonia.Controls;
using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QRCoder;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Seed;
using Umbrella.Wallet.Core.Utxo;
using Umbrella.Wallet.Infrastructure;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.App.ViewModels;

// View-model model types (records + small display/helper classes) extracted verbatim from
// MainViewModel.cs to shrink that monolith. Same namespace and assembly, so nothing else changes;
// no behaviour change (roadmap §8).
/// <summary>One slice of the portfolio-overview breakdown: an asset, its share, value and colour.</summary>
public sealed record PortfolioSlice(string Symbol, double Percent, double Value, Avalonia.Media.IBrush Brush)
{
    public string PercentLabel => $"{Percent:0.#}%";
    public string ValueLabel => Fx.Money(Value);
    /// <summary>Segment width for a fixed 232 px stacked bar (min 3 px so a tiny slice stays visible).</summary>
    public double BarWidth => System.Math.Max(3, Percent / 100.0 * 232.0);
}

/// <summary>A stakeable coin: symbol, name, typical (approximate) reward and how staking is done.</summary>
public sealed record StakingOption(string Symbol, string Name, string Apr, string Method);

/// <summary>A coin on/off toggle for restricting which coins a wallet shows.</summary>
public sealed record CoinToggle(string Symbol, string Name, bool Enabled)
{
    public string BadgeColor => CoinBadge.Color(Symbol);
    public string BadgeGlyph => CoinGlyphs.For(Symbol);
    public Bitmap? BadgeLogo => CoinBadge.Logo(Symbol);
    public bool HasBadgeLogo => CoinBadge.HasLogo(Symbol);
    /// <summary>The disc behind the coin mark: transparent when we have a real round logo (it is
    /// already a complete brand icon), else the brand colour behind the letter-glyph fallback.</summary>
    public string BadgeBg => HasBadgeLogo ? "Transparent" : BadgeColor;
}

/// <summary>A staking row personalised to the user's holdings.</summary>
public sealed record StakingRowViewModel(
    string Symbol, string Name, string Apr, string Method, string HoldLabel, bool HasHolding)
{
    public string BadgeColor => CoinBadge.Color(Symbol);
    public string BadgeGlyph => CoinGlyphs.For(Symbol);
    public Bitmap? BadgeLogo => CoinBadge.Logo(Symbol);
    public bool HasBadgeLogo => CoinBadge.HasLogo(Symbol);
    /// <summary>The disc behind the coin mark: transparent when we have a real round logo (it is
    /// already a complete brand icon), else the brand colour behind the letter-glyph fallback.</summary>
    public string BadgeBg => HasBadgeLogo ? "Transparent" : BadgeColor;
}

public sealed record WalletAccountViewModel(
    string Symbol,
    string Name,
    string SupportStatus,
    string Address,
    string Derivation,
    double Price,
    double Amount,
    string Chain,
    double Change24h,
    /// <summary>True when this row is an unsolicited airdrop token rather than an asset the user
    /// chose to hold — see <see cref="Umbrella.Wallet.Core.Safety.SpamTokenInspector"/>. The row is
    /// kept, never deleted; Holdings simply folds it away behind a count the user can open.</summary>
    bool IsSuspectedSpam = false,
    /// <summary>
    /// How much the wallet knows about <see cref="Amount"/>. A freshly derived account starts
    /// <see cref="BalanceRead.Unknown"/> — zero is what it holds in the absence of an answer, not
    /// what the chain said — and only a successful read promotes it (roadmap P0.6).
    /// </summary>
    BalanceRead Balance = BalanceRead.Unknown,
    /// <summary>The token's contract address, for a token row; empty for a native coin. A ticker does
    /// not identify a token — two contracts can call themselves USDC — so the send path routes on
    /// this, never on the symbol (roadmap N.1).</summary>
    string Contract = "",
    /// <summary>The token's decimals as its own contract reports them. Sending with the wrong value
    /// is wrong by powers of ten, so a row whose decimals were never read stays at -1 and the send
    /// path refuses rather than assuming 18.</summary>
    int TokenDecimals = -1,
    /// <summary>For a jetton: the sender's OWN jetton-wallet contract, which is where a transfer
    /// message is addressed. <see cref="Contract"/> holds the master, which identifies the token and
    /// cannot receive one (roadmap N.3).</summary>
    string TokenWallet = "",
    /// <summary>Why an unread balance is unread, when the wallet knows better than "the server did not
    /// answer" — the Monero service being off is not a server failing.</summary>
    string UnreadNote = "")
{
    /// <summary>When <see cref="Amount"/> was last read from its source; null when it never was, or was
    /// saved before the wallet kept the time. A failed read leaves it, so the row can say how old its
    /// figure is. A row built from a reading carries the time it was built.</summary>
    public DateTimeOffset? LastReadAt { get; init; } = Balance == BalanceRead.Live ? DateTimeOffset.UtcNow : null;

    /// <summary>This row after a read, with <see cref="BalanceReadout"/>'s verdict on it. Only a live
    /// verdict moves the time.</summary>
    public WalletAccountViewModel Reading(double amount, BalanceRead state) => this with
    {
        Amount = amount,
        Balance = state,
        LastReadAt = state == BalanceRead.Live ? DateTimeOffset.UtcNow : LastReadAt,
    };

    /// <summary>The amount as the row may honestly state it: a dash while nothing has been read.</summary>
    public string AmountLabel => BalanceReadout.AmountText(Amount, Balance, Symbol);

    /// <summary>True when this row has no reading at all, so the UI can say so instead of showing 0.</summary>
    public bool IsBalanceUnknown => Balance == BalanceRead.Unknown;

    /// <summary>True when the number on screen is the last known one rather than a current one.</summary>
    public bool IsBalanceStale => Balance == BalanceRead.Cached;

    /// <summary>True for a token row the wallet knows enough about to spend: a contract and the
    /// decimals that contract reports.</summary>
    public bool IsSpendableToken => Contract.Length > 0 && TokenDecimals >= 0;

    /// <summary>A jetton can only be sent when the wallet also knows which jetton-wallet contract
    /// holds it — the master cannot receive a transfer.</summary>
    public bool IsSpendableJetton => IsSpendableToken && TokenWallet.Length > 0;

    /// <summary>Colour hint for the Receive list so status reads at a glance.</summary>
    public string StatusColor => SupportStatus switch
    {
        "Ready" => Theming.OkHex,        // green — real address, balance tracked
        "Receive only" => Theming.InfoHex, // blue-green — real address, no balance sync (Monero)
        "Watch" => Theming.InfoHex,       // blue — external watch-only
        _ => Theming.MutedHex,               // muted — adapter pending
    };

    public bool IsReady => SupportStatus is "Ready" or "Watch" or "Receive only";
    /// <summary>The status in the reader's language. SupportStatus itself stays an English token: code
    /// compares against it.</summary>
    public string StatusLabel => SupportStatus switch
    {
        "Ready" => Loc.Instance["support.ready"],
        "Receive only" => Loc.Instance["support.receiveOnly"],
        "Watch" => Loc.Instance["support.watch"],
        "Planned" => Loc.Instance["support.notReady"],
        _ => SupportStatus,
    };

    /// <summary>
    /// Which chain this address actually lives on. Sending a coin over the wrong network is one
    /// of the most common ways people lose funds, so every row states it explicitly.
    /// </summary>
    public string NetworkLabel => CoinNetworks.For(Symbol, Chain);

    /// <summary>Coin badge (brand-coloured disc + glyph), matching Holdings/Market.</summary>
    public string BadgeColor => CoinBadge.Color(Symbol);
    public string BadgeGlyph => CoinGlyphs.For(Symbol);
    public Bitmap? BadgeLogo => CoinBadge.Logo(Symbol);
    public bool HasBadgeLogo => CoinBadge.HasLogo(Symbol);
    /// <summary>The disc behind the coin mark: transparent when we have a real round logo (it is
    /// already a complete brand icon), else the brand colour behind the letter-glyph fallback.</summary>
    public string BadgeBg => HasBadgeLogo ? "Transparent" : BadgeColor;
}

/// <summary>
/// Single source of truth for the human-readable network behind a ticker, so Holdings, Receive
/// and the pickers can never disagree about which chain a coin is on.
/// </summary>
public static class CoinNetworks
{
    /// <summary>
    /// The network line under a coin, translated. It sits on the Receive screen, where sending on the
    /// wrong network is the most common way people lose funds — so it has to be readable in the
    /// user's own language. The chain names and the standards (BIP84, ERC-20, TRC-20, SPL) stay as
    /// they are: those are identifiers the user matches against an exchange’s withdrawal screen.
    /// </summary>
    public static string For(string symbol, string fallback)
    {
        var key = "net." + symbol.ToUpperInvariant();
        var value = Umbrella.Wallet.App.Loc.Instance[key];
        // Loc echoes the key back when nothing matches — the "coin we have no line for" case.
        return value == key ? fallback : value;
    }
}

/// <summary>One candlestick, pre-computed to pixel coordinates: the container sits at (ItemX,ItemY)
/// with size W×H; inside, the wick is a thin bar at WickLocalX and the body starts at BodyLocalY.</summary>
public sealed record CandleVm(
    double ItemX, double ItemY, double W, double H,
    double WickLocalX, double BodyLocalY, double BodyH, string Color);

/// <summary>One volume bar under the price chart: a rectangle placed by Canvas.Left/Top.</summary>
public sealed record VolumeBarVm(double X, double Y, double W, double H, string Color);

/// <summary>
/// One line in the Security Center: a protection, what it is doing right now, and (when the answer is
/// "nothing") where to go and switch it on. Every field is derived from real wallet state — this
/// screen is a mirror, never a reassurance.
/// </summary>
public sealed record SecurityCheckVm(
    string Glyph,
    string Title,
    string Detail,
    string StateLabel,
    string StateColor,
    bool IsGood,
    string ActionLabel = "",
    string ActionTarget = "");

/// <summary>One row of the Send review's Privacy Radar: a glyph, a short title, the plain-language
/// explanation, and an accent colour (green for a strength, amber/red for a leak).</summary>
public sealed record SendPrivacyFindingVm(string Glyph, string Title, string Detail, string Color);

/// <summary>One row in the Ctrl+K command palette: a glyph, a label, a hint, and a target the
/// view model resolves (a section name, "lock", or "coin:SYMBOL").</summary>
/// <summary>
/// One row in the Ctrl+K command palette. An observable object rather than a record because the row
/// has to light up as the user walks the list with ↑/↓ — the keyboard selection is what makes the
/// palette usable without the mouse.
/// </summary>
public sealed partial class PaletteCommand : ObservableObject
{
    public PaletteCommand(string glyph, string label, string hint, string target)
    {
        Glyph = glyph;
        Label = label;
        Hint = hint;
        Target = target;
    }

    public string Glyph { get; }
    public string Label { get; }
    public string Hint { get; }
    public string Target { get; }

    /// <summary>True while this row is the keyboard-highlighted one (Enter runs it).</summary>
    [ObservableProperty] private bool _isSelected;
}

/// <summary>
/// One spendable coin (UTXO) on the coin-control panel, with a checkbox the user ticks to decide
/// whether it may fund the current send. Wraps the underlying <see cref="OwnedUtxo"/> so the send
/// path can re-match the exact coins the user picked by (TxId, Vout) — coin control never lets the
/// planner reach a coin the user didn't select (roadmap §3.4, privacy: don't link identities).
/// </summary>
public sealed partial class CoinControlUtxoVm : ObservableObject
{
    public CoinControlUtxoVm(OwnedUtxo utxo, string symbol, bool selected)
    {
        Utxo = utxo;
        _isSelected = selected;
        Amount = $"{utxo.ValueSat / 100_000_000m:0.########} {symbol}";
        // Which address this coin sits on is the whole point of coin control: a change (internal)
        // output is already unlinked; a receive (external) output ties to whoever you gave it to.
        Kind = utxo.Path.Change == 1 ? "change" : "receive";
        var a = utxo.Address ?? string.Empty;
        AddressShort = a.Length > 16 ? $"{a[..8]}…{a[^6..]}" : a;
        FullAddress = a;
        Status = utxo.Confirmed ? "confirmed" : "pending";
        IsPending = !utxo.Confirmed;
    }

    public OwnedUtxo Utxo { get; }
    public string TxId => Utxo.TxId;
    public int Vout => Utxo.Vout;
    public long ValueSat => Utxo.ValueSat;
    public bool Confirmed => Utxo.Confirmed;

    [ObservableProperty] private bool _isSelected;

    public string Amount { get; }
    public string Kind { get; }
    public string AddressShort { get; }
    public string FullAddress { get; }
    public string Status { get; }
    public bool IsPending { get; }
}

/// <summary>One row in the P2P & DEX directory — a self-custody venue the user opens externally.</summary>
public sealed record P2pVenue(
    string Name, string Kind, string Custody, string Description, string Url, string Tag, string Accent)
{
    // The catalogue is written in English; these are what the Buy and P2P pages show, in the wallet's
    // language ("venue.kind.<kind>", "venue.custody.<custody>", "venue.desc.<tag>"), the English as written
    // when a line has no translation. They were shown as written — English inside a Ukrainian wallet.
    public string KindLabel => Translate("venue.kind." + Slug(Kind), Kind);
    public string CustodyLabel => Translate("venue.custody." + Slug(Custody), Custody);
    public string DescriptionLabel => Translate("venue.desc." + Tag.ToLowerInvariant(), Description);

    private static string Translate(string key, string english)
    {
        var text = Umbrella.Wallet.App.Loc.Instance[key];
        return text == key ? english : text;
    }

    private static string Slug(string text) => new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}

/// <summary>A searchable Settings entry: a label, the pane it lives in, and hidden keywords.</summary>
/// <summary>One thing Settings search can find: the string that titles it, its pane, every string the
/// card shows, and words people type for it that the card does not say.</summary>
public sealed record SettingsShortcut(string TitleKey, string Tab, IReadOnlyList<string> Keys, string Keywords)
{
    /// <summary>The title in the wallet's language. Card headings are written in capitals; a result reads
    /// as a sentence, with the acronyms kept.</summary>
    public string Label => SentenceCase(Umbrella.Wallet.App.Loc.Instance[TitleKey]);

    /// <summary>The string that names the pane on its tab.</summary>
    public string TabKey => Tab switch
    {
        "Wallets" => "settings.tabWallets",
        "Security" => "settings.security",
        "Privacy" => "settings.privacy",
        "Backup" => "settings.backup",
        "Guide" => "settings.guide",
        "Danger" => "settings.danger",
        _ => "settings.appearance",
    };

    public string TabLabel => Umbrella.Wallet.App.Loc.Instance[TabKey];

    private static readonly HashSet<string> Acronyms = new(StringComparer.Ordinal)
    {
        "IP", "IPV4", "IPV6", "SOCKS5", "PSBT", "QR", "API", "XMR", "BTC", "ETH", "RPC", "KYC", "PIN", "URL",
        "HD", "UTXO", "NFT", "ID", "EVM", "USD", "SHA256", "PGP", "GPG", "CSV", "PDF",
    };

    public static string SentenceCase(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Any(char.IsLower)) return text;
        var words = text.Split(' ');
        for (var i = 0; i < words.Length; i++)
        {
            var bare = new string(words[i].Where(char.IsLetterOrDigit).ToArray());
            if (Acronyms.Contains(bare)) continue;
            words[i] = bare == "TOR" ? words[i].Replace("TOR", "Tor") : words[i].ToLowerInvariant();
        }
        var joined = string.Join(' ', words);
        var first = joined.IndexOf(joined.FirstOrDefault(char.IsLetter));
        return first < 0 ? joined : joined[..first] + char.ToUpperInvariant(joined[first]) + joined[(first + 1)..];
    }
}

/// <summary>One wallet in the multi-wallet switcher.</summary>
public sealed record WalletListItemViewModel(
    string Id, string Label, bool IsActive, bool IsLegacy, string? Color = null, string? TotalLabel = null,
    bool RemoveArmed = false)
{
    /// <summary>"Remove", or — after the first press — "Confirm removal", for a few seconds.</summary>
    public string RemoveLabel => Umbrella.Wallet.App.Loc.Instance[RemoveArmed ? "wallets.removeConfirm" : "settings.walletRemove"];

    /// <summary>The wallet's balance in the switcher, when that option is on.</summary>
    public bool HasTotal => !string.IsNullOrEmpty(TotalLabel);

    public string Badge => IsLegacy ? "MAIN" : Label.Length > 0 ? Label[..1].ToUpperInvariant() : "W";
    public string StatusLabel => IsActive
        ? Umbrella.Wallet.App.Loc.Instance["settings.walletActive"]
        : Umbrella.Wallet.App.Loc.Instance["settings.walletLocked"];
    public bool CanRemove => !IsActive; // the active wallet (and the Main seed file) are protected

    /// <summary>Optional colour tag as a brush (null when untagged), for a dot in the list.</summary>
    public bool HasColor => !string.IsNullOrWhiteSpace(Color);
    public Avalonia.Media.IBrush? ColorBrush =>
        HasColor ? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(Color!)) : null;
}

/// <summary>Which coins are tokens — contracts on another blockchain — and not a blockchain's own coin.</summary>
public static class CoinKinds
{
    private static readonly HashSet<string> Tokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "USDT", "USDC", "DAI", "LINK", "UNI", "WBTC", "SHIB", "PEPE", "AAVE",
    };

    public static bool IsToken(string symbol) => Tokens.Contains(symbol);
}

/// <summary>A wallet taken out of the list whose vault is still on this device.</summary>
public sealed record RemovedWalletRow(string Key, string Label, string When);

/// <summary>A network chip (Receive's "which network"), lit when chosen.</summary>
public sealed record NetworkChip(string Name, bool IsActive);

/// <summary>One network a coin is held on, on the coin's own page.</summary>
public sealed record AssetNetworkRow(string Network, string Amount, string Value);

public sealed record HoldingRowViewModel(
    string Symbol,
    string Name,
    string Chain,
    double Price,
    double Amount,
    double Value,
    double Change24h,
    string Address,
    string SupportStatus,
    /// <summary>What the wallet knows about this amount — see <see cref="BalanceRead"/> (P0.6).
    /// Defaults to <see cref="BalanceRead.Live"/> so a row built from a real reading reads normally;
    /// the account list passes its own state through.</summary>
    BalanceRead Balance = BalanceRead.Live,
    /// <summary>Why an unread balance is unread, when that is known (see WalletAccountViewModel).</summary>
    string UnreadNote = "")
{
    /// <summary>The networks this coin is held on, when it is held on more than one ("TRON · Polygon").</summary>
    public string? Networks { get; init; }

    public bool HasNetworks => !string.IsNullOrEmpty(Networks);

    /// <summary>Under the coin's name: the ticker, and the networks when there are several.</summary>
    public string SymbolLine => HasNetworks ? $"{Symbol} · {Networks}" : Symbol;

    public string PriceLabel => Fx.Price(Price);
    public string AmountLabel => BalanceReadout.AmountText(Amount, Balance, Symbol);
    public string ValueLabel => Balance == BalanceRead.Unknown ? "—" : Fx.Money(Value);

    /// <summary>No reading at all: the row says so rather than showing a confident zero.</summary>
    public bool IsBalanceUnknown => Balance == BalanceRead.Unknown;

    /// <summary>A number from the last successful read, not from now.</summary>
    public bool IsBalanceStale => Balance == BalanceRead.Cached;

    /// <summary>For a stale amount (<see cref="IsBalanceStale"/>), when it was last read: the oldest of
    /// its stale networks for a coin held on several. Null for a current or unread amount, or when the
    /// time was never kept.</summary>
    public DateTimeOffset? LastReadAt { get; init; }

    /// <summary><see cref="LastReadAt"/> as a row shows it: the time today, the day as well before that.</summary>
    public string LastReadLabel => LastReadAt?.ToLocalTime() is { } at
        ? at.ToString(at.Date == DateTime.Today ? "HH:mm" : "d MMM, HH:mm", Fx.Culture)
        : string.Empty;

    /// <summary>The short note under an unread or stale amount, in the user's language.</summary>
    public string BalanceNote => Balance switch
    {
        BalanceRead.Unknown when UnreadNote.Length > 0 => UnreadNote,
        BalanceRead.Unknown => Loc.Instance["balance.unavailable"],
        BalanceRead.Cached when LastReadAt is not null => string.Format(Loc.Instance["balance.staleAt"], LastReadLabel),
        BalanceRead.Cached => Loc.Instance["balance.stale"],
        _ => string.Empty,
    };
    public string ChangeLabel =>
        $"{(Change24h > 0 ? "▲" : Change24h < 0 ? "▼" : "·")} {Math.Abs(Change24h):0.00}%";
    public string ChangeColor =>
        Change24h > 0 ? Theming.OkHex : Change24h < 0 ? Theming.DangerHex : Theming.MutedHex;

    /// <summary>The coin's price line over the market window, drawn in the row (from the market list).</summary>
    public System.Collections.Generic.List<Avalonia.Point> Spark { get; init; } = new();

    public bool HasSpark => Spark.Count > 1;

    /// <summary>The chain this holding sits on — shown under the coin name.</summary>
    public string NetworkLabel => CoinNetworks.For(Symbol, Chain);

    /// <summary>Each coin's own brand colour, so the token badges read at a glance instead of
    /// being ten identical grey discs. Falls back to the app violet for anything unmapped.</summary>
    public string BadgeColor => Symbol.ToUpperInvariant() switch
    {
        "BTC" => "#F7931A",
        "ETH" => "#627EEA",
        "LTC" => "#4C6FB1",
        "DOGE" => "#C2A633",
        "TRX" => "#EF0027",
        "SOL" => "#14A87A",
        "TON" => "#0098EA",
        "ADA" => "#2A5ED9",
        "XMR" => "#F26822",
        "USDT" => "#26A17B",
        _ => "#4B5563",
    };

    /// <summary>No glow: the icons are flat, like the rest of the house style. Typed as
    /// <see cref="Avalonia.Media.BoxShadows"/> because that is what the badge binds.</summary>
    public Avalonia.Media.BoxShadows BadgeShadow => default;

    /// <summary>A single recognizable mark for each coin, replacing the 3-letter ticker on the badge.
    /// Uses each coin's own currency/symbol glyph where one exists (rendered in a symbol-capable
    /// font); anything unmapped falls back to its initial.</summary>
    public string BadgeGlyph => CoinGlyphs.For(Symbol);
    public Bitmap? BadgeLogo => CoinBadge.Logo(Symbol);
    public bool HasBadgeLogo => CoinBadge.HasLogo(Symbol);
    /// <summary>The disc behind the coin mark: transparent when we have a real round logo (it is
    /// already a complete brand icon), else the brand colour behind the letter-glyph fallback.</summary>
    public string BadgeBg => HasBadgeLogo ? "Transparent" : BadgeColor;
}

/// <summary>Coin badge marks — the coins' own currency symbols, so the token badges read as logos
/// rather than tickers, without shipping any external icon set.</summary>
public static class CoinGlyphs
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BTC"] = "₿",   // ₿
        ["ETH"] = "Ξ",   // Ξ
        ["LTC"] = "Ł",   // Ł
        ["DOGE"] = "Ð",  // Ð
        ["ADA"] = "₳",   // ₳
        ["USDT"] = "₮",  // ₮
        ["XMR"] = "ɱ",   // ɱ
        ["SOL"] = "◎",   // ◎
        ["TON"] = "◈",   // ◈
        ["TRX"] = "▲",   // ▲
        ["BNB"] = "◆",   // ◆
        ["MATIC"] = "⬡", // ⬡
    };

    public static string For(string symbol) =>
        Map.TryGetValue(symbol ?? "", out var g) ? g
        : string.IsNullOrEmpty(symbol) ? "?" : symbol[..1].ToUpperInvariant();
}

/// <summary>Each coin's brand colour for its badge disc, so Market/Receive/Holdings all read the
/// same way. Falls back to the app violet for anything unmapped.</summary>
public static class CoinBadge
{
    public static string Color(string symbol) => (symbol ?? "").ToUpperInvariant() switch
    {
        "BTC" => "#F7931A",
        "ETH" => "#627EEA",
        "LTC" => "#4C6FB1",
        "DOGE" => "#C2A633",
        "TRX" => "#EF0027",
        "SOL" => "#14A87A",
        "TON" => "#0098EA",
        "ADA" => "#2A5ED9",
        "XMR" => "#F26822",
        "USDT" => "#26A17B",
        "USDC" => "#2775CA",
        "BNB" => "#F3BA2F",
        "MATIC" => "#8247E5",
        "AVAX" => "#E84142",
        "FTM" => "#1969FF",
        "CRO" => "#103F68",
        "XRP" => "#23292F",
        "DOT" => "#E6007A",
        "BCH" => "#0AC18E",
        "ZEC" => "#ECB244",
        "LINK" => "#2A5ADA",
        "UNI" => "#FF007A",
        "XLM" => "#2B2F3A",
        "ATOM" => "#2E3148",
        "NEAR" => "#00B07A",
        "XNO" => "#209CE9",
        "DCR" => "#2970FF",
        _ => "#4B5563",
    };

    // Coin logos in Assets/coins/<SYMBOL>.png. A symbol NOT here falls back to the coloured glyph
    // badge, which renders cleanly — a symbol here with no file renders an empty square, so
    // CoinLogoAssetTests pins the two to each other.
    private static readonly HashSet<string> LogoSymbols = new(StringComparer.OrdinalIgnoreCase)
    {
        "BTC", "ETH", "LTC", "DOGE", "TRX", "SOL", "TON", "ADA", "XMR", "USDT",
        "BCH", "DOT", "XRP", "UNI", "LINK", "USDC", "CRO", "FTM", "AVAX", "MATIC", "BNB",
        // Zcash shipped as a supported chain with no logo, so it drew a letter glyph next to
        // eleven real brand marks.
        "ZEC",
        // Stellar, Cosmos, NEAR, Nano and Decred: drawn in the supplied icon pack's rounded-square
        // construction (Nano and Decred from the pack itself).
        "XLM", "ATOM", "NEAR", "XNO", "DCR",
    };
    private static readonly Dictionary<string, Bitmap> LogoCache = new(StringComparer.OrdinalIgnoreCase);

    public static bool HasLogo(string? symbol) => LogoSymbols.Contains((symbol ?? "").ToUpperInvariant());

    /// <summary>The round logo bitmap for a symbol (cached), or null when there is no bundled logo.</summary>
    public static Bitmap? Logo(string? symbol)
    {
        var key = (symbol ?? "").ToUpperInvariant();
        if (!LogoSymbols.Contains(key)) return null;
        if (LogoCache.TryGetValue(key, out var cached)) return cached;
        try
        {
            using var s = Avalonia.Platform.AssetLoader.Open(
                new Uri($"avares://Umbrella.Wallet.App/Assets/coins/{key}.png"));
            var bmp = new Bitmap(s);
            LogoCache[key] = bmp;
            return bmp;
        }
        catch { return null; }
    }
}

/// <summary>
/// One entry in an asset / network picker.
///
/// <see cref="Symbol"/> is the KEY the send path switches on. For a native coin that is the ticker;
/// for an ERC-20 it is <c>ERC20:0x…</c>, because a ticker does not identify a token — two contracts
/// can call themselves USDC, and only one of them is the one you hold. <see cref="Ticker"/> is what
/// the user reads.
///
/// <para>
/// It also carries what the active wallet holds of the asset, which changes on every refresh — so the
/// item is updated in place, never replaced. A replaced item is a different object to the ComboBox:
/// the selection would jump, and the Send screen would reset in the middle of a review. Two options
/// are therefore equal when they ROUTE the same way; the balance and the display text are not part of
/// what the option is.
/// </para>
/// </summary>
public sealed class SendOption : ObservableObject, IEquatable<SendOption>
{
    public SendOption(string symbol, string name, string network, string? ticker = null)
    {
        Symbol = symbol;
        _name = name;
        _network = network;
        _ticker = ticker;
    }

    /// <summary>The routing key. Never changes: it is what the option IS.</summary>
    public string Symbol { get; }

    private string _name;
    private string _network;
    private string? _ticker;

    /// <summary>Display text, so it can follow the language (a token's network line is translated)
    /// without the item being replaced — see <see cref="CopyDisplayFrom"/>.</summary>
    public string Name { get => _name; private set { if (SetProperty(ref _name, value)) OnPropertyChanged(nameof(Display)); } }

    public string Network { get => _network; private set => SetProperty(ref _network, value); }

    public string? Ticker
    {
        get => _ticker;
        private set
        {
            if (!SetProperty(ref _ticker, value)) return;
            OnPropertyChanged(nameof(DisplayTicker));
            OnPropertyChanged(nameof(Display));
        }
    }

    /// <summary>What to show for this asset: the ticker, never the routing key.</summary>
    public string DisplayTicker => Ticker ?? Symbol;

    public string Display => $"{DisplayTicker} · {Name}";

    /// <summary>Takes the display text of a freshly built option for the same asset — how a picker
    /// entry follows a language change while staying the same object.</summary>
    public void CopyDisplayFrom(SendOption other)
    {
        if (!string.Equals(Symbol, other.Symbol, StringComparison.OrdinalIgnoreCase)) return;
        Name = other.Name;
        Network = other.Network;
        Ticker = other.Ticker;
    }

    private string _balance = string.Empty;

    /// <summary>
    /// What the active wallet holds of this asset, as it may honestly be said: an amount, a dash when
    /// it has not been read (never a zero standing in for "unknown"), or empty when this wallet has no
    /// account for the coin at all.
    /// </summary>
    public string Balance
    {
        get => _balance;
        set
        {
            if (SetProperty(ref _balance, value)) OnPropertyChanged(nameof(HasBalance));
        }
    }

    public bool HasBalance => Balance.Length > 0;

    private string _balanceFiat = string.Empty;

    /// <summary>The balance in the display currency, when there is a price and something to price.</summary>
    public string BalanceFiat
    {
        get => _balanceFiat;
        set => SetProperty(ref _balanceFiat, value);
    }

    public bool Equals(SendOption? other) =>
        other is not null && string.Equals(Symbol, other.Symbol, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => Equals(obj as SendOption);

    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Symbol);

    public override string ToString() => Display;
}

public sealed record ActivityRowViewModel(
    string Kind,
    string Asset,
    string Amount,
    string Counterparty,
    string When,
    string? Explorer = null,
    string Status = "Confirmed",
    long UnixMs = 0,
    string? RetryTo = null,
    string? RetryAmount = null,
    string? RetryChain = null,
    string? TxId = null,
    string? Note = null,
    string? WalletId = null,
    string? CounterpartyFull = null)
{
    /// <summary>
    /// The amount as shown: at most eight significant digits after the leading zeros, in the wallet's
    /// number format. Explorers answer in base units, so an Ethereum receipt read
    /// "+0.000009698659261008". <see cref="Amount"/> keeps every digit for the CSV export; a row whose
    /// amount is a word ("unlocked") passes through untouched.
    /// </summary>
    public string AmountShort => ShortAmount(Amount);

    public static string ShortAmount(string amount)
    {
        if (string.IsNullOrWhiteSpace(amount)) return amount;
        var sign = amount[0] is '+' or '-' ? amount[..1] : string.Empty;
        if (!decimal.TryParse(amount.AsSpan(sign.Length), System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out var value))
            return amount;
        var decimals = value >= 1 ? 6 : Math.Min(12, (int)Math.Floor(-Math.Log10((double)value)) + 8);
        if (value == 0) decimals = 0;
        var rounded = Math.Round(value, Math.Max(0, decimals), MidpointRounding.AwayFromZero);
        return sign + rounded.ToString("#,0." + new string('#', Math.Max(0, decimals)), Umbrella.Wallet.App.Fx.Culture);
    }

    /// <summary>"Received · TRX" for a transfer; "Vault · unlocked" for anything else — in the wallet's language.</summary>
    public string Title => IsTransaction
        ? $"{T(Kind)} · {Asset}"
        : string.IsNullOrWhiteSpace(Amount) ? T(Asset) : $"{T(Asset)} · {T(Amount)}";

    /// <summary>Under the title: the other side of a transfer — by the name the address book has for
    /// it, when it has one — or what the event did.</summary>
    public string Detail => CounterpartyLabel is { Length: > 0 } name
        ? string.IsNullOrWhiteSpace(Counterparty) ? name : $"{name} · {T(Counterparty)}"
        : T(Counterparty);

    /// <summary>The name the user gave this row's other side (set by the feed from the address book).</summary>
    public string? CounterpartyLabel { get; init; }

    /// <summary>The note-and-name editor is open under this row.</summary>
    public bool IsEditingNote { get; init; }

    /// <summary>The other side's whole address is known, so it can be given a name.</summary>
    public bool CanLabel => IsTransaction && !string.IsNullOrWhiteSpace(CounterpartyFull);

    /// <summary>There is something to write on this row: a note on its transaction, a name for its address.</summary>
    public bool CanAnnotate => CanHaveNote || CanLabel;

    /// <summary>What tells this row from every other while its editor is open.</summary>
    public string EditKey => !string.IsNullOrWhiteSpace(TxId) ? TxId! : $"{UnixMs}|{Asset}|{Amount}|{Counterparty}";

    /// <summary>
    /// The transaction id an explorer link ends in. A row the wallet wrote itself has the link but was
    /// never given the id, so it could not carry a note until an explorer listed the same transaction.
    /// </summary>
    public static string? TxIdFromExplorer(string? explorer)
    {
        if (string.IsNullOrWhiteSpace(explorer)) return null;
        var path = explorer.Split('?', '#')[0].TrimEnd('/');
        var id = path[(path.LastIndexOf('/') + 1)..];
        return id.Length >= 16 ? id : null;   // shorter than any transaction id: a page, not a transaction
    }

    /// <summary>"≈ $3.42" under a transfer's amount (set by the feed from today's price).</summary>
    public string? FiatLabel { get; init; }

    public bool HasFiat => !string.IsNullOrEmpty(FiatLabel);

    /// <summary>"Today", "Yesterday", "30 September" over the first event of each day (set by the feed).</summary>
    public string? DayHeader { get; init; }

    public bool HasDayHeader => !string.IsNullOrEmpty(DayHeader);

    private static string T(string? s) => Umbrella.Wallet.App.ActivityLabelConverter.Translate(s);

    /// <summary>The event's own icon: in, out, swap, the vault's lock, Tor, the network, the duress
    /// shield, a key, a link — every kind of event recognisable at a glance.</summary>
    public Avalonia.Media.Geometry IconGeometry => Kind switch
    {
        "Received" => ReceivedGlyph,
        "Sent" => SentGlyph,
        "Swap" => SwapGlyph,
        "Staked" => StakeGlyph,
        "Connected" => LinkGlyph,
        "Settings" => GearGlyph,
        "Security" => Asset switch
        {
            "Vault" or "Auto-lock" or "Lock on minimize" => LockGlyph,
            "Tor" or "Tor-only" => OnionGlyph,
            "Duress" => ShieldGlyph,
            "Watch-only keys" => KeyGlyph,
            _ => GlobeGlyph,   // IP version, proxy, endpoints, Monero node
        },
        _ => OtherGlyph,
    };

    /// <summary>The icon's colour, from the CURRENT theme: money in is the theme's gain colour, money
    /// out a soft red, everything the wallet itself did its accent; settings stay neutral. A theme
    /// resource key or a literal colour — <see cref="Umbrella.Wallet.App.ThemeBrushConverter"/> reads both.</summary>
    public string IconColor => Kind switch
    {
        "Received" => "UmPos",
        "Sent" => Theming.DangerHex,
        "Settings" => "UmTextDim",
        _ => "UmAccentBright",
    };

    private static readonly Avalonia.Media.Geometry LockGlyph = Avalonia.Media.StreamGeometry.Parse(
        "M8 11 V8 C8 5.8 9.8 4 12 4 C14.2 4 16 5.8 16 8 V11 M6 11 H18 V20 H6 Z M12 14.5 V16.5");
    // An onion: the bulb, one layer inside it, and the sprout on top — few enough lines to read at 19 px.
    // (It was two nested leaf shapes that read as a flame or a drop, not as Tor.)
    private static readonly Avalonia.Media.Geometry OnionGlyph = Avalonia.Media.StreamGeometry.Parse(
        "M12 7.6 C8.2 9.9 5.2 12.3 5.2 15.4 C5.2 18.6 8.2 21 12 21 C15.8 21 18.8 18.6 18.8 15.4 C18.8 12.3 15.8 9.9 12 7.6 Z " +
        "M12 11.8 C10.3 13.2 9.4 14.3 9.4 15.6 C9.4 17 10.5 18 12 18 C13.5 18 14.6 17 14.6 15.6 C14.6 14.3 13.7 13.2 12 11.8 Z " +
        "M12 7.6 C12 5.7 12.8 4.3 14.7 3.2 M12 7.6 C11.6 6.1 10.6 5.1 9.1 4.7");
    private static readonly Avalonia.Media.Geometry GlobeGlyph = Avalonia.Media.StreamGeometry.Parse(
        "M12 3.5 C16.7 3.5 20.5 7.3 20.5 12 C20.5 16.7 16.7 20.5 12 20.5 C7.3 20.5 3.5 16.7 3.5 12 C3.5 7.3 7.3 3.5 12 3.5 Z M3.5 12 H20.5 M12 3.5 C9 7 9 17 12 20.5 M12 3.5 C15 7 15 17 12 20.5");
    private static readonly Avalonia.Media.Geometry ShieldGlyph = Avalonia.Media.StreamGeometry.Parse(
        "M12 3 L19 6 V11 C19 15.5 16 18.8 12 20.5 C8 18.8 5 15.5 5 11 V6 Z M12 8 V12.5 M12 15.5 V16");
    private static readonly Avalonia.Media.Geometry KeyGlyph = Avalonia.Media.StreamGeometry.Parse(
        "M15 5 C17.2 5 19 6.8 19 9 C19 11.2 17.2 13 15 13 C12.8 13 11 11.2 11 9 C11 6.8 12.8 5 15 5 Z M12.2 11.8 L5 19 M7.5 16.5 L9.5 18.5 M5.5 18.5 L7 20");
    private static readonly Avalonia.Media.Geometry GearGlyph = Avalonia.Media.StreamGeometry.Parse(
        "M12 9 C13.7 9 15 10.3 15 12 C15 13.7 13.7 15 12 15 C10.3 15 9 13.7 9 12 C9 10.3 10.3 9 12 9 Z M12 3 V6 M12 18 V21 M3 12 H6 M18 12 H21 M5.6 5.6 L7.8 7.8 M16.2 16.2 L18.4 18.4 M5.6 18.4 L7.8 16.2 M16.2 7.8 L18.4 5.6");
    private static readonly Avalonia.Media.Geometry LinkGlyph = Avalonia.Media.StreamGeometry.Parse(
        "M10 14 L14 10 M9 11 L7 13 C5.6 14.4 5.6 16.6 7 18 C8.4 19.4 10.6 19.4 12 18 L14 16 M15 13 L17 11 C18.4 9.6 18.4 7.4 17 6 C15.6 4.6 13.4 4.6 12 6 L10 8");

    /// <summary>This row is a real on-chain transaction the user can attach a private note to.</summary>
    public bool CanHaveNote => !string.IsNullOrWhiteSpace(TxId) && IsTransaction;

    /// <summary>A private note has been saved for this transaction.</summary>
    public bool HasNote => !string.IsNullOrWhiteSpace(Note);

    /// <summary>A block-explorer link exists, so the row is actionable (copy the URL).</summary>
    public bool HasLink => !string.IsNullOrWhiteSpace(Explorer);

    /// <summary>True for money movements (used by the Transactions section and the "Transactions" filter).</summary>
    public bool IsTransaction => Kind is "Sent" or "Received" or "Swap" or "Staked";

    /// <summary>The glyph on the home screen's recent transactions: in, out, swap, or anything else.</summary>
    public Avalonia.Media.Geometry KindGeometry => Kind switch
    {
        "Received" => ReceivedGlyph,
        "Sent" => SentGlyph,
        "Swap" => SwapGlyph,
        _ => OtherGlyph,
    };

    private static readonly Avalonia.Media.Geometry ReceivedGlyph = Avalonia.Media.StreamGeometry.Parse("M12 6 V18 M6 12 L12 18 L18 12");
    private static readonly Avalonia.Media.Geometry SentGlyph = Avalonia.Media.StreamGeometry.Parse("M7 17 L17 7 M9 7 H17 V15");
    private static readonly Avalonia.Media.Geometry SwapGlyph = Avalonia.Media.StreamGeometry.Parse("M6 8 H17 L14 5 M18 16 H7 L10 19");
    private static readonly Avalonia.Media.Geometry StakeGlyph = Avalonia.Media.StreamGeometry.Parse(
        "M5 8 L12 4.5 L19 8 L12 11.5 Z M5 12 L12 15.5 L19 12 M5 16 L12 19.5 L19 16");
    private static readonly Avalonia.Media.Geometry OtherGlyph = Avalonia.Media.StreamGeometry.Parse("M12 7 V13 M12 16.5 V17");

    /// <summary>Which activity filter tab this row belongs to.</summary>
    public string Category => Kind switch
    {
        "Sent" or "Received" or "Swap" or "Staked" => "Transactions",
        "Connected" => "Connections",
        "Theme" or "Settings" => "Settings",
        _ => "System",
    };

    /// <summary>Colour the type at a glance: outgoing red, incoming/connected teal, swap violet,
    /// theme/settings/security/sync housekeeping muted.</summary>
    public string KindColor => Kind switch
    {
        "Sent" => Theming.DangerHex,
        "Received" => Theming.OkHex,
        "Connected" => Theming.OkHex,
        "Swap" => "#8A5FD6",
        "Staked" => Theming.InfoHex,
        "Theme" => Theming.WarnHex,
        _ => Theming.MutedHex,
    };

    // ---- Confirmation status (roadmap §6: pending / confirmed / failed) ----

    public bool IsPending => string.Equals(Status, "Pending", StringComparison.OrdinalIgnoreCase);
    public bool IsFailed => string.Equals(Status, "Failed", StringComparison.OrdinalIgnoreCase);

    /// <summary>A status pill is only meaningful on money movements; housekeeping rows stay quiet.</summary>
    public bool ShowStatus => IsTransaction;

    /// <summary>Amber for in-flight, red for failed, teal for confirmed — read the outcome at a glance.</summary>
    public string StatusColor => Status switch
    {
        "Pending" => Theming.WarnHex,
        "Refunded" => Theming.WarnHex,   // the money is back; the swap did not happen
        "Failed" => Theming.DangerHex,
        _ => Theming.OkHex,
    };

    /// <summary>Localized status text for the pill (falls back to English via Loc's missing-key handling).</summary>
    public string StatusLabel => Loc.Instance[$"status.{Status.ToLowerInvariant()}"];

    /// <summary>A failed broadcast never left this device, so re-sending it is safe (and offered).</summary>
    public bool CanRetry => IsFailed && !string.IsNullOrWhiteSpace(RetryTo) && !string.IsNullOrWhiteSpace(RetryChain);
}

/// <summary>One entry in the News section: a tagged, dated product note.</summary>
/// <summary>
/// One product-news entry. <paramref name="Key"/> makes an entry translatable: when
/// <c>news.&lt;key&gt;.title</c> / <c>.body</c> exist in the translation table they are shown, otherwise
/// the English text passed in is used as-is.
///
/// The fallback is deliberate. Release notes are long, and copying English into all six language
/// tables just to satisfy a lookup would bloat the file without helping anyone — historical entries
/// stay English until someone translates them, while the current release reads in the user's language.
/// </summary>
public sealed record NewsItemViewModel(string Tag, string TitleText, string BodyText, string Date, string? Key = null)
{
    public string Title => Translated("title", TitleText);
    public string Body => Translated("body", BodyText);

    private string Translated(string part, string fallback)
    {
        if (string.IsNullOrEmpty(Key)) return fallback;
        var slug = $"news.{Key}.{part}";
        var value = Umbrella.Wallet.App.Loc.Instance[slug];
        // Loc echoes the key back when it has no entry in any language.
        return value == slug ? fallback : value;
    }

    /// <summary>Tag accent colour, so update/security/guide read at a glance.</summary>
    public string TagColor => Tag switch
    {
        "SECURITY" => Theming.WarnHex,
        "GUIDE" => Theming.OkHex,
        _ => "#8A5FD6",
    };
}

/// <summary>
/// One coin in the market list. <see cref="IsSupported"/> states plainly whether this wallet can
/// actually hold the coin today — a "Planned" coin has no address adapter, so claiming
/// otherwise would invite someone to send funds nowhere.
/// </summary>
public sealed record MarketRowViewModel(
    string Symbol,
    string Name,
    double Price,
    double Change24h,
    bool IsSupported,
    bool HasPrice)
{
    public static MarketRowViewModel Pending(ChainInfo chain) =>
        new(chain.Symbol, chain.Name, 0, 0, chain.Support == ChainSupportLevel.Supported, false);

    public static MarketRowViewModel Live(ChainInfo chain, double price, double change) =>
        new(chain.Symbol, chain.Name, price, change, chain.Support == ChainSupportLevel.Supported, price > 0);

    /// <summary>A market-only coin (priced + charted, held via the token/EVM balance paths, not a
    /// separate wallet chain). Marked supported since its balance already surfaces in Holdings.</summary>
    public static MarketRowViewModel PendingCoin(string symbol, string name, bool holdable) =>
        new(symbol, name, 0, 0, holdable, false);

    public static MarketRowViewModel LiveCoin(string symbol, string name, double price, double change, bool holdable) =>
        new(symbol, name, price, change, holdable, price > 0);

    /// <summary>On the user's local watchlist. Carried across refreshes by the view model, which owns
    /// the list — the row itself stays a value.</summary>
    public bool IsWatched { get; init; }

    /// <summary>Filled star when watched, hollow when not — the whole control is one toggle.</summary>
    public string WatchGlyph => IsWatched ? "★" : "☆";

    public string WatchColor => IsWatched ? Theming.WarnHex : Theming.MutedHex;

    public string PriceLabel => HasPrice ? Fx.Price(Price) : "—";

    public string ChangeLabel => HasPrice
        ? $"{(Change24h > 0 ? "▲" : Change24h < 0 ? "▼" : "·")} {Math.Abs(Change24h):0.00}%"
        : "";

    public string ChangeColor =>
        !HasPrice ? Theming.MutedHex : Change24h > 0 ? Theming.OkHex : Change24h < 0 ? Theming.DangerHex : Theming.MutedHex;

    /// <summary>What this wallet holds of the coin ("2,1974 SOL · $258,19"), set by the view model from
    /// the read balances; null when nothing is held.</summary>
    public string? Held { get; init; }

    public string Accepts => Held ?? Umbrella.Wallet.App.Loc.Instance[IsSupported ? "market.canReceive" : "market.notYet"];
    public string AcceptsColor => Held is not null ? Theming.TextHex : IsSupported ? Theming.OkHex : Theming.MutedHex;

    /// <summary>Inline sparkline drawn in every row, so no coin is left without a chart.</summary>
    public System.Collections.Generic.List<Avalonia.Point> Spark { get; init; } = new();

    public bool HasSpark => Spark.Count > 1;

    /// <summary>The chain this coin settles on — same wording as Holdings and Receive. A token says
    /// which networks carry it; an EVM network says it is one.</summary>
    public string NetworkLabel
    {
        get
        {
            var key = "mnet." + Symbol.ToUpperInvariant();
            var market = Umbrella.Wallet.App.Loc.Instance[key];
            return market != key ? market : CoinNetworks.For(Symbol, Name);
        }
    }

    /// <summary>A token (a contract on another network: USDT, USDC, Chainlink, Uniswap) rather than a
    /// blockchain's own coin. Market lists the two apart, so nobody takes Uniswap for a blockchain.</summary>
    public bool IsToken => CoinKinds.IsToken(Symbol);

    /// <summary>Coin badge (brand-coloured disc + glyph), matching Holdings.</summary>
    public string BadgeColor => CoinBadge.Color(Symbol);
    public string BadgeGlyph => CoinGlyphs.For(Symbol);
    public Bitmap? BadgeLogo => CoinBadge.Logo(Symbol);
    public bool HasBadgeLogo => CoinBadge.HasLogo(Symbol);
    /// <summary>The disc behind the coin mark: transparent when we have a real round logo (it is
    /// already a complete brand icon), else the brand colour behind the letter-glyph fallback.</summary>
    public string BadgeBg => HasBadgeLogo ? "Transparent" : BadgeColor;
}

/// <summary>
/// One line of the send review’s "what will happen": a translated label, the amount already
/// formatted with its symbol, an optional clarifying hint, and whether it is one of the two
/// numbers that matter most (what leaves, and what is left).
/// </summary>
public sealed record SendSimulationRow(string Label, string Amount, string Hint, bool Emphasis, bool Outflow = false)
{
    public bool HasHint => Hint.Length > 0;
}

/// <summary>
/// One line of the Privacy Radar: what is on (or off), and — always, never optionally — what that
/// does not do. Roadmap P1.11 / MANIFESTO §2: both halves render together or neither does.
/// </summary>
public sealed record PrivacyFindingVm(string Text, string Limit, bool IsStrength)
{
    public string Glyph => IsStrength ? "✓" : "!";
    public string Color => IsStrength ? Theming.OkHex : Theming.WarnHex;
}

/// <summary>One address the wallet has handed out, and what the last complete scan found on it
/// (roadmap P0.1, §3.4). <see cref="Address"/> is what Copy copies — never the status text.</summary>
public sealed record ReceiveHistoryRow(string Address, string Status);
