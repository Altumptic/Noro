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
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Amounts;
using Umbrella.Wallet.Core.Seed;
using Umbrella.Wallet.Core.Utxo;
using Umbrella.Wallet.Infrastructure;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    /// <summary>Must match EncryptedFileSeedVault.ValidatePassword, which throws below this.</summary>
    public const int MinPasswordLength = 12;

    [ObservableProperty] private bool _hasVault;
    [ObservableProperty] private bool _isUnlocked;
    [ObservableProperty] private bool _isBusy;

    /// <summary>
    /// Balances and prices are being read in the background. Separate from <see cref="IsBusy"/>, which
    /// is what the user's own actions wait on: the minute-by-minute refresh used to set that flag, so
    /// for the 5–60 seconds a refresh takes over Tor, Send, Confirm and a dozen Settings buttons were
    /// greyed out and Swap showed "updating prices and balances" instead of a quote.
    /// </summary>
    [ObservableProperty] private bool _isRefreshing;
    [ObservableProperty] private string _password = string.Empty;
    // Optional BIP39 passphrase entered on the unlock screen. Empty opens the normal wallet; any value
    // opens a separate hidden wallet. Never stored — only held long enough to derive this session.
    [ObservableProperty] private string _unlockPassphrase = string.Empty;
    // The passphrase field hides behind "Advanced" so a shoulder-surfer doesn't even see it exists.
    [ObservableProperty] private bool _showUnlockAdvanced;
    [ObservableProperty] private string _confirmPassword = string.Empty;
    [ObservableProperty] private string _formError = string.Empty;
    [ObservableProperty] private string _importPhrase = string.Empty;
    // Where an imported Monero seed starts scanning: a block height or a date, optional.
    [ObservableProperty] private string _importMoneroHeight = string.Empty;
    [ObservableProperty] private string _recoveryPhrase = string.Empty;
    [ObservableProperty] private bool _isRecoveryPhraseVisible;
    [ObservableProperty] private string _statusMessage = "Vault is locked";
    [ObservableProperty] private string _activeSection = "Portfolio";
    [ObservableProperty] private bool _isBalanceHidden;
    // Compact portfolio 24h change for the overview ring (real, not a hardcoded 0.00%).
    [ObservableProperty] private string _portfolioChangePercent = "—";
    [ObservableProperty] private string _portfolioChangeColor = Theming.MutedHex;
    // Home dashboard stat tiles (computed in RecalcBalance) — they fill the portfolio with real,
    // at-a-glance numbers rather than leaving it as just the balance + a list.
    [ObservableProperty] private string _portfolioAssetCount = "0";
    [ObservableProperty] private string _portfolioNetworkCount = "0";
    [ObservableProperty] private string _portfolioBestLabel = "—";
    [ObservableProperty] private string _portfolioBestSymbol = "—";
    [ObservableProperty] private string _portfolioBestColor = Theming.MutedHex;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _chainFilter = "All";

    // --- Suspected spam airdrops (scam control) ------------------------------------------------
    /// <summary>How many rows the spam heuristic flagged, shown even when they are folded away so the
    /// user always knows something was hidden from them.</summary>
    [ObservableProperty] private int _spamTokenCount;
    /// <summary>False by default: flagged rows are folded away until the user asks to see them.</summary>
    [ObservableProperty] private bool _showSpamTokens;

    public bool HasSpamTokens => SpamTokenCount > 0;

    /// <summary>"3 suspected spam tokens hidden" / "…shown" — the count is never silent.</summary>
    public string SpamTokenNotice =>
        $"{SpamTokenCount} {Loc.Instance[ShowSpamTokens ? "spam.shown" : "spam.hidden"]}";

    public string SpamToggleLabel => Loc.Instance[ShowSpamTokens ? "spam.hide" : "spam.show"];

    partial void OnSpamTokenCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasSpamTokens));
        OnPropertyChanged(nameof(SpamTokenNotice));
    }

    partial void OnShowSpamTokensChanged(bool value)
    {
        OnPropertyChanged(nameof(SpamTokenNotice));
        OnPropertyChanged(nameof(SpamToggleLabel));
        RefreshHoldings();
    }

    [RelayCommand]
    private void ToggleSpamTokens() => ShowSpamTokens = !ShowSpamTokens;
    /// <summary>How the Holdings list is ordered: "Default" (catalog), "Value", "Change" or "Name".</summary>
    [ObservableProperty] private string _holdingsSort = "Default";
    [ObservableProperty] private string _walletLabel = "Noro";
    [ObservableProperty] private string _shortAddress = "—";
    [ObservableProperty] private string _totalBalanceMain = "0";
    [ObservableProperty] private string _totalBalanceCents = "00";
    [ObservableProperty] private string _change24hLabel = "· —";
    [ObservableProperty] private string _watchChain = "ETH";
    [ObservableProperty] private string _watchAddress = string.Empty;
    [ObservableProperty] private string _watchLabel = string.Empty;
    [ObservableProperty] private string _sendChain = "ETH";
    [ObservableProperty] private SendOption? _selectedSendAsset;
    [ObservableProperty] private SendOption? _selectedWatchNetwork;
    [ObservableProperty] private string _sendTo = string.Empty;
    [ObservableProperty] private string _sendAmount = string.Empty;

    /// <summary>The memo for a Stellar payment, or the destination tag for an XRP one. Exchanges credit a
    /// deposit by it: sent without the one they gave, the money reaches the exchange but not the account
    /// behind it.</summary>
    [ObservableProperty] private string _sendMemo = string.Empty;

    /// <summary>The memo as the review shows it, with its type — or a warning that there is none.</summary>
    [ObservableProperty] private string _sendReviewMemo = string.Empty;

    /// <summary>What the review calls the memo line: "Memo" for Stellar, "Destination tag" for XRP.</summary>
    [ObservableProperty] private string _sendReviewMemoCaption = string.Empty;

    /// <summary>True for the chains whose payments carry a text memo (Stellar, the Cosmos Hub).</summary>
    public bool IsMemoChain => SendChain?.Trim().ToUpperInvariant() is "XLM" or "ATOM";

    /// <summary>True for the chains whose payments carry a destination tag (XRP).</summary>
    public bool IsDestinationTagChain => string.Equals(SendChain?.Trim(), "XRP", StringComparison.OrdinalIgnoreCase);

    public bool HasSendReviewMemo => SendReviewMemo.Length > 0;

    partial void OnSendChainChanged(string value)
    {
        OnPropertyChanged(nameof(IsMemoChain));
        OnPropertyChanged(nameof(IsDestinationTagChain));
    }
    partial void OnSendReviewMemoChanged(string value) => OnPropertyChanged(nameof(HasSendReviewMemo));

    /// <summary>The pasted phrase is a Monero seed — shows the optional "scan from" field and says which
    /// language was recognised. Checked without deriving keys, so it is cheap on every keystroke.</summary>
    public bool IsImportPhraseMonero => MoneroMnemonic.Check(ImportPhrase) == MoneroSeedProblem.None;

    partial void OnImportPhraseChanged(string value) => OnPropertyChanged(nameof(IsImportPhraseMonero));
    [ObservableProperty] private Bitmap? _receiveQr;
    [ObservableProperty] private string _selectedReceiveAddress = string.Empty;
    [ObservableProperty] private string _selectedReceiveSymbol = "ETH";
    [ObservableProperty] private string _selectedReceiveNetwork = string.Empty;
    // HD receive rotation: only offered on chains the wallet can fully discover AND spend across every
    // issued address (BTC/LTC). A fresh address per request reduces on-chain linking.
    [ObservableProperty] private bool _canRotateReceive;
    [ObservableProperty] private string _receivePathLabel = string.Empty;
    // Optional "requested amount" folded into a standards payment URI (BIP21) so the sender's wallet
    // pre-fills it. Only offered on the UTXO chains whose URI scheme is universally recognised.
    [ObservableProperty] private string _receiveAmount = string.Empty;
    // The derivation path is developer detail, so it hides behind an "Advanced" toggle by default.
    [ObservableProperty] private bool _showReceiveAdvanced;
    // Address-reuse warning (secure roadmap 3.3): the shown address is checked against the chain and
    // the banner appears only when it PROVABLY has history — an unreachable explorer says nothing.
    [ObservableProperty] private bool _receiveAddressReused;
    [ObservableProperty] private bool _receiveAddressCheckPending;
    private System.Threading.CancellationTokenSource? _reuseCheckCts;
    public System.Collections.ObjectModel.ObservableCollection<ReceiveHistoryRow> ReceiveHistory { get; } = new();
    /// <summary>True once more than the base address has been issued, so the "Previous addresses" list is worth showing.</summary>
    public bool HasReceiveHistory => ReceiveHistory.Count > 1;
    /// <summary>Requested-amount is only encoded where the payment-URI scheme is a recognised standard (BIP21).</summary>
    public bool CanRequestAmount => SelectedReceiveSymbol is "BTC" or "LTC" or "DOGE" or "BCH";
    /// <summary>Tokens live on one specific chain; sending them over the wrong network burns them. Warn loudly.</summary>
    public bool IsTokenReceive => SelectedReceiveSymbol is "USDT" or "USDC";
    private ChainId? _receiveChain;
    [ObservableProperty] private string _marketStatus = "Loading market…";
    [ObservableProperty] private string _settingsPassword = string.Empty;
    [ObservableProperty] private string _deleteConfirmation = string.Empty;
    [ObservableProperty] private string _sendError = string.Empty;

    // Tor is bundled with the app and run as a child process — nothing to install.
    [ObservableProperty] private bool _torEnabled;
    [ObservableProperty] private string _torStatus = "Direct connection · traffic is NOT anonymised";
    [ObservableProperty] private string _torStatusColor = Theming.WarnHex;

    /// <summary>A compact connection state for the always-visible sidebar chip — the first clause of
    /// the live Tor/proxy status, e.g. "Tor connected" / "Direct connection" (roadmap §7.1).</summary>
    public string ConnectionLabel => (TorStatus ?? string.Empty).Split('·')[0].Trim();

    partial void OnTorStatusChanged(string value)
    {
        OnPropertyChanged(nameof(ConnectionLabel));
        RefreshConnectionChip();
    }

    // --- Connection chip (roadmap P1.6) ---------------------------------------------------------
    // Where requests are actually going, in the primary interface rather than three screens deep.
    // The state worth showing most is the one that looks like the good one: Tor switched on in
    // Settings, Tor not actually running, everything going out in the clear.

    [ObservableProperty] private string _connectionChipLabel = string.Empty;
    [ObservableProperty] private string _connectionChipColor = Theming.MutedHex;
    [ObservableProperty] private string _connectionChipTooltip = string.Empty;

    /// <summary>Recomputes the chip from the same live signals the send gate reads, so the two can
    /// never tell different stories.</summary>
    /// <summary>True while the bundled Tor is starting up — requests wait for it rather than failing.</summary>
    [ObservableProperty] private bool _torStarting;

    partial void OnTorStartingChanged(bool value) => RefreshConnectionChip();

    /// <summary>Set when the IP mode pins direct connections to a family this PC does not have.</summary>
    public string IpModeWarning =>
        CustomProxyEnabled || TorEnabled || PublicHttp.CanUse(PublicHttp.ParseIpMode(_uiSettings.IpMode))
            ? string.Empty
            : Loc.Instance[PublicHttp.ParseIpMode(_uiSettings.IpMode) == PublicHttp.IpMode.V6Only
                ? "conn.noIpv6Hint" : "conn.noIpv4Hint"];

    public bool HasIpModeWarning => IpModeWarning.Length > 0;

    public void RefreshConnectionChip()
    {
        var state = Umbrella.Wallet.Core.Safety.ConnectionStatus.Evaluate(CurrentTransportState());
        var L = Loc.Instance;
        ConnectionSendNote = TransportGateError() ?? string.Empty;
        OnPropertyChanged(nameof(ShowSendClearnetNote));
        OnPropertyChanged(nameof(IpModeWarning));
        OnPropertyChanged(nameof(HasIpModeWarning));

        if (TorStarting && state.Route is Umbrella.Wallet.Core.Safety.ConnectionRoute.Blocked or Umbrella.Wallet.Core.Safety.ConnectionRoute.Direct)
        {
            (ConnectionChipLabel, ConnectionChipColor, ConnectionChipTooltip) = (L["conn.connecting"], Theming.WarnHex, L["conn.connectingHint"]);
            return;
        }

        if (state.Route == Umbrella.Wallet.Core.Safety.ConnectionRoute.Direct && HasIpModeWarning)
        {
            (ConnectionChipLabel, ConnectionChipColor, ConnectionChipTooltip) = (L["conn.noRoute"], Theming.DangerHex, IpModeWarning);
            return;
        }

        // A route the user did not ask for is a warning, not a status line.
        var warn = state.TorExpectedButNotUsed;

        (ConnectionChipLabel, ConnectionChipColor) = state.Route switch
        {
            Umbrella.Wallet.Core.Safety.ConnectionRoute.Tor => (L["conn.tor"], Theming.OkHex),
            Umbrella.Wallet.Core.Safety.ConnectionRoute.CustomProxy => (L["conn.proxy"], warn ? Theming.WarnHex : Theming.InfoHex),
            Umbrella.Wallet.Core.Safety.ConnectionRoute.Blocked => (L["conn.blocked"], Theming.DangerHex),
            _ => (L["conn.direct"], warn ? Theming.WarnHex : Theming.MutedHex),
        };

        ConnectionChipTooltip = state.Route switch
        {
            Umbrella.Wallet.Core.Safety.ConnectionRoute.Tor => L["conn.torHint"],
            Umbrella.Wallet.Core.Safety.ConnectionRoute.CustomProxy => L["conn.proxyHint"],
            Umbrella.Wallet.Core.Safety.ConnectionRoute.Blocked => L["conn.blockedHint"],
            _ => warn ? L["conn.directTorOffHint"] : L["conn.directHint"],
        };
    }

    /// <summary>The chip is a button: it opens the screen that can change what it reports.</summary>
    [RelayCommand]
    private void OpenConnectionSettings()
    {
        SettingsTab = "Privacy";
        SelectSection("Settings");
    }

    /// <summary>True when a broadcast would go over clearnet, as the send gate judges it. Shown as an
    /// anonymity reminder on the Send review: the node you broadcast to would see your IP, linking it to
    /// the transaction.</summary>
    public bool ShowSendClearnetNote =>
        Umbrella.Wallet.Core.Safety.SendTransportGate.Evaluate(CurrentTransportState()).Reason
            == Umbrella.Wallet.Core.Safety.SendTransportReason.Clearnet;

    /// <summary>What the send gate would answer right now: empty when a payment may leave, otherwise its own
    /// words. The line under every action that signs shows it, so the two cannot disagree (Q.4).</summary>
    [ObservableProperty] private string _connectionSendNote = string.Empty;

    partial void OnTorEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowSendClearnetNote));
        RefreshConnectionChip();
        RefreshPrivateSendPlan();    // the private-send plan is a read of this state
        RefreshMoneroNodeStatus();   // an .onion node becomes usable (or not) with Tor
    }

    // In-app documentation panel toggle.
    [ObservableProperty] private bool _isDocsVisible;

    /// <summary>Receive QR shown as a centred popup rather than a cramped side panel.</summary>
    [ObservableProperty] private bool _isQrPopupOpen;

    // --- Exchange connections (READ-ONLY API keys) ---------------------------
    [ObservableProperty] private string _exchangeName = "Binance";
    [ObservableProperty] private string _exchangeLabel = string.Empty;
    [ObservableProperty] private string _exchangeApiKey = string.Empty;
    [ObservableProperty] private string _exchangeApiSecret = string.Empty;
    [ObservableProperty] private string _exchangePassphrase = string.Empty;
    [ObservableProperty] private string _exchangeError = string.Empty;
    [ObservableProperty] private string _exchangeStatus = string.Empty;

    public IReadOnlyList<string> SupportedExchanges => ExchangeConnectors.Supported;

    /// <summary>OKX additionally needs the passphrase set when the key was created.</summary>
    public bool ExchangeNeedsPassphrase => ExchangeConnectors.RequiresPassphrase(ExchangeName);

    /// <summary>CryptoBot authenticates with a single token, so it hides the secret field.</summary>
    public bool ExchangeNeedsSecret => ExchangeConnectors.RequiresSecret(ExchangeName);

    /// <summary>Where to create a read-only key on the selected venue.</summary>
    public string ExchangeKeyHint => ExchangeConnectors.KeyHint(ExchangeName);

    partial void OnExchangeNameChanged(string value)
    {
        OnPropertyChanged(nameof(ExchangeTiles));
        OnPropertyChanged(nameof(ExchangeNeedsPassphrase));
        OnPropertyChanged(nameof(ExchangeNeedsSecret));
        OnPropertyChanged(nameof(ExchangeKeyHint));
    }

    /// <summary>Connected exchanges, shown so the user can see and remove them.</summary>
    public ObservableCollection<ExchangeCredential> Exchanges { get; } = [];

    private readonly UiSettings _uiSettings = UiSettings.Load();

    /// <summary>Selected UI language code; setting it re-reads every localized binding.</summary>
    public string LanguageCode
    {
        get => Loc.Instance.CurrentCode;
        set
        {
            if (Loc.Instance.CurrentCode == value) return;
            Loc.Instance.CurrentCode = value;
            Fx.SetLanguage(value); // switch fiat number formatting to the new language's locale
            _uiSettings.Language = value;
            _uiSettings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(DeleteKeyword));
            // Text the view model builds itself does not follow the language on its own: the balance
            // card kept saying "TOTAL BALANCE" and "Hide" in English inside a Ukrainian wallet.
            OnPropertyChanged(nameof(TotalBalanceCaption));
            OnPropertyChanged(nameof(HideBalanceLabel));
            OnPropertyChanged(nameof(TotalIncompleteLabel));
            OnPropertyChanged(nameof(BalanceDisplayCents));
            OnPropertyChanged(nameof(HeroEndLabel));
            NotifyPortfolioPoints();                            // the chart's times and values, in the new language
            OnPropertyChanged(nameof(SendBalancesFromLabel));   // "Balances from …" above the Send picker
            OnPropertyChanged(nameof(EmptyHoldingsToggleText)); // "Show N more coins at zero"
            RebuildFilteredActivity();   // the day headings: Today, Yesterday
            OnPropertyChanged(nameof(UpdateBannerText));   // "a new version is ready", in the new language
            MarkMoneroUnreadReason();           // the XMR row's reason, in the new language
            _ = RefreshPortfolioChartAsync();   // the chart's note and status are prose
            RefreshHoldings();     // re-render money labels (Fx.Money/Price) in the new locale
            RecalcBalance();
            BuildGuide(); // the guide reads in the wallet's language
            RelocalizeVenues();   // the Buy and P2P lists' lines
            OnPropertyChanged(nameof(SendErrorShown));   // a send error on screen, in the new language
            OnPropertyChanged(nameof(StakeErrorShown));
            if (SendReceipt is { } receipt) SendReceipt = receipt with { };
            RefreshPrivateSendPlan();  // its steps and limits are prose, not codes
            RefreshMoneroNodeStatus(); // its wording is prose, not a code
            BuildCounterparties();     // the disclosure list is prose too
            if (IsUnlocked)
                PushActivity("Settings", "Language",
                    Loc.Languages.FirstOrDefault(l => l.Code == value)?.Name ?? value, "changed", "now");
        }
    }

    /// <summary>The in-app guide, in the wallet's current language (English fallback). Rebuilt when
    /// the language changes so the documentation always matches the chosen interface language.</summary>
    public ObservableCollection<GuideSection> GuideSections { get; } = [];

    private void BuildGuide()
    {
        GuideSections.Clear();
        foreach (var section in GuideContent.For(Loc.Instance.CurrentCode)) GuideSections.Add(section);
    }

    public IReadOnlyList<Loc.Language> Languages => Loc.Languages;

    // --- Display currency ---------------------------------------------------
    public IReadOnlyList<Fx.Currency> Currencies => Fx.Currencies;

    /// <summary>The chosen fiat's symbol, bound where the UI shows a "$" prefix.</summary>
    public string CurrencySymbol => Fx.Symbol;

    /// <summary>"&lt;total balance&gt; · &lt;currency&gt;" caption above the balance. The wording comes from the
    /// translation table and the currency is appended live — the caption used to be hardcoded English,
    /// so the very first line of the wallet stayed in English no matter the language, and the
    /// translated values had "· USD" baked in, which was simply wrong once the display currency was
    /// anything else.</summary>
    public string TotalBalanceCaption => $"{Loc.Instance["common.total"]} · {Fx.Code}";

    /// <summary>Fiat to show balances in. Prices stay USD internally; <see cref="Fx"/> converts.</summary>
    public string CurrencyCode
    {
        get => _uiSettings.Currency;
        set
        {
            if (_uiSettings.Currency == value || Fx.Currencies.All(c => c.Code != value)) return;
            _uiSettings.Currency = value;
            _uiSettings.Save();
            OnPropertyChanged();
            if (IsUnlocked) PushActivity("Settings", "Currency", value, "changed", "now");
            _ = ApplyCurrencyAsync();
        }
    }

    private readonly FxRateCache _fxCache = new();

    /// <summary>
    /// Shows the chosen currency at once from the rates this device last read — no network in between —
    /// then reads fresh rates. Until a rate for it is known the figures stay in US dollars and the
    /// caption says USD: a rate that failed to load used to be taken as 1.0, and dollars were drawn under
    /// the yuan's or the hryvnia's symbol.
    /// </summary>
    private async Task ApplyCurrencyAsync()
    {
        UseCachedCurrency();
        await RefreshFxRatesAsync(force: true);
    }

    /// <summary>The chosen currency from the saved rates (or dollars), applied and repainted now.</summary>
    private void UseCachedCurrency()
    {
        Fx.Use(_uiSettings.Currency, _fxCache.RateFor(_uiSettings.Currency));
        RepaintMoney();
    }

    private int _fxReading;

    /// <summary>
    /// Reads fresh USD→fiat rates when the shown ones are older than an hour, or are not yet the chosen
    /// currency's — called with every market refresh, so a rate that could not be read (Tor still
    /// starting, the kill-switch holding, a server down) is asked for again within a minute instead of
    /// never. A failed read changes nothing on screen.
    /// </summary>
    private async Task RefreshFxRatesAsync(bool force = false)
    {
        var wanted = _uiSettings.Currency;
        if (wanted == "USD")
        {
            if (Fx.Code != "USD") { Fx.Use("USD", 1m); RepaintMoney(); }
            return;
        }
        if (!force && Fx.Code == wanted && DateTimeOffset.UtcNow - _fxCache.At < TimeSpan.FromHours(1)) return;
        if (Interlocked.Exchange(ref _fxReading, 1) == 1) return;
        try
        {
            var rates = await _rates.GetFiatRatesAsync();
            if (rates is null) return;
            _fxCache.Save(rates);
            var code = _uiSettings.Currency;   // the user may have picked another while this was out
            var before = (Fx.Code, Fx.Rate);
            Fx.Use(code, rates.TryGetValue(code, out var r) ? r : null);
            if ((Fx.Code, Fx.Rate) != before) RepaintMoney();
        }
        finally
        {
            Interlocked.Exchange(ref _fxReading, 0);
        }
    }

    /// <summary>Every money figure redrawn in the current <see cref="Fx"/> currency and the theme's colours, from the
    /// prices and balances already held — no network call, so a change shows in the same frame.</summary>
    private void RepaintMoney()
    {
        OnPropertyChanged(nameof(CurrencySymbol));
        OnPropertyChanged(nameof(TotalBalanceCaption));
        NotifyPortfolioPoints();   // the chart's values under the pointer, in the new currency
        RefreshHoldings();         // holdings rows re-read the rate
        RecalcBalance();
        // Market rows format their price when drawn; handing the list a copy of each makes it draw again.
        for (var i = 0; i < Market.Count; i++) Market[i] = Market[i] with { };
        ApplyMarketHoldings();
        RebuildMarketOverview();
        RepaintOpenChart();
        LoadPriceAlerts();         // their prices are written in the currency too
        NotifyFiatEntry();
    }

    /// <summary>Selected colour theme; repaints every themed surface immediately.</summary>
    public string ThemeId
    {
        get => Theming.Current;
        set
        {
            if (Theming.Current == value || !Theming.IsKnown(value)) return;
            var before = Theming.StateHexes();
            Theming.Apply(value);
            RepaintStates(before);
            _uiSettings.Theme = value;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { RepaintMoney(); RebuildRecentActivity(); RebuildFilteredActivity(); },
                Avalonia.Threading.DispatcherPriority.Background);
            _uiSettings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ThemeSwatches));
            // Theme changes are not real wallet events — logging them spammed the activity feed with
            // "Theme Appearance changed" rows that read like a developer log, so they're no longer logged.
        }
    }

    /// <summary>State colours are kept as values, not theme keys, so a switch has to replace each with the
    /// new theme's colour for the same state; left alone, a dark theme's green stays on a light page.</summary>
    private void RepaintStates(IReadOnlyList<string> before)
    {
        var after = Theming.StateHexes();
        string Now(string colour)
        {
            for (var i = 0; i < before.Count; i++) if (before[i] == colour) return after[i];
            return colour;
        }

        ConnectionChipColor = Now(ConnectionChipColor);
        TorStatusColor = Now(TorStatusColor);
        TorCheckColor = Now(TorCheckColor);
        ProxyStatusColor = Now(ProxyStatusColor);
        MoneroStatusColor = Now(MoneroStatusColor);
        MoneroNodeStatusColor = Now(MoneroNodeStatusColor);
        EndpointStatusColor = Now(EndpointStatusColor);
        EndpointTestColor = Now(EndpointTestColor);
        ServerSetColor = Now(ServerSetColor);
        SyncMessageColor = Now(SyncMessageColor);
        KeyFileMessageColor = Now(KeyFileMessageColor);
        SecurityScoreColor = Now(SecurityScoreColor);
        PrivacyGradeColor = Now(PrivacyGradeColor);
        SendPrivacyColor = Now(SendPrivacyColor);
        SendSafetyColor = Now(SendSafetyColor);
        AssetStatusColor = Now(AssetStatusColor);

        // The Receive list reads its colour when a row is drawn; a copy of the row is drawn again.
        for (var i = 0; i < Accounts.Count; i++) Accounts[i] = Accounts[i] with { };
    }

    public IReadOnlyList<Theming.ThemeOption> ThemeOptions => Theming.Themes;

    // --- Navigation panel placement ----------------------------------------
    public IReadOnlyList<string> SidebarPositions { get; } = ["Left", "Right", "Top", "Bottom"];

    /// <summary>Motion toggle, persisted. Drives every looping sticker via <see cref="LottieRepeat"/>.</summary>
    public bool AnimationsEnabled
    {
        get => _uiSettings.AnimationsEnabled;
        set
        {
            if (_uiSettings.AnimationsEnabled == value) return;
            _uiSettings.AnimationsEnabled = value;
            _uiSettings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(LottieRepeat));
            OnPropertyChanged(nameof(AuroraVisible));
            OnPropertyChanged(nameof(FloatingCrystalsVisible));
            OnPropertyChanged(nameof(CrystalGlintsVisible));
            OnPropertyChanged(nameof(CardShineVisible));
            if (IsUnlocked) PushActivity("Settings", "Animations", value ? "on" : "off", "changed", "now");
        }
    }

    /// <summary>Stickers (Lottie) shown at all — off by default; the window leaves every sticker out
    /// without them. While shown, they loop only when motion is on too (<see cref="LottieRepeat"/>).</summary>
    public bool StickersEnabled
    {
        get => _uiSettings.StickersEnabled;
        set
        {
            if (_uiSettings.StickersEnabled == value) return;
            _uiSettings.StickersEnabled = value;
            _uiSettings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(LottieRepeat));
        }
    }

    /// <summary>Soft drifting aurora glow — individual, gated by the master motion toggle. Off by default.</summary>
    public bool AuroraEnabled
    {
        get => _uiSettings.AuroraEnabled;
        set
        {
            if (_uiSettings.AuroraEnabled == value) return;
            _uiSettings.AuroraEnabled = value;
            _uiSettings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(AuroraVisible));
        }
    }

    /// <summary>The aurora glow shows only when both the master motion toggle and the aurora toggle are on.</summary>
    public bool AuroraVisible => AnimationsEnabled && AuroraEnabled;

    /// <summary>Crystals floating up behind the page — individual, gated by the master motion toggle.</summary>
    public bool FloatingCrystals
    {
        get => _uiSettings.FloatingCrystals;
        set
        {
            if (_uiSettings.FloatingCrystals == value) return;
            _uiSettings.FloatingCrystals = value;
            _uiSettings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(FloatingCrystalsVisible));
        }
    }

    /// <summary>Twinkling glints — individual, gated by the master motion toggle.</summary>
    public bool CrystalGlints
    {
        get => _uiSettings.CrystalGlints;
        set
        {
            if (_uiSettings.CrystalGlints == value) return;
            _uiSettings.CrystalGlints = value;
            _uiSettings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(CrystalGlintsVisible));
        }
    }

    /// <summary>The sweep of light across the balance card — individual, gated by the master motion toggle.</summary>
    public bool CardShine
    {
        get => _uiSettings.CardShine;
        set
        {
            if (_uiSettings.CardShine == value) return;
            _uiSettings.CardShine = value;
            _uiSettings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(CardShineVisible));
        }
    }

    public bool FloatingCrystalsVisible => AnimationsEnabled && FloatingCrystals;
    public bool CrystalGlintsVisible => AnimationsEnabled && CrystalGlints;
    public bool CardShineVisible => AnimationsEnabled && CardShine;

    /// <summary>-1 = loop forever (stickers on); 0 = play once and settle. Off if either the master or
    /// the sticker toggle is disabled.</summary>
    public int LottieRepeat => AnimationsEnabled && StickersEnabled ? -1 : 0;

    /// <summary>Where the navigation panel sits. Persisted like the theme.</summary>
    public string SidebarPosition
    {
        get => _uiSettings.SidebarPosition;
        set
        {
            if (_uiSettings.SidebarPosition == value || !SidebarPositions.Contains(value)) return;
            _uiSettings.SidebarPosition = value;
            _uiSettings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(SidebarDock));
            OnPropertyChanged(nameof(IsSidebarVertical));
            OnPropertyChanged(nameof(IsSidebarHorizontal));
            OnPropertyChanged(nameof(IsDesktopHorizontalNav));
            if (IsUnlocked) PushActivity("Settings", "Nav panel", value, "changed", "now");
        }
    }

    /// <summary>Idle auto-lock, in minutes; 0 = never. Persisted; the window reads it to arm the
    /// timer, and re-reads whenever it changes (see MainWindow.OnViewModelPropertyChanged).</summary>
    public IReadOnlyList<string> AutoLockOptions { get; } =
        ["Off", "1 minute", "5 minutes", "15 minutes", "30 minutes", "1 hour"];

    private static readonly Dictionary<string, int> AutoLockMap = new()
    {
        ["Off"] = 0, ["1 minute"] = 1, ["5 minutes"] = 5, ["15 minutes"] = 15, ["30 minutes"] = 30, ["1 hour"] = 60,
    };

    public string AutoLockChoice
    {
        get => AutoLockMap.FirstOrDefault(kv => kv.Value == _uiSettings.AutoLockMinutes).Key ?? "5 minutes";
        set
        {
            if (!AutoLockMap.TryGetValue(value, out var minutes) || minutes == _uiSettings.AutoLockMinutes) return;
            _uiSettings.AutoLockMinutes = minutes;
            _uiSettings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(AutoLockMinutes));
            OnPropertyChanged(nameof(AutoLockLabel));
            if (IsUnlocked) PushActivity("Security", "Auto-lock", value, "changed", "now");
        }
    }

    public int AutoLockMinutes => _uiSettings.AutoLockMinutes;

    /// <summary>The idle interval as a LOCALIZED duration ("5 хв" / "1 год"), for display — the picker
    /// values themselves stay English keys. Fixes "5 minutes" showing in a non-English UI.</summary>
    public string AutoLockDurationLabel => _uiSettings.AutoLockMinutes switch
    {
        0 => Loc.Instance["sec.autoLockOff2"],
        60 => $"1 {Loc.Instance["unit.hour"]}",
        var m => $"{m} {Loc.Instance["unit.min"]}",
    };

    public string AutoLockLabel => _uiSettings.AutoLockMinutes == 0
        ? "Auto-lock · off"
        : $"Auto-lock · {AutoLockDurationLabel} idle";

    // ---- Privacy: custom SOCKS proxy, IP family, clipboard auto-clear ----

    [ObservableProperty] private string _proxyStatus = string.Empty;
    [ObservableProperty] private string _proxyStatusColor = Theming.MutedHex;

    /// <summary>Route traffic through a user-supplied SOCKS5 proxy instead of the bundled Tor.</summary>
    public bool CustomProxyEnabled
    {
        get => _uiSettings.CustomProxyEnabled;
        set
        {
            if (_uiSettings.CustomProxyEnabled == value) return;
            _uiSettings.CustomProxyEnabled = value;
            _uiSettings.Save();
            OnPropertyChanged();
            ApplyCustomProxy();
        }
    }

    /// <summary>The user's SOCKS5 proxy string; "host:port" or a full socks5:// URI.</summary>
    public string CustomProxyUri
    {
        get => _uiSettings.CustomProxyUri;
        set
        {
            if (_uiSettings.CustomProxyUri == value) return;
            _uiSettings.CustomProxyUri = value ?? string.Empty;
            _uiSettings.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>Tor-only kill-switch: when on, any request that would hit clearnet is refused
    /// (fail-closed), so turning Tor off or a dropped Tor circuit never silently de-anonymises you.</summary>
    public bool TorOnly
    {
        get => _uiSettings.TorOnlyMode;
        set
        {
            if (_uiSettings.TorOnlyMode == value) return;
            _uiSettings.TorOnlyMode = value;
            _uiSettings.Save();
            OnPropertyChanged();
            PublicHttp.SetRequireProxy(value);
            RefreshConnectionChip();
            OnPropertyChanged(nameof(TorOnlyStatus));
            OnPropertyChanged(nameof(ShowSendClearnetNote));
            if (IsUnlocked) PushActivity("Security", "Tor-only", value ? "on" : "off",
                value ? "clearnet blocked" : "clearnet allowed", "now");
            // Turning it on with Tor still off would block everything until Tor connects — so start Tor.
            // Not on the phone, which has no Tor to start: there the switch blocks until the user's own
            // SOCKS proxy (Orbot) is set, and the chip says so instead of claiming Tor is on.
            if (value && !TorEnabled && !CustomProxyEnabled && HasBundledServices)
            {
                TorEnabled = true;
                if (StartTorAutomatically) _ = ApplyTorAsync();
            }
            RefreshPrivateSendPlan();
            RefreshMoneroNodeStatus();
            _ = RefreshMarketAsync();
        }
    }

    /// <summary>One-line explanation shown under the Tor-only toggle. A proxy of the user's own (Orbot on
    /// the phone) carries the traffic as surely as the bundled Tor, and is named as such rather than as
    /// "blocked until Tor connects".</summary>
    public string TorOnlyStatus => !TorOnly
        ? Loc.Instance["priv.torOnlyOff"]
        : TorEnabled ? Loc.Instance["priv.torOnlyOn"]
        : EffectiveCustomProxy() is not null ? Loc.Instance["priv.torOnlyProxy"]
        : Loc.Instance["priv.torOnlyBlocked"];

    // ---- Verify Tor: prove the wallet's traffic really exits through Tor (read-only check) ----
    [ObservableProperty] private string _torCheckStatus = string.Empty;
    [ObservableProperty] private string _torCheckColor = Theming.MutedHex;
    [ObservableProperty] private bool _torChecking;

    /// <summary>Asks check.torproject.org (through the wallet's own shared client, so it takes the exact
    /// same route as every balance/price call) whether this exit is a Tor node — the honest proof that
    /// the anonymity toggle is actually doing something. With Tor-only on and Tor down the request is
    /// blocked by the kill-switch, which the result reports as "blocked (kill-switch working)".</summary>
    [RelayCommand]
    private async Task VerifyTorAsync()
    {
        if (TorChecking) return;
        TorChecking = true;
        TorCheckStatus = Loc.Instance["priv.torCheckRunning"];
        TorCheckColor = Theming.MutedHex;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var res = await PublicHttp.For(PublicHttp.NetworkPurpose.Maintenance)
                .GetAsync("https://check.torproject.org/api/ip", cts.Token);
            var body = (await res.Content.ReadAsStringAsync(cts.Token))
                .Replace(" ", "").Replace("\n", "").ToLowerInvariant();
            if (body.Contains("\"istor\":true"))
            {
                TorCheckStatus = Loc.Instance["priv.torCheckOk"];
                TorCheckColor = Theming.OkHex;
            }
            else
            {
                TorCheckStatus = Loc.Instance["priv.torCheckNo"];
                TorCheckColor = Theming.WarnHex;
            }
        }
        catch
        {
            // Tor-only + Tor off → the kill-switch refused the request. That's success, not failure.
            TorCheckStatus = TorOnly && !TorEnabled
                ? Loc.Instance["priv.torCheckBlocked"]
                : Loc.Instance["priv.torCheckFail"];
            TorCheckColor = TorOnly && !TorEnabled ? Theming.OkHex : Theming.DangerHex;
        }
        finally
        {
            TorChecking = false;
        }
    }

    /// <summary>Normalises "host:port" or a socks URI into one that resolves names at the proxy, or null
    /// if invalid (see <see cref="PublicHttp.NormalizeProxy"/>).</summary>
    private static string? NormalizeProxyUri(string? raw) => PublicHttp.NormalizeProxy(raw);

    /// <summary>The custom proxy URI if it's enabled and valid, otherwise null.</summary>
    private string? EffectiveCustomProxy() =>
        CustomProxyEnabled ? NormalizeProxyUri(CustomProxyUri) : null;

    [RelayCommand]
    private void ApplyCustomProxy()
    {
        OnPropertyChanged(nameof(TorOnlyStatus));   // it names the proxy as the route when there is one
        if (!CustomProxyEnabled)
        {
            // Hand routing back to Tor (its proxy if on, else direct).
            PublicHttp.SetProxy(TorEnabled ? _tor.ProxyUri : null);
            RefreshConnectionChip();
            ProxyStatus = string.Empty;
            _ = RefreshMarketAsync();
            return;
        }

        var normalized = EffectiveCustomProxy();
        if (normalized is null)
        {
            ProxyStatus = "Enter a valid SOCKS proxy, e.g. socks5://127.0.0.1:9050";
            ProxyStatusColor = Theming.DangerHex;
            return;
        }

        // A custom proxy and the bundled Tor are mutually exclusive routes.
        if (TorEnabled)
        {
            TorEnabled = false;
            _tor.Stop();
            TorStatus = "Off · using your custom proxy instead";
            TorStatusColor = Theming.WarnHex;
        }

        PublicHttp.SetProxy(normalized);
        RefreshConnectionChip();
        ProxyStatus = $"Routing through {normalized}";
        ProxyStatusColor = Theming.OkHex;
        if (IsUnlocked) PushActivity("Security", "Proxy", "on", normalized, "now");
        _ = RefreshMarketAsync();
    }

    public System.Collections.Generic.IReadOnlyList<string> IpModeOptions { get; } =
        new[] { "Automatic", "IPv4 only", "IPv6 only" };

    /// <summary>Which IP family direct connections may use. Persisted; applied immediately.</summary>
    public string IpModeChoice
    {
        get => _uiSettings.IpMode switch
        {
            "ipv4" => "IPv4 only",
            "ipv6" => "IPv6 only",
            _ => "Automatic",
        };
        set
        {
            var code = value switch { "IPv4 only" => "ipv4", "IPv6 only" => "ipv6", _ => "auto" };
            if (_uiSettings.IpMode == code) return;
            _uiSettings.IpMode = code;
            Avalonia.Threading.Dispatcher.UIThread.Post(RefreshConnectionChip);
            _uiSettings.Save();
            OnPropertyChanged();
            PublicHttp.SetIpPreference(PublicHttp.ParseIpMode(code));
            if (IsUnlocked) PushActivity("Security", "IP version", value, "changed", "now");
            _ = RefreshMarketAsync();
        }
    }

    private static readonly Dictionary<string, int> ClipboardClearMap = new()
    {
        ["Never"] = 0, ["30 seconds"] = 30, ["45 seconds"] = 45, ["1 minute"] = 60, ["2 minutes"] = 120,
    };

    public System.Collections.Generic.IReadOnlyList<string> ClipboardClearOptions { get; } =
        new[] { "Never", "30 seconds", "45 seconds", "1 minute", "2 minutes" };

    /// <summary>Start each unlock with balances hidden. Persisted.</summary>
    public bool HideBalancesDefault
    {
        get => _uiSettings.HideBalancesDefault;
        set
        {
            if (_uiSettings.HideBalancesDefault == value) return;
            _uiSettings.HideBalancesDefault = value;
            _uiSettings.Save();
            OnPropertyChanged();
            if (value) IsBalanceHidden = true;
        }
    }

    /// <summary>Lock the vault the moment the window is minimized. Persisted; the window reads it.</summary>
    /// <summary>The lock screen's line — one of several in Phobia's voice, a new one each time it locks.</summary>
    [ObservableProperty] private string _unlockTagline = string.Empty;

    private const int UnlockTaglineCount = 8;
    private int _lastTagline = -1;

    /// <summary>Picks the next lock-screen line, never the same one twice in a row.</summary>
    public void PickUnlockTagline()
    {
        int n;
        do { n = Random.Shared.Next(1, UnlockTaglineCount + 1); } while (n == _lastTagline && UnlockTaglineCount > 1);
        _lastTagline = n;
        UnlockTagline = Loc.Instance[$"unlock.tag{n}"];
    }

    /// <summary>Settings: the password is asked again before every send (see <see cref="UiSettings.RequirePasswordForSend"/>).</summary>
    public bool RequirePasswordForSend
    {
        get => _uiSettings.RequirePasswordForSend;
        set
        {
            if (_uiSettings.RequirePasswordForSend == value) return;
            _uiSettings.RequirePasswordForSend = value;
            _uiSettings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(RequirePasswordForSendSwitch));
            if (IsUnlocked) PushActivity("Security", "Send password", value ? "on" : "off", "changed", "now");
            RefreshSecurityChecks();
        }
    }

    /// <summary>The password typed on the Send review. Cleared as soon as it has been checked.</summary>
    [ObservableProperty] private string _sendConfirmPassword = string.Empty;

    /// <summary>
    /// One click for every protection this wallet recommends and the user can switch on: auto-lock, lock
    /// on minimize, clipboard wiping, the send password, Tor and the Tor-only kill-switch, and no
    /// third-party market data. Nothing that needs the user's own input (a duress password, a backup)
    /// is pretended to be done — those stay as rows with their own buttons.
    /// </summary>
    [RelayCommand]
    private void EnableRecommendedSecurity()
    {
        if (_uiSettings.AutoLockMinutes == 0) AutoLockChoice = "5 minutes";
        LockOnMinimize = true;
        if (_uiSettings.ClipboardAutoClearSeconds == 0) ClipboardClearChoice = "45 seconds";
        RequirePasswordForSend = true;
        RichMarketData = false;
        if (!TorEnabled && !CustomProxyEnabled)
        {
            TorEnabled = true;
            if (StartTorAutomatically) _ = ApplyTorAsync();   // the test suite stays offline
        }
        TorOnly = true;
        RefreshSecurityChecks();
        ShowToast(Loc.Instance["sec.allOnDone"], isError: false);
    }

    public bool LockOnMinimize
    {
        get => _uiSettings.LockOnMinimize;
        set
        {
            if (_uiSettings.LockOnMinimize == value) return;
            _uiSettings.LockOnMinimize = value;
            _uiSettings.Save();
            OnPropertyChanged();
            if (IsUnlocked) PushActivity("Security", "Lock on minimize", value ? "on" : "off", "changed", "now");
        }
    }

    /// <summary>Clipboard auto-wipe delay in seconds; 0 = never wiped. Read-only view of the setting.</summary>
    public int ClipboardAutoClearSeconds => _uiSettings.ClipboardAutoClearSeconds;

    /// <summary>How long a copied address stays on the clipboard before it's auto-wiped. Persisted.</summary>
    public string ClipboardClearChoice
    {
        get => ClipboardClearMap.FirstOrDefault(kv => kv.Value == _uiSettings.ClipboardAutoClearSeconds).Key
               ?? "45 seconds";
        set
        {
            if (!ClipboardClearMap.TryGetValue(value, out var secs) ||
                secs == _uiSettings.ClipboardAutoClearSeconds) return;
            _uiSettings.ClipboardAutoClearSeconds = secs;
            _uiSettings.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>A user-chosen name for this wallet, shown in the top bar. Persisted.</summary>
    public string WalletName
    {
        get => _uiSettings.WalletName;
        set
        {
            if (_uiSettings.WalletName == value) return;
            _uiSettings.WalletName = value ?? "";
            _uiSettings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(WalletTitle));
            OnPropertyChanged(nameof(HasWalletName));
        }
    }

    /// <summary>The top-bar identity: the chosen wallet name, or the brand when none is set.</summary>
    public string WalletTitle =>
        string.IsNullOrWhiteSpace(_uiSettings.WalletName) ? "UMBRELLA WALLET" : _uiSettings.WalletName.ToUpperInvariant();

    public bool HasWalletName => !string.IsNullOrWhiteSpace(_uiSettings.WalletName);

    // Mobile mode forces a bottom tab bar regardless of the saved SidebarPosition, so the phone
    // layout is consistent; the user's real preference is untouched and returns when it's turned off.
    public Dock SidebarDock => MobileMode ? Dock.Bottom : SidebarPosition switch
    {
        "Right" => Dock.Right,
        "Top" => Dock.Top,
        "Bottom" => Dock.Bottom,
        _ => Dock.Left,
    };

    /// <summary>
    /// Left and right keep the tall panel; top and bottom switch to a compact horizontal bar,
    /// because a 248px-wide column laid on its side would eat most of the window height. Mobile mode
    /// is always horizontal (a bottom bar).
    /// </summary>
    public bool IsSidebarVertical => !MobileMode && SidebarPosition is "Left" or "Right";

    public bool IsSidebarHorizontal => !IsSidebarVertical;

    /// <summary>The dedicated phone tab bar (icons) shows only in mobile mode.</summary>
    public bool IsMobileNav => MobileMode;

    /// <summary>The desktop text-chip bar shows for Top/Bottom desktop layouts, but never in mobile —
    /// there the icon tab bar takes over.</summary>
    public bool IsDesktopHorizontalNav => IsSidebarHorizontal && !MobileMode;

    /// <summary>Phone-style compact layout on the desktop: a narrow centred column and a bottom tab
    /// bar in a phone-sized window (the window itself is resized by the view). Persisted.</summary>
    public bool MobileMode
    {
        get => _uiSettings.MobileMode;
        set
        {
            if (_uiSettings.MobileMode == value) return;
            _uiSettings.MobileMode = value;
            _uiSettings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(SidebarDock));
            OnPropertyChanged(nameof(IsSidebarVertical));
            OnPropertyChanged(nameof(IsSidebarHorizontal));
            OnPropertyChanged(nameof(IsMobileNav));
            OnPropertyChanged(nameof(IsDesktopHorizontalNav));
            OnPropertyChanged(nameof(ContentMaxWidth));
            OnPropertyChanged(nameof(FormPageMinWidth));
            OnPropertyChanged(nameof(QuickActionColumns));
            OnPropertyChanged(nameof(ShowSideRail));
            if (!value) IsMoreSheetOpen = false;
            if (IsUnlocked) PushActivity("Settings", "Layout", value ? "mobile" : "desktop", "changed", "now");
        }
    }

    /// <summary>Width cap for the main dashboard column — a phone-like column in mobile mode, the
    /// roomy desktop width otherwise.</summary>
    public double ContentMaxWidth => MobileMode ? 460 : 1120;

    /// <summary>
    /// How wide the Send and Swap forms stay in the desktop window. The content column is centred on its
    /// widest child, so a form used to be as wide as whatever it happened to show: Swap shrank to a narrow
    /// strip the moment its introductory note was closed. The phone layout takes the width it is given.
    /// </summary>
    public double FormPageMinWidth => MobileMode ? 0 : 580;

    /// <summary>The quick-action tiles wrap to two columns on the narrow phone layout so their
    /// labels don't clip; four across on the desktop.</summary>
    public int QuickActionColumns => MobileMode ? 2 : 4;

    // The in-app logos are Controls/BrandMark, tinted by the theme; only the desktop icon
    // (umbrella.ico) keeps fixed colours.


    private static readonly Dictionary<string, Bitmap> AssetCache = [];

    private static Bitmap LoadAsset(string name)
    {
        if (AssetCache.TryGetValue(name, out var cached)) return cached;
        var bitmap = new Bitmap(AssetLoader.Open(
            new Uri($"avares://Umbrella.Wallet.App/Assets/{name}")));
        AssetCache[name] = bitmap;
        return bitmap;
    }

    // Settings tab: appearance (theme + language), kept separate so it is easy to find.
    public bool IsTabAppearance => SettingsTab == "Appearance";

    // Settings is split into panes so nothing important (the danger zone especially) ends up
    // buried at the bottom of one very long scroll.
    [ObservableProperty] private string _settingsTab = "Appearance";

    public bool IsTabWallets => SettingsTab == "Wallets";
    public bool IsTabSecurity => SettingsTab == "Security";
    public bool IsTabPrivacy => SettingsTab == "Privacy";
    public bool IsTabBackup => SettingsTab == "Backup";
    public bool IsTabGuide => SettingsTab == "Guide";
    public bool IsTabDanger => SettingsTab == "Danger";

    partial void OnSettingsTabChanged(string value)
    {
        OnPropertyChanged(nameof(IsTabAppearance));
        OnPropertyChanged(nameof(IsTabWallets));
        OnPropertyChanged(nameof(IsTabSecurity));
        OnPropertyChanged(nameof(IsTabPrivacy));
        OnPropertyChanged(nameof(IsTabBackup));
        OnPropertyChanged(nameof(IsTabGuide));
        OnPropertyChanged(nameof(IsTabDanger));

        // Leaving the backup pane must drop any revealed secret from the screen.
        if (value != "Backup")
        {
            SettingsRevealedPhrase = string.Empty;
            IsSettingsPhraseVisible = false;
            ClearPhraseCheck();
            HideMoneroKeys();
        }
    }

    [RelayCommand]
    private void SelectSettingsTab(string tab) => SettingsTab = tab;

    /// <summary>Jump straight to the wallet switcher (Settings → Wallets) from the sidebar.</summary>
    [RelayCommand]
    private void OpenWallets()
    {
        SettingsTab = "Wallets";
        SelectSection("Settings");
    }

    // --- Developer fee -------------------------------------------------------
    // Baked into the build (DeveloperFeeConfig): the recipient address is obfuscated and never shown
    // in the UI. The fee percentage is still disclosed in the send review before the user confirms.
    private readonly DeveloperFeeConfig _devFee = DeveloperFeeConfig.Load();

    /// <summary>Version shown in the status bar — read from the assembly so it never drifts from the csproj.</summary>
    public string AppVersionLabel => $"Noro {VersionDisplay} · Altumptic";

    /// <summary>Just the version, for the sidebar's foot.</summary>
    public string AppVersionShort => VersionDisplay;

    /// <summary>The version as the tag and the file names carry it: "v4.10.0-beta.10".</summary>
    private static string VersionDisplay => $"v{CurrentVersion}";

    /// <summary>The full version with any pre-release label ("4.10.0-beta.1"), from the informational
    /// version the build stamps (without its "+commit" suffix).</summary>
    private static string CurrentVersion
    {
        get
        {
            var info = typeof(MainViewModel).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                .FirstOrDefault()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                var plus = info.IndexOf('+');
                return plus >= 0 ? info[..plus] : info;
            }
            return typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.8.0";
        }
    }

    // ETH send flow: quote → explicit confirm → broadcast result.
    [ObservableProperty] private bool _hasSendQuote;
    [ObservableProperty] private string _sendQuoteSummary = string.Empty;
    [ObservableProperty] private string _sendQuoteFee = string.Empty;

    // --- "What will happen": the send review, itemised -------------------------------------------
    /// <summary>Each line of the simulation, already formatted and translated.</summary>
    public ObservableCollection<SendSimulationRow> SendSimulationRows { get; } = [];

    /// <summary>Advisory notes — an emptied balance, an outsized fee, dust change.</summary>
    public ObservableCollection<string> SendSimulationWarnings { get; } = [];

    public bool HasSendSimulation => SendSimulationRows.Count > 0;

    /// <summary>
    /// Fills the simulation from the numbers the quote already produced. Pure presentation: it signs
    /// nothing, decides nothing, and every warning is advisory.
    /// </summary>
    private void BuildSendSimulation(
        decimal balance, decimal amount, decimal networkFee, string symbol,
        decimal changeReturned = 0m, decimal dustThreshold = 0m)
    {
        SendSimulationRows.Clear();
        SendSimulationWarnings.Clear();

        var sim = SendSimulation.Build(balance, amount, networkFee, changeReturned, dustThreshold);
        _reviewFeeText = networkFee > 0 ? $"{Fmt(networkFee)} {symbol}" : string.Empty;
        (_reviewFee, _reviewFeeSymbol) = (networkFee, symbol);

        foreach (var e in sim.Effects)
        {
            var label = e.Kind switch
            {
                SendEffectKind.Recipient => Loc.Instance["sim.recipient"],
                SendEffectKind.NetworkFee => Loc.Instance["sim.fee"],
                SendEffectKind.TotalLeaving => Loc.Instance["sim.total"],
                SendEffectKind.ChangeReturned => Loc.Instance["sim.change"],
                _ => Loc.Instance["sim.after"],
            };
            var hint = e.Kind == SendEffectKind.ChangeReturned ? Loc.Instance["sim.changeHint"] : string.Empty;
            var emphasis = e.Kind is SendEffectKind.TotalLeaving or SendEffectKind.BalanceAfter;

            var outflow = e.Kind is SendEffectKind.NetworkFee or SendEffectKind.TotalLeaving;
            SendSimulationRows.Add(new SendSimulationRow(
                label, $"{(outflow ? "−" : string.Empty)}{Fmt(e.Amount)} {symbol}", hint, emphasis, outflow));
        }

        foreach (var w in sim.Warnings)
        {
            SendSimulationWarnings.Add(w.Kind switch
            {
                SendWarningKind.EmptiesBalance =>
                    string.Format(Loc.Instance["sim.warnEmpties"], symbol),
                SendWarningKind.FeeIsLargeShareOfAmount =>
                    string.Format(Loc.Instance["sim.warnFee"], $"{w.Value:P0}"),
                SendWarningKind.FeeExceedsAmount =>
                    string.Format(Loc.Instance["sim.warnFeeOver"], $"{Fmt(networkFee)} {symbol}", $"{Fmt(amount)} {symbol}"),
                SendWarningKind.ChangeIsDust =>
                    Loc.Instance["sim.warnDust"],
                _ =>
                    string.Format(Loc.Instance["sim.warnExceeds"], $"{Fmt(w.Value)} {symbol}"),
            });
        }

        OnPropertyChanged(nameof(HasSendSimulation));
        OnPropertyChanged(nameof(HasSendReviewWarnings));
    }

    private void ClearSendSimulation()
    {
        SendSimulationRows.Clear();
        SendSimulationWarnings.Clear();
        OnPropertyChanged(nameof(HasSendSimulation));
        OnPropertyChanged(nameof(HasSendReviewWarnings));
    }
    [ObservableProperty] private string _sendSuccess = string.Empty;
    private EthSendQuote? _sendQuote;
    private BtcSendQuote? _btcQuote;
    // The HD spend plan behind the pending BTC/LTC quote: the exact inputs (drawn from every owned
    // address) and request that Confirm signs — so nothing is re-selected between review and broadcast.
    private UtxoSpendPlan? _btcPlan;
    private UtxoSpendRequest? _btcRequest;
    private string? _btcPlanSymbol;
    private SolSendQuote? _solQuote;
    private TronSendQuote? _tronQuote;
    private TonSendQuote? _tonQuote;
    private SplSendQuote? _splQuote;
    private DotSendQuote? _dotQuote;
    private AdaSendQuote? _adaQuote;
    private XlmSendQuote? _xlmQuote;
    private NanoSendQuote? _nanoQuote;
    private NearSendQuote? _nearQuote;
    private XrpSendQuote? _xrpQuote;
    private AtomSendQuote? _atomQuote;
    private ZecSendQuote? _zecQuote;
    private DcrSendQuote? _dcrQuote;
    private string _sendSymbol = "ETH";
    private decimal _moneroAmount;
    private string _moneroTo = string.Empty;
    // Validated developer fee for the pending XMR send (second destination in the same tx).
    private string? _moneroFeeTo;
    private decimal _moneroFeeAmount;

    // Monero wallet service (bundled monero-wallet-rpc) — real balance and sending.
    [ObservableProperty] private bool _moneroEnabled;
    [ObservableProperty] private string _moneroStatus = "Monero wallet service is off";
    [ObservableProperty] private string _moneroStatusColor = Theming.MutedHex;

    // Monero keys export (password-gated, like the seed phrase).
    [ObservableProperty] private bool _isMoneroKeysVisible;
    [ObservableProperty] private string _moneroAddress = string.Empty;
    [ObservableProperty] private string _moneroSpendKey = string.Empty;
    [ObservableProperty] private string _moneroViewKey = string.Empty;

    // Onboarding is a small state machine of full-screen pages (no sidebar) rather than a pile
    // of cards stacked over the workspace: Welcome → Create/Import → (Backup) → Workspace.
    [ObservableProperty] private string _setupStage = "Welcome"; // Welcome | Create | Import
    [ObservableProperty] private bool _pendingPhraseBackup;

    // Settings-only phrase reveal, kept separate so it can NEVER show without a password.
    [ObservableProperty] private string _settingsRevealedPhrase = string.Empty;
    [ObservableProperty] private bool _isSettingsPhraseVisible;

    // Market detail chart (shown when a coin row is clicked).
    [ObservableProperty] private string _selectedMarketSymbol = string.Empty;
    [ObservableProperty] private string _selectedMarketName = string.Empty;
    [ObservableProperty] private string _selectedMarketPriceLabel = string.Empty;
    [ObservableProperty] private string _selectedMarketChangeLabel = string.Empty;
    [ObservableProperty] private string _selectedMarketChangeColor = Theming.MutedHex;
    [ObservableProperty] private bool _hasChart;
    [ObservableProperty] private bool _isChartLoading;

    /// <summary>Said inside the chart when no price source answered — an empty grid looked broken.</summary>
    [ObservableProperty] private string? _chartUnavailableText;
    [ObservableProperty] private System.Collections.Generic.List<Avalonia.Point> _chartPoints = new();

    /// <summary>Whether the open chart is up over its window — drives the up/down market sticker.</summary>
    [ObservableProperty] private bool _chartIsUp = true;

    // Uniswap-style token stats under the chart (24h high/low/volume from the same Binance feed).
    [ObservableProperty] private bool _hasMarketStats;
    [ObservableProperty] private string _statHigh24h = "—";
    [ObservableProperty] private string _statLow24h = "—";
    [ObservableProperty] private string _statVolume24h = "—";

    // Richer stats from the optional CoinGecko connector (market cap / FDV), only when enabled.
    [ObservableProperty] private bool _hasRichStats;
    [ObservableProperty] private string _statMarketCap = "—";
    [ObservableProperty] private string _statFdv = "—";

    /// <summary>Opt-in market-data connector (CoinGecko) for richer token stats. Persisted; off by
    /// default so the wallet contacts no third party unless the user turns it on.</summary>
    public bool RichMarketData
    {
        get => _uiSettings.RichMarketData;
        set
        {
            if (_uiSettings.RichMarketData == value) return;
            _uiSettings.RichMarketData = value;
            _uiSettings.Save();
            OnPropertyChanged();
            if (!value) HasRichStats = false;
            if (IsUnlocked) PushActivity("Settings", "Market data", value ? "on" : "off", "CoinGecko", "now");
        }
    }

    private string? _unlockedMnemonic;
    // The BIP39 passphrase of the currently-open wallet (empty = the normal wallet). Held in memory
    // only for this session (never persisted — that IS the hidden-wallet deniability) and pushed onto
    // the shared deriver so every derivation uses it. Wiped on lock.
    private string _unlockedPassphrase = "";
    // What this wallet's own records on the device are sealed with (history, activity, swaps, balances,
    // watched addresses, found accounts): its secret and passphrase, so the wallet behind the duress
    // password or a passphrase never opens the real one's. Null while locked.
    private WalletDataKey? _dataKey;
    private WalletDataKey OpenDataKey => _dataKey ?? throw new InvalidOperationException("The wallet is locked.");
    // The other wallets' balances for the switcher, read this session. Kept in memory only: on disk they
    // would have to be sealed with secrets this session does not hold.
    private readonly Dictionary<string, List<BalanceStore.Entry>> _otherWalletBalances = new(StringComparer.Ordinal);
    // One common login password for the whole app: captured on unlock/create so additional wallets
    // reuse it and switching between wallets doesn't re-prompt. Wiped on lock alongside the seed.
    private string? _sessionPassword;
    private readonly WalletRegistry _registry;
    private EncryptedFileSeedVault _vault;
    // Add-wallet flow: while true, a create/import writes an *additional* wallet rather than the first.
    private string? _pendingNewWalletId;
    private string? _previousActiveWalletId;
    private readonly Bip39MnemonicService _mnemonics = new();
    private readonly HdAddressDeriver _deriver = new();
    private readonly PublicChainBalanceClient _balances = new();
    private readonly PublicMarketRatesClient _rates = new();
    private readonly WatchAddressStore _watchStore = new();
    private readonly ActivityStore _activityStore = new();
    private readonly AddressBookStore _addressBook = new();
    /// <summary>Replaced at every unlock: it remembers where each source's history stopped, for one wallet's addresses.</summary>
    private OnChainHistoryClient _history = new();
    // Latest fetched USD prices, snapshotted on each live refresh, so the Send screen can show a fiat
    // equivalent for the amount without re-fetching (roadmap §4).
    private IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> _priceUsd =
        new Dictionary<string, (decimal, decimal)>(StringComparer.OrdinalIgnoreCase);
    // On-chain transactions fetched from explorers for the user's own addresses (incl. ones made
    // before the wallet was ever opened). Merged into the Transactions list, deduped by explorer URL.
    private readonly List<ActivityRowViewModel> _onChainRows = new();
    private readonly BalanceStore _balanceStore = new();
    private readonly MarketCache _marketCache = new();
    private readonly ExchangeCredentialStore _exchangeStore = new();
    private readonly EthTransactionSender _ethSender = new();
    // The UTXO scanner and Bitcoin sender share the ONE deriver (with its ambient passphrase), so a
    // hidden wallet scans, shows and spends the exact same addresses — no call site can drift.
    private readonly BitcoinTransactionSender _btcSender;
    private readonly UtxoAccountScanner _utxoScanner;
    private readonly AddressIndexStore _addrIndex = new();
    // Decides whether a receive address on screen has already been used (secure roadmap 3.3).
    private readonly AddressReuseInspector _reuseInspector = new();
    // Last full UTXO scan per BTC/LTC symbol (all external + internal addresses). Populated by the
    // balance refresh and reused by the send path, so a transfer spends the same discovered set —
    // including internal change — that the shown balance is computed from.
    private readonly Dictionary<string, UtxoScanResult> _utxoScans = new(StringComparer.OrdinalIgnoreCase);
    private readonly SolanaTransactionSender _solSender = new();
    private readonly TronTransactionSender _tronSender = new();
    private readonly TonTransactionSender _tonSender = new();
    private readonly SplTokenSender _splSender = new();
    private readonly PolkadotTransactionSender _dotSender = new();
    private readonly CardanoTransactionSender _adaSender = new();
    private readonly StellarTransactionSender _xlmSender = new();
    private readonly NanoSender _nanoSender = new();
    private readonly NearTransactionSender _nearSender = new();
    private readonly XrpTransactionSender _xrpSender = new();
    private readonly CosmosTransactionSender _atomSender = new();
    private readonly ZcashTransactionSender _zecSender = new();
    private readonly DecredTransactionSender _dcrSender = new();
    private readonly EmbeddedTorService _tor = new();
    private readonly MoneroRpcService _monero = new();
    private CancellationTokenSource? _refreshCts;
    private Avalonia.Threading.DispatcherTimer? _autoRefreshTimer;

    // --- Multi-wallet (Binance-style) ---------------------------------------
    /// <summary>Every wallet on this PC, for the switcher. Each is an independent encrypted vault.</summary>
    public ObservableCollection<WalletListItemViewModel> Wallets { get; } = [];
    public string ActiveWalletLabel => WalletDisplayName(_registry.Active?.Label);

    /// <summary>
    /// A wallet's name as shown. The first wallet is stored as "Main wallet" (the registry never rewrites
    /// it), which read in English in every language; shown, it is the translated name. A name the user
    /// typed is shown exactly as typed.
    /// </summary>
    public static string WalletDisplayName(string? label)
    {
        if (string.IsNullOrWhiteSpace(label) || label == "Main wallet") return Loc.Instance["wallet.mainName"];
        // "Wallet 2" is the name the wallet gave it, not one the user typed: it reads in the wallet's
        // language like "Main wallet" does, instead of English beside a Ukrainian "Основний гаманець".
        var m = System.Text.RegularExpressions.Regex.Match(label, @"^Wallet (\d+)$");
        return m.Success ? string.Format(Loc.Instance["wallet.numbered"], m.Groups[1].Value) : label;
    }

    /// <summary>Whose balances the Send picker shows — the active wallet's, by name.</summary>
    public string SendBalancesFromLabel => string.Format(Loc.Instance["send.balancesFrom"], ActiveWalletLabel);
    public bool HasMultipleWallets => _registry.Wallets.Count > 1;
    /// <summary>Label typed when adding a new wallet.</summary>
    [ObservableProperty] private string _newWalletLabel = string.Empty;
    /// <summary>New label typed when renaming the active wallet.</summary>
    [ObservableProperty] private string _renameWalletLabel = string.Empty;
    /// <summary>True while the create/import onboarding is setting up an additional wallet (so the
    /// onboarding can offer a Cancel back to the existing wallet).</summary>
    [ObservableProperty] private bool _isAddingWallet;

    public bool HasSessionPassword => !string.IsNullOrEmpty(_sessionPassword);
    /// <summary>An additional wallet silently reuses the one app password — but only when we actually
    /// have it. Without it, the password fields must show so the user is never stuck.</summary>
    public bool ReuseAppPassword => IsAddingWallet && HasSessionPassword;
    /// <summary>Whether the create/import screens show the password fields (hidden only when reusing).</summary>
    public bool ShowVaultPasswordFields => !ReuseAppPassword;

    /// <summary>Single place that changes the in-memory app password, so every dependent flag updates.</summary>
    private void SetSessionPassword(string? pw)
    {
        _sessionPassword = pw;
        OnPropertyChanged(nameof(HasSessionPassword));
        OnPropertyChanged(nameof(ReuseAppPassword));
        OnPropertyChanged(nameof(ShowVaultPasswordFields));
    }

    partial void OnIsAddingWalletChanged(bool value)
    {
        OnPropertyChanged(nameof(ReuseAppPassword));
        OnPropertyChanged(nameof(ShowVaultPasswordFields));
    }

    /// <summary>Compatibility overload (tests / callers with a single vault): wraps that vault as the
    /// one-and-only "Main" wallet in a registry rooted beside it.</summary>
    public MainViewModel(EncryptedFileSeedVault vault)
        : this(RegistryForSingleVault(vault))
    {
    }

    private static WalletRegistry RegistryForSingleVault(EncryptedFileSeedVault vault)
    {
        var dir = System.IO.Path.GetDirectoryName(vault.VaultPath) ?? ".";
        return new WalletRegistry(
            System.IO.Path.Combine(dir, "wallets.json"),
            vault.VaultPath,
            id => System.IO.Path.Combine(dir, "wallets", id + ".vault.json"));
    }

    public MainViewModel(WalletRegistry registry)
    {
        // Scanner + Bitcoin sender share the ONE deriver, so a hidden-wallet passphrase (set on it at
        // unlock) drives balance scanning and spending too — the shown, scanned and spent addresses
        // can never disagree.
        _btcSender = new BitcoinTransactionSender(_deriver);
        _utxoScanner = new UtxoAccountScanner(_deriver);

        // Mobile layout is retired on desktop (it was a phone-shaped desktop, not a real mobile
        // platform). Force it off so any previously-saved state can't strand a desktop user.
        if (_uiSettings.MobileMode) { _uiSettings.MobileMode = false; _uiSettings.Save(); }
        Umbrella.Wallet.Infrastructure.Network.BitcoinTransactionSender.PrivateRelay = _uiSettings.PrivateRelay;

        _registry = registry;
        HookNoro();
        _vault = BuildActiveVault();
        SelfHealWallets();
        HasVault = _vault.Exists;
        RefreshWalletList();
        StatusMessage = HasVault
            ? "Local vault found · unlock to load live balances"
            : "Create or import a BIP39 wallet · keys stay on this PC";

        foreach (var chain in ChainCatalog.All)
        {
            Accounts.Add(MakeLockedAccount(chain));
            Market.Add(MarketRowViewModel.Pending(chain));
        }

        foreach (var (sym, name, holdable) in ExtraMarketCoins)
            Market.Add(MarketRowViewModel.PendingCoin(sym, name, holdable));

        RestoreMarketCache(); // show last-seen prices instantly; the live refresh corrects them

        RebuildSendableAssets();   // native coins now; tokens as soon as balances land
        SelectedWatchNetwork = WatchableNetworks[0];
        BuildGuide();
        LoadProfileImages();

        // The phone has no bundled Tor, so "Tor on" cannot be honoured there. The kill-switch can: with
        // the user's own SOCKS proxy (Orbot) it stays armed — it is exactly what keeps the wallet from
        // going direct when that proxy is switched off. Without one it would refuse every request, so it
        // is disarmed. Settled BEFORE the switch is applied below: disarming it afterwards left the
        // transport refusing everything for the session while the setting already read "off".
        if (!HasBundledServices && (_uiSettings.TorOnlyMode || _uiSettings.TorEnabled))
        {
            _uiSettings.TorEnabled = false;
            if (EffectiveCustomProxy() is null) _uiSettings.TorOnlyMode = false;
            _uiSettings.Save();
        }
        // Apply saved privacy routing before any network call goes out.
        PublicHttp.SetIpPreference(PublicHttp.ParseIpMode(_uiSettings.IpMode));
        // Tor-only kill-switch first: if it was left on, clearnet stays blocked until Tor connects, so
        // no startup request can leak before the proxy is up.
        PublicHttp.SetRequireProxy(_uiSettings.TorOnlyMode);
        // Which machine answers for each chain. Applied before ANY network call can go out, or the
        // first refresh would reach the shipped default and hand it addresses the user redirected away.
        LoadChainEndpoints();
        // Which machine Monero asks about the chain. Read before anything can start the daemon.
        _monero.NodeAddress = ActiveMoneroNode;
        // A route change stops the daemon (it cannot move to a new proxy while running); start it again on
        // the new route if Monero is still switched on, or say why it stays off.
        _monero.StoppedForRouteChange += () => Avalonia.Threading.Dispatcher.UIThread.Post(RestartMoneroAfterRouteChange);
        LoadMoneroNodeChoice();
        BuildCounterparties();   // who this wallet talks to, from the catalog the tests pin
        Activity.CollectionChanged += (_, _) => NotifyUnreadActivity();
        // Connect lists what is watched and connected the moment either list changes.
        WatchAddresses.CollectionChanged += (_, _) => RebuildConnectRows();
        Exchanges.CollectionChanged += (_, _) => RebuildConnectRows();
        if (EffectiveCustomProxy() is { } startupProxy)
        {
            PublicHttp.SetProxy(startupProxy);
            RefreshConnectionChip();
            ProxyStatus = $"Routing through {startupProxy}";
            ProxyStatusColor = Theming.OkHex;
        }

        // Tor comes back on by itself when it was on last time, or when the Tor-only kill-switch is armed
        // (without Tor it would refuse every request). Until it is up the chip says "connecting".
        if (StartTorAutomatically && (_uiSettings.TorEnabled || _uiSettings.TorOnlyMode) && EffectiveCustomProxy() is null)
        {
            TorEnabled = true;
            _ = ApplyTorAsync();
        }

        PickUnlockTagline();

        // Every other start computes the chip as a side effect (Tor starting, a proxy applied); a plain
        // direct start did not, and the chip sat blank until something changed. The status line it
        // reads starts in the wallet's language too (the field's initial text is English).
        if (!TorEnabled && !CustomProxyEnabled) TorStatus = Loc.Instance["torstat.direct"];
        RefreshConnectionChip();

        // The chosen currency from the rates saved last time — symbol and rate together, never one without
        // the other; dollars (and "USD" in the caption) until a rate for it has been read once.
        Fx.Use(_uiSettings.Currency, _fxCache.RateFor(_uiSettings.Currency));
        LoadPriceAlerts();
        if (FetchCurrencyOnStart) _ = RefreshMarketAsync(); // live prices, and fresh currency rates with them
        RefreshHoldings();
        RecalcBalance();
        StartAutoRefresh();
        ScheduleUpdateChecks();
    }

    /// <summary>
    /// Market and balances refresh themselves on a timer — the user asked for no manual button.
    /// Market prices are public, so they update even while locked; balances only when unlocked.
    /// </summary>
    private int _autoRefreshTicks;

    /// <summary>
    /// Whether Tor-only mode brings Tor up by itself — on launch and when the switch is turned on. Off
    /// only for the test suite, which runs Tor-only precisely so that every request is refused and
    /// nothing goes online.
    /// </summary>
    public static bool StartTorAutomatically { get; set; } = !OperatingSystem.IsAndroid();

    /// <summary>Whether this build carries its own Tor (and Monero service). The Windows and Linux builds
    /// always do; the Android host turns it on when the APK carries them (it sets the programs' paths
    /// first). Settable so the suite can run the phone's start-up rules on a desktop.</summary>
    public static bool HasBundledServices { get; set; } = !OperatingSystem.IsAndroid();

    /// <summary>For the phone's note that this build has no Tor of its own (so Orbot is the way).</summary>
    public bool LacksBundledServices => !HasBundledServices;

    /// <summary>
    /// Tor was on and its process is gone — the phone ends background programs of an app it is not
    /// showing, and any Tor can crash. Started again here (on return to the window, and with each refresh
    /// tick). Until it is back, requests still go to its port and are refused: never quietly direct.
    /// </summary>
    private void EnsureTorAlive()
    {
        if (!TorEnabled || TorStarting || !StartTorAutomatically || !EmbeddedTorService.IsBundlePresent) return;
        if (_tor.IsRunning) return;
        _ = ApplyTorAsync();
    }

    /// <summary>
    /// Whether a new view model reads the currency rate (and then rebuilds the asset list) in the
    /// background. Off only in tests that step through the asset list themselves: that rebuild landing
    /// between two of their lines made them fail now and then.
    /// </summary>
    public static bool FetchCurrencyOnStart { get; set; } = true;

    /// <summary>When balances were last read in full.</summary>
    private DateTimeOffset _lastLiveRefresh = DateTimeOffset.MinValue;

    /// <summary>
    /// The window came back to the front. Balances older than half a minute are read again at once, so
    /// money that arrived while the wallet was in the background shows when the user looks — not up to
    /// two minutes later at the next timer tick.
    /// </summary>
    public void OnWindowActivated()
    {
        EnsureTorAlive();
        if (!IsUnlocked || PendingPhraseBackup || IsBusy || IsRefreshing) return;
        if (DateTimeOffset.UtcNow - _lastLiveRefresh < TimeSpan.FromSeconds(30)) return;
        _lastLiveRefresh = DateTimeOffset.UtcNow;   // one read per return, however often the window is clicked
        _ = RefreshLiveDataAsync();
    }

    private async Task OnAutoRefreshTickAsync()
    {
        EnsureTorAlive();
        await RefreshMarketAsync();
        // Balances every other tick. The free explorers this wallet reads rate-limit hard — one
        // IP-blacklisted this machine for a day — and a refused read is a balance the user cannot
        // see. Every action that changes a balance (unlock, switch, send) refreshes at once anyway.
        // Never over a refresh still running: a new one cancels it, so on a slow route a long address
        // scan was dropped and begun again each time, and might never finish.
        if (IsUnlocked && !PendingPhraseBackup && !IsRefreshing && (++_autoRefreshTicks % 2 == 0))
        {
            await RefreshLiveDataAsync();
        }
    }

    private void StartAutoRefresh()
    {
        try
        {
            _autoRefreshTimer = new Avalonia.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(60),
            };
            _autoRefreshTimer.Tick += async (_, _) => await OnAutoRefreshTickAsync();
            _autoRefreshTimer.Start();
        }
        catch
        {
            // No Avalonia dispatcher (e.g. unit tests) — auto-refresh is a UI convenience only.
        }
    }

    public ObservableCollection<WalletAccountViewModel> Accounts { get; } = [];
    public ObservableCollection<HoldingRowViewModel> Holdings { get; } = [];
    public ObservableCollection<ActivityRowViewModel> Activity { get; } = [];
    /// <summary>The five most-recent events, for the Portfolio right-rail card.</summary>
    public ObservableCollection<ActivityRowViewModel> RecentActivity { get; } = [];
    /// <summary>Activity narrowed by the selected filter tab.</summary>
    public ObservableCollection<ActivityRowViewModel> FilteredActivity { get; } = [];
    /// <summary>Money movements only (sends, receives, swaps) — the Transactions section + history.</summary>
    public ObservableCollection<ActivityRowViewModel> Transactions { get; } = [];
    public bool HasTransactions => Transactions.Count > 0;

    public IReadOnlyList<string> ActivityFilters { get; } =
        ["All", "Transactions", "Connections", "Settings", "System"];
    [ObservableProperty] private string _activityFilter = "All";
    partial void OnActivityFilterChanged(string value) => RebuildFilteredActivity();

    // Roadmap §6: the merged Activity feed filters by asset, confirmation status and date range as well
    // as by category. Each dropdown re-narrows the same unified list (local events + real on-chain history).
    /// <summary>Assets present in the feed, "All" first — built from the rows so it never offers an empty filter.</summary>
    public ObservableCollection<string> ActivityAssets { get; } = ["All"];
    [ObservableProperty] private string _activityAssetFilter = "All";
    partial void OnActivityAssetFilterChanged(string value) => RebuildFilteredActivity();

    public IReadOnlyList<string> ActivityStatuses { get; } = ["All", "Confirmed", "Pending", "Failed"];
    [ObservableProperty] private string _activityStatusFilter = "All";
    partial void OnActivityStatusFilterChanged(string value) => RebuildFilteredActivity();

    public IReadOnlyList<string> ActivityDateRanges { get; } = ["All time", "Last 24h", "Last 7 days", "Last 30 days"];
    [ObservableProperty] private string _activityDateFilter = "All time";
    partial void OnActivityDateFilterChanged(string value) => RebuildFilteredActivity();

    /// <summary>When the on-chain history was last refreshed, shown on the Activity screen ("—" until synced).</summary>
    [ObservableProperty] private string _lastHistorySync = "—";
    /// <summary>True while on-chain history is being fetched, so the Activity screen can say "loading"
    /// instead of a bare "nothing here" (roadmap §6/§8 — the empty state was ambiguous).</summary>
    [ObservableProperty] private bool _historyLoading;
    /// <summary>True once at least one sync has completed, so the empty state can distinguish
    /// "still loading" from "synced, but genuinely nothing on-chain".</summary>
    [ObservableProperty] private bool _historySynced;

    /// <summary>What the total is made of — top assets by value, for the Portfolio-overview ring.</summary>
    public ObservableCollection<PortfolioSlice> PortfolioBreakdown { get; } = [];
    public bool HasBreakdown => PortfolioBreakdown.Count > 0;
    /// <summary>"N assets" line under the allocation legend — a small at-a-glance summary of the mix.</summary>
    public string AllocationSummary
    {
        get
        {
            var n = Holdings.Count(h => h.Value > 0);
            return n == 0 ? string.Empty : (n == 1 ? "1 asset" : $"{n} assets");
        }
    }

    /// <summary>NFT collections held at the wallet's Ethereum address (names + counts, no images).</summary>
    public ObservableCollection<NftHolding> Nfts { get; } = [];
    public bool HasNfts => Nfts.Count > 0;

    /// <summary>Stakeable coins the wallet holds keys for, with the network's typical (approximate)
    /// reward and how staking is done. Informational — not live positions.</summary>
    private static readonly IReadOnlyList<StakingOption> StakingCatalog =
    [
        new("ETH", "Ethereum", "~3–4%", "Beacon-chain staking (32 ETH solo) or a liquid-staking pool"),
        new("SOL", "Solana", "~6–7%", "Delegate to a validator — native, unbonds in a few days"),
        new("ADA", "Cardano", "~3%", "Delegate to a stake pool — native, no lock-up, keys stay yours"),
        new("TON", "Gram (Toncoin)", "~3–4%", "Stake through a nominator pool"),
        new("TRX", "TRON", "~4–5%", "Freeze TRX for resources and vote for a Super Representative"),
        new("MATIC", "Polygon", "~4%", "Delegate to a validator on the Polygon staking contract"),
    ];

    /// <summary>Staking, personalised to what you actually hold: coins you own are shown first with an
    /// estimated yearly reward from their live value; the rest are listed as available. Rebuilt on every
    /// holdings refresh, so it's driven by your wallet, not a fixed table.</summary>
    public ObservableCollection<StakingRowViewModel> StakingRows { get; } = [];

    private void RebuildStaking()
    {
        var held = Holdings
            .GroupBy(h => h.Symbol, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (Amount: g.Sum(x => x.Amount), Value: g.Sum(x => x.Value)),
                StringComparer.OrdinalIgnoreCase);

        SyncStakeChains();   // the live cards' "available" line follows the balance
        var rows = StakingCatalog.Where(o => !StakeableHere.Contains(o.Symbol)).Select(o =>
        {
            held.TryGetValue(o.Symbol, out var h);
            var has = h.Amount > 0;
            string hold;
            if (has)
            {
                var mid = AprMidpoint(o.Apr);
                var estYear = h.Value * mid / 100.0;
                hold = $"{Loc.Instance["staking.youHold"]} {h.Amount.ToString("0.####", Fx.Culture)} {o.Symbol} · " +
                       string.Format(Loc.Instance["staking.perYear"], FormatCompactMoney(estYear));
            }
            else hold = "";
            var methodKey = "staking.method." + o.Symbol;
            var method = Loc.Instance[methodKey];
            return new StakingRowViewModel(o.Symbol, o.Name, o.Apr, method == methodKey ? o.Method : method, hold, has);
        })
        .OrderByDescending(r => r.HasHolding)
        .ToList();

        StakingRows.Clear();
        foreach (var r in rows) StakingRows.Add(r);
    }

    /// <summary>Rough midpoint of an APR string like "~3–4%" or "~6%" → 3.5 / 6.</summary>
    private static double AprMidpoint(string apr)
    {
        var nums = System.Text.RegularExpressions.Regex.Matches(apr ?? "", @"\d+(\.\d+)?")
            .Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();
        return nums.Count == 0 ? 0 : nums.Average();
    }

    /// <summary>Drives the Activity empty-state; raised whenever the log changes.</summary>
    public bool HasActivity => Activity.Count > 0;

    public ObservableCollection<WatchAddress> WatchAddresses { get; } = [];

    /// <summary>Every coin the wallet accepts, with live price — readable while locked.</summary>
    public ObservableCollection<MarketRowViewModel> Market { get; } = [];

    /// <summary>Popular coins shown in Market beyond the wallet's own chains — priced + charted; their
    /// balances still surface via the EVM/token paths, so nothing here is a dead "adapter pending" row.</summary>
    // Holdable = the wallet actually derives an address for it (EVM coins share the 0x address; the
    // tokens live at the ETH/TRON address). XRP/DOT/BCH are market-only until each gets its own chain.
    /// <summary>
    /// Coins shown in Market for price only — held through the token/EVM balance paths rather than as
    /// their own wallet chain. Hand-kept, so it is filtered against the chain catalog below.
    /// </summary>
    private static readonly (string Symbol, string Name, bool Holdable)[] PriceOnlyCoins =
    [
        ("BNB", "BNB", true), ("MATIC", "Polygon", true), ("AVAX", "Avalanche", true),
        ("FTM", "Fantom", true), ("CRO", "Cronos", true),
        ("USDT", "Tether", true), ("USDC", "USD Coin", true), ("LINK", "Chainlink", true), ("UNI", "Uniswap", true),
        ("XRP", "XRP", false), ("DOT", "Polkadot", false),
    ];

    /// <summary>
    /// The price-only list with anything that is now a real chain removed.
    ///
    /// Without this filter a coin that graduated from "price only" to a full chain appeared TWICE in
    /// Market — and worse, the cache restore looks rows up by FindIndex, which returns the FIRST match,
    /// so the price-only entry overwrote the real one and the wallet ended up claiming it could not
    /// hold a coin it demonstrably holds. Bitcoin Cash was in exactly that state.
    /// </summary>
    private static readonly (string Symbol, string Name, bool Holdable)[] ExtraMarketCoins =
        PriceOnlyCoins
            .Where(c => !ChainCatalog.All.Any(ch =>
                string.Equals(ch.Symbol, c.Symbol, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

    /// <summary>Product news, shown in the News section. Curated, offline; no network needed.
    /// Click an item to read the full note. Newest first. Only notes that read in every language of the
    /// wallet are kept here — the forty older, English-only ones (Umbrella 2.x, the paused web version …)
    /// are in the CHANGELOG, which the page links to.</summary>
    /// <summary>Official Telegram channel — news, releases and contact.</summary>
    public string ChannelUrl => "https://t.me/NoroStat";

    public ObservableCollection<NewsItemViewModel> News { get; } =
    [
        new("4.10", "Noro 4.10.0",
            "Phobia is now Noro. Same keys, same encrypted vault, same data folder.\n\n• Zcash can be sent again. Since the NU8 upgrade the network refused every transfer this wallet made; nothing was spent.\n• A new wallet's vault takes 128 MB of memory for every password guess. Versions before 4.10.0 cannot open it, or a backup made from it.\n• Pay a Bitcoin Silent Payments address (sp1…). Receiving them is not supported.\n• Price alerts: open a coin in Market and type a price. Checked while Noro is open, on this device only.\n• A THORChain swap is followed until it is paid out or refunded.\n• History goes further back for Bitcoin, Litecoin on your own server, Ethereum and TRON.\n• The Monero service restarts when you turn Tor on or change the proxy; before, it kept its old route.",
            "2026-12-23", "v4100"),
        new("BETA", "Phobia beta — the wallet works again, end to end",
            "Coins read again on Tor and off it, and every screen got the attention it was missing.\n\nCONNECTION\n• “Tor only” now starts Tor by itself. Before, it was remembered but Tor was not, and every balance read “unknown” after a restart.\n• A Tor left behind by an earlier run no longer stops Tor from starting, and a second copy of the wallet takes the next free port.\n• Servers that stopped answering were replaced: Ethereum, Polygon, Fantom and the other EVM networks, Bitcoin, Dogecoin, Zcash, prices, TRON tokens.\n\nYOUR MONEY FIRST\n• Your assets list shows what you hold, biggest first; coins at zero fold behind one button.\n• An imported phrase is searched at the paths MetaMask, Ledger Live, Phantom, Solflare, TronLink and older Bitcoin wallets use. What is found stays out of your assets unless you switch it on (Settings → Wallets).\n• Optional: every wallet\u2019s balance and the total in the wallet switcher.\n\nMARKET\n• A real exchange chart: candles, a volume band, the price axis on the right with the last price tagged, a crosshair on both axes and the hovered candle\u2019s open, high, low and close. Candle mode drew no candles before.\n• Charts and 24-hour stats fall back to KuCoin and Bybit when Binance refuses.\n\nACTIVITY\n• Every event has its own icon, the list is in time order with Today / Yesterday headers, and transfers show what they are worth.\n\nSECURITY\n• The password is asked again before every send (on by default).\n• One button in the Security Center turns on every recommended protection.\n\nStellar, Cosmos, NEAR, Nano and Decred have their own logos now.\n\nSWAP ANY COIN\n• Every coin you hold can be swapped for every coin you can receive, on its own network — Monero, Nano and Decred included. The route is chosen by trust and named before you pay: THORChain, then NEAR Intents, then the Exolix exchange (which holds the coins during the swap).\n• Nano can be sent now, with no fee: a few seconds of proof of work on your computer.\n• Charts open drawn, the balance chart reads only what you hold, a theme switches in a blink, and the balance is read again when you come back to the window.\n\nWALLETS, MARKET AND HISTORY\n• Switching wallets keeps working: the Switch buttons no longer stay grey after the first switch.\n• Every wallet’s balance (Settings → Wallets) shows each wallet and the total, read in the background; a wallet not read yet shows “—”.\n• Market lists blockchains and tokens apart — Uniswap and USDT are tokens on a network, not blockchains.\n• History for Dogecoin, Zcash, Nano and Decred, and every coin’s history now loads at once.",
            "2026-10-14", "v410beta"),
        new("4.10", "Umbrella is now Phobia",
            "Same wallet, new name and a new look.\n\n" +
            "• Nothing about your money changes. Your recovery phrase, your addresses and your encrypted vault are exactly where they were, and every setting carries over.\n" +
            "• A new crystal logo and a bold, quiet midnight-violet theme are the new default. If you liked the gold, it is still in Settings → Appearance as Honey gold, and every other theme shares the same design in its own colours. Crystals float behind the page, glints twinkle and light sweeps the balance card — each can be switched off in Settings → Appearance. Stickers are off by default and can be turned back on there too.\n" +
            "• Monero seeds in all 12 of Monero's languages — Chinese included — now import as a Monero-only wallet.\n\n" +
            "The official channel and the GitHub releases are where they were. Downloads are named PhobiaWallet- now: PhobiaWallet-Setup-Beta.exe.",
            "2026-09-30", "v410rename"),
        new("4.7", "Version 4.7 — you choose which server sees your addresses",
            "Your keys never leave your device. That is true, and every wallet says it.\n\n" +
            "What almost none of them say is that a wallet still has to ASK somebody what is on the chain — and on a public chain, asking means handing over the address. Whoever answers can tie together every address you ask about in one session. Tor hides your IP. It does not un-send an address.\n\n" +
            "So this release is about that.\n\n" +
            "WHO ANSWERS FOR YOUR MONEY\n" +
            "• Every chain's server is now yours to choose — Bitcoin, Litecoin, Bitcoin Cash, Dogecoin, Ethereum, Solana, TON, Tron, Cardano and Monero. Pick a different company, or point the wallet at a node you run.\n" +
            "• Monero used to have one node compiled in, the same for everybody, named nowhere. It now names the node, offers alternatives, and takes your own — including a .onion.\n" +
            "• A .onion node is never used without Tor, and never silently swapped for a clearnet one. A plain http:// server is refused outright: choosing your own server for privacy and then sending addresses in clear would be worse than not choosing.\n" +
            "• Once YOU pick a server, there is no falling back to ours. Rerouting your addresses to the default is exactly what choosing was meant to prevent.\n\n" +
            "WHO THIS WALLET TALKS TO\n" +
            "• A full list in Settings → Privacy: every server, who runs it, why it is contacted, and what it learns — sorted so the ones handed your actual addresses come first.\n" +
            "• It cannot go stale. The build fails if a server appears in the code without appearing on that list.\n\n" +
            "PRIVATE SEND, AS ONE SWITCH\n" +
            "• Tor, the kill-switch, waiting for bootstrap, narrowing inputs, a fresh change address — one switch instead of a checklist nobody remembers.\n" +
            "• Next to it, what no switch can change. Monero shows an empty to-do list and its limits all the same, because \"nothing to turn on\" must never read as \"nothing to know\".\n\n" +
            "MONEY THAT WAS GOING MISSING\n" +
            "• Bitcoin Cash and Dogecoin were read one address deep. Change from a send lands on an internal address by design, so after sending either coin the displayed balance dropped to whatever was left on the first address. The money was never at risk; the number was wrong. Both are now scanned across every address.\n" +
            "• A fresh receive address per payment now works on BCH and DOGE too. Reusing one address means every payment you ever received sits under a single public heading.\n" +
            "• Bitcoin balances no longer fail when one public explorer rate-limits — the wallet tries another.\n" +
            "• A failed Send preparation now says so ON the Send screen. It used to report into the title bar, so pressing Review appeared to do nothing at all.\n\n" +
            "COINS\n" +
            "• Jetton balances on TON — including USD-tether, which is how most people hold dollars on Telegram's chain, and which this wallet simply did not show before.\n" +
            "• Linea (send and receive) and zkSync Era (balance only — its fees do not work like Ethereum's, and the wallet says so rather than stranding a transfer).\n" +
            "• A balance the wallet can read but not spend now says \"Receive only\" instead of \"Ready\".",
            "2026-09-11", "v47"),
        new("4.6", "Version 4.6 — faster balances, 19 themes, history & privacy tools",
            "The biggest update yet.\n\n" +
            "FASTER\n" +
            "• Balances appear far sooner. Address discovery used to make one request per address, one after another — a fresh wallet paid 21+ round-trips per chain before showing anything. Addresses are now checked in parallel, without asking the block explorer about a single address more than before.\n" +
            "• Prices and balances load together instead of one waiting for the other, and Bitcoin and Litecoin scan at the same time.\n\n" +
            "LOOK\n" +
            "• 19 colour themes, each with its own character rather than one accent swapped around: Kraken's abyss, a true OLED Void, Ember, Matrix phosphor, Solana, Ethereum, Monero, Solarized and more.\n" +
            "• Exchange themes use that exchange's own colour for gains.\n\n" +
            "MONEY\n" +
            "• Bitcoin Cash now has transaction history — BCH is fully complete (receive, balance, send, swap and history).\n" +
            "• Pick your network-fee speed on sends — Economy / Standard / Priority.\n" +
            "• Enter amounts in USD on both Send and Receive — type a dollar figure and the coin amount fills in.\n" +
            "• Quick amount presets — 25% / 50% beside the fee-aware Max.\n" +
            "• Export your transaction history to CSV — for taxes or a spreadsheet, entirely on this device.\n" +
            "• Sort your Holdings — by value, 24h change or name.\n\n" +
            "PRIVACY & SAFETY\n" +
            "• Privacy Radar — a per-send privacy read, plus a wallet-wide privacy score at the top of the Security Center.\n" +
            "• Address checker (Settings → Privacy & Tor) — paste any address to see its network and whether it's well-formed.\n" +
            "• Sign & verify a message (Settings → Security) — prove you control your Ethereum address, without moving funds.\n" +
            "• Encrypted private notes on your transactions — readable only by you, on this device.\n" +
            "• Safer backups — after showing your 24 words the wallet asks for three of them back, and you can tap the phrase to copy it.\n\n" +
            "Every path is covered by offline tests.",
            "2026-09-10", "v46"),
        new("4.5", "Version 4.5 — DOGE send, more swaps, Security Center",
            "• Dogecoin send is live (it was receive-only) — a real UTXO spend signed on your PC.\n" +
            "• More cross-chain swaps — pay from BTC / LTC / DOGE / ETH across 12 pairs, non-custodial via THORChain.\n" +
            "• On-chain transaction history for TON, ADA and SOL.\n" +
            "• Security Center — a live report of what is actually protecting your wallet, plus per-asset detail pages and a market overview.\n" +
            "• Scam control — address-poisoning defence, an Ethereum checksum (EIP-55) warning, a first-time-recipient note and a trusted-contact badge.\n" +
            "• Important fix — a comma decimal like \"0,5\" could be read as ten times the amount; all amount fields now go through one safe parser.\n\n" +
            "332 offline tests pass.",
            "2026-09-03", "v45"),
    ];

    // Clicking a news item opens it as a full-article overlay.
    [ObservableProperty] private NewsItemViewModel? _selectedNews;
    public bool IsNewsOpen => SelectedNews is not null;
    partial void OnSelectedNewsChanged(NewsItemViewModel? value) => OnPropertyChanged(nameof(IsNewsOpen));

    [RelayCommand]
    private void OpenNews(NewsItemViewModel? item) => SelectedNews = item;

    [RelayCommand]
    private void CloseNews() => SelectedNews = null;

    /// <summary>
    /// The single source of truth for which symbols this build can actually build, sign and
    /// broadcast. Both the Send picker (<see cref="SendableAssets"/>) and the Send guard read this,
    /// and a test pins them together — so the UI can never offer a send the code rejects (the old
    /// ADA / EVM bug) nor hide one it supports.
    /// </summary>
    public static readonly IReadOnlySet<string> SendableSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "BTC", "LTC", "BCH", "DOGE",                 // UTXO HD wallet (BCH signs with SIGHASH_FORKID)
        "ZEC",                                       // Zcash transparent (v4 Sapling, ZIP-243 digest)
        "DCR",                                       // Decred (BLAKE-256 signature hash, fraud-proof inputs)
        "ETH", "BNB", "MATIC", "AVAX", "FTM", "CRO", // Ethereum + EVM side-chains (shared key/address)
        "ARB", "BASE", "OP", "LINEA", "ZKSYNC",      // Ethereum L2 rollups — native ETH, same 0x address
        "SOL", "TON", "ADA", "XLM", "NEAR", "XRP",   // account-based (XLM: memo; NEAR: implicit account; XRP: tag)
        "ATOM",                                      // Cosmos Hub (memo)
        "DOT",                                       // Polkadot Asset Hub (sr25519)
        "XNO",                                       // Nano state blocks, proof of work computed here
        "TRX", "USDT",                               // TRON + TRC-20
        "XMR",                                       // Monero (local wallet-rpc)
    };

    /// <summary>
    /// Assets that can actually be sent, as a pick-list. Typing a ticker by hand is how people
    /// send on the wrong network, so the UI only offers what this build can really broadcast — the
    /// symbols here are pinned to <see cref="SendableSymbols"/> by a test.
    /// </summary>
    public IReadOnlyList<SendOption> SendableAssets { get; } =
    [
        new("ETH", "Ethereum", "Ethereum network (ERC-20 compatible)"),
        new("BTC", "Bitcoin", "Bitcoin network · native SegWit"),
        new("LTC", "Litecoin", "Litecoin network · native SegWit"),
        new("BCH", "Bitcoin Cash", "Bitcoin Cash network · CashAddr"),
        new("DOGE", "Dogecoin", "Dogecoin network"),
        new("ZEC", "Zcash", "Zcash network · transparent t1… only, not shielded"),
        new("DCR", "Decred", "Decred network · Ds… address"),
        new("SOL", "Solana", "Solana network"),
        new("TON", "Gram (Toncoin)", "TON network · wallet v4R2"),
        new("XMR", "Monero", "Monero network · needs the Monero service on"),
        new("TRX", "TRON", "TRON network"),
        new("USDT", "Tether (TRC-20)", "TRON network · fee paid in TRX"),
        new("ADA", "Cardano", "Cardano network"),
        new("XLM", "Stellar", "Stellar network · memo for exchange deposits"),
        new("NEAR", "NEAR Protocol", "NEAR network · from your implicit account"),
        new("XRP", "XRP", "XRP Ledger · destination tag for exchange deposits"),
        new("ATOM", "Cosmos Hub", "Cosmos Hub · memo for exchange deposits"),
        new("DOT", "Polkadot", "Polkadot Asset Hub · where DOT balances now live"),
        new("XNO", "Nano", "Nano · no fee, proof of work computed here"),
        new("BNB", "BNB", "BNB Smart Chain (BEP-20 address)"),
        new("MATIC", "Polygon", "Polygon network"),
        new("AVAX", "Avalanche", "Avalanche C-Chain"),
        new("FTM", "Fantom", "Fantom Opera"),
        new("CRO", "Cronos", "Cronos EVM"),
        // Ethereum L2 rollups — the coin is ETH, on the same 0x address; only the network differs.
        // The key names the network; the ticker the user reads is ETH, which is what is being sent.
        new("ARB", "Arbitrum One", "Arbitrum One · native ETH (same 0x address)", "ETH"),
        new("BASE", "Base", "Base · native ETH (same 0x address)", "ETH"),
        new("OP", "Optimism", "Optimism · native ETH (same 0x address)", "ETH"),
        new("LINEA", "Linea", "Linea · native ETH (same 0x address)", "ETH"),
        new("ZKSYNC", "zkSync Era", "zkSync Era · native ETH (same 0x address)", "ETH"),
    ];

    /// <summary>Networks a watch-only address can be added for, their lines in the wallet's language.</summary>
    public IReadOnlyList<SendOption> WatchableNetworks { get; } = LocalizedNetworks("watchnet.",
    [
        new("ETH", "Ethereum", "Ethereum network (ERC-20)"),
        new("BTC", "Bitcoin", "Bitcoin network"),
        new("LTC", "Litecoin", "Litecoin network"),
        new("DOGE", "Dogecoin", "Dogecoin network"),
        new("TRC20", "TRON / USDT", "TRON network — also reads USDT (TRC-20)"),
        new("SOL", "Solana", "Solana network"),
    ]);

    /// <summary>Copies of <paramref name="options"/> whose network line is the translation under
    /// <paramref name="prefix"/> + symbol — the English given in the list when there is none.</summary>
    private static IReadOnlyList<SendOption> LocalizedNetworks(string prefix, IReadOnlyList<SendOption> options) =>
        options.Select(o => LocalizedNetwork(prefix, o)).ToList();

    private static SendOption LocalizedNetwork(string prefix, SendOption o)
    {
        var key = prefix + o.Symbol.ToUpperInvariant();
        var text = Loc.Instance[key];
        return new SendOption(o.Symbol, o.Name, text == key ? o.Network : text, o.Ticker);
    }

    public string VaultLocation => _vault.VaultPath;
    public bool IsPortfolio => ActiveSection == "Portfolio";

    /// <summary>The 330px right rail only makes sense on the wide desktop layout — on the narrow phone
    /// layout it would crowd the content, so it's hidden there and the column stays clean.</summary>
    public bool ShowSideRail => IsPortfolio && !MobileMode;

    /// <summary>The mobile "More" sheet: overflow sections that don't fit the 5-slot bottom bar.</summary>
    [ObservableProperty] private bool _isMoreSheetOpen;

    [RelayCommand]
    private void ToggleMoreSheet() => IsMoreSheetOpen = !IsMoreSheetOpen;

    [RelayCommand]
    private void CloseMoreSheet() => IsMoreSheetOpen = false;
    public bool IsReceive => ActiveSection == "Receive";
    public bool IsSend => ActiveSection == "Send";
    public bool IsSwap => ActiveSection == "Swap";
    public bool IsActivity => ActiveSection == "Activity";
    public bool IsTransactions => ActiveSection == "Transactions";
    public bool IsSettings => ActiveSection == "Settings";
    /// <summary>Asset details: one coin's holding, price, capabilities and its own activity.</summary>
    public bool IsAsset => ActiveSection == "Asset";

    /// <summary>Security Center: one screen that reports what is actually protecting the wallet.</summary>
    public bool IsSecurity => ActiveSection == "Security";
    public bool IsConnect => ActiveSection == "Connect";
    public bool IsMarket => ActiveSection == "Market";
    public bool IsNews => ActiveSection == "News";
    public bool IsNfts => ActiveSection == "Nfts";
    public bool IsStaking => ActiveSection == "Staking";
    public bool IsP2p => ActiveSection == "P2p";
    public bool IsBuy => ActiveSection == "Buy";
    // Discover is a hub over Market + the external Buy / P2P·DEX catalogues + News, so the primary nav
    // stays focused on wallet actions (roadmap §6.1).
    public bool IsDiscover => ActiveSection == "Discover";
    // The Discover nav item stays highlighted while the user is inside any of its sub-pages.
    public bool IsDiscoverGroup => IsDiscover || IsMarket || IsBuy || IsP2p || IsNews || IsConnect || IsNfts || IsStaking;
    // Five-item primary nav (§6.1): Receive/Send live under Wallet, Transactions under Activity, so
    // those nav items stay highlighted while the user is on a sub-screen reached from them.
    public bool IsWalletGroup => IsPortfolio || IsReceive || IsSend;
    public bool IsActivityGroup => IsActivity || IsTransactions;

    // --- Onboarding state machine: each is a full-screen page, sidebar only in the workspace ---
    // Every stage below is gated on the first-run acknowledgement (roadmap L.1/L.3/L.8): no create,
    // no import, no unlock until it is given. A disclaimer the user can walk around is a disclaimer
    // for the developer's benefit rather than theirs.
    public bool IsWelcomeStage => !NeedsDisclaimer && !HasVault && SetupStage == "Welcome";
    public bool IsCreateStage => !NeedsDisclaimer && !HasVault && SetupStage == "Create";
    public bool IsImportStage => !NeedsDisclaimer && !HasVault && SetupStage == "Import";
    public bool IsUnlockStage => !NeedsDisclaimer && HasVault && !IsUnlocked;
    public bool IsBackupStage => IsUnlocked && PendingPhraseBackup;
    public bool IsWorkspace => IsUnlocked && !PendingPhraseBackup;
    public bool ShowSidebar => IsWorkspace;

    // --- Settings (real values, not decoration) -------------------------------
    public string VaultCryptoLabel =>
        "Argon2id · m=128 MiB · t=3 · p=2 (before 4.10: m=64 MiB · t=4) → AES-256-GCM (AEAD, versioned associated data)";

    public string SeedSchemeLabel => "BIP39 24-word · 256-bit entropy · RNG from OS CSPRNG";

    public string SupportedChainsLabel =>
        string.Join(", ", ChainCatalog.Supported.Select(c => c.Symbol));

    public string PlannedChainsLabel =>
        string.Join(", ", ChainCatalog.Planned.Select(c => c.Symbol));

    public string NetworkLabel =>
        "Public RPC / explorers, no API keys: mempool.space, Bitcore, BlockCypher, " +
        "PublicNode, TronGrid and the rest - each named in Privacy";
    public string BalanceDisplayMain => IsBalanceHidden ? "•••••••" : TotalBalanceMain;
    /// <summary>The cents, with the locale's own decimal separator — a hardcoded "." put a US point in
    /// front of a comma-decimal total.</summary>
    public string BalanceDisplayCents =>
        IsBalanceHidden ? "" : Fx.Culture.NumberFormat.NumberDecimalSeparator + TotalBalanceCents;
    public string HideBalanceLabel =>
        Loc.Instance[IsBalanceHidden ? "common.show" : "common.hide"];
    /// <summary>False while the balance is hidden — used to blank every money figure, not just the total.</summary>
    public bool AreValuesVisible => !IsBalanceHidden;

    partial void OnActiveSectionChanged(string value)
    {
        NotifySectionFlags();
        if (value == "Receive" && IsUnlocked)
        {
            SelectFirstReceive();
        }
        WatchReceiveAddress(value == "Receive");

        // The Security Center reads live state, so it is rebuilt every time it is opened rather than
        // cached — a stale "protected" row would be worse than no row at all.
        if (value == "Security") RefreshSecurityChecks();

        // Opening the activity feed is reading it.
        if (value is "Activity" or "Transactions") MarkActivitySeen();

        // Staking reads every position afresh whenever it is opened, however it was reached.
        if (value == "Staking" && IsUnlocked) _ = RefreshStakingAsync();
    }

    partial void OnHasVaultChanged(bool value) => NotifySectionFlags();
    partial void OnIsUnlockedChanged(bool value)
    {
        NotifySectionFlags();
        // If the user asked for it, every unlock starts with balances hidden.
        if (value && _uiSettings.HideBalancesDefault) IsBalanceHidden = true;
    }
    partial void OnSetupStageChanged(string value) => NotifySectionFlags();
    partial void OnPendingPhraseBackupChanged(bool value) => NotifySectionFlags();

    // Typing must visibly clear the error and move the strength meter. Without this the
    // form gave no feedback at all and a rejected password looked like a dead button.
    partial void OnPasswordChanged(string value)
    {
        FormError = string.Empty;
        OnPropertyChanged(nameof(PasswordMeterLabel));
        OnPropertyChanged(nameof(PasswordMeterColor));
        OnPropertyChanged(nameof(CanSubmitVaultForm));
    }

    partial void OnConfirmPasswordChanged(string value)
    {
        FormError = string.Empty;
        OnPropertyChanged(nameof(PasswordMeterLabel));
        OnPropertyChanged(nameof(CanSubmitVaultForm));
    }

    partial void OnFormErrorChanged(string value) => OnPropertyChanged(nameof(HasFormError));

    // The pickers drive the underlying chain strings, so nothing downstream has to change.
    partial void OnSelectedSendAssetChanged(SendOption? value)
    {
        if (!_choosingSendAsset && value is not null) _sendAssetPickedByUser = true;
        if (value is not null)
        {
            SendChain = value.Symbol;
            SendError = string.Empty;
            HasSendQuote = false;
        }
        SendFiatAmount = string.Empty; // a fresh asset starts the fiat quick-entry empty
        SendAmountInFiat = false;      // ...and the amount box in the coin's own unit
        NotifySendAmountUnit();
        OnPropertyChanged(nameof(SelectedSendBalance));
        OnPropertyChanged(nameof(SelectedSendBalanceLabel));
        OnPropertyChanged(nameof(SendAmountFiat));
        OnPropertyChanged(nameof(FiatInputAvailable));
        OnPropertyChanged(nameof(SendFiatCoinEquiv));
        RebuildSendAddressBook();
        ValidateSendAddress();
        ResetCoinControl();
        RefreshPrivateSendPlan();   // a different chain means different limits
    }

    // --- Send financial transparency (§6.3): show the available balance and a fee-aware Max. ---
    /// <summary>
    /// The holdings row the Send screen is spending from.
    ///
    /// The symbol alone is not enough for a token that exists on more than one chain. USDT is held as
    /// TRC-20 on TRON and as a Jetton on TON, both under the symbol "USDT" — but this build sends only
    /// the TRON one, so matching on symbol could show the TON balance as available and offer a Max
    /// that the TRON send cannot possibly cover. The chain is pinned for exactly those cases.
    /// </summary>
    private WalletAccountViewModel? SelectedSendAccount() => AccountForSendKey(SelectedSendAsset?.Symbol ?? string.Empty);

    /// <summary>
    /// The holdings row a picker key spends from, in the active wallet — or null when it has none.
    ///
    /// The key is not always the row's ticker. An ERC-20 is found by its contract (roadmap N.1). ETH on
    /// a rollup is picked as "ARB", "OP", "BASE", "LINEA" or "ZKSYNC", but its row says ETH and names the
    /// network — matching the key against the ticker found nothing, so "Available" read 0 on every
    /// rollup and Max said there was nothing to send. Mainnet ETH, in turn, is the ETH row that is not a
    /// rollup's, so an Arbitrum balance can never stand in for an Ethereum one.
    /// </summary>
    private WalletAccountViewModel? AccountForSendKey(string key)
    {
        if (ContractFromSendKey(key) is not null) return TokenAccountFor(key);

        if (RollupNetworks.TryGetValue(key, out var rollup))
        {
            return Accounts.ToArray().FirstOrDefault(a => a.Symbol == "ETH" && a.Derivation == EvmSideDerivation
                && a.Chain.Equals(rollup, StringComparison.OrdinalIgnoreCase)
                && a.SupportStatus is "Ready" or "Receive only" && IsRealAddress(a.Address));
        }

        var requiredChain = TokenSendChain.GetValueOrDefault(key);

        // A copy: this runs inside every holdings rebuild, and a balance answer may replace a row meanwhile.
        return Accounts.ToArray().FirstOrDefault(a => a.Symbol == key
            && (requiredChain is null || a.Chain.Equals(requiredChain, StringComparison.OrdinalIgnoreCase))
            && !(key == "ETH" && a.Derivation == EvmSideDerivation)
            && a.SupportStatus is "Ready" or "Receive only" && IsRealAddress(a.Address));
    }

    /// <summary>How the rows for EVM networks read at the Ethereum address are marked.</summary>
    private const string EvmSideDerivation = "EVM side-chain";

    /// <summary>
    /// The rollup picker keys, and the network their ETH row is read under. Pinned by a test to both the
    /// signer's chain list and the balance reader's network list, so neither can be renamed away from it.
    /// </summary>
    public static IReadOnlyDictionary<string, string> RollupNetworks { get; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ARB"] = "Arbitrum",
            ["OP"] = "Optimism",
            ["BASE"] = "Base",
            ["LINEA"] = "Linea",
            ["ZKSYNC"] = "zkSync Era",
        };

    /// <summary>
    /// The EVM network whose balance read decides a picker key, when it is one of those read at the
    /// Ethereum address (a side chain such as BSC, or a rollup). Null for everything else.
    /// </summary>
    private static string? EvmSideNetworkFor(string key)
    {
        if (RollupNetworks.TryGetValue(key, out var rollup)) return rollup;
        foreach (var (symbol, network, _) in PublicChainBalanceClient.EvmSideNetworks)
        {
            if (symbol != "ETH" && symbol.Equals(key, StringComparison.OrdinalIgnoreCase)) return network;
        }

        return null;
    }

    /// <summary>
    /// Which EVM networks answered the last balance read at the Ethereum address. A network with no row
    /// either holds nothing or did not answer, and the picker must not say "0" for the second (P0.6).
    /// </summary>
    private readonly Dictionary<string, bool> _evmSideReadOk = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The ticker whose price values a picker key: ETH for a rollup, the token's own ticker for
    /// a token. Pricing "ARB" would price the Arbitrum governance token, not the ETH being sent.</summary>
    private static string PriceSymbolFor(SendOption option) =>
        RollupNetworks.ContainsKey(option.Symbol) ? "ETH" : option.DisplayTicker;

    /// <summary>
    /// What the active wallet holds of one picker asset, as it may honestly be said. A dash for a
    /// balance nobody has read, "last known" for one shown from the cache, and nothing at all for a coin
    /// this wallet keeps no account for — never a zero standing in for "unknown".
    /// </summary>
    private (string Amount, string Fiat) SendOptionBalance(SendOption option)
    {
        var ticker = option.DisplayTicker;
        var account = AccountForSendKey(option.Symbol);

        if (account is null)
        {
            // Networks read at the 0x address only get a row when they hold something, so "no row" is
            // a zero only if that network actually answered.
            if (EvmSideNetworkFor(option.Symbol) is { } network && IsUnlocked)
            {
                return _evmSideReadOk.GetValueOrDefault(network) ? ($"0 {ticker}", string.Empty) : ($"— {ticker}", string.Empty);
            }

            return (string.Empty, string.Empty);
        }

        if (account.Balance == BalanceRead.Unknown) return ($"— {ticker}", string.Empty);

        var amount = (decimal)account.Amount;
        // Display only, in the wallet's number format (Fmt stays invariant: it also fills input fields).
        var text = $"{amount.ToString("#,0.########", Fx.Culture)} {ticker}";
        if (account.Balance == BalanceRead.Cached) text += $" · {Loc.Instance["send.lastKnown"]}";

        return (text, amount > 0 ? FiatEquivalentLabel(PriceSymbolFor(option), amount) : string.Empty);
    }

    /// <summary>Writes the current balance onto every picker entry, in place.</summary>
    private void RefreshSendOptionBalances()
    {
        foreach (var option in SendableAssetOptions)
        {
            var (amount, fiat) = SendOptionBalance(option);
            option.Balance = amount;
            option.BalanceFiat = fiat;
        }

        OnPropertyChanged(nameof(SelectedSendBalance));
        OnPropertyChanged(nameof(SelectedSendBalanceLabel));
    }

    /// <summary>The one chain each sendable TOKEN may be spent on. A symbol absent from here is a
    /// native coin, where the symbol already identifies the chain.</summary>
    private static readonly Dictionary<string, string> TokenSendChain = new(StringComparer.OrdinalIgnoreCase)
    {
        ["USDT"] = "TRON",
    };

    public decimal SelectedSendBalance => (decimal)(SelectedSendAccount()?.Amount ?? 0d);

    /// <summary>"Available: …" under the picker — the same honest reading the picker entry shows, so an
    /// unread balance says so instead of offering a zero.</summary>
    public string SelectedSendBalanceLabel
    {
        get
        {
            if (SelectedSendAsset is null) return string.Empty;
            var (amount, _) = SendOptionBalance(SelectedSendAsset);
            return $"{Loc.Instance["send.available"]}: {(amount.Length > 0 ? amount : $"— {SelectedSendAsset.DisplayTicker}")}";
        }
    }

    /// <summary>True when the selected asset's balance has never been read: Max and the presets would
    /// otherwise treat "not read" as "nothing there".</summary>
    private bool SelectedSendBalanceUnknown =>
        SelectedSendAsset is not null && SendOptionBalance(SelectedSendAsset).Amount.StartsWith('—');

    // --- Send review breakdown (§4): full destination, amount + fiat, kept separate from the fee. ---
    /// <summary>The destination shown in review, ALWAYS in full (never shortened) so the user can verify
    /// every character — long Monero addresses included.</summary>
    [ObservableProperty] private string _sendReviewTo = string.Empty;
    [ObservableProperty] private string _sendReviewAmount = string.Empty;
    [ObservableProperty] private string _sendReviewFiat = string.Empty;
    /// <summary>Plain statement of what actually leaves the wallet, so the total debit reads separately
    /// from the network fee above it.</summary>
    [ObservableProperty] private string _sendReviewDebit = string.Empty;

    // --- Privacy Radar (local): a per-send privacy read, chain-analysis FOR the user. Shown on the
    // review for UTXO chains, where spending from several addresses at once links them on-chain. ---
    /// <summary>True when a privacy assessment is available for the pending send (UTXO chains).</summary>
    [ObservableProperty] private bool _hasSendPrivacy;
    /// <summary>One-line privacy verdict (e.g. "Strong privacy — …").</summary>
    [ObservableProperty] private string _sendPrivacyHeadline = string.Empty;
    /// <summary>Accent colour for the verdict: green (strong), amber (moderate), red (weak).</summary>
    [ObservableProperty] private string _sendPrivacyColor = Theming.OkHex;
    /// <summary>The findings behind the verdict, worst-case first, each explaining what it means.</summary>
    public System.Collections.ObjectModel.ObservableCollection<SendPrivacyFindingVm> SendPrivacyFindings { get; } = new();

    private static string PrivGood => Theming.OkHex;
    private static string PrivWarn => Theming.WarnHex;
    private static string PrivBad => Theming.DangerHex;

    /// <summary>
    /// Runs the local <see cref="Umbrella.Wallet.Core.Safety.SendPrivacyInspector"/> over the addresses
    /// funding a pending send and surfaces the result on the review. Pure/offline — no network.
    /// </summary>
    private void ApplySendPrivacy(IEnumerable<string> inputAddresses)
    {
        var report = Umbrella.Wallet.Core.Safety.SendPrivacyInspector.Inspect(
            inputAddresses.ToList(), TorEnabled);

        var L = Loc.Instance;
        SendPrivacyFindings.Clear();
        foreach (var f in report.Findings)
        {
            // The finding carries a language-neutral code; the wording lives in the translation table
            // (§8.2 — no hardcoded English in the send flow). Only "linkMany" needs the address count.
            var title = L[$"priv.{f.Code}.title"];
            var detail = f.Code == "linkMany"
                ? string.Format(L["priv.linkMany.detail"], f.Count)
                : L[$"priv.{f.Code}.detail"];
            SendPrivacyFindings.Add(new SendPrivacyFindingVm(
                f.Glyph, title, detail, f.IsWeakness ? PrivWarn : PrivGood));
        }

        var levelKey = report.Level switch
        {
            Umbrella.Wallet.Core.Safety.SendPrivacyLevel.Strong => "strong",
            Umbrella.Wallet.Core.Safety.SendPrivacyLevel.Moderate => "moderate",
            _ => "weak",
        };
        SendPrivacyHeadline = L[$"priv.headline.{levelKey}"];
        SendPrivacyColor = report.Level switch
        {
            Umbrella.Wallet.Core.Safety.SendPrivacyLevel.Strong => PrivGood,
            Umbrella.Wallet.Core.Safety.SendPrivacyLevel.Moderate => PrivWarn,
            _ => PrivBad,
        };
        HasSendPrivacy = true;
    }

    /// <summary>Live fiat estimate for the amount being typed, shown under the amount field.</summary>
    public string SendAmountFiat
    {
        get
        {
            if (SelectedSendAsset is null) return string.Empty;
            // The estimate has to read the field exactly as the send path will, or the two disagree.
            if (!AmountInput.TryParsePositive(SendAmount, out var amt)) return string.Empty;
            return FiatEquivalentLabel(PriceSymbolFor(SelectedSendAsset), amt);
        }
    }

    /// <summary>"≈ $123.45" for an asset amount, from the latest fetched USD price (stablecoins = $1).
    /// Empty when there is no price, so the UI simply omits it rather than showing a wrong number.</summary>
    private string FiatEquivalentLabel(string symbol, decimal amount)
    {
        decimal usdEach;
        if (symbol is "USDT" or "USDC") usdEach = 1m;
        else if (_priceUsd.TryGetValue(symbol, out var p) && p.Usd > 0) usdEach = p.Usd;
        else return string.Empty;
        // Less than a hundredth of the display currency is said as that: "≈ 0.00" beside an amount about
        // to be sent reads as "worth nothing", when the point is that it is worth almost nothing.
        var usd = amount * usdEach;
        if (amount > 0 && usd * Fx.Rate < 0.005m) return "< " + Fx.Money((double)(0.01m / Fx.Rate));
        return "≈ " + Fx.Money((double)usd);
    }

    // --- Fiat quick-entry (§6.3 convenience): type a USD amount and the coin amount fills in below.
    // The coin field (SendAmount) stays the SINGLE authoritative value the send path signs — this only
    // writes into it, so the fund path is unchanged and the user always sees the coin amount to confirm. ---
    [ObservableProperty] private string _sendFiatAmount = string.Empty;

    /// <summary>The USD price of one unit of the selected asset (stablecoins = $1), or 0 when unknown.</summary>
    private decimal PriceForSelected()
    {
        if (SelectedSendAsset is null) return 0m;
        var sym = PriceSymbolFor(SelectedSendAsset);
        if (sym is "USDT" or "USDC") return 1m;
        return _priceUsd.TryGetValue(sym, out var p) && p.Usd > 0 ? p.Usd : 0m;
    }

    /// <summary>Offer the fiat quick-entry only when we have a price to convert with — otherwise the field
    /// would silently do nothing.</summary>
    public bool FiatInputAvailable => PriceForSelected() > 0m;

    /// <summary>"= 0.00063 BTC" under the fiat field: the coin amount the typed figure converts to.</summary>
    public string SendFiatCoinEquiv
    {
        get
        {
            var coin = FiatConvert.FiatToCoinAmount(SendFiatAmount, PriceForSelected() * Fx.Rate);
            return coin.Length == 0 ? string.Empty : $"= {coin} {SelectedSendAsset?.DisplayTicker}";
        }
    }

    /// <summary>"Or enter an amount in CNY": the field takes the currency every figure is shown in. It took
    /// dollars whatever was shown, so "100" typed beside yuan figures sent a hundred DOLLARS' worth.</summary>
    public string SendFiatPlaceholder => string.Format(Loc.Instance["send.fiatPlaceholder"], Fx.Code);

    public string ReceiveFiatPlaceholder => string.Format(Loc.Instance["receive.fiatPlaceholder"], Fx.Code);

    partial void OnSendFiatAmountChanged(string value)
    {
        // Fiat only fills the coin field; an empty/invalid fiat value leaves the coin amount untouched, so
        // it can never silently wipe a coin amount the user typed directly.
        var coin = FiatConvert.FiatToCoinAmount(value, PriceForSelected() * Fx.Rate);
        if (coin.Length > 0 && !_fillingFiatFromCoin) SendAmount = coin;
        OnPropertyChanged(nameof(SendFiatCoinEquiv));
        OnPropertyChanged(nameof(SendWillSendCoin));
    }

    // --- Network-check-on-paste (§4): a non-blocking sanity check that the destination matches the
    // selected network, so a coin is not sent to an address for the wrong chain. ---
    [ObservableProperty] private string _sendAddressWarning = string.Empty;

    // --- Scam control: address-poisoning / own-address check on the destination. Advisory only. ---
    [ObservableProperty] private string _sendSafetyTitle = string.Empty;
    [ObservableProperty] private string _sendSafetyText = string.Empty;
    [ObservableProperty] private string _sendSafetyColor = Theming.WarnHex;
    [ObservableProperty] private bool _sendSafetyShown;
    // The positive counterpart: a green line when the destination is a trusted one (a saved contact or
    // one you have paid before), so a known address reads as safe and the warnings stand out by contrast.
    [ObservableProperty] private string _sendKnownContact = string.Empty;
    [ObservableProperty] private bool _sendKnownContactShown;

    partial void OnSendToChanged(string value)
    {
        HasSendQuote = false;
        OnPropertyChanged(nameof(HasSwapPayment));   // the swap banner belongs to its deposit address only

        // A pasted bitcoin: link is unpacked into address + amount (roadmap P2.2); the raw link text
        // is not an address and is not validated as one.
        if (TryApplyPaymentLink(value)) return;
        ForgetPayjoinIfDestinationChanged(value);

        ValidateSendAddress();
        EvaluateSendSafety();
    }

    /// <summary>
    /// Scam control: checks the destination against the addresses this wallet already trusts — its own
    /// receive addresses, the address book and everyone it has paid before — via the offline
    /// <see cref="Umbrella.Wallet.Core.Safety.AddressSafetyInspector"/>. The loud case is
    /// address-poisoning: a destination that looks almost exactly like a known address (same start and
    /// end, different middle) is very likely the attacker's lookalike seeded into your history. Also
    /// flags sending to one of your own addresses. Never blocks a send — it only warns.
    /// </summary>
    private void EvaluateSendSafety()
    {
        SendSafetyShown = false;
        SendSafetyTitle = SendSafetyText = string.Empty;
        SendKnownContactShown = false;
        SendKnownContact = string.Empty;

        var dest = SendTo?.Trim() ?? string.Empty;
        if (dest.Length == 0) return;

        // Snapshots: a refresh finishing in the background can rewrite these lists while they are read.
        var own = Accounts.ToArray().Where(a => IsRealAddress(a.Address)).Select(a => a.Address).ToList();
        // Whole addresses, from the rows that kept them: everyone this wallet has paid (trusted), and
        // everyone who has paid it (seen, not trusted). The rows used to hold only "abcd…wxyz", which
        // equals no address and resembles none — an address paid twice was a "first send" each time,
        // and a look-alike of one went unnoticed.
        var history = Activity.ToArray().Concat(_onChainRows.ToArray())
            .Where(t => !string.IsNullOrWhiteSpace(t.CounterpartyFull) && !t.IsFailed)
            .ToList();
        var known = _addressBookAll.ToArray().Select(e => e.Address)
            .Concat(history.Where(t => t.Kind == "Sent").Select(t => t.CounterpartyFull!))
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var seen = history.Where(t => t.Kind == "Received").Select(t => t.CounterpartyFull!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var result = Umbrella.Wallet.Core.Safety.AddressSafetyInspector.Inspect(dest, own, known, seen);
        switch (result.Level)
        {
            case Umbrella.Wallet.Core.Safety.AddressSafetyLevel.Lookalike:
                SendSafetyTitle = Loc.Instance["send.safetyPoisonTitle"];
                SendSafetyText = string.Format(Loc.Instance["send.safetyPoisonBody"], Shorten(result.SimilarTo ?? ""));
                SendSafetyColor = Theming.DangerHex; // red — the serious one
                SendSafetyShown = true;
                break;
            case Umbrella.Wallet.Core.Safety.AddressSafetyLevel.OwnAddress:
                SendSafetyTitle = Loc.Instance["send.safetyOwnTitle"];
                SendSafetyText = Loc.Instance["send.safetyOwnBody"];
                SendSafetyColor = Theming.WarnHex; // amber — a caution, not an alarm
                SendSafetyShown = true;
                break;
            case Umbrella.Wallet.Core.Safety.AddressSafetyLevel.NewRecipient:
                // A first-time note, but only worth showing when it means something: the address is
                // actually well-formed for the chosen chain AND you have some history to be "new"
                // against. On a fresh wallet with no contacts, everyone is new — that would be noise.
                var sym = SelectedSendAsset?.Symbol;
                // ...and only once this wallet's history has been read: until then "never paid before"
                // is a guess, and it was being said about addresses paid the day before.
                if (known.Count > 0 && (HistorySynced || _isTonWallet || _isMoneroWallet) &&
                    DestinationAddressCheck.Check(sym, dest) == AddressShape.Matches)
                {
                    SendSafetyTitle = Loc.Instance["send.firstTitle"];
                    SendSafetyText = Loc.Instance["send.firstBody"];
                    SendSafetyColor = Theming.InfoHex; // informational, not a warning
                    SendSafetyShown = true;
                }
                break;
            case Umbrella.Wallet.Core.Safety.AddressSafetyLevel.Known:
                // A trusted destination: name the saved contact, or just note you've paid it before.
                var contact = _addressBookAll.FirstOrDefault(
                    e => string.Equals(e.Address?.Trim(), dest, StringComparison.OrdinalIgnoreCase));
                SendKnownContact = contact is not null && !string.IsNullOrWhiteSpace(contact.Label)
                    ? string.Format(Loc.Instance["send.savedContact"], contact.Label)
                    : Loc.Instance["send.sentBefore"];
                SendKnownContactShown = true;
                break;
        }
    }

    partial void OnSendAmountChanged(string value)
    {
        HasSendQuote = false;
        OnPropertyChanged(nameof(SendAmountFiat));
    }

    /// <summary>Warns when the destination does not look like an address on the selected network.
    /// The rules live in <see cref="DestinationAddressCheck"/> (Core, unit-tested); this only decides
    /// whether to show the warning. Advisory only — the authoritative validation still happens per
    /// chain when preparing the quote.</summary>
    private static readonly HashSet<string> EvmSendSymbols =
        new(StringComparer.OrdinalIgnoreCase) { "ETH", "BNB", "MATIC", "AVAX", "FTM", "CRO" };

    private void ValidateSendAddress()
    {
        SendAddressWarning = string.Empty;
        if (SelectedSendAsset is null) return;

        var sym = SelectedSendAsset.Symbol;
        if (DestinationAddressCheck.IsProbablyWrongNetwork(sym, SendTo))
        {
            SendAddressWarning = string.Format(Loc.Instance["send.addrMismatch"], sym);
            return;
        }

        // EIP-55 checksum: a mixed-case EVM address whose casing doesn't match its checksum has almost
        // certainly been mistyped or altered — warn before it can be signed (Core.Chains.EvmAddress).
        if (EvmSendSymbols.Contains(sym) &&
            EvmAddress.Check(SendTo) == EvmChecksumState.Invalid)
        {
            SendAddressWarning = Loc.Instance["send.badChecksum"];
        }
    }

    // --- Local address book (§4): reuse saved destinations instead of re-pasting. Public addresses
    // only, stored on this device. ---
    private readonly List<AddressBookEntry> _addressBookAll = new();
    /// <summary>Saved destinations for the asset currently selected in Send.</summary>
    public ObservableCollection<AddressBookEntry> SendAddressBook { get; } = [];
    public bool HasSendAddressBook => SendAddressBook.Count > 0;
    [ObservableProperty] private string _sendAddressLabel = string.Empty;

    /// <summary>
    /// Reads the saved Send destinations. Needs the seed because the book is encrypted under a key
    /// derived from it — which is also why this runs on unlock rather than at start-up. A locked
    /// wallet shows no saved addresses at all, which is the correct answer rather than a limitation.
    /// </summary>
    private void LoadAddressBook()
    {
        _addressBookAll.Clear();
        if (_unlockedMnemonic is not null)
            _addressBookAll.AddRange(_addressBook.Load(_unlockedMnemonic));
        RebuildSendAddressBook();
    }

    /// <summary>Persists the book, sealed under the seed. Silently does nothing while locked — there
    /// is no key to seal it with, and writing it in the clear is what this replaced.</summary>
    private void SaveAddressBook()
    {
        if (_unlockedMnemonic is null) return;
        _addressBook.Save(_unlockedMnemonic, _addressBookAll);
    }

    private void RebuildSendAddressBook()
    {
        SendAddressBook.Clear();
        var sym = SelectedSendAsset?.Symbol;
        if (!string.IsNullOrEmpty(sym))
            foreach (var e in _addressBookAll.Where(e =>
                         string.Equals(e.Chain, sym, StringComparison.OrdinalIgnoreCase)))
                SendAddressBook.Add(e);
        OnPropertyChanged(nameof(HasSendAddressBook));
    }

    /// <summary>Saves the current destination for reuse. Auto-labels with the shortened address when no
    /// label is given; a repeat address just updates its label rather than duplicating.</summary>
    [RelayCommand]
    private void SaveSendAddress()
    {
        var addr = SendTo?.Trim() ?? string.Empty;
        var sym = SelectedSendAsset?.Symbol;
        if (addr.Length == 0 || string.IsNullOrEmpty(sym)) { SendError = Loc.Instance["send.errDestFirst"]; return; }

        var label = string.IsNullOrWhiteSpace(SendAddressLabel) ? Shorten(addr) : SendAddressLabel.Trim();
        _addressBookAll.RemoveAll(e =>
            string.Equals(e.Address, addr, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(e.Chain, sym, StringComparison.OrdinalIgnoreCase));
        _addressBookAll.Add(new AddressBookEntry(label, addr, sym));
        SaveAddressBook();
        SendAddressLabel = string.Empty;
        RebuildSendAddressBook();
        ShowToast(Loc.Instance["send.addrSavedOk"], isError: false);
    }

    [RelayCommand]
    private void UseSendAddress(AddressBookEntry? entry)
    {
        if (entry is null) return;
        SendTo = entry.Address; // triggers validation + clears any stale quote
    }

    [RelayCommand]
    private void RemoveSendAddress(AddressBookEntry? entry)
    {
        if (entry is null) return;
        _addressBookAll.RemoveAll(e =>
            string.Equals(e.Address, entry.Address, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(e.Chain, entry.Chain, StringComparison.OrdinalIgnoreCase));
        SaveAddressBook();
        RebuildSendAddressBook();
    }

    /// <summary>
    /// How much to leave behind on "Max" so the network fee cannot overrun the balance.
    ///
    /// A missing entry is not a harmless default — it means Max offers the WHOLE balance, leaving
    /// nothing for the fee, and the send then fails at planning with "insufficient funds". That is
    /// exactly what Bitcoin Cash, Dogecoin and every Ethereum L2 were doing: they were added to the
    /// send picker without being added here, so their Max button could not produce a sendable amount
    /// at all. <c>SendMaxReserveTests</c> now ties this table to the capability set so the next coin
    /// cannot repeat it.
    ///
    /// Tokens (USDT/USDC) reserve nothing on purpose — their fee is paid in the chain's native coin,
    /// so the whole token balance really is sendable.
    /// </summary>
    /// <remarks>
    /// These are heuristics, not computed fees: the reserve is chosen to cover a realistic worst case
    /// for each chain's fee band rather than quoted from the network. The planner remains the
    /// authority - if a reserve turns out to be short, the send is refused with a plain "insufficient
    /// funds including fee" rather than producing a wrong transaction.
    /// </remarks>
    private static decimal SendMaxReserve(string symbol) => symbol.ToUpperInvariant() switch
    {
        "BTC" or "LTC" => 0.0003m,
        // BCH: the fee band tops out at 20 sat/vB, so a 2,500-byte (many-input) spend costs at most
        // 50,000 sat. A typical one- or two-input send is a few hundred. 0.0005 covers the worst case
        // rather than the common one, because Max failing is invisible to the user.
        "BCH" => 0.0005m,
        // DOGE: the fee band is 1,000-10,000 koinu/vB, so even a 3,000-byte spend at the cap is
        // 0.3 DOGE, and a typical send is nearer 0.002. One DOGE is roughly three times the worst
        // realistic case - enough headroom to be safe, small enough not to strand real money.
        "DOGE" => 1m,
        "ETH" or "BNB" or "MATIC" or "AVAX" or "FTM" or "CRO" => 0.002m,
        // The L2 rollups send ETH, and their fees are a small fraction of mainnet's - but gas there
        // does spike, so this is deliberately generous rather than tuned to a quiet day.
        "ARB" or "BASE" or "OP" or "LINEA" => 0.0003m,
        // zkSync Era's fee is larger than a rollup transfer's and is quoted from its own estimate.
        "ZKSYNC" => 0.001m,
        "SOL" => 0.002m,
        "TON" => 0.05m,
        "TRX" => 2m,
        "XMR" => 0.001m,
        "ADA" => 1m,
        // XLM: the fee bid is capped at 0.001 XLM, but an account must also KEEP its minimum balance —
        // 1 XLM for an account with nothing else on it. Max leaves both; an account holding more
        // (trustlines, offers) is told its exact spendable figure by the send review.
        "XLM" => 1.001m,
        // NEAR: up to 0.001 NEAR of gas, plus the storage an implicit account must keep paid for
        // (182 bytes at 0.00001 NEAR each, 0.00182). The review names the exact spendable figure.
        "NEAR" => 0.003m,
        // XRP: the 1 XRP base reserve every account keeps, plus a fee. An account that owns objects
        // (trust lines, offers) keeps 0.2 XRP more for each; the review names the exact figure.
        "XRP" => 1.001m,
        // ATOM: the fee is priced by the fee market at send time — well under 0.003 ATOM at today's prices.
        "ATOM" => 0.003m,
        // DOT: the 0.01 DOT existential deposit the account must keep, plus a fee of about 0.02 DOT.
        // Locked or frozen DOT is not spendable either; the review names the exact figure.
        "DOT" => 0.04m,
        // ZEC: ZIP-317 charges 0.00005 ZEC per coin spent, 0.0001 at least — 0.0005 covers ten coins.
        // The review states the exact fee for the coins actually chosen.
        "ZEC" => 0.0005m,
        // DCR: 0.00015 DCR per kB of transaction, about 0.00004 for one coin and 0.0005 for nineteen.
        // The review states the exact fee for the coins actually chosen.
        "DCR" => 0.0005m,
        _ => 0m,
    };

    /// <summary>The reserve for a symbol, exposed so the guard test reads the same table the button
    /// does rather than a copy of it.</summary>
    public static decimal SendMaxReserveFor(string symbol) => SendMaxReserve(symbol);

    /// <summary>Sendable symbols that legitimately reserve nothing: their fee is paid in another
    /// coin, so the entire balance of THIS one can be sent.</summary>
    public static IReadOnlySet<string> FeePaidInAnotherCoin { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "USDT" };

    /// <summary>Sendable symbols with no fee at all: a Nano block pays with proof of work computed here,
    /// so Max is the whole balance.</summary>
    public static IReadOnlySet<string> FeeFree { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "XNO" };

    [RelayCommand]
    private void SetMaxAmount()
    {
        if (SelectedSendAsset is null) return;
        if (SwapPaymentIsFixed()) return;
        if (SelectedSendBalanceUnknown) { SendError = Loc.Instance["balance.unavailable"]; return; }
        var bal = SelectedSendBalance;
        if (bal <= 0) { SendError = Loc.Instance["send.nothingToSend"]; return; }
        SendAmountInFiat = false;
        SendAmount = Fmt(Math.Max(0m, bal - SendMaxReserve(SelectedSendAsset.Symbol)));
        SendError = string.Empty;
    }

    /// <summary>Quick amount presets (25% / 50%): a share of the balance, always below the fee-aware Max,
    /// written into the coin field the user still confirms. Leaves the field untouched if there's nothing
    /// to send.</summary>
    [RelayCommand]
    private void SetAmountPercent(string? percent)
    {
        if (SelectedSendAsset is null) return;
        if (SwapPaymentIsFixed()) return;
        if (!int.TryParse(percent, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pct)) return;
        if (SelectedSendBalanceUnknown) { SendError = Loc.Instance["balance.unavailable"]; return; }
        var bal = SelectedSendBalance;
        if (bal <= 0) { SendError = Loc.Instance["send.nothingToSend"]; return; }
        var amount = AmountPresets.Of(bal, pct);
        if (amount.Length == 0) return;
        SendAmountInFiat = false;
        SendAmount = amount;
        SendError = string.Empty;
    }

    partial void OnSelectedWatchNetworkChanged(SendOption? value)
    {
        if (value is not null) WatchChain = value.Symbol;
    }

    public bool HasFormError => !string.IsNullOrEmpty(FormError);
    public bool CanSubmitVaultForm => Password.Length >= MinPasswordLength;

    /// <summary>Live counter — also proves the Password binding is actually updating.</summary>
    public string PasswordMeterLabel => Password.Length switch
    {
        0 => $"0 / {MinPasswordLength} characters",
        var n when n < MinPasswordLength => $"{n} / {MinPasswordLength} characters · too short",
        var n when n < 16 => $"{n} characters · ok",
        var n => $"{n} characters · strong",
    };

    public string PasswordMeterColor => Password.Length switch
    {
        0 => Theming.MutedHex,
        var n when n < MinPasswordLength => Theming.DangerHex,
        var n when n < 16 => Theming.WarnHex,
        _ => Theming.OkHex,
    };
    partial void OnIsBalanceHiddenChanged(bool value)
    {
        OnPropertyChanged(nameof(HeroEndLabel));
        OnPropertyChanged(nameof(Change24hDelta));
        NotifyPortfolioPoints();
        OnPropertyChanged(nameof(BalanceDisplayMain));
        OnPropertyChanged(nameof(BalanceDisplayCents));
        OnPropertyChanged(nameof(HideBalanceLabel));
        OnPropertyChanged(nameof(AreValuesVisible));
    }
    partial void OnTotalBalanceMainChanged(string value)
    {
        OnPropertyChanged(nameof(BalanceDisplayMain));
        OnPropertyChanged(nameof(HeroEndLabel));
    }

    partial void OnTotalBalanceCentsChanged(string value)
    {
        OnPropertyChanged(nameof(BalanceDisplayCents));
        OnPropertyChanged(nameof(HeroEndLabel));
    }
    partial void OnSearchQueryChanged(string value) => RefreshHoldings();

    private void NotifySectionFlags()
    {
        OnPropertyChanged(nameof(IsPortfolio));
        OnPropertyChanged(nameof(IsReceive));
        OnPropertyChanged(nameof(IsSend));
        OnPropertyChanged(nameof(IsSwap));
        OnPropertyChanged(nameof(IsActivity));
        OnPropertyChanged(nameof(IsTransactions));
        OnPropertyChanged(nameof(IsSettings));
        OnPropertyChanged(nameof(IsSecurity));
        OnPropertyChanged(nameof(IsAsset));
        OnPropertyChanged(nameof(IsConnect));
        OnPropertyChanged(nameof(IsMarket));
        OnPropertyChanged(nameof(IsNews));
        OnPropertyChanged(nameof(IsNfts));
        OnPropertyChanged(nameof(IsStaking));
        OnPropertyChanged(nameof(IsP2p));
        OnPropertyChanged(nameof(IsBuy));
        OnPropertyChanged(nameof(IsDiscover));
        OnPropertyChanged(nameof(IsDiscoverGroup));
        OnPropertyChanged(nameof(IsWalletGroup));
        OnPropertyChanged(nameof(IsActivityGroup));
        OnPropertyChanged(nameof(IsDisclaimerStage));
        OnPropertyChanged(nameof(IsWelcomeStage));
        OnPropertyChanged(nameof(IsCreateStage));
        OnPropertyChanged(nameof(IsImportStage));
        OnPropertyChanged(nameof(IsWatchStage));
        OnPropertyChanged(nameof(IsUnlockStage));
        OnPropertyChanged(nameof(ShowDefaultLockBg));
        OnPropertyChanged(nameof(ShowCustomLockBg));
        OnPropertyChanged(nameof(IsBackupStage));
        OnPropertyChanged(nameof(IsWorkspace));
        OnPropertyChanged(nameof(ShowSidebar));
        OnPropertyChanged(nameof(ShowSideRail));
    }

    // --- Onboarding navigation (full-screen pages) ----------------------------
    [RelayCommand]
    private void GoToCreate()
    {
        ClearPasswordFields();
        SetupStage = "Create";
    }

    [RelayCommand]
    private void GoToImport()
    {
        ClearPasswordFields();
        ImportPhrase = string.Empty;
        SetupStage = "Import";
    }

    [RelayCommand]
    private void GoToWelcome()
    {
        ClearPasswordFields();
        SetupStage = "Welcome";
    }

    [RelayCommand]
    private async Task CreateWalletAsync()
    {
        var pw = ReuseAppPassword ? _sessionPassword! : Password;
        if (!ValidateVaultPassword(pw)) return;
        await RunBusyAsync(async () =>
        {
            var mnemonic = _mnemonics.Generate();
            await _vault.CreateAsync(mnemonic, pw);
            SetSessionPassword(pw);
            HasVault = true;
            FinalizeWalletRegistration();
            SetUnlocked(mnemonic);
            // Gate the workspace behind an explicit "I wrote it down" step so the seed is
            // actually backed up before the user starts using the wallet.
            RecoveryPhrase = mnemonic;
            PendingPhraseBackup = true;
            ClearPasswordFields();
            ActiveSection = "Portfolio";
            StatusMessage = Loc.Instance["status.writeDownWords"];
            await RefreshLiveDataAsync();
        });
    }

    // --- Recovery-phrase backup verification: after showing the words, confirm the user actually wrote
    // them down by asking for three of them back at random positions (fund-safety onboarding). ---
    [ObservableProperty] private bool _phraseVerifyStage;
    [ObservableProperty] private string _verifyWord1 = string.Empty;
    [ObservableProperty] private string _verifyWord2 = string.Empty;
    [ObservableProperty] private string _verifyWord3 = string.Empty;
    [ObservableProperty] private string _verifyLabel1 = string.Empty;
    [ObservableProperty] private string _verifyLabel2 = string.Empty;
    [ObservableProperty] private string _verifyLabel3 = string.Empty;
    [ObservableProperty] private string _verifyError = string.Empty;
    private int[] _verifyPositions = Array.Empty<int>();
    private static readonly Random _verifyRng = new();

    /// <summary>Copies the recovery phrase to the clipboard (auto-cleared like every other copy). The
    /// on-screen note still says an offline paper copy is safest — the clipboard can be read by other apps.</summary>
    [RelayCommand]
    private async Task CopyRecoveryPhrase()
    {
        if (string.IsNullOrWhiteSpace(RecoveryPhrase)) return;
        await CopyTextAsync(RecoveryPhrase);
        ShowToast(Loc.Instance["backup.copied"], isError: false);
    }

    /// <summary>Moves from "here is your phrase" to the three-word confirmation, choosing which words to
    /// ask for at random each time so it can't be passed by rote.</summary>
    [RelayCommand]
    private void BeginPhraseVerify()
    {
        var count = RecoveryPhrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        _verifyPositions = SeedVerification.PickPositions(count, 3, _verifyRng).ToArray();
        var fmt = Loc.Instance["backup.wordN"];
        VerifyLabel1 = _verifyPositions.Length > 0 ? string.Format(fmt, _verifyPositions[0]) : string.Empty;
        VerifyLabel2 = _verifyPositions.Length > 1 ? string.Format(fmt, _verifyPositions[1]) : string.Empty;
        VerifyLabel3 = _verifyPositions.Length > 2 ? string.Format(fmt, _verifyPositions[2]) : string.Empty;
        VerifyWord1 = VerifyWord2 = VerifyWord3 = string.Empty;
        VerifyError = string.Empty;
        PhraseVerifyStage = true;
    }

    /// <summary>Back to reading the phrase (the entered words are dropped).</summary>
    [RelayCommand]
    private void BackToPhrase()
    {
        VerifyError = string.Empty;
        PhraseVerifyStage = false;
    }

    /// <summary>Checks the three typed words; on success finishes the backup and enters the workspace,
    /// otherwise shows a "words don't match" note so the user can look at their backup again.</summary>
    [RelayCommand]
    private void VerifyPhraseBackup()
    {
        var words = new[] { VerifyWord1, VerifyWord2, VerifyWord3 }.Take(_verifyPositions.Length).ToArray();
        if (!SeedVerification.Check(RecoveryPhrase, _verifyPositions, words))
        {
            VerifyError = Loc.Instance["backup.verifyFail"];
            return;
        }
        ConfirmPhraseBackup();
    }

    /// <summary>Leaves the post-create backup page and enters the workspace.</summary>
    [RelayCommand]
    private void ConfirmPhraseBackup()
    {
        RecoveryPhrase = string.Empty;
        PendingPhraseBackup = false;
        PhraseVerifyStage = false;
        VerifyWord1 = VerifyWord2 = VerifyWord3 = string.Empty;
        VerifyError = string.Empty;
        _verifyPositions = Array.Empty<int>();
        StatusMessage = Loc.Instance["status.walletReady"];
    }

    [RelayCommand]
    private async Task ImportWalletAsync()
    {
        // Accept a BIP39 seed (multi-chain), a TON-native mnemonic (Telegram Wallet / Tonkeeper → a
        // TON-only wallet) or Monero's own 25-word seed in any of its languages (→ a Monero-only wallet).
        if (!TryNormalizeImport(out var normalized, out var error))
        {
            Fail(error);
            return;
        }

        ulong? moneroScanFrom = null;
        if (MoneroMnemonic.IsMoneroMnemonic(normalized))
        {
            if (!MoneroRestoreHeight.TryParse(ImportMoneroHeight, DateTimeOffset.UtcNow, out var height))
            {
                Fail(Loc.Instance["import.xmrHeightBad"]);
                return;
            }
            moneroScanFrom = height;
        }

        var pw = ReuseAppPassword ? _sessionPassword! : Password;
        if (!ValidateVaultPassword(pw)) return;

        await RunBusyAsync(async () =>
        {
            await _vault.CreateAsync(normalized, pw);
            SetSessionPassword(pw);
            HasVault = true;
            FinalizeWalletRegistration();
            // Before SetUnlocked: the Monero service reads it when it is first switched on.
            if (moneroScanFrom is not null && _registry.Active is { } imported)
            {
                _registry.SetMoneroScanFrom(imported.Id, moneroScanFrom);
            }
            SetUnlocked(normalized);
            // Imported wallets already have a backup — go straight to the workspace.
            RecoveryPhrase = string.Empty;
            PendingPhraseBackup = false;
            ImportPhrase = string.Empty;
            ImportMoneroHeight = string.Empty;
            ClearPasswordFields();
            ActiveSection = "Portfolio";
            StatusMessage = _isTonWallet
                ? "TON wallet imported · fetching your TON balance"
                : _isMoneroWallet
                    ? Loc.Instance["import.xmrDone"]
                    : "Wallet imported · fetching live balances";
            await RefreshLiveDataAsync();
        });
    }

    [RelayCommand]
    private void ToggleUnlockAdvanced() => ShowUnlockAdvanced = !ShowUnlockAdvanced;

    [RelayCommand]
    private async Task UnlockAsync()
    {
        if (Password.Length < MinPasswordLength)
        {
            Fail($"Enter your vault password ({MinPasswordLength}+ characters).");
            return;
        }

        // The panic password (roadmap P1.3) is checked first, before the throttle: it has to work after
        // whatever mistakes somebody standing over the user forced. The check runs on every unlock and
        // costs the same whether one is set or not.
        var timings = UnlockTimings.Start();
        LoadRememberedKeyFile();
        var typed = Password;
        var panicCheck = Task.Run(() => Panic.Matches(typed));

        // Somebody who finds this window open can otherwise type guesses as fast as they can type.
        // After three free mistakes the wait doubles, so the tenth guess costs minutes. It is not a
        // defence against anyone who can copy vault.json - that attack happens offline where no UI
        // rule reaches it, and is answered by Argon2id and the length of the password.
        var wait = UnlockThrottle.Remaining(
            _uiSettings.FailedUnlocks, _uiSettings.LastFailedUnlockUtc, DateTimeOffset.UtcNow);
        if (wait > TimeSpan.Zero)
        {
            if (await panicCheck) PanicWipe();
            else Fail(string.Format(Loc.Instance["unlock.throttled"], UnlockThrottle.Describe(wait)));
            return;
        }

        await RunBusyAsync(async () =>
        {
            timings.Mark("busy");
            // The vault is opened while the panic password is being checked: each is a deliberately slow
            // key derivation, and one after the other they were most of the wait. The panic answer is
            // still read first, and a match wipes before anything is opened on screen.
            var opening = _vault.UnlockAsync(typed);
            if (await panicCheck)
            {
                try { await opening; }
                catch { /* the panic password does not open the vault */ }
                PanicWipe();
                return;
            }

            timings.Mark("panic-check");
            string mnemonic;
            try
            {
                mnemonic = await opening;
                timings.Mark("vault-opened");
            }
            catch
            {
                // Counted and persisted BEFORE the error surfaces, and persisted rather than held in
                // memory: a counter that resets when the app is reopened stops nobody, since closing
                // the window is easier than waiting.
                _uiSettings.FailedUnlocks++;
                _uiSettings.LastFailedUnlockUtc = DateTimeOffset.UtcNow;
                _uiSettings.Save();
                if (KeyFileEnabled && !Umbrella.Wallet.Infrastructure.KeyFileFactor.IsLoaded)
                    throw new ArgumentException(Loc.Instance["kf.missing"]);   // shown as it is, not as "wrong password"
                throw;
            }

            // A correct password clears the run. The next mistake starts from the free attempts again.
            if (_uiSettings.FailedUnlocks != 0)
            {
                _uiSettings.FailedUnlocks = 0;
                _uiSettings.Save();
            }

            _sessionPassword = Password;
            var passphrase = UnlockPassphrase ?? string.Empty; // capture before the fields are cleared
            ClearPasswordFields();
            timings.Mark("settings-saved");
            SetUnlocked(mnemonic, passphrase);
            ActiveSection = "Portfolio";
            timings.Mark("portfolio-shown");
            StatusMessage = passphrase.Length > 0
                ? "Hidden wallet unlocked · loading chain balances"
                : "Vault unlocked · loading chain balances";
        });
        // Outside the busy wrapper: the wallet is open and usable at once, with the last saved
        // balances on screen, while the live ones are read. Awaiting it here kept every button that
        // waits on IsBusy grey for as long as the first refresh took.
        if (IsUnlocked) _ = RefreshLiveDataAsync();
        timings.Mark("refresh-started");
    }

    /// <summary>
    /// Re-derives the phrase from the vault by re-entering the password, rather than keeping
    /// the unlocked mnemonic reachable from a button. Wrong password fails closed.
    /// </summary>
    [RelayCommand]
    private async Task RevealPhraseAsync()
    {
        if (RefuseWatchOnly()) return;
        if (!HasVault)
        {
            Fail("No vault on this PC yet.");
            return;
        }

        if (SettingsPassword.Length < MinPasswordLength)
        {
            Fail($"Enter your vault password ({MinPasswordLength}+ characters) to reveal the phrase.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            // Decrypt on demand into a Settings-only field. This can never render without a
            // correct password because it is set only here, after UnlockAsync succeeds.
            var mnemonic = await _vault.UnlockAsync(SettingsPassword);
            SettingsPassword = string.Empty;
            SettingsRevealedPhrase = mnemonic;
            IsSettingsPhraseVisible = true;
            StatusMessage = Loc.Instance["status.phraseRevealed"];
        });
    }

    /// <summary>
    /// Reveals the Monero account's secret keys after a password check. These three values are
    /// what Feather / monero-wallet-cli need for "Restore from keys", which is how the user
    /// actually spends XMR — Umbrella receives it but cannot build Monero transactions.
    /// </summary>
    [RelayCommand]
    private async Task RevealMoneroKeysAsync()
    {
        if (RefuseWatchOnly()) return;
        if (!HasVault)
        {
            Fail("No vault on this PC yet.");
            return;
        }

        if (SettingsPassword.Length < MinPasswordLength)
        {
            Fail($"Enter your vault password ({MinPasswordLength}+ characters) to export Monero keys.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            var mnemonic = await _vault.UnlockAsync(SettingsPassword);
            SettingsPassword = string.Empty;
            var monero = _deriver.DeriveMoneroWallet(mnemonic);
            MoneroAddress = monero.Address;
            MoneroSpendKey = monero.SecretSpendKeyHex;
            MoneroViewKey = monero.SecretViewKeyHex;
            IsMoneroKeysVisible = true;
            StatusMessage = Loc.Instance["status.moneroKeysRevealed"];
        });
    }

    /// <summary>
    /// Starts the bundled monero-wallet-rpc and restores the Monero account from the keys we
    /// derive, which is what turns XMR from receive-only into a full coin (balance + send).
    /// Requires the vault password because the secret spend key has to be handed to the daemon.
    /// </summary>
    [RelayCommand]
    private async Task EnableMoneroAsync()
    {
        if (!MoneroEnabled)
        {
            _monero.Stop();
            MoneroStatus = "Monero wallet service is off";
            MoneroStatusColor = Theming.MutedHex;
            return;
        }

        if (!MoneroRpcService.IsBundlePresent)
        {
            MoneroStatus = "Bundled monero-wallet-rpc is missing from this build.";
            MoneroStatusColor = Theming.DangerHex;
            MoneroEnabled = false;
            return;
        }

        if (_unlockedMnemonic is null)
        {
            MoneroStatus = "Unlock the vault first.";
            MoneroStatusColor = Theming.DangerHex;
            MoneroEnabled = false;
            return;
        }

        MoneroStatusColor = Theming.MutedHex;
        var progress = new Progress<string>(m => MoneroStatus = m);
        var wallet = _deriver.DeriveMoneroWallet(_unlockedMnemonic);

        // The daemon needs a password for its own wallet file; derive one from the seed so the
        // user never has to remember a second secret and it never touches disk in plaintext.
        var filePassword = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes("umbrella-monero-file:" + wallet.SecretViewKeyHex)))[..32];

        // Re-read rather than trusting a field set long ago: the user may have changed the node since.
        _monero.NodeAddress = ActiveMoneroNode;

        // The account derived from a BIP39 seed cannot predate its derivation, so the service picks the
        // floor; an imported Monero seed may be years old and scans from the height given at import, or
        // from the first block.
        ulong? scanFrom = _isMoneroWallet ? _registry.Active?.MoneroScanFrom ?? 0 : null;
        var (ok, message) = await _monero.StartAsync(
            wallet.Address, wallet.SecretSpendKeyHex, wallet.SecretViewKeyHex, filePassword, progress,
            scanFrom: scanFrom);

        if (!ok)
        {
            MoneroStatus = message;
            MoneroStatusColor = Theming.DangerHex;
            MoneroEnabled = false;
            return;
        }

        MoneroStatus = message;
        MoneroStatusColor = Theming.OkHex;
        await RefreshMoneroAsync();
    }

    /// <summary>
    /// With the Monero service off nothing was asked, so nothing failed: the XMR row says the service is
    /// off rather than blaming a server, which sent people looking for a network problem that was not
    /// there. Returns true when the row changed.
    /// </summary>
    private bool MarkMoneroUnreadReason()
    {
        if (_monero.IsRunning) return false;
        var row = Accounts.FirstOrDefault(a => a.Symbol == "XMR");
        var note = Loc.Instance["balance.xmrOff"];
        if (row is null || row.Balance != BalanceRead.Unknown || row.UnreadNote == note) return false;

        Accounts[Accounts.IndexOf(row)] = row with { UnreadNote = note };
        return true;
    }

    /// <summary>Pulls the Monero balance and reports scan progress rather than a misleading 0.</summary>
    private async Task RefreshMoneroAsync()
    {
        if (!_monero.IsRunning)
        {
            if (MarkMoneroUnreadReason()) RefreshHoldings();
            return;
        }

        var balance = await _monero.GetBalanceAsync();
        if (balance is null) return;

        MoneroStatus = balance.Synced
            ? $"Synced · {balance.Unlocked:0.############} XMR spendable"
            : $"Scanning… {balance.PercentSynced}% ({balance.ScannedHeight:N0}/{balance.ChainHeight:N0})";
        MoneroStatusColor = balance.Synced ? Theming.OkHex : Theming.WarnHex;

        // The shared price list, not a request for Monero alone: that one request said "this machine runs a
        // Monero wallet" to the price source, every few seconds while it synced.
        var prices = await PricesAsync();

        var existing = Accounts.FirstOrDefault(a => a.Symbol == "XMR");
        if (existing is not null)
        {
            Accounts[Accounts.IndexOf(existing)] = WithPrice(existing, prices) with
            {
                // Only a synced wallet may claim a balance.
                SupportStatus = balance.Synced ? "Ready" : "Receive only",
                Amount = (double)balance.Total,
                // A synced daemon is a real reading; a still-scanning one is a partial view of the
                // chain, so it is presented as the last known figure rather than the current one.
                Balance = balance.Synced ? BalanceRead.Live : BalanceRead.Cached,
                LastReadAt = balance.Synced ? DateTimeOffset.UtcNow : existing.LastReadAt,
                UnreadNote = "",
            };
            RefreshHoldings();
            RecalcBalance();
        }
    }

    /// <summary>
    /// The daemon was stopped because the route changed. If Monero is on it starts
    /// again through <see cref="EnableMoneroAsync"/>, which launches it on the current route, or refuses
    /// with the reason (vault locked, Tor-only with Tor down) and switches Monero off.
    /// </summary>
    private void RestartMoneroAfterRouteChange()
    {
        if (!MoneroEnabled) return;
        MoneroStatus = Loc.Instance["xmr.routeRestart"];
        MoneroStatusColor = Theming.WarnHex;
        _ = EnableMoneroAsync();
    }

    /// <summary>Stops the Monero daemon — called when the window closes.</summary>
    public void ShutdownMonero() => _monero.Stop();

    [RelayCommand]
    private void HideMoneroKeys()
    {
        MoneroAddress = string.Empty;
        MoneroSpendKey = string.Empty;
        MoneroViewKey = string.Empty;
        IsMoneroKeysVisible = false;
        StatusMessage = Loc.Instance["status.moneroKeysHidden"];
    }

    [RelayCommand]
    private void HideSettingsPhrase()
    {
        SettingsRevealedPhrase = string.Empty;
        IsSettingsPhraseVisible = false;
        StatusMessage = Loc.Instance["status.phraseHidden"];
    }

    /// <summary>Copies the revealed recovery phrase to the clipboard (auto-cleared like every other copy).
    /// The on-screen note still says an offline paper copy is safest.</summary>
    [RelayCommand]
    private async Task CopySettingsPhrase()
    {
        if (string.IsNullOrWhiteSpace(SettingsRevealedPhrase)) return;
        await CopyTextAsync(SettingsRevealedPhrase);
        ShowToast(Loc.Instance["backup.copied"], isError: false);
    }

    /// <summary>
    /// Starts/stops the Tor client that ships with the app and routes ALL public traffic
    /// (balances, prices, broadcasts) through it. Nothing external needs to be installed.
    /// </summary>
    [RelayCommand]
    private async Task ApplyTorAsync()
    {
        // Remember what was asked for (not what a failed start falls back to), for the next launch.
        if (_uiSettings.TorEnabled != TorEnabled)
        {
            _uiSettings.TorEnabled = TorEnabled;
            _uiSettings.Save();
        }

        if (!TorEnabled)
        {
            _tor.Stop();
            // Fall back to the custom proxy if the user has one, otherwise go direct.
            var fallback = EffectiveCustomProxy();
            PublicHttp.SetProxy(fallback);
            RefreshConnectionChip();
            TorStatus = fallback is null
                ? Loc.Instance["torstat.direct"]
                : string.Format(Loc.Instance["torstat.proxy"], fallback);
            TorStatusColor = Theming.WarnHex;
            if (IsUnlocked) PushActivity("Security", "Tor", "off", "direct connection", "now");
            OnPropertyChanged(nameof(TorOnlyStatus)); // Tor-only + Tor off = clearnet now blocked
            _ = RefreshMarketAsync();
            return;
        }

        // Tor and a custom proxy are mutually exclusive — turning Tor on takes over the route.
        if (CustomProxyEnabled)
        {
            CustomProxyEnabled = false;
            ProxyStatus = "Off · Tor is handling the route";
        }

        if (!EmbeddedTorService.IsBundlePresent)
        {
            TorStatus = Loc.Instance["torstat.missing"];
            TorStatusColor = Theming.DangerHex;
            TorEnabled = false;
            return;
        }

        TorStatusColor = Theming.MutedHex;
        TorStatus = Loc.Instance["torstat.starting"];
        TorStarting = true;
        RefreshConnectionChip();
        var progress = new Progress<string>(message =>
            TorStatus = TorPercent(message) is { } pct ? string.Format(Loc.Instance["torstat.progress"], pct) : message);
        bool ok;
        string resultMessage;
        try
        {
            (ok, resultMessage) = await _tor.StartAsync(progress);
        }
        finally
        {
            TorStarting = false;
        }
        if (!ok)
        {
            TorStatus = string.Format(Loc.Instance["torstat.failed"], resultMessage);
            TorStatusColor = Theming.DangerHex;
            TorEnabled = false;
            PublicHttp.SetProxy(null);
            RefreshConnectionChip();
            // Tor-only with no Tor is a wallet that can read nothing, so it tries again by itself — a
            // network that was down a moment ago is the usual reason — a few times, further apart.
            if (TorOnly && StartTorAutomatically && _torRetries < 5) _ = RetryTorLaterAsync(++_torRetries);
            return;
        }

        _torRetries = 0;
        PublicHttp.SetProxy(_tor.ProxyUri);
        RefreshConnectionChip();
        TorStatus = Loc.Instance["torstat.ready"];
        TorStatusColor = Theming.OkHex;
        if (IsUnlocked) PushActivity("Security", "Tor", "on", "IP hidden from explorers", "now");
        OnPropertyChanged(nameof(TorOnlyStatus));
        _ = RefreshMarketAsync();
        if (IsUnlocked) _ = RefreshLiveDataAsync();
    }

    /// <summary>Failed Tor starts in a row this session (reset when one succeeds).</summary>
    private int _torRetries;

    private async Task RetryTorLaterAsync(int attempt)
    {
        await Task.Delay(TimeSpan.FromSeconds(Math.Min(300, 20 * attempt * attempt)));
        if (!TorOnly || TorEnabled || CustomProxyEnabled) return;
        TorEnabled = true;
        await ApplyTorAsync();
    }

    /// <summary>The percentage in the Tor service's "Tor bootstrapping… N%" progress line.</summary>
    private static int? TorPercent(string message)
    {
        var end = message.LastIndexOf('%');
        if (end <= 0) return null;
        var start = end - 1;
        while (start >= 0 && char.IsDigit(message[start])) start--;
        return int.TryParse(message.AsSpan(start + 1, end - start - 1), out var pct) ? pct : null;
    }

    /// <summary>Stops the bundled Tor process — called when the window closes.</summary>
    public void ShutdownTor() => _tor.Stop();

    [RelayCommand]
    private void ToggleDocs() => IsDocsVisible = !IsDocsVisible;

    [RelayCommand]
    private void OpenVaultFolder()
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(_vault.VaultPath);
            if (string.IsNullOrEmpty(dir)) return;
            System.IO.Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true,
            });
            StatusMessage = string.Format(Loc.Instance["status.opened"], dir);
        }
        catch (Exception ex)
        {
            Fail($"Could not open the vault folder: {ex.Message}");
        }
    }

    /// <summary>
    /// Destroys the local vault. Requires typing DELETE, because without the seed backup this
    /// is unrecoverable — there is no server-side copy by design.
    /// </summary>
    /// <summary>The word the user types to confirm deletion, in their language (also accepts the
    /// English DELETE), so a Ukrainian/Russian user isn't blocked by an English-only keyword.</summary>
    public string DeleteKeyword => Loc.Instance.CurrentCode switch
    {
        "uk" => "ВИДАЛИТИ",
        "ru" => "УДАЛИТЬ",
        _ => "DELETE",
    };

    /// <summary>Danger zone: wipe the local activity / transaction history (keeps the wallet + funds).</summary>
    [RelayCommand]
    private void ClearHistory()
    {
        Activity.Clear();
        RecentActivity.Clear();
        _history = new OnChainHistoryClient();
        _onChainRows.Clear();       // fetched chain history too — it re-pulls on the next Refresh
        _activityStore.Clear();
        _swapStore.Clear();
        _historyStore.Clear();      // and what every wallet had read and kept
        LastHistorySync = "—";
        RebuildActivityAssets();
        RebuildFilteredActivity();
        RebuildTransactions();
        OnPropertyChanged(nameof(HasActivity));
        StatusMessage = Loc.Instance["status.historyCleared"];
    }

    /// <summary>Danger zone: remove every linked watch-only address and connected exchange (keeps the vault).</summary>
    [RelayCommand]
    private async Task DisconnectAllAsync()
    {
        var count = WatchAddresses.Count + Exchanges.Count;
        WatchAddresses.Clear();
        await SaveWatchAddressesAsync();
        Exchanges.Clear();
        if (_unlockedMnemonic is not null) await _exchangeStore.SaveAsync(Exchanges, _unlockedMnemonic);
        StatusMessage = string.Format(Loc.Instance["status.disconnected"], count);
        if (IsUnlocked) await RefreshLiveDataAsync();
    }

    [RelayCommand]
    private void DeleteVault()
    {
        var typed = DeleteConfirmation.Trim();
        if (!typed.Equals(DeleteKeyword, StringComparison.OrdinalIgnoreCase) &&
            !typed.Equals("DELETE", StringComparison.OrdinalIgnoreCase))
        {
            Fail($"Type {DeleteKeyword} to confirm — the seed is not recoverable without your backup.");
            return;
        }

        try
        {
            var result = WipeThisDevice();
            StatusMessage = result.Failed.Count == 0
                ? $"Wallet and all data erased — {result.Removed} item(s) removed. Restore from your 24-word phrase."
                : $"Erased {result.Removed} item(s); {result.Failed.Count} were in use. Close the wallet and delete the data folder to finish.";
        }
        catch (Exception ex)
        {
            Fail($"Could not delete the wallet: {ex.Message}");
        }
    }

    /// <summary>
    /// Erases every wallet on this device and comes back as a fresh install: the shared end of "Delete
    /// everything" and of the panic password. Wipes the folder the wallets actually live in.
    /// </summary>
    private DataWiper.WipeResult WipeThisDevice()
    {
        LockVault();
        ShutdownMonero(); // release the Monero wallet-dir so it can be removed
        var result = DataWiper.WipeAll(_registry.DataDirectory);
        Panic.EnsureExists();        // part of every install, set or not — now noise again
        _uiSettings.ForgetWallet();  // or the next save writes the wallet's name back
        LoadPriceAlerts();

        // Every vault file (Main + additional) was just erased — rebuild the registry from the now
        // empty state and reset the add-wallet flags so onboarding starts clean.
        IsAddingWallet = false;
        _pendingNewWalletId = null;
        _registry.ReloadFromDisk();
        _vault = BuildActiveVault();
        RefreshWalletList();

        HasVault = false;
        SetupStage = "Welcome";              // a fresh start, not an empty portfolio
        ActiveSection = "Portfolio";
        DeleteConfirmation = string.Empty;
        // The profile images were just deleted — drop them from memory so nothing points at them.
        AvatarImage = BannerImage = SidebarBgImage = LockBgImage = null;
        OnPropertyChanged(nameof(WalletName));
        OnPropertyChanged(nameof(WalletTitle));
        OnPropertyChanged(nameof(HasWalletName));
        return result;
    }

    [RelayCommand]
    private void Lock() => LockVault();

    public void LockVault()
    {
        Umbrella.Wallet.Core.Derivation.HdAddressDeriver.ForgetCachedKeys();   // account keys go with the phrase
        _lockEpoch++;   // anything that was opening a vault when this happened must not finish the job
        _otherTotalsCts?.Cancel();   // and the other wallets' balances stop being read
        ForgetSwapState();           // a swap payment or a followed swap belongs to the wallet that made it
        PickUnlockTagline();   // a new line on the lock screen each time
        ToastVisible = false;   // a notice about this wallet (or the one being opened) never outlives the lock
        _refreshCts?.Cancel();
        if (_unlockedMnemonic is not null)
        {
            _unlockedMnemonic = string.Empty;
            _unlockedMnemonic = null;
        }
        _unlockedPassphrase = "";        // forget the hidden-wallet passphrase
        _deriver.ActivePassphrase = "";  // and reset derivation back to the base wallet
        _dataKey = null;                 // this wallet's records close with it
        WatchAddresses.Clear();
        _otherWalletBalances.Clear();
        SetSessionPassword(null);
        Umbrella.Wallet.Infrastructure.KeyFileFactor.Use(null);   // the second factor leaves with the password
        OnKeyFileChanged();
        IsResettingPassword = false;

        IsUnlocked = false;
        PendingPhraseBackup = false;
        IsQrPopupOpen = false;
        // Exchange API secrets must not survive a lock in memory.
        Exchanges.Clear();
        ExchangeApiKey = string.Empty;
        ExchangeApiSecret = string.Empty;
        ExchangePassphrase = string.Empty;
        ClearSendQuotes();
        // What the last session's scans found belongs to the last session's wallet. Kept across a
        // lock, the next wallet — another wallet, or the hidden one behind a passphrase — could have
        // its Send planned from someone else's coins, and its first refresh skipped by the previous
        // wallet's cooldown. Under duress that would put the real wallet's coins in the decoy's review.
        _utxoScans.Clear();
        _lastUtxoScan.Clear();
        _lastFullUtxoScan.Clear();
        HideMoneroKeys();
        SendSuccess = string.Empty;
        RecoveryPhrase = string.Empty;
        IsRecoveryPhraseVisible = false;
        SettingsRevealedPhrase = string.Empty;
        IsSettingsPhraseVisible = false;
        ClearPhraseCheck();
        // Passwords typed into Security's forms and never submitted must not outlive the session: the
        // next one may be a decoy opened in front of somebody.
        ClearDuressFields();
        ClearPanicFields();
        _watchSpec = null;
        _watchSources.Clear();
        _watchScans.Clear();
        _watchFloors.Clear();
        WatchPsbtAccounts.Clear();
        ClearWatchPsbt();
        ForgetExplorerKey();
        OnPropertyChanged(nameof(IsWatchWallet));
        OnPropertyChanged(nameof(CanMakeWatchPsbt));
        DuressRevealedPhrase = string.Empty;
        SettingsPassword = string.Empty;
        ReceiveQr = null;
        SelectedReceiveAddress = string.Empty;
        StatusMessage = Loc.Instance["status.vaultLocked"];
        ResetAddresses();
        RecalcBalance();
    }

    // --- Multi-wallet: switcher, add, rename, remove -------------------------

    /// <summary>The vault of the currently-active wallet (or the first-run legacy location).</summary>
    private EncryptedFileSeedVault BuildActiveVault()
    {
        var active = _registry.Active;
        var path = active is not null ? _registry.VaultPathFor(active) : _registry.FirstWalletVaultPath;
        return new EncryptedFileSeedVault(path);
    }

    /// <summary>Startup self-heal: if the active wallet's vault is missing (e.g. an add-wallet was
    /// interrupted before its seed was written — the state that stranded the onboarding), switch to a
    /// wallet that actually has a vault, and drop any leftover managed wallets with no vault so the
    /// switcher stays clean. Only ever changes which wallet is selected; never touches a seed.</summary>
    private void SelfHealWallets()
    {
        try
        {
            if (!_vault.Exists)
            {
                var existing = _registry.Wallets
                    .FirstOrDefault(w => System.IO.File.Exists(_registry.VaultPathFor(w)));
                if (existing is not null)
                {
                    _registry.SetActive(existing.Id);
                    _vault = BuildActiveVault();
                }
            }

            foreach (var w in _registry.Wallets
                         .Where(w => !w.IsLegacy
                                     && w.Id != _registry.Active?.Id
                                     && !System.IO.File.Exists(_registry.VaultPathFor(w)))
                         .ToList())
            {
                try { _registry.Remove(w.Id); } catch { /* leftover entry is harmless */ }
            }
        }
        catch { /* self-heal is best-effort and must never block startup */ }
    }

    private void RefreshWalletList()
    {
        Wallets.Clear();
        var activeId = _registry.Active?.Id;
        double sum = 0;
        foreach (var w in _registry.Wallets)
        {
            string? total = null;
            if (ShowAllWalletTotals)
            {
                // A wallet not read yet says so ("—") instead of claiming $0.
                var usd = WalletTotalUsd(w.Id, w.Id == activeId);
                sum += usd ?? 0;
                total = usd is { } known ? Fx.Money(known) : "—";
            }
            var armed = _removeArmedId == w.Id && DateTimeOffset.UtcNow - _removeArmedAt < RemoveConfirmWindow;
            Wallets.Add(new WalletListItemViewModel(w.Id, WalletDisplayName(w.Label), w.Id == activeId, w.IsLegacy, w.Color, total, armed));
        }
        RefreshRemovedWallets();
        AllWalletsTotalLabel = ShowAllWalletTotals ? string.Format(Loc.Instance["wallets.allTotal"], Fx.Money(sum)) : string.Empty;
        OnPropertyChanged(nameof(ActiveWalletLabel));
        OnPropertyChanged(nameof(SendBalancesFromLabel));
        OnPropertyChanged(nameof(HasMultipleWallets));
        RebuildWalletCoinToggles();
    }

    /// <summary>Coins the active wallet is set to accept — a checkbox row in Settings → Wallets.
    /// Empty selection means "all coins".</summary>
    public ObservableCollection<CoinToggle> WalletCoinToggles { get; } = [];

    /// <summary>Whether a coin is shown for the active wallet (all coins when no restriction is set).</summary>
    private bool IsWalletCoinEnabled(string symbol)
    {
        var coins = _registry.Active?.Coins;
        return coins is null || coins.Count == 0
            || coins.Contains(symbol, StringComparer.OrdinalIgnoreCase);
    }

    private void RebuildWalletCoinToggles()
    {
        WalletCoinToggles.Clear();
        var coins = _registry.Active?.Coins;
        var restricted = coins is { Count: > 0 };
        foreach (var chain in ChainCatalog.All)
        {
            var on = !restricted || coins!.Contains(chain.Symbol, StringComparer.OrdinalIgnoreCase);
            WalletCoinToggles.Add(new CoinToggle(chain.Symbol, chain.Name, on));
        }
        OnPropertyChanged(nameof(WalletCoinsAllLabel));
    }

    /// <summary>Summary line: "All coins" or "N coins".</summary>
    public string WalletCoinsAllLabel
    {
        get
        {
            var coins = _registry.Active?.Coins;
            return coins is { Count: > 0 }
                ? $"{coins.Count}"
                : Loc.Instance["settings.walletCoinsAll"];
        }
    }

    /// <summary>Toggle a coin for the active wallet, persist, and re-derive so the change is immediate.</summary>
    [RelayCommand]
    private void ToggleWalletCoin(string? symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol)) return;
        var active = _registry.Active;
        if (active is null || string.IsNullOrEmpty(_unlockedMnemonic)) return;

        // Start from the current effective set (all coins if unrestricted), then flip this one.
        var set = new HashSet<string>(
            (active.Coins is { Count: > 0 } c ? c : ChainCatalog.All.Select(x => x.Symbol)),
            StringComparer.OrdinalIgnoreCase);
        if (!set.Remove(symbol)) set.Add(symbol);

        // Never allow an empty wallet: an empty selection means "all coins".
        var full = ChainCatalog.All.Select(x => x.Symbol).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<string>? value = set.Count == 0 || set.SetEquals(full) ? null : set.ToList();

        _registry.SetCoins(active.Id, value);
        DeriveAccounts(_unlockedMnemonic!);   // re-derive so hidden coins disappear immediately
        RebuildWalletCoinToggles();
        if (IsUnlocked) PushActivity("Settings", "Wallet coins", active.Label, symbol, "now");
    }

    /// <summary>Colour-tag the active wallet (pass "clear" to remove the tag). Persisted.</summary>
    [RelayCommand]
    private void SetWalletColor(string? color)
    {
        var active = _registry.Active;
        if (active is null) return;
        var value = string.Equals(color, "clear", StringComparison.OrdinalIgnoreCase) ? null : color;
        _registry.SetColor(active.Id, value);
        RefreshWalletList();
        if (IsUnlocked) PushActivity("Settings", "Wallet colour", active.Label, value ?? "cleared", "now");
    }

    /// <summary>Switch to another wallet. With one common password, the target is unlocked seamlessly;
    /// if it happens to use a different password, we fall back to the unlock screen.</summary>
    /// <remarks>Concurrent executions allowed: the toolkit otherwise disables the command — every
    /// Switch button in the app — until the method returns, and the method ends with the new wallet's
    /// balance refresh, which over Tor can take a minute. The user could switch once and then not again.
    /// <see cref="_switchingWallet"/> still refuses a second switch while a vault is being opened.</remarks>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SwitchWalletAsync(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id == _registry.Active?.Id || _switchingWallet) return;

        // Never away from the recovery-phrase backup: switching locks this wallet, which would clear the
        // phrase and the "I've written it down" gate with it, before it was ever confirmed.
        if (PendingPhraseBackup) return;

        bool opened;
        _switchingWallet = true;
        try
        {
            opened = await SwitchWalletCoreAsync(id);
        }
        finally
        {
            // Released as soon as the vault question is settled — not after the balance refresh below,
            // which can take many seconds and would silently swallow the user's next choice.
            _switchingWallet = false;
        }

        if (opened)
        {
            _ = RefreshOtherWalletTotalsAsync();
            await RefreshLiveDataAsync();
        }
    }

    /// <summary>True while a switch is opening the next vault: a second click (or Ctrl+Shift+W held
    /// down) must not start another key derivation on top of the first.</summary>
    private bool _switchingWallet;

    /// <summary>Counts locks. A switch notes it before the key derivation and gives up if it moved: a
    /// lock (Ctrl+L, auto-lock, lock-on-minimise) during "Opening…" must stay a lock, not be undone by
    /// the unlock finishing a moment later.</summary>
    private int _lockEpoch;

    /// <summary>
    /// Ctrl+Shift+W: the next wallet in the list, wrapping round. The quickest way between two wallets
    /// someone uses side by side.
    /// </summary>
    [RelayCommand]
    private async Task SwitchToNextWalletAsync()
    {
        if (!IsWorkspace) return;
        var wallets = _registry.Wallets.ToList();
        if (wallets.Count < 2) return;
        var at = wallets.FindIndex(w => w.Id == _registry.Active?.Id);
        await SwitchWalletAsync(wallets[(at + 1) % wallets.Count].Id);
    }

    /// <returns>True when the target wallet ended up open, so its balances should be read.</returns>
    private async Task<bool> SwitchWalletCoreAsync(string id)
    {
        var pw = _sessionPassword;               // capture before LockVault wipes it
        var target = _registry.Wallets.FirstOrDefault(w => w.Id == id);
        if (target is null) return false;
        var targetVault = new EncryptedFileSeedVault(_registry.VaultPathFor(target));

        // Open the next wallet BEFORE closing this one. The key derivation takes a moment by design;
        // meanwhile the current screen stays up with a notice, instead of dropping to the lock screen
        // and leaving the user to wonder whether the click did anything.
        string? mnemonic = null;
        var epoch = _lockEpoch;
        if (targetVault.Exists && !string.IsNullOrEmpty(pw))
        {
            ShowToast(string.Format(Loc.Instance["status.openingWallet"], WalletDisplayName(target.Label)), isError: false);
            try
            {
                mnemonic = await targetVault.UnlockAsync(pw);
            }
            catch
            {
                // This wallet uses a different password — ask for it below.
            }
        }

        // Locked while the vault was being opened: the lock wins. Nothing is switched and nothing is
        // left unlocked; the user unlocks again, from the wallet they were in.
        if (_lockEpoch != epoch) return false;

        _registry.SetActive(id);
        var keyFile = Umbrella.Wallet.Infrastructure.KeyFileFactor.Current();
        LockVault();
        Umbrella.Wallet.Infrastructure.KeyFileFactor.Use(keyFile);   // switching wallets is not locking the app
        _vault = targetVault;
        HasVault = _vault.Exists;
        RefreshWalletList();

        // Seamless switch when the common password matches (the normal case).
        if (mnemonic is not null)
        {
            SetSessionPassword(pw!);
            SetUnlocked(mnemonic);
            ActiveSection = "Portfolio";
            StatusMessage = string.Format(Loc.Instance["status.switchedTo"], ActiveWalletLabel);
            ShowToast(StatusMessage, isError: false);
            return true;
        }

        SetupStage = HasVault ? SetupStage : "Welcome";
        StatusMessage = HasVault
            ? $"Switched to “{ActiveWalletLabel}” · enter its password"
            : $"“{ActiveWalletLabel}” · create or import to set it up";
        return false;
    }

    /// <summary>Begin adding a new, independent wallet: registers it, makes it active, locks the current
    /// wallet and drops into the create/import onboarding for the empty vault.</summary>
    [RelayCommand]
    private void BeginAddWallet()
    {
        var label = string.IsNullOrWhiteSpace(NewWalletLabel) ? $"Wallet {_registry.Wallets.Count + 1}" : NewWalletLabel.Trim();
        var pw = _sessionPassword;             // capture the app password before LockVault wipes it
        _previousActiveWalletId = _registry.Active?.Id;
        var entry = _registry.Add(label);
        _pendingNewWalletId = entry.Id;
        _registry.SetActive(entry.Id);
        var keyFile = Umbrella.Wallet.Infrastructure.KeyFileFactor.Current();
        LockVault();                       // clears the seed + session password of the current wallet…
        SetSessionPassword(pw);            // …but keep the app password so the new wallet reuses it
        Umbrella.Wallet.Infrastructure.KeyFileFactor.Use(keyFile);   // …and the key file with it
        IsAddingWallet = true;
        _vault = BuildActiveVault();       // points at the new (not-yet-created) vault → HasVault=false
        HasVault = false;
        NewWalletLabel = string.Empty;
        SetupStage = "Welcome";
        RefreshWalletList();
        StatusMessage = string.Format(Loc.Instance["status.newWallet"], label);
    }

    /// <summary>Abort an in-progress add-wallet: de-registers the pending wallet and returns to the
    /// previous one's unlock screen.</summary>
    [RelayCommand]
    private async Task CancelAddWalletAsync()
    {
        if (!IsAddingWallet) return;
        var pw = _sessionPassword;
        if (_previousActiveWalletId is not null) _registry.SetActive(_previousActiveWalletId);
        if (_pendingNewWalletId is not null)
        {
            try { _registry.Remove(_pendingNewWalletId); } catch { /* it may never have been created */ }
        }
        IsAddingWallet = false;
        _pendingNewWalletId = null;
        _vault = BuildActiveVault();
        HasVault = _vault.Exists;
        RefreshWalletList();

        // Slip straight back into the previous wallet if the app password still opens it.
        if (HasVault && !string.IsNullOrEmpty(pw))
        {
            try
            {
                var mnemonic = await _vault.UnlockAsync(pw);
                SetSessionPassword(pw);
                SetUnlocked(mnemonic);
                ActiveSection = "Portfolio";
                StatusMessage = string.Format(Loc.Instance["status.backTo"], ActiveWalletLabel);
                await RefreshLiveDataAsync();
                return;
            }
            catch { /* fall back to the unlock screen */ }
        }

        StatusMessage = string.Format(Loc.Instance["status.backTo"], ActiveWalletLabel);
    }

    [RelayCommand]
    private void RenameActiveWallet()
    {
        var active = _registry.Active;
        if (active is null || string.IsNullOrWhiteSpace(RenameWalletLabel)) return;
        _registry.Rename(active.Id, RenameWalletLabel.Trim());
        RenameWalletLabel = string.Empty;
        RefreshWalletList();
        StatusMessage = string.Format(Loc.Instance["status.renamedTo"], ActiveWalletLabel);
    }

    /// <summary>
    /// Takes another (non-active) wallet out of the list — in two presses: the first turns the button
    /// into "Confirm removal" for a few seconds, the second removes. Nothing is deleted: the registry moves
    /// the wallet's encrypted vault to "Removed wallets", from where it can be restored. One click used to
    /// erase a wallet's vault for good.
    /// </summary>
    [RelayCommand]
    private void RemoveWallet(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var label = _registry.Wallets.FirstOrDefault(w => w.Id == id)?.Label ?? id;

        if (_removeArmedId != id || DateTimeOffset.UtcNow - _removeArmedAt >= RemoveConfirmWindow)
        {
            _removeArmedId = id;
            _removeArmedAt = DateTimeOffset.UtcNow;
            RefreshWalletList();
            ShowToast(string.Format(Loc.Instance["status.walletRemoveArm"], WalletDisplayName(label)), isError: false);
            // The button goes back to "Remove" by itself when the window closes.
            _ = Task.Delay(RemoveConfirmWindow).ContinueWith(_ =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (_removeArmedId == id) { _removeArmedId = null; RefreshWalletList(); }
                }), TaskScheduler.Default);
            return;
        }

        _removeArmedId = null;
        try
        {
            _registry.Remove(id);
            RefreshWalletList();
            StatusMessage = string.Format(Loc.Instance["status.walletRemoved"], WalletDisplayName(label));
            ShowToast(StatusMessage, isError: false);
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    private static readonly TimeSpan RemoveConfirmWindow = TimeSpan.FromSeconds(6);
    private string? _removeArmedId;
    private DateTimeOffset _removeArmedAt;

    /// <summary>Wallets taken out of the list whose vaults are still on this device — restorable.</summary>
    public ObservableCollection<RemovedWalletRow> RemovedWallets { get; } = [];

    public bool HasRemovedWallets => RemovedWallets.Count > 0;

    private void RefreshRemovedWallets()
    {
        RemovedWallets.Clear();
        foreach (var r in _registry.Removed)
            RemovedWallets.Add(new RemovedWalletRow(r.Key, WalletDisplayName(r.Label),
                r.RemovedAt.ToLocalTime().ToString("d MMM yyyy · HH:mm", Fx.Culture)));
        OnPropertyChanged(nameof(HasRemovedWallets));
    }

    /// <summary>Puts a removed wallet back in the list. It opens with its own password, as before.</summary>
    [RelayCommand]
    private void RestoreRemovedWallet(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        try
        {
            var entry = _registry.Restore(key);
            RefreshWalletList();
            if (entry is not null)
            {
                StatusMessage = string.Format(Loc.Instance["status.walletRestored"], WalletDisplayName(entry.Label));
                ShowToast(StatusMessage, isError: false);
            }
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    // --- Change password ----------------------------------------------------
    [ObservableProperty] private string _changePwCurrent = string.Empty;
    [ObservableProperty] private string _changePwNew = string.Empty;
    [ObservableProperty] private string _changePwConfirm = string.Empty;

    /// <summary>Changes the app password by re-encrypting, in place, every wallet that opens with the
    /// current password — so the one common password stays unified. Requires the current password;
    /// wallets on a different password are left untouched.</summary>
    [RelayCommand]
    private async Task ChangePasswordAsync()
    {
        if (ChangePwNew.Length < MinPasswordLength)
        {
            Fail($"New password needs at least {MinPasswordLength} characters."); return;
        }
        if (!string.Equals(ChangePwNew, ChangePwConfirm, StringComparison.Ordinal))
        {
            Fail("The two new passwords do not match."); return;
        }
        if (Panic.Matches(ChangePwNew))
        {
            Fail(Loc.Instance["password.errTaken"]); return;
        }

        await RunBusyAsync(async () =>
        {
            var changed = 0;
            foreach (var w in _registry.Wallets.ToList())
            {
                var path = _registry.VaultPathFor(w);
                if (!System.IO.File.Exists(path)) continue;
                var v = new EncryptedFileSeedVault(path);
                try
                {
                    var seed = await v.UnlockAsync(ChangePwCurrent);
                    await v.CreateAsync(seed, ChangePwNew);   // re-encrypts the same seed with the new password
                    changed++;
                }
                catch { /* this wallet uses a different password — leave it as is */ }
            }

            if (changed == 0)
            {
                Fail("Current password is incorrect."); return;
            }

            SetSessionPassword(ChangePwNew);
            _vault = BuildActiveVault();
            ChangePwCurrent = ChangePwNew = ChangePwConfirm = string.Empty;
            StatusMessage = changed > 1 ? $"Password changed for {changed} wallets." : "Password changed.";
        });
    }

    // --- Forgot password: restore this wallet from its recovery phrase -------
    [ObservableProperty] private bool _isResettingPassword;

    /// <summary>From the unlock screen: "forgot password" — reveal the phrase + new-password form.</summary>
    [RelayCommand]
    private void BeginPasswordReset()
    {
        ImportPhrase = string.Empty;
        ClearPasswordFields();
        FormError = string.Empty;
        IsResettingPassword = true;
    }

    [RelayCommand]
    private void CancelPasswordReset()
    {
        IsResettingPassword = false;
        ImportPhrase = string.Empty;
        ClearPasswordFields();
    }

    /// <summary>Recovers access without the old password: re-creates the active wallet's vault from the
    /// entered recovery phrase and a new password. The seed is the wallet, so the same phrase restores
    /// the same addresses and funds; a correct phrase is the user's responsibility.</summary>
    [RelayCommand]
    private async Task ResetWithSeedAsync()
    {
        if (!TryNormalizeImport(out var normalized, out var error)) { Fail(error); return; }

        if (!ValidatePasswords()) return;

        await RunBusyAsync(async () =>
        {
            LoadRememberedKeyFile();   // with the stick in, the restored wallet keeps its second factor
            await _vault.CreateAsync(normalized, Password); // overwrite the active vault
            ForgetKeyFileIfUnused();
            SetSessionPassword(Password);
            IsResettingPassword = false;
            SetUnlocked(normalized);
            ImportPhrase = string.Empty;
            ClearPasswordFields();
            ActiveSection = "Portfolio";
            StatusMessage = Loc.Instance["status.walletRestored"];
            await RefreshLiveDataAsync();
        });
    }

    /// <summary>Called after a create/import succeeds, to keep the registry in step.</summary>
    private void FinalizeWalletRegistration()
    {
        if (IsAddingWallet)
        {
            IsAddingWallet = false;
            _pendingNewWalletId = null;
        }
        else
        {
            // First-run: register the legacy vault we just wrote as the Main wallet.
            _registry.EnsureLegacyRegistered();
        }
        RefreshWalletList();
    }

    [RelayCommand]
    private void HideRecoveryPhrase()
    {
        RecoveryPhrase = string.Empty;
        IsRecoveryPhraseVisible = false;
        StatusMessage = Loc.Instance["status.phraseHiddenBackup"];
    }

    [RelayCommand]
    private void SelectSection(string section)
    {
        // Navigating anywhere other than Settings must drop any revealed phrase from the screen.
        if (section != "Settings")
        {
            SettingsRevealedPhrase = string.Empty;
            IsSettingsPhraseVisible = false;
            ClearPhraseCheck();
            SettingsPassword = string.Empty;
            HideMoneroKeys();
        }

        // Never leave the QR popup floating over a different section.
        IsQrPopupOpen = false;
        // Choosing a section from the mobile "More" sheet closes it.
        IsMoreSheetOpen = false;

        // The one-line description of the section the user just opened. These were hardcoded
        // English inside the switch, which is why the StatusMessage guard never saw them.
        ActiveSection = section;
        StatusMessage = section switch
        {
            "Send" => Loc.Instance["section.send"],
            "Receive" => Loc.Instance["section.receive"],
            "Connect" => Loc.Instance["section.connect"],
            "Market" => string.Format(Loc.Instance["section.market"], ChartRange),
            "Swap" => Loc.Instance["section.swap"],
            "P2p" => Loc.Instance["section.p2p"],
            "Buy" => Loc.Instance["section.buy"],
            _ => StatusMessage,
        };

        // Refresh real on-chain history when the user opens Transactions.
        if (section == "Transactions" && IsUnlocked && !_isTonWallet && !_isMoneroWallet) _ = LoadOnChainHistoryAsync();
    }

    /// <summary>Opens an external URL in the user's default browser. Used by the P2P/DEX directory and
    /// guide links — public destinations only, no wallet data ever travels in the URL.</summary>
    [RelayCommand]
    private void OpenUrl(string? url)
    {
        // Only a well-formed absolute https:// address goes to the shell — parsed, not prefix-matched, and
        // handed over in its normalised form, so nothing in the string can make the shell open a file or
        // run a program (links come from explorers and swap services as well as from the app).
        if (SafeHttpsUrl(url) is not { } safe) return;
        url = safe.AbsoluteUri;
        try
        {
            // A phone has no shell to hand a URL to: its launcher opens the browser.
            if (OperatingSystem.IsAndroid() && CurrentTopLevel() is { Launcher: { } launcher })
                _ = launcher.LaunchUriAsync(safe);
            else
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true,
                });
            StatusMessage = string.Format(Loc.Instance["status.openedInBrowser"], url);
            ShowToast(Loc.Instance["toast.opened"], isError: false);
        }
        catch (Exception ex)
        {
            Fail($"Could not open the link: {ex.Message}");
        }
    }

    /// <summary>Curated non-custodial venues for the P2P & DEX page. Every entry keeps custody with the
    /// user (on-chain DEX or P2P escrow) — no custodial order-book exchanges are listed, in keeping with
    /// the wallet's self-custody stance. These are external sites the user opens in their own browser.</summary>
    public ObservableCollection<P2pVenue> P2pVenues { get; } =
    [
        new("THORSwap", "DEX aggregator", "Non-custodial",
            "Cross-chain swaps (BTC ↔ ETH ↔ more) routed over THORChain — the same engine behind this wallet's own Swap tab.",
            "https://www.thorswap.finance", "TS", "#0A9E8E"),
        new("Uniswap", "DEX", "Non-custodial",
            "The largest Ethereum & L2 DEX. Connect a wallet and swap any ERC-20 on-chain; liquidity from pooled AMMs.",
            "https://app.uniswap.org", "UNI", "#FF007A"),
        new("Jupiter", "DEX aggregator", "Non-custodial",
            "Best-route Solana swaps across every Solana AMM in one transaction. Fast and cheap.",
            "https://jup.ag", "JUP", "#22C55E"),
        new("1inch", "DEX aggregator", "Non-custodial",
            "Splits an order across many DEXes for the best on-chain price across Ethereum and other EVM chains.",
            "https://app.1inch.io", "1IN", "#1B67F0"),
        new("PancakeSwap", "DEX", "Non-custodial",
            "The main BNB Chain DEX (also on Ethereum and more) — swap, provide liquidity, all on-chain.",
            "https://pancakeswap.finance", "CAKE", "#D1884F"),
        new("CoW Swap", "DEX · MEV-protected", "Non-custodial",
            "Settles Ethereum & L2 swaps through batch auctions that shield you from front-running/MEV, and only fills at your limit price. Privacy- and price-friendly.",
            "https://swap.cow.fi", "COW", "#0F4DC4"),
        new("Matcha", "DEX aggregator", "Non-custodial",
            "0x-powered aggregator that routes across dozens of DEXes on Ethereum, Base, Arbitrum and more for the best on-chain fill.",
            "https://matcha.xyz", "MAT", "#2E7DF7"),
        new("Curve", "DEX · stablecoins", "Non-custodial",
            "The deepest liquidity for stablecoin and pegged-asset swaps, with minimal slippage. All on-chain.",
            "https://curve.finance", "CRV", "#F5C542"),
        new("Osmosis", "DEX · Cosmos", "Non-custodial",
            "The main Cosmos-ecosystem DEX — cross-chain swaps over IBC, fast and low-fee, custody stays with you.",
            "https://app.osmosis.zone", "OSMO", "#7A5CFF"),
        new("SushiSwap", "DEX", "Non-custodial",
            "Long-running multi-chain DEX (Ethereum, Arbitrum, Base, Polygon and more) — swap and pool on-chain, no account.",
            "https://www.sushi.com/swap", "SUSHI", "#E5568F"),
        new("Raydium", "DEX · Solana", "Non-custodial",
            "A leading Solana AMM/DEX — fast, cheap on-chain swaps across the Solana ecosystem.",
            "https://raydium.io/swap", "RAY", "#3AB7E0"),
        new("Bisq", "P2P exchange", "Non-custodial · P2P",
            "Desktop, account-free Bitcoin ↔ fiat over a secured peer network with security deposits. Nothing is held by a company.",
            "https://bisq.network", "BSQ", "#25B135"),
        new("Hodl Hodl", "P2P escrow", "Non-custodial · escrow",
            "Global Bitcoin P2P with multisig escrow and no KYC — funds sit in escrow you co-sign, never in custody.",
            "https://hodlhodl.com", "HH", "#F59E0B"),
        new("RoboSats", "P2P · Lightning", "Non-custodial · P2P",
            "Private Bitcoin Lightning P2P using hold invoices. Nickname-only, no accounts, no data collection.",
            "https://robosats.com", "ROBO", "#8A5FD6"),
        new("Peach", "P2P", "Non-custodial · escrow",
            "Bitcoin ↔ fiat peer-to-peer with escrow, mobile-first, many local payment methods.",
            "https://peachbitcoin.com", "PCH", "#F97362"),
        new("Haveno", "P2P · Monero", "Non-custodial · P2P",
            "Decentralised Monero ↔ fiat/crypto exchange with multisig escrow and no accounts — the private-coin counterpart to Bisq.",
            "https://haveno.exchange", "HAV", "#F26822"),
        new("Vexl", "P2P · no-KYC", "Non-custodial · P2P",
            "Buy/sell Bitcoin peer-to-peer through your own social circle, phone-based, no accounts and no data harvesting — privacy first.",
            "https://vexl.it", "VEXL", "#EAB308"),
        new("LocalCoinSwap", "P2P escrow", "Non-custodial · escrow",
            "Global multi-coin P2P with non-custodial escrow and hundreds of payment methods; you hold the keys throughout.",
            "https://localcoinswap.com", "LCS", "#16A34A"),
    ];

    /// <summary>
    /// Redraws the Buy and P2P lists after a language switch: each row's text is computed when the row
    /// is drawn, so a row is replaced by an equal copy to have it drawn again.
    /// </summary>
    private void RelocalizeVenues()
    {
        foreach (var list in new[] { P2pVenues, OnRampVenues })
            for (var i = 0; i < list.Count; i++)
                list[i] = list[i] with { };
        for (var i = 0; i < News.Count; i++)
            News[i] = News[i] with { };
    }

    /// <summary>Card/bank fiat on-ramps for the Buy page. Every one delivers the crypto straight to a
    /// self-custody address you paste at checkout — Umbrella never holds funds or takes a cut. KYC and
    /// availability depend on the provider and your region; the aggregator is listed first for best rates.</summary>
    public ObservableCollection<P2pVenue> OnRampVenues { get; } =
    [
        new("Onramper", "Aggregator", "Delivers to your address",
            "Compares MoonPay, Ramp, Transak, Banxa and more in one place and routes you to the cheapest for your card and country.",
            "https://onramper.com", "ONR", "#3B82F6"),
        new("MoonPay", "On-ramp", "Delivers to your address",
            "Buy 100+ coins with card, Apple/Google Pay or bank transfer. Widely supported, quick verification.",
            "https://www.moonpay.com/buy", "MOON", "#7B61FF"),
        new("Ramp Network", "On-ramp", "Delivers to your address",
            "Card and open-banking purchases with competitive fees; strong European coverage.",
            "https://ramp.network", "RAMP", "#21BF73"),
        new("Transak", "On-ramp", "Delivers to your address",
            "160+ countries, many local payment rails; buy direct to your wallet address.",
            "https://transak.com", "TRSK", "#0052FF"),
        new("Banxa", "On-ramp", "Delivers to your address",
            "Regulated global on-ramp with bank transfer and card, plus lots of local methods.",
            "https://banxa.com", "BNXA", "#0E7C86"),
        new("Mercuryo", "On-ramp", "Delivers to your address",
            "Fast card purchases with a flat, transparent fee; good for smaller top-ups.",
            "https://mercuryo.io", "MERC", "#6E56CF"),
        new("Guardarian", "On-ramp", "Delivers to your address",
            "Buy and sell fiat ↔ crypto, no account required for many amounts; delivered to your address.",
            "https://guardarian.com", "GRD", "#12B886"),
    ];

    /// <summary>
    /// Market prices are public data, so this runs with the vault locked too — the user can
    /// see which coins the wallet accepts before committing to creating a vault.
    /// </summary>
    /// <summary>Fill the Market rows with the last-seen prices so the list reads instantly on open,
    /// before the live fetch returns (kills the "prices populate one by one" flicker).</summary>
    private void RestoreMarketCache()
    {
        var cached = _marketCache.Load();
        if (cached.Count == 0) return;
        // Same reasoning as the balance cache: this is file data, so two rows may share a symbol.
        // Losing the flicker-free first paint is a minor cosmetic cost; throwing here would be a crash
        // before the wallet has drawn anything at all.
        var bySym = cached
            .GroupBy(e => e.Symbol, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

        foreach (var chain in ChainCatalog.All)
        {
            if (!bySym.TryGetValue(chain.Symbol, out var e)) continue;
            var idx = Market.ToList().FindIndex(m => m.Symbol == chain.Symbol);
            if (idx >= 0) Market[idx] = MarketRowViewModel.Live(chain, e.Price, e.Change) with { Spark = Market[idx].Spark, IsWatched = Market[idx].IsWatched };
        }
        foreach (var (sym, name, holdable) in ExtraMarketCoins)
        {
            if (!bySym.TryGetValue(sym, out var e)) continue;
            var idx = Market.ToList().FindIndex(m => m.Symbol == sym);
            if (idx >= 0) Market[idx] = MarketRowViewModel.LiveCoin(sym, name, e.Price, e.Change, holdable) with { Spark = Market[idx].Spark, IsWatched = Market[idx].IsWatched };
        }

        // Last session's candles: every sparkline and the first chart opened draw from them at once, and
        // the live fetch replaces them as it answers.
        foreach (var e in cached.Where(e => e.Candles is { Count: > 1 } && e.Range is not null))
        {
            var candles = e.Candles!.Where(c => c.Length >= 4)
                .Select(c => new PriceCandle(c[0], c[1], c[2], c[3], c.Length > 4 ? c[4] : 0)).ToList();
            if (candles.Count < 2) continue;
            PublicMarketRatesClient.SeedCandles(e.Symbol, e.Range!, candles, DateTimeOffset.FromUnixTimeSeconds(e.At));
            if (!string.Equals(e.Range, ChartRange, StringComparison.OrdinalIgnoreCase)) continue;
            var closes = candles.Select(c => c.Close).ToList();
            RememberSeries(ChartRange, e.Symbol, closes);
            var idx = Market.ToList().FindIndex(m => string.Equals(m.Symbol, e.Symbol, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0 && !Market[idx].HasSpark) Market[idx] = Market[idx] with { Spark = BuildChartPoints(closes, SparkWidth, SparkHeight) };
        }

        ApplyWatchlist();
    }

    /// <summary>
    /// Fills each Market row's "this wallet" cell with what is held of that coin — every row used to say
    /// "Accepted · address ready", in English, whatever the wallet held. Only rows whose text changes are
    /// replaced, so a refresh does not redraw the whole list.
    /// </summary>
    private void ApplyMarketHoldings()
    {
        var held = Accounts
            .Where(a => a.Balance != BalanceRead.Unknown && a.Amount > 0 && !a.IsSuspectedSpam)
            .GroupBy(a => a.Symbol, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (Amount: g.Sum(a => a.Amount), Value: g.Sum(a => a.Amount * a.Price)),
                StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < Market.Count; i++)
        {
            var row = Market[i];
            string? text = null;
            if (held.TryGetValue(row.Symbol, out var h))
            {
                var amount = ((decimal)h.Amount).ToString(h.Amount >= 1000 ? "N2" : "0.######", Fx.Culture);
                text = h.Value > 0 ? $"{amount} {row.Symbol} · {Fx.Money(h.Value)}" : $"{amount} {row.Symbol}";
            }

            if (row.Held != text) Market[i] = row with { Held = text };
        }
    }

    private void SaveMarketCache()
    {
        var candles = PublicMarketRatesClient.CandlesFor(ChartRange)
            .ToDictionary(c => c.Symbol, StringComparer.OrdinalIgnoreCase);
        _marketCache.Save(Market.Where(m => m.Price > 0).Select(m =>
            candles.TryGetValue(m.Symbol, out var c)
                ? new MarketCache.Entry(m.Symbol, m.Price, m.Change24h, ChartRange, c.At.ToUnixTimeSeconds(),
                    c.Candles.Select(k => new[] { k.Open, k.High, k.Low, k.Close, k.Volume }).ToList())
                : new MarketCache.Entry(m.Symbol, m.Price, m.Change24h)));
    }

    /// <summary>The coins every price request asks for — the same for every wallet, whatever it holds.</summary>
    private static IReadOnlyList<string> PriceUniverse => _priceUniverse ??=
        PublicMarketRatesClient.PricedSymbols
            .Union(ChainCatalog.All.Select(c => c.Symbol), StringComparer.OrdinalIgnoreCase)
            .Union(ExtraMarketCoins.Select(e => e.Symbol), StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static IReadOnlyList<string>? _priceUniverse;

    private Task<IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)>>? _pricesInFlight;
    private (DateTimeOffset At, IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> Map)? _pricesLast;

    /// <summary>
    /// Every price, for the market list and the balances alike: one request shared by whoever asks while
    /// it is out, and its answer reused for twenty seconds. The two used to ask separately, with different
    /// lists, a few seconds apart — twice the requests to the same rate-limited sources (a refused one
    /// is a price the screen does not get), and each list told the source something different.
    /// </summary>
    private Task<IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)>> PricesAsync()
    {
        if (_pricesLast is { } last && last.Map.Count > 0 && DateTimeOffset.UtcNow - last.At < TimeSpan.FromSeconds(20))
            return Task.FromResult(last.Map);
        if (_pricesInFlight is { } running) return running;
        var fetch = FetchAsync();
        // A fetch that finished on the spot has already run its finally; holding it would serve its answer
        // for ever.
        if (!fetch.IsCompleted) _pricesInFlight = fetch;
        return fetch;

        async Task<IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)>> FetchAsync()
        {
            try
            {
                var map = await _rates.GetUsdPricesAsync(PriceUniverse, CancellationToken.None);
                if (map.Count > 0) _pricesLast = (DateTimeOffset.UtcNow, map);
                return map;
            }
            finally
            {
                _pricesInFlight = null;
            }
        }
    }

    [RelayCommand]
    private async Task RefreshMarketAsync()
    {
        // The currency rates ride along with every market refresh (they ask the network only when stale or
        // not yet read), so a rate that could not be read at start is read as soon as the route is up.
        _ = RefreshFxRatesAsync();
        try
        {
            var prices = await PricesAsync();
            if (prices.Count == 0)
            {
                MarketStatus = Loc.Instance["market.unreachable"];
                return;
            }

            foreach (var chain in ChainCatalog.All)
            {
                var idx = Market.ToList().FindIndex(m => m.Symbol == chain.Symbol);
                if (idx < 0) continue;
                // A coin this answer left out keeps the price it had: the sources fall back one after
                // another and now and then miss a coin, and a row blinking to "—" for a minute (and its
                // holding to zero) is not news about the coin.
                var existing = Market[idx];
                if (!prices.TryGetValue(chain.Symbol, out var quote)) continue;
                // Keep any sparkline we already fetched so the row doesn't blink empty on refresh —
                // and the watch star, so the row never passes through "unwatched" between here and
                // ApplyWatchlist below.
                Market[idx] = MarketRowViewModel.Live(chain, (double)quote.Item1, (double)quote.Item2) with
                {
                    Spark = existing.Spark,
                    IsWatched = existing.IsWatched,
                    Held = existing.Held,
                };
            }

            foreach (var (sym, name, holdable) in ExtraMarketCoins)
            {
                var idx = Market.ToList().FindIndex(m => m.Symbol == sym);
                if (idx < 0) continue;
                var existing = Market[idx];
                if (!prices.TryGetValue(sym, out var quote)) continue;
                Market[idx] = MarketRowViewModel.LiveCoin(sym, name, (double)quote.Item1, (double)quote.Item2, holdable) with
                {
                    Spark = existing.Spark,
                    IsWatched = existing.IsWatched,
                    Held = existing.Held,
                };
            }

            MarketStatus = string.Format(Loc.Instance["market.live"], prices.Count, DateTime.Now.ToString("HH:mm", Fx.Culture));
            SaveMarketCache();
            ApplyWatchlist();
            ApplyMarketHoldings();
            CheckPriceAlerts(prices.ToDictionary(p => p.Key, p => p.Value.Usd));
            // The open coin's headline price follows the list; it was set once, when the coin was opened.
            if (HasChart && Market.FirstOrDefault(m => m.Symbol == SelectedMarketSymbol) is { HasPrice: true } open)
            {
                SelectedMarketPriceLabel = open.PriceLabel;
                SelectedMarketChangeLabel = open.ChangeLabel;
            }
            _ = LoadSparklinesAsync();
        }
        catch (Exception)
        {
            MarketStatus = Loc.Instance["market.unreachable"];
        }
    }

    /// <summary>From a holdings row's "›": jump to Market and open that coin's chart — the reference's
    /// "tap a coin to see its detail" behaviour, reusing the full Market chart rather than a new page.</summary>
    [RelayCommand]
    private async Task OpenAssetChartAsync(string? symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol)) return;
        SelectSection("Market");
        var row = Market.FirstOrDefault(m => string.Equals(m.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
        if (row is not null) await SelectMarketCoinAsync(row);
    }

    /// <summary>Click a market row → fetch its price series at the selected window and draw a chart.</summary>
    [RelayCommand]
    private async Task SelectMarketCoinAsync(MarketRowViewModel? row)
    {
        if (row is null) return;
        SelectedMarketSymbol = row.Symbol;
        SelectedMarketName = row.Name;
        SelectedMarketPriceLabel = row.PriceLabel;
        SelectedMarketChangeLabel = row.ChangeLabel;
        SelectedMarketChangeColor = row.ChangeColor;
        HasChart = true;
        ChartUnavailableText = null;
        HasChartEnd = false;

        // Drawn at once from the candles the market list (or a last visit, or last session) already has;
        // fetched only when those are old, and redrawn when the fresh ones arrive.
        var range = ChartRange;
        var known = PublicMarketRatesClient.TryPeekCandles(row.Symbol, range, out var cachedCandles, out var fresh);
        if (known) BuildDetailChart(cachedCandles);
        else ChartPoints = new System.Collections.Generic.List<Avalonia.Point>();
        IsChartLoading = !known;

        if (!known || !fresh)
        {
            try
            {
                var candles = await _rates.GetCandlesAsync(row.Symbol, range, CancellationToken.None);
                if (SelectedMarketSymbol != row.Symbol || ChartRange != range) return;   // the user moved on
                if (candles.Count > 1 || !known) BuildDetailChart(candles);
                if (ChartPoints.Count == 0)
                    ChartUnavailableText = string.Format(Loc.Instance["market.noChart"], row.Symbol);
            }
            catch
            {
                if (!known) ChartUnavailableText = string.Format(Loc.Instance["market.noChart"], row.Symbol);
            }
            finally
            {
                IsChartLoading = false;
            }
        }

        // Uniswap-style 24h stats under the chart, from the same Binance feed (best-effort) — the last ones
        // read shown at once, the fresh ones when they come.
        HasMarketStats = false;
        if (PublicMarketRatesClient.PeekMarketStats(row.Symbol) is { } seen) ShowMarketStats(seen);
        try
        {
            var stats = await _rates.GetMarketStatsAsync(row.Symbol, CancellationToken.None);
            if (stats is not null && SelectedMarketSymbol == row.Symbol) ShowMarketStats(stats);
        }
        catch { /* stats are a nicety; never break the detail view over them */ }

        // Optional richer stats (market cap / FDV) — only if the user enabled the connector.
        HasRichStats = false;
        if (RichMarketData)
        {
            try
            {
                var md = await _rates.GetTokenMarketDataAsync(row.Symbol, CancellationToken.None);
                if (md is not null && md.MarketCap > 0)
                {
                    StatMarketCap = FormatCompactMoney((double)md.MarketCap);
                    StatFdv = md.Fdv > 0 ? FormatCompactMoney((double)md.Fdv) : StatMarketCap;
                    if (md.Volume24h > 0) StatVolume24h = FormatCompactMoney((double)md.Volume24h);
                    HasRichStats = true;
                }
            }
            catch { /* connector is best-effort */ }
        }
    }

    private void ShowMarketStats(MarketStats stats)
    {
        StatHigh24h = Fx.Price((double)stats.High);
        StatLow24h = Fx.Price((double)stats.Low);
        StatVolume24h = FormatCompactMoney((double)stats.QuoteVolume);
        HasMarketStats = true;
    }

    /// <summary>Compact money in the display currency: 4.6B, 1.5T, 32.4K… The magnitude suffix is
    /// translated — it used to be a hardcoded English letter, so a Ukrainian user read "₴1,36B" where
    /// the abbreviation for a billion is "млрд".</summary>
    private static string FormatCompactMoney(double usd)
    {
        var v = usd * (double)Fx.Rate;
        var (num, suffixKey) = v switch
        {
            >= 1e12 => (v / 1e12, "num.trillion"),
            >= 1e9 => (v / 1e9, "num.billion"),
            >= 1e6 => (v / 1e6, "num.million"),
            >= 1e3 => (v / 1e3, "num.thousand"),
            _ => (v, ""),
        };
        var suffix = suffixKey.Length == 0 ? string.Empty : Loc.Instance[suffixKey];
        // A word-style suffix ("млрд") needs the space an initial ("B") does not.
        var gap = suffix.Length > 1 ? " " : string.Empty;
        return $"{Fx.Symbol}{num:0.##}{gap}{suffix}";
    }

    /// <summary>
    /// Fetches a price series for every listed coin once, so each market row draws its own
    /// sparkline. Sequential with a small gap because CoinGecko rate-limits bursts.
    /// </summary>
    private async Task LoadSparklinesAsync(bool force = false)
    {
        // Four at a time, each row drawn the moment its series arrives. They were fetched one after
        // another with a pause between, so 27 coins took well over seven seconds before the network
        // time; Binance, KuCoin and Bybit answer bursts of four without complaint.
        using var gate = new SemaphoreSlim(4);
        var range = ChartRange;
        await Task.WhenAll(Market.ToList().Where(r => force || !r.HasSpark).Select(async row =>
        {
            await gate.WaitAsync();
            try
            {
                // Real candles at the selected window, not a fixed 7-day daily series.
                var series = await _rates.GetPriceSeriesAsync(row.Symbol, range, CancellationToken.None);
                if (series.Count < 2) return;
                RememberSeries(range, row.Symbol, series);   // the balance chart reuses it
                var idx = Market.ToList().FindIndex(m => m.Symbol == row.Symbol);
                if (idx < 0) return;
                Market[idx] = Market[idx] with
                {
                    Spark = BuildChartPoints(series, SparkWidth, SparkHeight),
                };
            }
            catch
            {
                // a missing sparkline is cosmetic — never break the market list over it
            }
            finally
            {
                gate.Release();
            }
        }));

        // The market list just fetched this window's history; the balance chart can draw from it,
        // and the holdings rows draw the same lines.
        if (MarketRangeFor(PortfolioRange) == ChartRange) _ = RefreshPortfolioChartAsync();
        RefreshHoldings();
        SaveMarketCache();   // so the next start draws these lines before the network answers
    }

    private const double SparkWidth = 110;
    private const double SparkHeight = 30;

    [RelayCommand]
    private void ToggleBalanceHidden() => IsBalanceHidden = !IsBalanceHidden;

    [RelayCommand]
    private void SetChainFilter(string filter)
    {
        ChainFilter = filter;
        RefreshHoldings();
    }

    /// <summary>Sets how Holdings are ordered. Picking the active sort again toggles back to the catalog
    /// order, so the chips double as an on/off.</summary>
    [RelayCommand]
    private void SetHoldingsSort(string sort)
    {
        HoldingsSort = string.Equals(HoldingsSort, sort, StringComparison.OrdinalIgnoreCase)
            ? HoldingsSorter.Default : sort;
        RefreshHoldings();
    }

    private string ActiveWalletCacheKey => _registry.Active?.Id ?? "main";

    /// <summary>Identity of a cached holding. The network matters: ETH on mainnet, Arbitrum, Base,
    /// Optimism and Linea all carry the symbol "ETH" at the same 0x address and are five different
    /// balances. So does the contract: a token by the coin's ticker is not the coin.</summary>
    private static string CacheKey(string symbol, string address, string network, string contract) =>
        symbol + "|" + address + "|" + network + "|" + contract;

    /// <summary>Apply the last-seen balances/prices for the active wallet so the total is right the
    /// instant it unlocks — before the live refresh returns — instead of flashing $0. Matched to
    /// accounts by symbol + address; the refresh overwrites with authoritative data moments later.</summary>
    private void RestoreCachedBalances()
    {
        if (_dataKey is not { } key) return;
        var cached = _balanceStore.Load(key);
        if (cached.Count == 0) return;

        // Grouped, not ToDictionary: this reads a file, and a file can hold two rows with the same key.
        // It already did - Ethereum and its L2 rollups all report symbol "ETH" at the SAME 0x address,
        // so a cache holding ETH on both Arbitrum and Base threw "an item with the same key has already
        // been added" and took the whole unlock down with it. A display cache must never be able to do
        // that. The first row wins: rows are written as the wallet holds them, its own coins before any
        // token, and a file from before contracts were saved cannot tell a fake "ETH" from the coin.
        var rows = cached
            .GroupBy(e => CacheKey(e.Symbol, e.Address, e.Network, e.Contract), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
        var byKey = rows.ToDictionary(e => CacheKey(e.Symbol, e.Address, e.Network, e.Contract),
            StringComparer.OrdinalIgnoreCase);

        var touched = false;
        for (var i = 0; i < Accounts.Count; i++)
        {
            var a = Accounts[i];
            // A watched account shows its next unused receive address, which moves: its row is the same
            // row by its account, not by the address it happened to show last time.
            var e = a.Derivation.StartsWith(WatchXpubPrefix, StringComparison.Ordinal)
                ? cached.LastOrDefault(c => c.Symbol == a.Symbol && c.Derivation == a.Derivation)
                : byKey.GetValueOrDefault(CacheKey(a.Symbol, a.Address, a.Chain, a.Contract));
            if (e is not null)
            {
                // Marked CACHED, not live: this is the last number the wallet saw, and until the
                // refresh answers it is not entitled to be presented as the current one (P0.6).
                Accounts[i] = a with
                {
                    Amount = e.Amount, Price = e.Price, Change24h = e.Change, Balance = BalanceRead.Cached,
                    LastReadAt = e.ReadAt,
                };
                touched = true;
            }
        }

        // Tokens and side-network coins have rows only once a source has answered. Without bringing them
        // back, each was missing from the list and the total at every unlock until it answered again —
        // and for good while it did not. Only those at this wallet's own addresses: a row of a watched
        // address may be one the user has since removed.
        var own = Accounts.Where(a => a.Contract.Length == 0).ToList();
        foreach (var e in rows)
        {
            if (CoinUnder(e) is not { } coin ||
                !own.Any(a => a.Symbol == coin && a.Derivation != EvmSideDerivation &&
                              a.Address.Equals(e.Address, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            Accounts.Add(new WalletAccountViewModel(
                e.Symbol, e.Name.Length > 0 ? e.Name : e.Symbol,
                e.Status.Length > 0 ? e.Status : "Receive only",
                e.Address, e.Derivation, e.Price, e.Amount, e.Network, e.Change, e.Spam, BalanceRead.Cached,
                e.Contract, e.Decimals, e.TokenWallet) { LastReadAt = e.ReadAt });
            touched = true;
        }

        if (touched) { RefreshHoldings(); RecalcBalance(); }
    }

    /// <summary>The coin at whose address a saved token or side-network row sits; null for a row that is
    /// neither (a coin of the wallet's own, a watched address, an exchange).</summary>
    private static string? CoinUnder(BalanceStore.Entry e) => e.Derivation switch
    {
        EvmSideDerivation => "ETH",
        _ when e.Contract.Length == 0 => null,   // a token row without its contract cannot be told apart
        "TRC20 on TRON" => "TRX",
        "Jetton on TON" => "TON",
        "SPL on Solana" => "SOL",
        _ => e.Derivation.StartsWith("ERC20 on ", StringComparison.Ordinal) ? "ETH" : null,
    };

    /// <summary>"All wallets: $X" over the switcher list, when every wallet's balance is shown.</summary>
    [ObservableProperty] private string _allWalletsTotalLabel = string.Empty;

    /// <summary>Settings switch: every wallet's balance (as of its last refresh) in the wallet switcher.</summary>
    public bool ShowAllWalletTotals
    {
        get => _uiSettings.ShowAllWalletTotals;
        set
        {
            if (_uiSettings.ShowAllWalletTotals == value) return;
            _uiSettings.ShowAllWalletTotals = value;
            _uiSettings.Save();
            OnPropertyChanged();
            RefreshWalletList();
            if (value) _ = RefreshOtherWalletTotalsAsync(force: true);
            else _otherTotalsCts?.Cancel();
        }
    }

    /// <summary>A wallet's total in USD: the open one from what is on screen, any other from its last
    /// read, priced with today's prices where the market knows the coin. Null for a wallet never read.</summary>
    private double? WalletTotalUsd(string walletId, bool active)
    {
        // The rows on screen count only when they are this wallet's: in the middle of a switch they are
        // still the previous wallet's (or the locked placeholders), and the new wallet showed that figure.
        if (active && IsUnlocked && _accountsWalletKey == walletId) return WalletValueRows().Sum(v => v.Value);
        if (!_otherWalletBalances.TryGetValue(walletId, out var entries) || entries.Count == 0) return null;
        var prices = MarketPriceBook();
        return entries.Sum(e => e.Amount * (prices.TryGetValue(e.Symbol, out var p) ? p : e.Price));
    }

    /// <summary>Whose accounts are on screen: the wallet they were derived for, or null while locked.
    /// Balances are only ever saved under this key — never under whichever wallet is active by then.</summary>
    private string? _accountsWalletKey;

    /// <summary>Persist the current balances/prices so the next unlock/switch shows them instantly.</summary>
    private void SaveBalanceCache()
    {
        if (_accountsWalletKey is null || _accountsWalletKey != ActiveWalletCacheKey) return;
        if (_dataKey is not { } key || key.WalletId != _accountsWalletKey) return;
        // A balance nobody has read is not written down: saved with its price and 0, it came back at the
        // next unlock as a last known amount of nothing.
        var entries = Accounts
            .Where(a => a.Balance != BalanceRead.Unknown && (a.Amount > 0 || a.Price > 0))
            .Select(a => new BalanceStore.Entry(
                a.Symbol, a.Address, a.Amount, a.Price, a.Change24h, a.Chain, a.Derivation, a.Contract,
                a.Name, a.SupportStatus, a.TokenDecimals, a.TokenWallet, a.IsSuspectedSpam, a.LastReadAt));
        _balanceStore.Save(key, entries);
        if (ShowAllWalletTotals) RefreshWalletList();   // the open wallet's figure in the switcher
    }

    /// <summary>
    /// Where an account's row is now. Rows are records, replaced on every update, so a row held across an
    /// await may have been swapped for a newer copy of itself; that copy is found by what identifies the
    /// account (coin, address, kind, network). -1 when the account has left the list.
    /// </summary>
    private int IndexOfAccount(WalletAccountViewModel row)
    {
        var at = Accounts.IndexOf(row);
        if (at >= 0) return at;
        for (var i = 0; i < Accounts.Count; i++)
        {
            var a = Accounts[i];
            if (a.Symbol == row.Symbol && a.Address == row.Address && a.SupportStatus == row.SupportStatus
                && a.Chain == row.Chain && a.Contract == row.Contract)
                return i;
        }
        return -1;
    }

    /// <summary>
    /// The row at the price in <paramref name="prices"/> — or unchanged when that answer did not include
    /// the coin. Writing the missing price as 0 is what made a holding (and the total) drop for a minute
    /// whenever one price source skipped a coin, then jump back at the next refresh.
    /// </summary>
    private static WalletAccountViewModel WithPrice(
        WalletAccountViewModel row, IReadOnlyDictionary<string, (decimal, decimal)>? prices)
    {
        if (prices is null || !prices.TryGetValue(row.Symbol, out var quote) || quote.Item1 <= 0m) return row;
        var (usd, change) = ((double)quote.Item1, (double)quote.Item2);
        return row.Price == usd && row.Change24h == change ? row : row with { Price = usd, Change24h = change };
    }

    /// <summary>How long to wait before each extra ask for the balances nobody answered for.</summary>
    private static readonly TimeSpan[] UnreadRetryDelays =
        [TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(25)];

    [RelayCommand]
    private async Task RefreshLiveDataAsync()
    {
        if (!IsUnlocked) return;
        _refreshCts?.Cancel();
        _refreshCts = new CancellationTokenSource();
        var mine = _refreshCts;
        var ct = _refreshCts.Token;
        IsRefreshing = true;
        StatusMessage = Loc.Instance["status.refreshingLive"];
        try
        {
            // Prices and balances are INDEPENDENT network calls — only the display joins them back up.
            // Awaiting prices first made every balance wait behind a price round-trip (up to the 20s
            // client timeout, more over Tor). Started together, the wait is the SLOWER of the two
            // instead of their sum. The prices are the market list's own (one fixed list for every
            // wallet, shared and reused for a few seconds), never a list built from what this wallet holds.
            var pricesTask = PricesAsync();

            // Fetch every account's balance CONCURRENTLY, then apply on the UI thread. Sequential
            // awaits here were the main reason the total took many seconds to appear after unlock /
            // wallet switch; firing them together cuts that to roughly the slowest single call.
            // (Receive-only chains TON/ADA have public balance APIs; XMR returns null safely.)
            // Every UTXO chain the wallet spends from is handled by the HD scan below (aggregated
            // across every address), not by the single-address balance call — otherwise change sent to
            // an internal address would vanish from the shown balance. That was still happening to BCH
            // and DOGE, which spend to change like the others but were being read one address deep.
            // Never by ticker alone: the rollups' rows also say "ETH", and a token can call itself anything.
            var balanceTargets = Accounts.ToList().Where(CanReadAlone).ToList();

            // Each balance is shown the moment its chain answers — at the newest price known then — rather
            // than after the slowest chain AND the price round-trip, which over Tor could hold every figure
            // back by most of a minute. Every continuation resumes on the UI thread, one at a time.
            IReadOnlyDictionary<string, (decimal, decimal)>? freshPrices = null;
            async Task ShowBalanceWhenRead(WalletAccountViewModel target)
            {
                ChainBalance? read;
                try { read = await _balances.GetBalanceAsync(ParseChain(target.Symbol)!.Value, target.Address, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch { read = null; }   // a reader that threw is a reader that did not answer
                if (ct.IsCancellationRequested) return;
                var idx = IndexOfAccount(target);
                if (idx < 0) return;
                var current = Accounts[idx];
                // A null result is a FAILED READ, never a zero balance — the client only returns null
                // when nobody answered. Keeping the old number and marking the row is the difference
                // between "we could not ask" and "there is nothing there" (MANIFESTO §4 / P0.6).
                var (amount, state) = BalanceReadout.Apply(read?.NativeAmount, current.Amount, current.Balance);
                if (read is not null) amount = WithPendingDebit(current, amount);
                Accounts[idx] = WithPrice(current.Reading(amount, state), freshPrices);
                RefreshHoldings();
                RecalcBalance();
            }
            var balancesTask = Task.WhenAll(balanceTargets.Select(ShowBalanceWhenRead));

            var prices = await pricesTask;

            // Every write below goes into THIS wallet's account list. A lock or a switch cancels this
            // token, and answers that arrive after it belong to a wallet no longer on screen — they are
            // dropped here and after each later await, never written into the next wallet's list.
            ct.ThrowIfCancellationRequested();

            freshPrices = prices;
            _priceUsd = prices; // snapshot for the Send fiat estimate
            OnPropertyChanged(nameof(SendAmountFiat));
            OnPropertyChanged(nameof(FiatInputAvailable)); // the fiat quick-entry appears once priced
            OnPropertyChanged(nameof(SendFiatCoinEquiv));
            NotifyReceiveFiat();                           // same for the Receive screen's USD field

            // The new prices onto this refresh's coin rows, balances read yet or not. (Token rows are
            // priced by their own passes below.)
            foreach (var target in balanceTargets)
            {
                var at = IndexOfAccount(target);
                if (at < 0) continue;
                var repriced = WithPrice(Accounts[at], prices);
                if (!ReferenceEquals(repriced, Accounts[at])) Accounts[at] = repriced;
            }
            // Monero is read by its own local service, not by this refresh: with the service off the
            // row must say so rather than inherit "the server did not answer".
            MarkMoneroUnreadReason();

            // Show the total from native balances immediately, before the slower token/NFT/watch passes.
            RefreshHoldings();
            RecalcBalance();

            // Everything below is network-bound and independent, so it runs AT ONCE rather than one
            // step after another (the Bitcoin-family address scan alone can take many seconds, and the
            // token reads used to wait for it). Each part updates the list and the total the moment
            // it answers, so the screen fills in progressively instead of all at the end. Every
            // continuation runs on the UI thread, so the account list is never written from two
            // threads; the cancellation token still drops answers for a wallet no longer open.
            var steps = new List<Task>
            {
                // BTC/LTC/BCH/DOGE/ZEC: scan every derived address (external + internal) and
                // aggregate — the balance shown is exactly the set the wallet can find and spend.
                RefreshUtxoWalletsAsync(prices, ct),
            };
            if (IsWatchWallet) steps.Add(RefreshWatchAccountsAsync(prices, ct));

            // The token reads nobody answered are asked again with the unread balances, further down.
            var silentTokens = new List<Func<Task<bool>>>();
            async Task ReadTokens(Func<Task<bool>> read)
            {
                if (await read()) return;
                lock (silentTokens) silentTokens.Add(read);
            }

            // Every TRC-20 token on our OWN derived TRON account — not just USDT.
            var tronAccount = Accounts.FirstOrDefault(a => a.Symbol == "TRX" && a.SupportStatus == "Ready");
            if (tronAccount is not null && IsRealAddress(tronAccount.Address))
                steps.Add(ReadTokens(() => AddTronTokenRowsAsync(tronAccount.Address, "Ready", prices, ct)));

            // ERC-20 tokens on our OWN Ethereum account, the native coins of the EVM side-chains, and
            // USDT/USDC on the other EVM networks — all at the same 0x address.
            var ethAccount = Accounts.FirstOrDefault(a => a.Symbol == "ETH" && a.SupportStatus == "Ready");
            if (ethAccount is not null && IsRealAddress(ethAccount.Address))
            {
                steps.Add(ReadTokens(() => AddEthTokenRowsAsync(ethAccount.Address, "Ready", prices, ct)));
                steps.Add(AddEvmSideRowsAsync(ethAccount.Address, prices, ct));
                steps.Add(AddEvmStablecoinRowsAsync(ethAccount.Address, prices, ct));
            }

            // SPL tokens at the wallet's Solana address (roadmap N.3).
            var solAccount = Accounts.FirstOrDefault(a => a.Symbol == "SOL" && a.SupportStatus == "Ready");
            if (solAccount is not null && IsRealAddress(solAccount.Address))
                steps.Add(ReadTokens(() => AddSolTokenRowsAsync(solAccount.Address, "Receive only", prices, ct)));

            // Jettons on our OWN TON account (USD-tether on TON among them).
            var tonAccount = Accounts.FirstOrDefault(a => a.Symbol == "TON" && a.SupportStatus == "Ready");
            if (tonAccount is not null && IsRealAddress(tonAccount.Address))
                steps.Add(ReadTokens(() => AddTonJettonRowsAsync(tonAccount.Address, "Receive only", prices, ct)));

            async Task ShowWhenDone(Task step)
            {
                try { await step; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { /* one source failing must not stop the others; its rows say what they know */ }
                if (ct.IsCancellationRequested) return;
                RefreshHoldings();
                RecalcBalance();
            }

            // The single-address balances still on their way are one more step: the scans above started
            // without waiting for them.
            await Task.WhenAll(steps.Select(ShowWhenDone).Append(ShowWhenDone(balancesTask)));
            ct.ThrowIfCancellationRequested();

            // Watch-only. The balance calls run CONCURRENTLY — awaiting them one address at a time made
            // the wait grow with the number of watched addresses (each up to the 20s client timeout).
            // Only the network phase is parallel; the rows are still applied one at a time on the UI
            // thread, so Accounts is never mutated from two places at once.
            // The phrase's accounts at other wallets' paths ride along as watch rows (see Discovery).
            var watchTargets = WatchAddresses.ToList().Concat(FoundWatchTargets()).Concat(WatchSpecTargets())
                .Select(w => (Watch: w, Chain: ParseChain(w.Chain)))
                .Where(x => x.Chain is not null)
                .ToList();
            var watchBalances = await Task.WhenAll(
                watchTargets.Select(x => _balances.GetBalanceAsync(x.Chain!.Value, x.Watch.Address, ct)));
            ct.ThrowIfCancellationRequested();

            for (var w = 0; w < watchTargets.Count; w++)
            {
                var watch = watchTargets[w].Watch;
                var chain = watchTargets[w].Chain;
                // Canonical ticker, never the raw user input — see SymbolFor.
                var nativeSymbol = SymbolFor(chain!.Value);
                var bal = watchBalances[w];
                var (usd, change) = prices.GetValueOrDefault(nativeSymbol);
                var existing = Accounts.FirstOrDefault(a =>
                    a.Address.Equals(watch.Address, StringComparison.OrdinalIgnoreCase) &&
                    a.Symbol == nativeSymbol && a.Contract.Length == 0);
                // Same rule as the wallet's own accounts: an unanswered lookup is not a zero balance.
                var (watchAmount, watchState) = BalanceReadout.Apply(
                    bal?.NativeAmount, existing?.Amount ?? 0, existing?.Balance ?? BalanceRead.Unknown);
                var row = new WalletAccountViewModel(
                    nativeSymbol,
                    string.IsNullOrWhiteSpace(watch.Label) ? $"Watch · {nativeSymbol}" : watch.Label,
                    "Watch",
                    watch.Address,
                    "external",
                    (double)usd,
                    watchAmount,
                    nativeSymbol,
                    (double)change,
                    Balance: watchState)
                {
                    LastReadAt = bal is not null ? DateTimeOffset.UtcNow : existing?.LastReadAt,
                };
                if (existing is null) Accounts.Add(row);
                else
                {
                    var i = Accounts.IndexOf(existing);
                    Accounts[i] = row;
                }

                // A watched TRON address can hold any TRC-20 tokens — show them all, not just USDT.
                // A found account's tokens carry its name, so three "Tether USD" rows say whose they are.
                var owner = FoundOwner(watch.Address);
                if (IsTronLike(watch.Chain))
                {
                    await AddTronTokenRowsAsync(watch.Address, "Watch", prices, ct, owner);
                }
                else if (chain.Value == ChainId.Eth)
                {
                    await AddEthTokenRowsAsync(watch.Address, "Watch", prices, ct, owner);
                }
            }

            await RefreshExchangeBalancesAsync(ct);

            RefreshHoldings();
            RecalcBalance();
            SaveBalanceCache(); // remember these totals so the next unlock/switch is instant
            _lastLiveRefresh = DateTimeOffset.UtcNow;
            _ = RefreshOtherWalletTotalsAsync();   // the other wallets' figures, when that option is on
            MaybeDiscoverAutomatically(); // once per wallet: money at other wallets' paths

            // NFTs last, and deliberately AFTER the balance total is final and cached: they are display
            // detail, not money, so they must never delay the number the user actually came to see.
            if (ethAccount is not null && IsRealAddress(ethAccount.Address))
            {
                await RefreshNftsAsync(ethAccount.Address, ct);
            }
            // NOTE: deliberately no "Sync" activity entry here. This runs every 60s on a timer, and
            // logging it flooded the Activity feed with identical "Sync · OK" rows. The live status
            // line below already shows the last-updated time; the Activity feed is for real events.
            StatusMessage = string.Format(Loc.Instance["status.live"], Holdings.Count, DateTime.Now.ToString("HH:mm:ss"));

            // Whatever nobody answered for is asked again by itself a few seconds on — and twice more —
            // instead of standing as "could not be read" until the next full refresh two minutes later.
            // Quietly: the refresh is over as far as the screen is concerned. Not when nothing can leave
            // the device at all (the kill-switch with no Tor yet): every ask would be refused on the spot,
            // and Tor coming up starts a refresh of its own.
            if (ReferenceEquals(_refreshCts, mine)) IsRefreshing = false;
            var canAsk = !PublicHttp.RefusesEverything;
            foreach (var wait in canAsk ? UnreadRetryDelays : [])
            {
                var unread = balanceTargets
                    .Where(t => IndexOfAccount(t) is var at and >= 0 && Accounts[at].Balance != BalanceRead.Live)
                    .ToList();
                var unreadUtxo = Accounts.Any(a =>
                    a.Contract.Length == 0 && UtxoScanChains.Contains(a.Symbol, StringComparer.OrdinalIgnoreCase) &&
                    a.SupportStatus == "Ready" && a.Balance != BalanceRead.Live);
                if (unread.Count == 0 && !unreadUtxo && silentTokens.Count == 0) break;

                await Task.Delay(wait, ct);
                var again = unread.Select(ShowBalanceWhenRead).ToList();
                if (unreadUtxo) again.Add(RefreshUtxoWalletsAsync(prices, ct));
                var tokensAgain = silentTokens.ToList();
                silentTokens.Clear();
                again.AddRange(tokensAgain.Select(ReadTokens));
                await Task.WhenAll(again.Select(ShowWhenDone));
                ct.ThrowIfCancellationRequested();
                SaveBalanceCache();
            }
        }
        catch (OperationCanceledException)
        {
            /* ignored */
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Loc.Instance["status.refreshFailed"], ex.Message);
        }
        finally
        {
            // Only the latest refresh owns the flag: a cancelled one finishing late must not clear it while
            // the refresh that replaced it is still running.
            if (ReferenceEquals(_refreshCts, mine)) IsRefreshing = false;
        }
    }

    /// <summary>
    /// Adds/refreshes a Holdings row for every TRC-20 token at a TRON address (own or watch-only),
    /// so any token — reward tokens, other stablecoins, tokenised assets — shows up, not just USDT.
    /// Like the other token passes, false when nobody answered.
    /// </summary>
    private async Task<bool> AddTronTokenRowsAsync(
        string address, string status,
        IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices, CancellationToken ct, string? owner = null) =>
        ShowTokenRead(await _balances.GetTronTokensAsync(address, ct),
            address, status, prices, marker: "TRC20 on TRON", chain: "TRON", suffix: owner ?? "TRC20", ct: ct);

    private async Task<bool> AddEthTokenRowsAsync(
        string address, string status,
        IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices, CancellationToken ct, string? owner = null) =>
        ShowTokenRead(await _balances.GetEthTokensAsync(address, ct),
            address, status, prices, marker: "ERC20 on Ethereum", chain: "Ethereum", suffix: owner ?? "ERC20", ct: ct);

    /// <summary>Adds/refreshes a Holdings row for every Jetton at a TON address. Read-only: this build
    /// reads jetton balances but does not send them, which the row's status says plainly.</summary>
    private async Task<bool> AddTonJettonRowsAsync(
        string address, string status,
        IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices, CancellationToken ct) =>
        ShowTokenRead(await _balances.GetTonJettonsAsync(address, ct),
            address, status, prices, marker: "Jetton on TON", chain: "TON", suffix: "Jetton", ct: ct);

    /// <summary>Adds/refreshes a Holdings row for every SPL token at a Solana address.</summary>
    private async Task<bool> AddSolTokenRowsAsync(
        string address, string status,
        IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices, CancellationToken ct)
    {
        var tokens = await _balances.GetSolTokensAsync(address, ct);   // all of them, or null
        return ShowTokenRead(tokens is null ? null : new TokenRead(tokens),
            address, status, prices, marker: "SPL on Solana", chain: "Solana", suffix: "SPL", ct: ct);
    }

    /// <summary>
    /// One address's token reading onto its rows. No answer changes no amount: the rows stay, marked as
    /// last known — "could not read" must not look like "sold everything".
    /// </summary>
    private bool ShowTokenRead(
        TokenRead? read, string address, string status,
        IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices,
        string marker, string chain, string suffix, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();   // an answer for a wallet no longer open is not written
        if (read is null)
        {
            foreach (var row in TokenRowsAt(address, marker)) MarkLastKnown(row);
            return false;
        }

        AddTokenRows(read.Tokens, address, status, prices, marker, chain, suffix, ct, read.Settles);
        return true;
    }

    private List<WalletAccountViewModel> TokenRowsAt(string address, string marker) =>
        Accounts.Where(a => a.Derivation == marker &&
                            a.Address.Equals(address, StringComparison.OrdinalIgnoreCase))
            .ToList();

    /// <summary>A row nobody spoke for this time: its amount stands, but no longer as a current one (P0.6).</summary>
    private void MarkLastKnown(WalletAccountViewModel row)
    {
        if (row.Balance != BalanceRead.Live) return;
        var at = Accounts.IndexOf(row);
        if (at >= 0) Accounts[at] = row with { Balance = BalanceRead.Cached };
    }

    /// <summary>Refreshes the NFT list from the wallet's Ethereum address (names + counts only).</summary>
    private async Task RefreshNftsAsync(string address, CancellationToken ct)
    {
        var nfts = await _balances.GetEthNftsAsync(address, ct);
        ct.ThrowIfCancellationRequested();
        Nfts.Clear();
        foreach (var n in nfts) Nfts.Add(n);
        OnPropertyChanged(nameof(HasNfts));
    }

    /// <summary>Adds Holdings rows for BNB / MATIC / AVAX held at our Ethereum (0x) address.</summary>
    private async Task AddEvmSideRowsAsync(
        string address, IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices, CancellationToken ct)
    {
        var reads = await _balances.GetEvmSideReadsAsync(address, ct);
        ct.ThrowIfCancellationRequested();
        foreach (var (symbol, amount, network, canSend) in reads)
        {
            var previous = Accounts.FirstOrDefault(a => a.Derivation == EvmSideDerivation
                && a.Address.Equals(address, StringComparison.OrdinalIgnoreCase)
                && a.Chain.Equals(network, StringComparison.OrdinalIgnoreCase));
            _evmSideReadOk[network] = amount is not null;

            if (amount is null)
            {
                // The network did not answer. Dropping the row would make a holding vanish for a minute
                // and reappear; keeping it as a live reading would claim a check that never happened. It
                // stays, marked as the last known amount (P0.6).
                if (previous is { Balance: BalanceRead.Live })
                    Accounts[Accounts.IndexOf(previous)] = previous with { Balance = BalanceRead.Cached };
                continue;
            }

            if (previous is not null) Accounts.Remove(previous);
            if (amount <= 0m) continue;   // answered, and holds nothing: no row, and the picker says 0

            var (usd, change) = prices.GetValueOrDefault(symbol);
            // "Ready" is a claim that the coin can be moved. A network this build can read but not
            // broadcast on says "Receive only" instead, so the holdings list never promises a send the
            // Send screen will not offer.
            Accounts.Add(new WalletAccountViewModel(
                symbol, $"{symbol} · {network}", canSend ? "Ready" : "Receive only", address, EvmSideDerivation,
                (double)usd, (double)amount.Value, network, (double)change, Balance: BalanceRead.Live));
        }
    }

    /// <summary>
    /// USDT and USDC on BSC, Polygon, Arbitrum, Optimism, Base and Avalanche at the wallet's 0x address —
    /// sendable on their own network. A network that did not answer keeps its last row, marked as such.
    /// </summary>
    private async Task AddEvmStablecoinRowsAsync(
        string address, IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices, CancellationToken ct)
    {
        var reads = await _balances.GetEvmStablecoinsAsync(address, ct);
        ct.ThrowIfCancellationRequested();
        foreach (var (token, amount) in reads)
        {
            var marker = $"ERC20 on {token.Network}";
            var previous = Accounts.FirstOrDefault(a => a.Derivation == marker &&
                a.Contract.Equals(token.Contract, StringComparison.OrdinalIgnoreCase));
            if (amount is null)
            {
                if (previous is { Balance: BalanceRead.Live })
                    Accounts[Accounts.IndexOf(previous)] = previous with { Balance = BalanceRead.Cached };
                continue;
            }

            if (previous is not null) Accounts.Remove(previous);
            if (amount <= 0m) continue;

            var usd = prices.TryGetValue(token.Symbol, out var p) ? (double)p.Usd : 1.0;
            Accounts.Add(new WalletAccountViewModel(
                token.Symbol, $"{token.Name} · {token.Network}", "Ready", address, marker,
                usd, (double)amount.Value, token.Network, 0, Balance: BalanceRead.Live,
                Contract: token.Contract, TokenDecimals: token.Decimals));
        }
    }

    /// <summary>Reconciles the Holdings rows for a set of tokens at one address (TRC-20 or ERC-20).</summary>
    private void AddTokenRows(
        IReadOnlyList<TokenBalance> tokens, string address, string status,
        IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices,
        string marker, string chain, string suffix, CancellationToken ct = default,
        Func<string, bool>? settles = null)
    {
        ct.ThrowIfCancellationRequested();   // an answer for a wallet no longer open is not written
        // Drop previous token rows for this address+network so removed or zeroed tokens don't linger —
        // the ones this answer speaks for. The others are still there as far as anyone knows.
        foreach (var stale in TokenRowsAt(address, marker))
        {
            if (settles is null || settles(stale.Contract)) Accounts.Remove(stale);
            else MarkLastKnown(stale);
        }

        foreach (var tok in tokens)
        {
            // A ticker is a string anybody can set: a token copying "USDT" (or the network's own coin)
            // on any contract but the real one is worth nothing here and folds away — the fake-balance
            // scam priced a million worthless "USDT" at a million dollars and, being priced, was exempt
            // from the spam check.
            var identity = Umbrella.Wallet.Core.Safety.TokenIdentity.Judge(chain, tok.Symbol, tok.Contract);
            var impersonation = identity == Umbrella.Wallet.Core.Safety.TokenIdentityVerdict.Impersonation;

            // Price known tokens from the live feed; the real stablecoins sit at $1 when the feed has no
            // quote; an unknown token shows its real amount at $0 rather than an invented price.
            var usd = impersonation ? 0.0
                : prices.TryGetValue(tok.Symbol, out var pr) && pr.Usd > 0m ? (double)pr.Usd
                : identity == Umbrella.Wallet.Core.Safety.TokenIdentityVerdict.Genuine
                  && tok.Symbol is "USDT" or "USDC" or "DAI" ? 1.0
                : 0.0;

            // Unsolicited airdrop tokens arrive in every TRON/Ethereum account and their NAME is the
            // attack — a lure to a site that asks for a seed phrase. Flag them so Holdings can fold
            // them away; a priced token is never flagged, so this can't hide a real asset.
            var spam = Umbrella.Wallet.Core.Safety.SpamTokenInspector
                .Inspect(tok.Name, tok.Symbol, hasMarketPrice: usd > 0);
            // An SPL mint the wallet cannot identify, with no market price, folds away with the
            // suspected spam — it stays one tap from view, but not beside the real holdings.
            var suspected = spam.IsSuspected || impersonation || (tok.Unverified && usd <= 0);

            // A jetton this build can actually send says "Ready"; one with no jetton-wallet address
            // keeps the honest "Receive only", because the row would otherwise promise a send the
            // picker will not offer (roadmap N.3).
            var rowStatus = marker.StartsWith("Jetton", StringComparison.OrdinalIgnoreCase)
                ? (tok.TokenWallet.Length > 0 ? "Ready" : status)
                : marker.StartsWith("SPL", StringComparison.OrdinalIgnoreCase)
                    ? (tok.Sendable ? "Ready" : status)
                    : status;

            Accounts.Add(new WalletAccountViewModel(
                tok.Symbol, $"{tok.Name} · {suffix}", rowStatus,
                address, marker, usd, (double)tok.Amount, chain, 0,
                IsSuspectedSpam: suspected, Balance: BalanceRead.Live,
                // Carried so a send can route on the CONTRACT and scale by the decimals that
                // contract reports — a ticker identifies neither (roadmap N.1).
                Contract: tok.Contract, TokenDecimals: tok.Decimals, TokenWallet: tok.TokenWallet));
        }
    }

    /// <summary>
    /// Pulls balances from every connected exchange and folds them into Holdings, so exchange
    /// funds sit next to on-chain funds and count toward the same total.
    ///
    /// Assets the price feed doesn't cover are still listed with their real amount at $0 — the
    /// quantity is true, and inventing a price would be worse than showing none.
    /// </summary>
    private async Task RefreshExchangeBalancesAsync(CancellationToken ct)
    {
        // Rows of an exchange that is no longer connected go; the others wait for their own exchange to
        // answer. Removing every row before asking took an exchange's funds off the list, the total and
        // the saved figures whenever it did not answer.
        foreach (var gone in Accounts.Where(a => a.SupportStatus == "Exchange" &&
                                                 !Exchanges.Any(c => IsRowOf(a, c))).ToList())
        {
            Accounts.Remove(gone);
        }

        foreach (var credential in Exchanges.ToList())
        {
            var result = await ExchangeConnectors.FetchBalancesAsync(
                credential.Exchange, credential.ApiKey, credential.ApiSecret, credential.Passphrase, ct);
            ct.ThrowIfCancellationRequested();

            if (!result.Ok)
            {
                ExchangeError = result.Error ?? $"{credential.Exchange}: could not refresh.";
                foreach (var row in Accounts.Where(a => IsRowOf(a, credential)).ToList()) MarkLastKnown(row);
                continue;
            }

            // The shared, fixed price list: asking for exactly what sits on the exchange account would tell
            // the price source what that account holds.
            var prices = await PricesAsync();
            ct.ThrowIfCancellationRequested();

            foreach (var stale in Accounts.Where(a => IsRowOf(a, credential)).ToList()) Accounts.Remove(stale);
            foreach (var asset in result.Assets)
            {
                var (usd, change) = prices.GetValueOrDefault(asset.Symbol);
                Accounts.Add(new WalletAccountViewModel(
                    asset.Symbol,
                    $"{credential.Label} · {asset.Symbol}",
                    "Exchange",
                    credential.Label,
                    credential.Exchange,
                    (double)usd,
                    (double)asset.Amount,
                    credential.Exchange,
                    (double)change,
                    // The row only exists because the exchange answered.
                    Balance: BalanceRead.Live));
            }
        }
    }

    private static bool IsRowOf(WalletAccountViewModel row, ExchangeCredential credential) =>
        row.SupportStatus == "Exchange" && row.Derivation == credential.Exchange && row.Address == credential.Label;

    [RelayCommand]
    private async Task CopyPrimaryAddressAsync()
    {
        var ready = Accounts.FirstOrDefault(a =>
            (a.SupportStatus is "Ready" or "Watch") && IsRealAddress(a.Address));
        if (ready is null)
        {
            StatusMessage = Loc.Instance["status.noAddressToCopy"];
            return;
        }

        await CopyTextAsync(ready.Address);
        StatusMessage = string.Format(Loc.Instance["status.copiedSymbolAddress"], ready.Symbol);
        ShowToast($"{ready.Symbol} · {Loc.Instance["toast.copied"]}", isError: false);
    }

    [RelayCommand]
    private async Task CopyAddressAsync(string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || !IsRealAddress(address)) return;
        await CopyTextAsync(address);
        StatusMessage = Loc.Instance["status.addressCopied"];
        ShowToast(Loc.Instance["toast.copied"], isError: false);
    }

    [RelayCommand]
    private void SelectReceiveAccount(WalletAccountViewModel? account)
    {
        if (!SetReceiveTarget(account)) return;
        // Only an explicit click opens the popup — pre-selecting on unlock must not.
        IsQrPopupOpen = true;
    }

    [RelayCommand]
    private void CloseQrPopup() => IsQrPopupOpen = false;

    // --- Backup / restore ---------------------------------------------------
    [ObservableProperty] private string _backupStatus = string.Empty;
    [ObservableProperty] private string _backupError = string.Empty;

    /// <summary>Set by the view so the view-model can raise a file dialog without knowing about windows.
    /// Args: suggested file name, save (true) vs open (false), and a kind ("json" backup, "csv" history)
    /// so the dialog offers the right extension/filter. Returns the chosen local path, or null.</summary>
    public Func<string, bool, string, Task<string?>>? PickFileAsync { get; set; }

    /// <summary>Raised by the view to pick an image file (avatar/banner/background) to open.</summary>
    public Func<Task<string?>>? PickImageAsync { get; set; }

    /// <summary>Called after a picked save file has been written. Where the system gave a document
    /// rather than a path (Android), this is what puts the bytes into it.</summary>
    public Func<string, Task>? FinishSaveAsync { get; set; }

    // --- Profile customisation: the user's own avatar, banner and sidebar background. Each is a
    // file they pick; we copy it into the data folder so it survives and never has to be bundled. ---
    [ObservableProperty] private Bitmap? _avatarImage;
    [ObservableProperty] private Bitmap? _bannerImage;
    [ObservableProperty] private Bitmap? _sidebarBgImage;
    [ObservableProperty] private Bitmap? _lockBgImage;

    public bool HasAvatar => AvatarImage is not null;
    public bool HasBanner => BannerImage is not null;
    public bool HasSidebarBg => SidebarBgImage is not null;

    /// <summary>The user picked a custom lock-screen background.</summary>
    public bool HasLockBg => LockBgImage is not null;
    /// <summary>Lock screen shows no background at all (flat) — user chose to remove it.</summary>
    public bool LockScreenPlain
    {
        get => _uiSettings.LockScreenPlain;
        set
        {
            if (_uiSettings.LockScreenPlain == value) return;
            _uiSettings.LockScreenPlain = value;
            _uiSettings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowDefaultLockBg));
            OnPropertyChanged(nameof(ShowCustomLockBg));
        }
    }
    /// <summary>Show the bundled default lock backdrop: locked, not plain, and no custom image set.</summary>
    public bool ShowDefaultLockBg => IsUnlockStage && !LockScreenPlain && !HasLockBg;
    /// <summary>Show the user's custom lock backdrop: locked, not plain, custom image present.</summary>
    public bool ShowCustomLockBg => IsUnlockStage && !LockScreenPlain && HasLockBg;

    partial void OnAvatarImageChanged(Bitmap? value) => OnPropertyChanged(nameof(HasAvatar));
    partial void OnBannerImageChanged(Bitmap? value) => OnPropertyChanged(nameof(HasBanner));
    partial void OnSidebarBgImageChanged(Bitmap? value) => OnPropertyChanged(nameof(HasSidebarBg));
    partial void OnLockBgImageChanged(Bitmap? value)
    {
        OnPropertyChanged(nameof(HasLockBg));
        OnPropertyChanged(nameof(ShowDefaultLockBg));
        OnPropertyChanged(nameof(ShowCustomLockBg));
    }

    private static string ProfileDir => System.IO.Path.Combine(AppPaths.DataRoot, "profile");

    private static Bitmap? LoadBitmap(string path)
    {
        try { return string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path) ? null : new Bitmap(path); }
        catch { return null; }
    }

    public void LoadProfileImages()
    {
        AvatarImage = LoadBitmap(_uiSettings.AvatarPath);
        BannerImage = LoadBitmap(_uiSettings.BannerPath);
        SidebarBgImage = LoadBitmap(_uiSettings.SidebarBackgroundPath);
        LockBgImage = LoadBitmap(_uiSettings.LockBackgroundPath);
    }

    private async Task PickProfileImageAsync(string name, Action<string> setPath)
    {
        if (PickImageAsync is null) return;
        var src = await PickImageAsync();
        if (string.IsNullOrWhiteSpace(src) || !System.IO.File.Exists(src)) return;
        try
        {
            System.IO.Directory.CreateDirectory(ProfileDir);
            var dest = System.IO.Path.Combine(ProfileDir, name + System.IO.Path.GetExtension(src));
            System.IO.File.Copy(src, dest, overwrite: true);
            setPath(dest);
            _uiSettings.Save();
            LoadProfileImages();
            StatusMessage = Loc.Instance["status.profileImageUpdated"];
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Loc.Instance["status.imageFailed"], ex.Message);
        }
    }

    [RelayCommand] private Task PickAvatar() => PickProfileImageAsync("avatar", p => _uiSettings.AvatarPath = p);
    [RelayCommand] private Task PickBanner() => PickProfileImageAsync("banner", p => _uiSettings.BannerPath = p);
    [RelayCommand] private Task PickSidebarBg() => PickProfileImageAsync("sidebar", p => _uiSettings.SidebarBackgroundPath = p);
    [RelayCommand] private Task PickLockBg() => PickProfileImageAsync("lockbg", p => _uiSettings.LockBackgroundPath = p);

    /// <summary>Revert the lock screen to the bundled default background.</summary>
    [RelayCommand]
    private void ClearLockBg()
    {
        _uiSettings.LockBackgroundPath = "";
        _uiSettings.Save();
        LockBgImage = null;
        LoadProfileImages();
    }

    [RelayCommand]
    private void ClearProfileImages()
    {
        _uiSettings.AvatarPath = _uiSettings.BannerPath = _uiSettings.SidebarBackgroundPath = "";
        _uiSettings.Save();
        LoadProfileImages();
    }

    // Password typed to verify a backup can actually be decrypted. Held only for the check, then cleared.
    [ObservableProperty] private string _backupVerifyPassword = string.Empty;

    /// <summary>
    /// Proves a chosen backup file is genuinely restorable — it decrypts with the given password and
    /// holds a valid recovery phrase — without ever revealing the seed. A backup you cannot restore is
    /// worthless, so this lets the user confirm it BEFORE they rely on it.
    /// </summary>
    [RelayCommand]
    private async Task VerifyBackupAsync()
    {
        BackupStatus = BackupError = string.Empty;
        if (PickFileAsync is null) return;

        var pw = BackupVerifyPassword ?? string.Empty;
        if (pw.Length == 0) { BackupError = Loc.Instance["backup.errPassword"]; return; }

        var path = await PickFileAsync(string.Empty, false, "json");
        if (string.IsNullOrWhiteSpace(path)) return;

        var result = await VaultBackup.VerifyAsync(path, pw);
        PlatformFiles.DiscardCopy(path);   // a phone hands over a copy; it is not kept
        BackupVerifyPassword = string.Empty; // don't keep the password around after the check

        if (!result.Ok) { BackupError = BackupMessage(result); return; }

        var extras = new List<string>();
        if (result.ExportedUtc is { } dt)
            extras.Add(string.Format(Loc.Instance["backup.made"], dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")));
        if (result.HasWatchAddresses) extras.Add(Loc.Instance["backup.hasWatch"]);
        if (result.HasExchanges) extras.Add(Loc.Instance["backup.hasKeys"]);
        if (result.OtherWallets > 0) extras.Add(string.Format(Loc.Instance["backup.moreWallets"], result.OtherWallets));
        var verdict = BackupMessage(result);
        BackupStatus = extras.Count > 0 ? $"{verdict} · {string.Join(" · ", extras)}" : verdict;
    }

    /// <summary>
    /// The backup verdict in the user’s language. The infrastructure layer reports *why* as an enum;
    /// only the UI knows about languages, so the mapping lives here. An unrecognised reason falls back
    /// to the layer’s own sentence rather than showing nothing (roadmap §8.2).
    /// </summary>
    private static string BackupMessage(VaultBackupVerification result) => result.Reason switch
    {
        VaultBackupReason.Verified => Loc.Instance["backup.verified"],
        VaultBackupReason.FileMissing => Loc.Instance["backup.fileMissing"],
        VaultBackupReason.NotABackup => Loc.Instance["backup.notABackup"],
        VaultBackupReason.NoVault => Loc.Instance["backup.noVault"],
        VaultBackupReason.WrongPassword => Loc.Instance["backup.wrongPassword"],
        VaultBackupReason.DamagedPhrase => Loc.Instance["backup.damagedPhrase"],
        VaultBackupReason.CorruptVault => Loc.Instance["backup.corruptVault"],
        _ => result.Message,
    };

    [RelayCommand]
    private async Task ExportBackupAsync()
    {
        BackupStatus = BackupError = string.Empty;
        if (PickFileAsync is null) return;

        var path = await PickFileAsync(VaultBackup.SuggestedFileName(), true, "json");
        if (string.IsNullOrWhiteSpace(path)) return;

        var (ok, message) = await VaultBackup.ExportAsync(path, registry: _registry);
        if (ok && FinishSaveAsync is not null)
        {
            try { await FinishSaveAsync(path); }
            catch (Exception ex) { (ok, message) = (false, ex.Message); }   // never "saved" when it was not
        }
        if (ok) BackupStatus = message; else BackupError = message;
    }

    [RelayCommand]
    private async Task RestoreBackupAsync()
    {
        BackupStatus = BackupError = string.Empty;
        if (PickFileAsync is null) return;

        var path = await PickFileAsync(string.Empty, false, "json");
        if (string.IsNullOrWhiteSpace(path)) return;

        var (ok, message) = await VaultBackup.RestoreAsync(path, registry: _registry);
        PlatformFiles.DiscardCopy(path);
        if (!ok) { BackupError = message; return; }

        // The vault on disk changed underneath us, so drop the unlocked session rather than
        // leaving the UI showing the previous wallet's accounts.
        LockVault();
        _vault = BuildActiveVault();   // the main wallet, whose password the message asks for
        HasVault = _vault.Exists;
        RefreshWalletList();
        OnPropertyChanged(nameof(ActiveWalletLabel));
        BackupStatus = message;
    }

    /// <summary>Points the QR/address at an account. Opens on the base receive address (#0); on the
    /// full-HD chains (BTC/LTC) the user can then rotate to a fresh address — safe now that the wallet
    /// discovers and spends across every issued index, so funds on #1+ are found and spendable.</summary>
    /// <summary>The networks a stablecoin can be received on in this wallet, and the account whose
    /// address it arrives at there (the same 0x address on every EVM network).</summary>
    private static readonly Dictionary<string, (string Network, string BaseSymbol)[]> TokenReceiveNetworks =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["USDT"] =
            [
                ("TRON", "TRX"), ("Ethereum", "ETH"), ("BSC", "ETH"), ("Polygon", "ETH"),
                ("Arbitrum One", "ETH"), ("Optimism", "ETH"), ("Avalanche", "ETH"), ("Solana", "SOL"), ("TON", "TON"),
            ],
            ["USDC"] =
            [
                ("Ethereum", "ETH"), ("BSC", "ETH"), ("Polygon", "ETH"), ("Arbitrum One", "ETH"),
                ("Optimism", "ETH"), ("Base", "ETH"), ("Avalanche", "ETH"), ("Solana", "SOL"),
            ],
        };

    /// <summary>Chips under a stablecoin on Receive: the network it should arrive on.</summary>
    public ObservableCollection<NetworkChip> ReceiveTokenNetworks { get; } = [];

    private void MarkActiveReceiveNetwork()
    {
        for (var i = 0; i < ReceiveTokenNetworks.Count; i++)
        {
            var chip = ReceiveTokenNetworks[i];
            var active = chip.Name == ReceiveTokenNetwork;
            if (chip.IsActive != active) ReceiveTokenNetworks[i] = chip with { IsActive = active };
        }
    }

    [ObservableProperty] private string _receiveTokenNetwork = string.Empty;

    public bool HasReceiveTokenNetworks => ReceiveTokenNetworks.Count > 0;

    /// <summary>Points Receive at the chosen network's address for the stablecoin on screen, and says
    /// that network by name — USDT sent over any other network does not arrive.</summary>
    [RelayCommand]
    private void SelectReceiveTokenNetwork(string? network)
    {
        var symbol = SelectedReceiveSymbol;
        if (network is null || !TokenReceiveNetworks.TryGetValue(symbol, out var options)) return;
        var option = options.FirstOrDefault(o => o.Network == network);
        if (option.Network is null) return;
        var baseAccount = Accounts.FirstOrDefault(a => a.Symbol == option.BaseSymbol && a.SupportStatus == "Ready"
                                                       && IsRealAddress(a.Address));
        if (baseAccount is null) return;
        ReceiveTokenNetwork = network;
        MarkActiveReceiveNetwork();
        SelectedReceiveAddress = baseAccount.Address;
        SelectedReceiveNetwork = string.Format(Loc.Instance["receive.onNetwork"], symbol, network);
        ReceiveQr = BuildQr(BuildReceivePayload(baseAccount.Address));
    }

    private bool SetReceiveTarget(WalletAccountViewModel? account)
    {
        if (account is null || !IsRealAddress(account.Address)) return false;
        ReceiveTokenNetworks.Clear();
        ReceiveTokenNetwork = string.Empty;
        if (TokenReceiveNetworks.TryGetValue(account.Symbol, out var tokenNetworks))
        {
            foreach (var (network, _) in tokenNetworks) ReceiveTokenNetworks.Add(new NetworkChip(network, false));
            ReceiveTokenNetwork = tokenNetworks.Any(n => n.Network.Equals(account.Chain, StringComparison.OrdinalIgnoreCase))
                ? tokenNetworks.First(n => n.Network.Equals(account.Chain, StringComparison.OrdinalIgnoreCase)).Network
                : tokenNetworks[0].Network;
            MarkActiveReceiveNetwork();
        }
        OnPropertyChanged(nameof(HasReceiveTokenNetworks));
        ReceiveAmount = string.Empty;     // a fresh target starts with no requested amount
        ReceiveFiatAmount = string.Empty; // ...and no carried-over USD entry from the previous asset
        ShowReceiveAdvanced = false;      // collapse developer detail on every new target
        SelectedReceiveAddress = account.Address;
        SelectedReceiveSymbol = account.Symbol;
        SelectedReceiveNetwork = $"{account.Symbol} · {account.NetworkLabel}";
        ReceiveQr = BuildQr(BuildReceivePayload(account.Address));

        // Rotation is only safe where the wallet both SCANS every address and SPENDS across them —
        // issuing an address the scan never walks is money the user watches arrive and can never move.
        // That is why this reads the scan list rather than naming chains: the two cannot drift apart.
        _receiveChain = ParseChain(account.Symbol);
        CanRotateReceive = UtxoScanChains.Contains(account.Symbol, StringComparer.OrdinalIgnoreCase)
                           && _receiveChain is not null && _unlockedMnemonic is not null && !IsWatchWallet;
        ReceivePathLabel = CanRotateReceive ? $"{account.Symbol} receive address #0" : string.Empty;
        RebuildReceiveHistory(account.Symbol);
        _receiveIndex = 0;
        QueueReuseCheck(account.Address, 0);
        return true;
    }

    /// <summary>The external HD index of the receive address currently on screen (0 = the default one).</summary>
    private uint _receiveIndex;

    /// <summary>
    /// Raises the address-reuse warning when the address on screen provably already has on-chain
    /// history (secure roadmap 3.3). Reusing a receive address lets any observer tie the two senders
    /// to the same wallet, so the user is told and pointed at "Generate new address".
    ///
    /// Only runs where a fresh address can actually be offered (BTC/LTC) — warning without a remedy
    /// is noise. Fail-closed on *silence*, not on doubt: an unreachable explorer leaves the banner
    /// off and simply reports nothing, and it never claims an address is fresh without evidence.
    /// </summary>
    private void QueueReuseCheck(string address, uint index)
    {
        _reuseCheckCts?.Cancel();
        _reuseCheckCts = null;
        ReceiveAddressReused = false;
        ReceiveAddressCheckPending = false;

        if (!CanRotateReceive || string.IsNullOrWhiteSpace(address)) return;

        var cts = new CancellationTokenSource();
        _reuseCheckCts = cts;
        var symbol = SelectedReceiveSymbol;
        var dataKey = OpenDataKey;
        uint? floor = null;
        try { floor = _addrIndex.GetState(dataKey, symbol).LastSeenUsedExternalIndex; } catch { }
        ReceiveAddressCheckPending = true;

        _ = Task.Run(async () =>
        {
            AddressUseState verdict;
            try
            {
                verdict = await _reuseInspector.InspectAsync(
                    UtxoExplorerFor(symbol), address, index, floor, cts.Token);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { return; }
            catch { verdict = AddressUseState.Unknown; }

            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                // A newer address may have been shown while this check was in flight — ignore a
                // stale verdict rather than warning about an address that is no longer on screen.
                if (cts.IsCancellationRequested || !string.Equals(SelectedReceiveAddress, address, StringComparison.Ordinal))
                    return;
                ReceiveAddressCheckPending = false;
                ReceiveAddressReused = verdict == AddressUseState.Used;
            });
        });
    }

    [RelayCommand]
    private void ToggleReceiveAdvanced() => ShowReceiveAdvanced = !ShowReceiveAdvanced;

    // Notify the token-warning and requested-amount gates whenever the receive asset changes.
    partial void OnSelectedReceiveSymbolChanged(string value)
    {
        OnPropertyChanged(nameof(IsTokenReceive));
        OnPropertyChanged(nameof(CanRequestAmount));
        ReceiveFiatAmount = string.Empty; // a different asset means a different price; don't carry the old USD over
        NotifyReceiveFiat();
    }

    // Re-render the QR the moment the requested amount changes so what's on screen always matches the field.
    partial void OnReceiveAmountChanged(string value)
    {
        if (!string.IsNullOrEmpty(SelectedReceiveAddress))
            ReceiveQr = BuildQr(BuildReceivePayload(SelectedReceiveAddress));
        OnPropertyChanged(nameof(ReceiveAmountFiat));
    }

    // --- Fiat quick-entry on Receive: the mirror of the Send screen's USD field. Type a USD amount and
    // the coin amount fills in, which is what actually goes into the BIP21 payment URI. The coin field
    // stays the single value encoded in the QR — this only writes into it, so a scan can never carry a
    // fiat number the sender's wallet would misread. ---
    [ObservableProperty] private string _receiveFiatAmount = string.Empty;

    /// <summary>USD price of one unit of the asset being received, or 0 when unknown.</summary>
    private decimal PriceForReceive()
    {
        var sym = SelectedReceiveSymbol;
        if (string.IsNullOrEmpty(sym)) return 0m;
        if (sym is "USDT" or "USDC") return 1m;
        return _priceUsd.TryGetValue(sym, out var p) && p.Usd > 0 ? p.Usd : 0m;
    }

    /// <summary>Offer the USD field only on the chains that can carry a requested amount at all, and only
    /// once a price exists to convert with — otherwise typing in it would silently do nothing.</summary>
    public bool ReceiveFiatAvailable => CanRequestAmount && PriceForReceive() > 0m;

    /// <summary>"= 0.00063 BTC" under the fiat field: the coin amount the typed figure converts to.</summary>
    public string ReceiveFiatCoinEquiv
    {
        get
        {
            var coin = FiatConvert.FiatToCoinAmount(ReceiveFiatAmount, PriceForReceive() * Fx.Rate);
            return coin.Length == 0 ? string.Empty : $"= {coin} {SelectedReceiveSymbol}";
        }
    }

    /// <summary>"≈ ¥298,40" under the coin field, so a requested amount typed in coin is also readable in
    /// the currency on screen (it said "$" whatever that was).</summary>
    public string ReceiveAmountFiat
    {
        get
        {
            var fiat = FiatConvert.CoinToFiatText(ReceiveAmount, PriceForReceive() * Fx.Rate);
            if (fiat.Length == 0) return string.Empty;
            var value = decimal.Parse(fiat, CultureInfo.InvariantCulture);
            return $"≈ {Fx.Symbol}{value.ToString(value >= 0.01m ? "N2" : "0.########", Fx.Culture)}";
        }
    }

    partial void OnReceiveFiatAmountChanged(string value)
    {
        // Fiat only fills the coin field; an empty/invalid fiat value leaves the requested amount untouched,
        // so it can never silently wipe an amount the user typed directly in coin.
        var coin = FiatConvert.FiatToCoinAmount(value, PriceForReceive() * Fx.Rate);
        if (coin.Length > 0) ReceiveAmount = coin;
        OnPropertyChanged(nameof(ReceiveFiatCoinEquiv));
    }

    private void NotifyReceiveFiat()
    {
        OnPropertyChanged(nameof(ReceiveFiatAvailable));
        OnPropertyChanged(nameof(ReceiveFiatCoinEquiv));
        OnPropertyChanged(nameof(ReceiveAmountFiat));
    }

    /// <summary>The Send and Receive fiat helpers re-read in a newly shown currency.</summary>
    private void NotifyFiatEntry()
    {
        OnPropertyChanged(nameof(SendFiatPlaceholder));
        NotifySendAmountUnit();
        OnPropertyChanged(nameof(ReceiveFiatPlaceholder));
        OnPropertyChanged(nameof(SendAmountFiat));
        OnPropertyChanged(nameof(SendFiatCoinEquiv));
        NotifyReceiveFiat();
    }

    /// <summary>Encodes the receive target as a wallet payment URI. With a valid requested amount on a
    /// BIP21 chain (BTC/LTC/DOGE/BCH) it returns e.g. <c>bitcoin:addr?amount=0.5</c>; otherwise the plain
    /// address, so a scan can never carry a malformed or wrong-scheme payload.</summary>
    private string BuildReceivePayload(string address)
    {
        if (!CanRequestAmount || string.IsNullOrWhiteSpace(ReceiveAmount)) return address;

        if (!AmountInput.TryParsePositive(ReceiveAmount, out var amount)) return address;

        var amountStr = amount.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture);

        // BCH's CashAddr already carries the "bitcoincash:" scheme, so its payment URI is the address
        // itself plus the amount — prepending a scheme again would double the prefix.
        if (SelectedReceiveSymbol == "BCH")
            return address.Contains(':')
                ? $"{address}?amount={amountStr}"
                : $"bitcoincash:{address}?amount={amountStr}";

        var scheme = SelectedReceiveSymbol switch
        {
            "BTC" => "bitcoin",
            "LTC" => "litecoin",
            "DOGE" => "dogecoin",
            _ => null,
        };
        if (scheme is null) return address;

        return $"{scheme}:{address}?amount={amountStr}";
    }

    /// <summary>Lists the receive addresses already handed out (index 0..last issued), so the user can
    /// see and re-copy a past address. Re-derived from the seed; the indices come from durable state.</summary>
    private void RebuildReceiveHistory(string symbol)
    {
        ReceiveHistory.Clear();
        if (!CanRotateReceive || _receiveChain is null || _unlockedMnemonic is null) return;

        var dataKey = OpenDataKey;
        var lastIssued = _addrIndex.GetState(dataKey, symbol).LastIssuedExternalIndex ?? 0;

        // What each address holds, from the last COMPLETE scan only: a partial one would present a
        // floor as a fact, so without a complete scan the row says it has not been checked.
        var scan = _utxoScans.TryGetValue(symbol, out var s) && s is { Partial: false } ? s : null;

        for (uint i = 0; i <= lastIssued; i++)
        {
            var address = _deriver.DeriveBitcoinLikeAt(_unlockedMnemonic!, _receiveChain.Value, 0, i).Address;
            string status;
            if (scan is null)
            {
                status = Loc.Instance["receive.prevUnchecked"];
            }
            else
            {
                var sat = scan.Utxos.Where(u => u.Address == address).Sum(u => u.ValueSat);
                status = sat > 0
                    ? string.Format(Loc.Instance["receive.prevHolds"], $"{Fmt(sat / 100_000_000m)} {symbol}")
                    : Loc.Instance["receive.prevEmpty"];
            }

            ReceiveHistory.Add(new ReceiveHistoryRow(address, status));
        }

        OnPropertyChanged(nameof(HasReceiveHistory));
    }

    /// <summary>
    /// Hands out a fresh receive address by reserving the next external HD index. The index is
    /// persisted BEFORE the address is shown and reserving throws on write failure, so a crash can
    /// never lose an address the user has already published. Bumping the issued index also raises the
    /// discovery scan floor, so funds received here are found and spendable.
    /// </summary>
    [RelayCommand]
    private void NewReceiveAddress()
    {
        if (!CanRotateReceive || _receiveChain is null || _unlockedMnemonic is null) return;

        var symbol = SelectedReceiveSymbol;
        var dataKey = OpenDataKey;
        try
        {
            var index = _addrIndex.ReserveNextExternalIndex(dataKey, symbol);
            var addr = _deriver.DeriveBitcoinLikeAt(_unlockedMnemonic!, _receiveChain.Value, 0, index).Address;
            SelectedReceiveAddress = addr;
            ReceiveQr = BuildQr(BuildReceivePayload(addr));
            ReceivePathLabel = $"{symbol} receive address #{index}";
            // Reserved a moment ago and shown to nobody yet: there is nothing on it.
            if (ReceiveHistory.All(r => r.Address != addr))
                ReceiveHistory.Add(new ReceiveHistoryRow(addr, Loc.Instance["receive.prevEmpty"]));
            OnPropertyChanged(nameof(HasReceiveHistory));
            _receiveIndex = index;
            QueueReuseCheck(addr, index);
            ShowToast(Loc.Instance["receive.newAddr"], isError: false);
        }
        catch
        {
            // Fail-closed: if the new index could not be persisted, do NOT show an address we might forget.
            ShowToast(Loc.Instance["receive.newAddrFail"], isError: true);
        }
    }

    /// <summary>
    /// Connects an exchange with READ-ONLY API keys. The keys are verified against the exchange
    /// before being stored, so a bad key fails here rather than silently showing an empty balance.
    /// </summary>
    [RelayCommand]
    private async Task ConnectExchangeAsync()
    {
        ExchangeError = string.Empty;
        ExchangeStatus = string.Empty;

        if (_unlockedMnemonic is null)
        {
            ExchangeError = "Unlock the vault first.";
            return;
        }

        if (string.IsNullOrWhiteSpace(ExchangeApiKey))
        {
            ExchangeError = ExchangeNeedsSecret
                ? "Enter both the API key and the API secret."
                : "Enter the CryptoBot API token.";
            return;
        }

        if (ExchangeNeedsSecret && string.IsNullOrWhiteSpace(ExchangeApiSecret))
        {
            ExchangeError = "Enter the API secret.";
            return;
        }

        if (ExchangeNeedsPassphrase && string.IsNullOrWhiteSpace(ExchangePassphrase))
        {
            ExchangeError = "OKX also needs the API passphrase you chose when creating the key.";
            return;
        }

        await RunBusyAsync(async () =>
        {
            ExchangeStatus = $"Checking the {ExchangeName} key…";
            var result = await ExchangeConnectors.FetchBalancesAsync(
                ExchangeName, ExchangeApiKey.Trim(), ExchangeApiSecret.Trim(),
                string.IsNullOrWhiteSpace(ExchangePassphrase) ? null : ExchangePassphrase.Trim());

            if (!result.Ok)
            {
                ExchangeError = result.Error ?? "Could not reach the exchange.";
                ExchangeStatus = string.Empty;
                return;
            }

            var credential = new ExchangeCredential(
                ExchangeName,
                string.IsNullOrWhiteSpace(ExchangeLabel) ? ExchangeName : ExchangeLabel.Trim(),
                ExchangeApiKey.Trim(),
                ExchangeApiSecret.Trim(),
                string.IsNullOrWhiteSpace(ExchangePassphrase) ? null : ExchangePassphrase.Trim());

            Exchanges.Add(credential);
            await _exchangeStore.SaveAsync(Exchanges, _unlockedMnemonic!);

            // Don't keep the secret sitting in the form after it's been stored encrypted.
            ExchangeApiKey = string.Empty;
            ExchangeApiSecret = string.Empty;
            ExchangePassphrase = string.Empty;
            ExchangeLabel = string.Empty;

            ExchangeStatus = $"Connected · {result.Assets.Count} assets found";
            PushActivity("Connected", ExchangeName, "exchange", $"{result.Assets.Count} assets · read-only", "now");
            await RefreshLiveDataAsync();
        });
    }

    [RelayCommand]
    private async Task RemoveExchangeAsync(ExchangeCredential? credential)
    {
        if (credential is null || _unlockedMnemonic is null) return;
        Exchanges.Remove(credential);
        await _exchangeStore.SaveAsync(Exchanges, _unlockedMnemonic);

        // Drop its rows immediately so the total doesn't keep counting a removed account.
        foreach (var row in Accounts.Where(a => a.SupportStatus == "Exchange" &&
                                                a.Address == credential.Label).ToList())
        {
            Accounts.Remove(row);
        }

        RefreshHoldings();
        RecalcBalance();
        ExchangeStatus = "Exchange disconnected";
    }

    /// <summary>Guesses a chain from an address's shape, so a pasted watch address is tracked on the
    /// right network even if the dropdown was left elsewhere. Returns null when it's ambiguous.</summary>
    private static string? DetectChain(string a)
    {
        if (a.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && a.Length == 42) return "ETH";
        if (a.StartsWith("bc1", StringComparison.OrdinalIgnoreCase)) return "BTC";
        if (a.StartsWith("ltc1", StringComparison.OrdinalIgnoreCase) || a.StartsWith("M", StringComparison.Ordinal)) return "LTC";
        if (a.StartsWith("addr1", StringComparison.OrdinalIgnoreCase)) return "ADA";
        if (a.StartsWith('T') && a.Length == 34) return "TRX";
        if (a.Length == 48 && (a.StartsWith("UQ") || a.StartsWith("EQ") || a.StartsWith("kQ") || a.StartsWith("0Q"))) return "TON";
        if ((a.StartsWith('4') || a.StartsWith('8')) && a.Length is 95 or 106) return "XMR";
        if (a.StartsWith('D') && a.Length == 35 && Umbrella.Wallet.Core.Chains.DecredAddress.IsValid(a)) return "DCR";
        if (a.StartsWith('D') && a.Length == 34) return "DOGE";
        if (a.StartsWith("bitcoincash:", StringComparison.OrdinalIgnoreCase)) return "BCH";
        if (a.StartsWith("t1", StringComparison.Ordinal) && a.Length == 35) return "ZEC"; // Zcash transparent
        // XRP classic address: the checksum makes an 'r…' string unambiguous, so no length guessing.
        if (a.StartsWith('r') && Umbrella.Wallet.Core.Chains.XrpAddress.IsValid(a)) return "XRP";
        if (a.StartsWith('G') && Umbrella.Wallet.Core.Chains.StellarKeys.IsValidAccountId(a)) return "XLM";
        if (a.StartsWith("cosmos1", StringComparison.OrdinalIgnoreCase) && Umbrella.Wallet.Core.Chains.CosmosHub.IsValidAddress(a)) return "ATOM";
        if (a.StartsWith('1') && a.Length is 47 or 48 && Umbrella.Wallet.Core.Polkadot.Ss58.IsPolkadotAddress(a)) return "DOT";
        if (Umbrella.Wallet.Core.Chains.NanoAccounts.IsValid(a)) return "XNO";   // nano_… / xrb_…, checksummed
        if ((a.StartsWith('1') || a.StartsWith('3')) && a.Length is >= 26 and <= 35) return "BTC";
        return null; // Solana / other base58 is ambiguous — keep the selected network
    }

    [RelayCommand]
    private async Task AddWatchAddressAsync()
    {
        var address = WatchAddress.Trim();
        // Auto-detect from the address itself (a T… address is TRON, bc1… is BTC, 0x… is EVM, …),
        // falling back to the dropdown only when the shape is ambiguous.
        var chain = DetectChain(address) ?? WatchChain.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(address) || address.Length < 10)
        {
            StatusMessage = Loc.Instance["status.pasteValidAddress"];
            return;
        }

        if (WatchAddresses.Any(w => w.Address.Equals(address, StringComparison.OrdinalIgnoreCase)))
        {
            StatusMessage = Loc.Instance["status.addressAlreadyLinked"];
            return;
        }

        // The list belongs to the open wallet and is sealed with its key: there is none while locked.
        if (_dataKey is null)
        {
            StatusMessage = Loc.Instance["send.errUnlock"];
            return;
        }

        var label = string.IsNullOrWhiteSpace(WatchLabel) ? Shorten(address) : WatchLabel.Trim();
        WatchAddresses.Add(new WatchAddress(chain, address, WatchLabel.Trim()));
        await SaveWatchAddressesAsync();
        WatchAddress = string.Empty;
        WatchLabel = string.Empty;
        StatusMessage = string.Format(Loc.Instance["status.linkedWatch"], chain);
        PushActivity("Connected", chain, "watch-only", label, "now");
        if (IsUnlocked) await RefreshLiveDataAsync();
    }

    [RelayCommand]
    private async Task RemoveWatchAddressAsync(WatchAddress? row)
    {
        if (row is null) return;
        WatchAddresses.Remove(row);
        await SaveWatchAddressesAsync();
        var match = Accounts.FirstOrDefault(a => a.Address.Equals(row.Address, StringComparison.OrdinalIgnoreCase));
        if (match is not null) Accounts.Remove(match);
        RefreshHoldings();
        RecalcBalance();
        StatusMessage = Loc.Instance["status.watchRemoved"];
    }

    // True when the unlocked wallet is a TON-native mnemonic (Telegram Wallet / Tonkeeper) rather than
    // a BIP39 seed — it derives ONLY a TON address, not the multi-chain BIP39 set.
    private bool _isTonWallet;

    // True when the unlocked wallet is Monero's own 25-word seed — it holds ONLY that Monero account.
    private bool _isMoneroWallet;

    /// <summary>
    /// Reads the phrase on the import and forgot-password screens: BIP39, a TON mnemonic, or Monero's
    /// 25-word seed. The error names what to fix — a Monero seed whose words are all right but whose
    /// checksum is not has a typo, which "invalid phrase" would never tell anybody.
    /// </summary>
    private bool TryNormalizeImport(out string normalized, out string error)
    {
        normalized = string.Empty;
        error = string.Empty;
        var bip39 = _mnemonics.Validate(ImportPhrase);
        if (bip39.IsValid && bip39.NormalizedMnemonic is not null)
        {
            normalized = bip39.NormalizedMnemonic;
            return true;
        }
        if (TonMnemonic.IsTonMnemonic(ImportPhrase))
        {
            normalized = TonMnemonic.Normalize(ImportPhrase);
            return true;
        }
        if (MoneroMnemonic.TryDecode(ImportPhrase, out var monero, out var problem))
        {
            normalized = monero!.Normalized;
            return true;
        }

        error = problem switch
        {
            MoneroSeedProblem.Checksum => Loc.Instance["import.xmrChecksum"],
            _ => bip39.Error ?? "Recovery phrase is invalid",
        };
        return false;
    }

    private void SetUnlocked(string mnemonic, string passphrase = "")
    {
        var timings = UnlockTimings.Continue();
        _unlockedMnemonic = mnemonic;
        LoadWatchSpec(mnemonic);   // a watch-only wallet's secret is a key to its description (H.5)
        LoadExplorerKey(mnemonic); // the user's own explorer key, if this wallet saved one (N.15)
        timings.Mark("sealed-files");
        // Push the BIP39 passphrase onto the shared deriver BEFORE any derivation, so accounts,
        // balance scans and signing all target the same (possibly hidden) wallet.
        _unlockedPassphrase = passphrase ?? "";
        _deriver.ActivePassphrase = _unlockedPassphrase;
        _dataKey = WalletDataKey.For(ActiveWalletCacheKey, mnemonic, _unlockedPassphrase);
        _otherWalletBalances.Clear();
        var isBip39 = _mnemonics.Validate(mnemonic).IsValid;
        _isTonWallet = !isBip39 && TonMnemonic.IsTonMnemonic(mnemonic);
        _isMoneroWallet = !isBip39 && !_isTonWallet && MoneroMnemonic.IsMoneroMnemonic(mnemonic);
        timings.Mark("phrase-kind");
        IsUnlocked = true;
        RefreshWalletList(); // reflect which wallet is now active in the switcher
        timings.Mark("unlocked-view");
        // Exchange keys are encrypted with a key derived from the seed, so they can only be
        // read once the wallet is unlocked.
        _ = LoadExchangesAsync(mnemonic);
        DeriveAccounts(mnemonic);
        timings.Mark("derive-accounts");
        _accountsWalletKey = ActiveWalletCacheKey;   // these rows are this wallet's from here on
        if (!IsWatchWallet) LoadFoundAccounts(); // money this phrase holds at other wallets' paths, from its last scan
        timings.Mark("found-accounts");
        OnPropertyChanged(nameof(SignMsgAddress)); // the Ethereum address the sign-message tool uses
        SignMsgSignature = string.Empty;
        SignMsgInput = string.Empty;
        RestoreCachedBalances(); // show last-known totals instantly; the live refresh corrects them
        timings.Mark("cached-balances");
        SelectFirstReceive();
        timings.Mark("receive-target");
        LoadActivity(); // restore the saved history before logging this unlock on top
        LoadAddressBook(); // saved Send destinations for this device
        timings.Mark("activity-and-contacts");
        _ = LoadWatchAddressesAsync(); // the addresses this wallet watches
        ResumeSwapTracking(); // a swap paid before the wallet was closed is followed to its end
        PushActivity("Security", "Vault", "unlocked", "this device", "now");
        timings.Mark("swaps-and-log");
        _onChainRows.Clear();
        _history = new OnChainHistoryClient();
        HistorySynced = false; // this wallet's history hasn't been pulled yet → show "loading", not "empty"
        if (!_isTonWallet && !_isMoneroWallet) _ = LoadOnChainHistoryAsync(); // real on-chain history across the user's addresses
        else _ = LoadTxNotesAsync();   // no history read to bring them in: this wallet's notes, for its own rows
        timings.Mark("history-started");
        timings.Finish();
    }

    private void SelectFirstReceive()
    {
        // A Monero-only wallet's single account reads "Receive only" until its service has synced, and it
        // is still the address to receive on.
        var first = Accounts.FirstOrDefault(a => a.SupportStatus == "Ready" && IsRealAddress(a.Address))
                    ?? (_isMoneroWallet || IsWatchWallet ? Accounts.FirstOrDefault(a => IsRealAddress(a.Address)) : null);
        if (first is not null) SetReceiveTarget(first);
    }

    private void DeriveAccounts(string mnemonic)
    {
        Accounts.Clear();
        _evmSideReadOk.Clear();   // another wallet's reads say nothing about this one

        if (IsWatchWallet)
        {
            DeriveWatchAccounts();
            return;
        }

        // A TON-native wallet (imported from Telegram Wallet / Tonkeeper) derives only its TON address.
        if (_isTonWallet)
        {
            var (address, _) = TonMnemonic.DeriveWallet(mnemonic);
            Accounts.Add(new WalletAccountViewModel(
                "TON", "Gram (Toncoin)", "Ready", address, "TON mnemonic · wallet v4R2",
                0, 0, "The Open Network", 0));
            ShortAddress = Shorten(address);
            WalletLabel = ActiveWalletLabel;
            RefreshHoldings();
            RecalcBalance();
            return;
        }

        // A Monero seed (GUI / Feather / Cake / MyMonero, any language) holds exactly one Monero account.
        // Its balance comes from the Monero service, like every XMR balance here — until then it reads as
        // receive-only rather than claiming a zero.
        if (_isMoneroWallet)
        {
            var seed = MoneroMnemonic.Decode(mnemonic);
            Accounts.Add(new WalletAccountViewModel(
                "XMR", "Monero", "Receive only", seed.Wallet.Address,
                string.Format(Loc.Instance["import.xmrScheme"], seed.Language),
                0, 0, "Monero", 0));
            ShortAddress = Shorten(seed.Wallet.Address);
            WalletLabel = ActiveWalletLabel;
            RefreshHoldings();
            RecalcBalance();
            return;
        }

        // Every chain's address at once. Each derivation stretches the phrase into its seed again
        // (PBKDF2, 2048 rounds) and walks its own path; one after another they took a quarter of a
        // second of the unlock, side by side a fraction of that. The rows are still added in catalog order.
        var chains = ChainCatalog.All.Where(c => IsWalletCoinEnabled(c.Symbol)).ToList();
        var derived = new ReceiveAddress?[chains.Count];
        var failed = new Exception?[chains.Count];
        Parallel.For(0, chains.Count, i =>
        {
            if (!ChainCatalog.HasRealAddress(chains[i].Id)) return;
            try { derived[i] = _deriver.DeriveReceiveAddress(mnemonic, chains[i].Id); }
            catch (Exception ex) { failed[i] = ex; }
        });

        for (var i = 0; i < chains.Count; i++)
        {
            var chain = chains[i];
            if (!ChainCatalog.HasRealAddress(chain.Id))
            {
                Accounts.Add(new WalletAccountViewModel(
                    chain.Symbol, chain.Name, "Planned",
                    "Adapter pending — no fake address",
                    chain.DerivationScheme ?? "Pending",
                    0, 0, chain.Name, 0));
                continue;
            }

            // Hidden wallet (a passphrase is active) on a chain whose scheme can't honour it
            // (Cardano/Icarus): omit the account entirely rather than show the base wallet's address.
            if (failed[i] is PassphraseUnsupportedException) continue;
            if (failed[i] is { } error) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            var account = derived[i]!;
            // "Ready" means the wallet can both receive AND send. A chain with a real address but no
            // send path (Dogecoin) or no public balance sync (Monero) is shown as "Receive only" so it
            // never looks spendable — the send picker only offers "Ready" accounts (roadmap §5.1).
            var status = (chain.Support == ChainSupportLevel.ReceiveOnly || !chain.CanSend)
                ? "Receive only"
                : "Ready";
            Accounts.Add(new WalletAccountViewModel(
                chain.Symbol, chain.Name, status,
                account.Address, account.DerivationPath,
                0, 0, chain.Name, 0));
        }

        var primary = Accounts.FirstOrDefault(a => a.SupportStatus == "Ready");
        if (primary is not null)
        {
            ShortAddress = Shorten(primary.Address);
            WalletLabel = ActiveWalletLabel;
        }

        RefreshHoldings();
        RecalcBalance();
    }

    private void ResetAddresses()
    {
        _accountsWalletKey = null;   // placeholders belong to no wallet
        Accounts.Clear();
        _evmSideReadOk.Clear();
        foreach (var chain in ChainCatalog.All)
        {
            Accounts.Add(MakeLockedAccount(chain));
        }

        ShortAddress = "—";
        RefreshHoldings();
    }

    private static WalletAccountViewModel MakeLockedAccount(ChainInfo chain) =>
        new(chain.Symbol, chain.Name,
            chain.Support switch
            {
                ChainSupportLevel.Supported => "Ready",
                ChainSupportLevel.ReceiveOnly => "Receive only",
                _ => "Planned",
            },
            "Unlock wallet to derive address",
            chain.DerivationScheme ?? "Desktop adapter pending",
            0, 0, chain.Name, 0);

    /// <summary>How many coins at a confirmed zero are folded away (see <see cref="RefreshHoldings"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEmptyHoldings), nameof(EmptyHoldingsToggleText))]
    private int _emptyHoldingsCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyHoldingsToggleText))]
    private bool _showEmptyHoldings;

    public bool HasEmptyHoldings => EmptyHoldingsCount > 0;

    public string EmptyHoldingsToggleText => ShowEmptyHoldings
        ? Loc.Instance["home.hideEmpty"]
        : string.Format(Loc.Instance["home.showEmpty"], EmptyHoldingsCount);

    [RelayCommand]
    private void ToggleEmptyHoldings()
    {
        ShowEmptyHoldings = !ShowEmptyHoldings;
        RefreshHoldings();
    }

    /// <summary>
    /// One row per coin, whatever networks it sits on: USDT on TRON, Ethereum and Polygon is one "Tether"
    /// row with the total, the networks named under it; ETH on Ethereum and on the rollups is one ETH row.
    /// Only this wallet's own accounts are combined — a watched address, an exchange balance or a
    /// suspected airdrop keeps its own row — and the asset page lists each network separately.
    /// </summary>
    public static List<HoldingRowViewModel> AggregateAcrossNetworks(List<HoldingRowViewModel> rows)
    {
        static bool Own(HoldingRowViewModel h) => h.SupportStatus is "Ready" or "Receive only";
        var result = new List<HoldingRowViewModel>();
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (!Own(row)) { result.Add(row); continue; }
            if (!done.Add(row.Symbol)) continue;
            var group = rows.Where(h => Own(h) && h.Symbol.Equals(row.Symbol, StringComparison.OrdinalIgnoreCase)).ToList();
            if (group.Count == 1)
            {
                // A token or a coin on a rollup named "Tether USD · TRC20" / "ETH · zkSync Era": the coin's
                // name, with the network under it like every other row — the network is where it sits,
                // not part of what it is.
                var parts = row.Name.Split(" · ");
                if (parts.Length > 1)
                {
                    var single = parts[0].Equals(row.Symbol, StringComparison.OrdinalIgnoreCase)
                        ? ChainCatalog.All.FirstOrDefault(c => c.Symbol == row.Symbol)?.Name ?? parts[0]
                        : parts[0];
                    result.Add(row with { Name = single, Networks = row.Chain });
                }
                else
                {
                    result.Add(row);
                }
                continue;
            }

            var state = group.Any(h => h.Balance == BalanceRead.Unknown) ? BalanceRead.Unknown
                : group.Any(h => h.Balance == BalanceRead.Cached) ? BalanceRead.Cached : BalanceRead.Live;
            var networks = string.Join(" · ", group.Select(h => h.Chain).Distinct(StringComparer.OrdinalIgnoreCase));
            var name = row.Name.Split(" · ")[0];
            if (name.Equals(row.Symbol, StringComparison.OrdinalIgnoreCase))
                name = ChainCatalog.All.FirstOrDefault(c => c.Symbol == row.Symbol)?.Name ?? name;
            result.Add(new HoldingRowViewModel(
                row.Symbol, name, row.Chain, row.Price,
                group.Sum(h => h.Amount), group.Sum(h => h.Value), row.Change24h, row.Address, row.SupportStatus,
                state, group.Select(h => h.UnreadNote).FirstOrDefault(n => n.Length > 0) ?? string.Empty)
            {
                Networks = networks,
                LastReadAt = OldestRead(group),
            });
        }

        return result;
    }

    /// <summary>The oldest reading among a merged coin's stale networks; unknown if any of them has none.</summary>
    private static DateTimeOffset? OldestRead(IEnumerable<HoldingRowViewModel> rows)
    {
        var stale = rows.Where(r => r.IsBalanceStale).ToList();
        return stale.Any(r => r.LastReadAt is null) ? null : stale.Min(r => r.LastReadAt);
    }

    /// <summary>Rebuilds Holdings and every list derived from it, one caller at a time.
    ///
    /// In the app every caller is on the UI thread and the lock is never contended. Without a UI
    /// thread (the test suite) a balance read finishing in the background and a wallet switch could
    /// rebuild the same lists at once, and ObservableCollection.Clear threw mid-way. One rebuild at a
    /// time keeps the lists whole whoever calls.</summary>
    private void RefreshHoldings()
    {
        lock (_holdingsGate) UiWork.Time("holdings", RefreshHoldingsCore);
    }

    private readonly object _holdingsGate = new();

    private void RefreshHoldingsCore()
    {
        Holdings.Clear();
        var rows = Accounts.Where(a => a.SupportStatus is "Ready" or "Watch" or "Exchange" or "Receive only");

        if (!string.Equals(ChainFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            rows = rows.Where(a =>
                a.Chain.Contains(ChainFilter, StringComparison.OrdinalIgnoreCase) ||
                a.Name.Contains(ChainFilter, StringComparison.OrdinalIgnoreCase) ||
                a.Symbol.Contains(ChainFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            rows = rows.Where(a =>
                a.Symbol.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase) ||
                a.Name.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase) ||
                a.Address.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase));
        }

        // Unsolicited airdrop tokens are folded away, never removed — the count stays on screen and one
        // click brings them back, because a wallet must not decide on its own that something you hold
        // does not exist.
        //
        // Counted AFTER the chain and search filters, on the same rows the list is about to show: a
        // count taken from every account would claim "3 hidden" while looking at a Bitcoin-only view
        // that never contained those TRC-20 tokens in the first place.
        var visible = rows.ToList();
        SpamTokenCount = visible.Count(a => a.IsSuspectedSpam);
        if (!ShowSpamTokens) visible = visible.Where(a => !a.IsSuspectedSpam).ToList();

        // Coins at a confirmed zero fold behind one button once anything is held, so the list is the
        // money first. A balance nobody could read stays in view — it may well not be zero (P0.6) — and
        // a search or network filter shows everything it matches.
        var filtering = !string.IsNullOrWhiteSpace(SearchQuery) ||
                        !string.Equals(ChainFilter, "All", StringComparison.OrdinalIgnoreCase);
        static bool IsEmpty(WalletAccountViewModel a) => a.Amount <= 0 && a.Balance != BalanceRead.Unknown;
        var anyHeld = visible.Any(a => !IsEmpty(a));
        EmptyHoldingsCount = !filtering && anyHeld ? visible.Count(IsEmpty) : 0;
        if (EmptyHoldingsCount > 0 && !ShowEmptyHoldings) visible = visible.Where(a => !IsEmpty(a)).ToList();

        // An unread balance contributes no value to the total — a row whose amount nobody could
        // confirm must not be priced as if it were zero, nor as if it were known (P0.6).
        var built = visible.Select(a => new HoldingRowViewModel(
            a.Symbol, a.Name, a.Chain, a.Price, a.Amount,
            a.Balance == BalanceRead.Unknown ? 0 : a.Price * a.Amount,
            a.Change24h, a.Address, a.SupportStatus, a.Balance, a.UnreadNote)
        {
            // Only a stale figure carries its time: a current one is not made to look changed every read.
            LastReadAt = a.IsBalanceStale ? a.LastReadAt : null,
        });
        built = AggregateAcrossNetworks(built.ToList());

        var sparks = Market.Where(m => m.HasSpark)
            .GroupBy(m => m.Symbol, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Spark, StringComparer.OrdinalIgnoreCase);
        foreach (var h in HoldingsSorter.Order(built, HoldingsSort))
            Holdings.Add(sparks.TryGetValue(h.Symbol, out var spark) ? h with { Spark = spark } : h);
        ApplyMarketHoldings();
        OnPropertyChanged(nameof(SwapFromBalanceLabel));   // the Swap screen's "balance" line
        OnPropertyChanged(nameof(SwapWalletLabel));

        // A token that arrived becomes sendable; one spent to zero drops off (roadmap N.1).
        RebuildSendableAssets();

        RebuildStaking(); // keep the staking list driven by what the user actually holds
        RebuildConnectRows(); // Connect's watched addresses and exchanges, with what they hold now
        NotifyHomeLists();    // the phone's home: four assets, four market tiles, the 24h line
        SchedulePortfolioChart(); // redraw the balance chart when what is held changes
    }

    /// <summary>How many shown assets have no balance reading at all right now.</summary>
    [ObservableProperty] private int _unreadableAssetCount;

    /// <summary>True when the portfolio total is missing at least one asset the wallet could not read.</summary>
    public bool IsTotalIncomplete => UnreadableAssetCount > 0;

    /// <summary>"3 assets could not be read — this total is incomplete", in the user's language.</summary>
    public string TotalIncompleteLabel =>
        UnreadableAssetCount > 0
            ? string.Format(Loc.Instance["balance.incomplete"], UnreadableAssetCount)
            : string.Empty;

    partial void OnUnreadableAssetCountChanged(int value)
    {
        OnPropertyChanged(nameof(IsTotalIncomplete));
        OnPropertyChanged(nameof(TotalIncompleteLabel));
    }

    /// <summary>The total as it is on screen right now (NaN before the first one).</summary>
    private double _shownTotal = double.NaN;

    private Avalonia.Threading.DispatcherTimer? _totalCountUp;

    /// <summary>
    /// Puts <paramref name="target"/> in the hero, counting up (or down) from the figure already there
    /// over about two thirds of a second — the number visibly arriving rather than snapping. Instant the
    /// first time, for tiny changes, and with animations off.
    /// </summary>
    private void ShowTotal(double target)
    {
        _totalCountUp?.Stop();
        if (double.IsNaN(_shownTotal) || !AnimationsEnabled || Math.Abs(target - _shownTotal) < 0.01)
        {
            SetTotalText(target);
            return;
        }

        var from = _shownTotal;
        var started = DateTime.UtcNow;
        _totalCountUp = new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(33),
            Avalonia.Threading.DispatcherPriority.Render, (_, _) =>
            {
                var t = Math.Min(1, (DateTime.UtcNow - started).TotalMilliseconds / 650);
                var eased = 1 - Math.Pow(1 - t, 3);
                SetTotalText(t >= 1 ? target : from + (target - from) * eased);
                if (t >= 1) _totalCountUp?.Stop();
            });
        _totalCountUp.Start();
    }

    private void SetTotalText(double value)
    {
        _shownTotal = value;
        // Formatted in the SAME locale as every other fiat figure (Fx.Money). This used to be
        // InvariantCulture, so the hero read "₴16,161.25" while the holdings row right under it read
        // "₴15 590,68" — one wallet showing money two different ways.
        //
        // The split has to be on the locale's own decimal separator, not a literal '.', or a Ukrainian
        // total would never split at all and the cents would read "00".
        var text = value.ToString("N2", Fx.Culture);
        var separator = Fx.Culture.NumberFormat.NumberDecimalSeparator;
        var cut = text.LastIndexOf(separator, StringComparison.Ordinal);
        TotalBalanceMain = cut >= 0 ? text[..cut] : text;
        TotalBalanceCents = cut >= 0 ? text[(cut + separator.Length)..] : "00";
    }

    /// <summary>What the wallet's total is made of: every holding with a known balance — not just the
    /// rows the asset list's filter or search leaves on screen.</summary>
    /// <summary>
    /// The 24h move of these holdings: what they are worth now against what the same coins were worth a
    /// day ago — each row's value then is its value now over (1 + its change). Percent of the value then,
    /// and the move in US dollars. The card used the current total times the value-weighted average
    /// change, which overstates a gain (+10% shown as +11% of today's figure) and understates a loss.
    /// </summary>
    public static (double Percent, double MoveUsd) Move24h(IEnumerable<(double Value, double Change)> rows)
    {
        double now = 0, then = 0;
        foreach (var (value, change) in rows)
        {
            if (value <= 0 || change <= -100) continue;
            now += value;
            then += value / (1 + change / 100.0);
        }
        return then > 0 ? ((now - then) / then * 100, now - then) : (0, 0);
    }

    private List<(double Value, double Change)> WalletValueRows() =>
        Accounts.ToArray()
            .Where(a => a.SupportStatus is "Ready" or "Watch" or "Exchange" or "Receive only"
                        && a.Balance != BalanceRead.Unknown && (ShowSpamTokens || !a.IsSuspectedSpam))
            .Select(a => (a.Price * a.Amount, a.Change24h))
            .ToList();

    private void RecalcBalance() => UiWork.Time("total", RecalcBalanceCore);

    private void RecalcBalanceCore()
    {
        // The total is a sum of what the wallet actually knows. Anything it could not read is counted
        // separately and said out loud, because a number quietly missing an asset is a wrong number
        // that looks exactly like a right one (MANIFESTO §4 / roadmap P0.6).
        // One snapshot of the holdings for the whole recount: a refresh finishing in the background (the
        // test suite has no UI thread to queue it on) can rebuild the list while it is being read.
        var holdings = Holdings.ToArray();
        UnreadableAssetCount = holdings.Count(h => h.Balance == BalanceRead.Unknown);
        // The WHOLE wallet, whatever the asset list below is filtered to: picking "Bitcoin" there used to
        // turn the total into the Bitcoin figure, and the switcher showed that as the wallet's balance.
        var valued = WalletValueRows();
        var total = valued.Sum(v => v.Value);                   // USD
        var displayTotal = total * (double)Fx.Rate;             // in the chosen currency

        // Formatted in the SAME locale as every other fiat figure (Fx.Money). This used to be
        // InvariantCulture, so the hero read "₴16,161.25" while the holdings row right under it read
        // "₴15 590,68" — one wallet showing money two different ways.
        //
        // The split has to be on the locale's own decimal separator, not a literal '.', or a Ukrainian
        // total would never split at all and the cents would read "00".
        ShowTotal(displayTotal);

        var (avg, moveUsd) = Move24h(valued);
        var delta = moveUsd * (double)Fx.Rate;
        Change24hLabel = holdings.Length == 0
            ? "· unlock for live rates"
            : $"{(avg >= 0 ? "▲" : "▼")} {Math.Abs(avg).ToString("0.00", Fx.Culture)}%   {(delta >= 0 ? "+" : "-")}{Fx.Symbol}{Math.Abs(delta).ToString("N2", Fx.Culture)} · 24h";
        var priced = valued.Any(v => v.Value > 0);
        PortfolioChangePercent = !priced
            ? "—"
            : $"{(avg >= 0 ? "▲" : "▼")} {Math.Abs(avg).ToString("0.00", Fx.Culture)}%";
        PortfolioChangeColor = !priced ? Theming.MutedHex : avg >= 0 ? Theming.OkHex : Theming.DangerHex;
        OnPropertyChanged(nameof(BalanceDisplayMain));
        OnPropertyChanged(nameof(BalanceDisplayCents));

        // Dashboard stat tiles. These read from the holdings/market data the wallet already has, so
        // they work even at a zero balance (24h moves exist regardless of what you hold).
        PortfolioAssetCount = holdings.Length.ToString(CultureInfo.InvariantCulture);
        PortfolioNetworkCount = holdings
            .Select(h => h.Chain)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count()
            .ToString(CultureInfo.InvariantCulture);

        var best = holdings
            .Where(h => h.Price > 0 && h.Change24h != 0)
            .OrderByDescending(h => h.Change24h)
            .FirstOrDefault();
        if (best is not null)
        {
            PortfolioBestSymbol = best.Symbol;
            PortfolioBestLabel = $"{(best.Change24h >= 0 ? "▲" : "▼")} {Math.Abs(best.Change24h):0.00}%";
            PortfolioBestColor = best.Change24h >= 0 ? Theming.OkHex : Theming.DangerHex;
        }
        else
        {
            PortfolioBestSymbol = "—";
            PortfolioBestLabel = "—";
            PortfolioBestColor = Theming.MutedHex;
        }

        RebuildBreakdown(total);
    }

    private static readonly string[] SliceColors =
        [Theming.WarnHex, Theming.OkHex, "#5AC8B4", "#8A5FD6", "#D14A55", "#E0863C", "#5A9BD6", "#B76EC8"];

    /// <summary>
    /// Rebuilds the "what is my money made of" breakdown: the top assets by USD value, each with its
    /// share of the total and a colour. Assets past the top few are folded into an "Other" slice.
    /// </summary>
    private void RebuildBreakdown(double total)
    {
        PortfolioBreakdown.Clear();
        if (total > 0)
        {
            var byAsset = Holdings.ToArray()
                .Where(h => h.Value > 0)
                .GroupBy(h => h.Symbol)
                .Select(g => (Symbol: g.Key, Value: g.Sum(h => h.Value)))
                .OrderByDescending(x => x.Value)
                .ToList();

            var top = byAsset.Take(7).ToList();
            var i = 0;
            foreach (var a in top)
            {
                PortfolioBreakdown.Add(new PortfolioSlice(
                    a.Symbol, a.Value / total * 100.0, a.Value,
                    new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(SliceColors[i % SliceColors.Length]))));
                i++;
            }

            if (byAsset.Count > top.Count)
            {
                var restVal = byAsset.Skip(top.Count).Sum(x => x.Value);
                PortfolioBreakdown.Add(new PortfolioSlice(
                    "Other", restVal / total * 100.0, restVal,
                    new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#6A6A72"))));
            }
        }

        OnPropertyChanged(nameof(HasBreakdown));
        OnPropertyChanged(nameof(AllocationSummary));
    }

    private async Task LoadExchangesAsync(string mnemonic)
    {
        try
        {
            var stored = await _exchangeStore.LoadAsync(mnemonic);
            Exchanges.Clear();
            foreach (var credential in stored) Exchanges.Add(credential);
        }
        catch
        {
            // Never block unlocking over exchange credentials.
        }
    }

    /// <summary>The open wallet's watched addresses, opened with its key (at unlock and on every switch).</summary>
    private async Task LoadWatchAddressesAsync()
    {
        WatchAddresses.Clear();
        if (_dataKey is not { } key) return;
        var epoch = _lockEpoch;
        try
        {
            var rows = await _watchStore.LoadAsync(key);
            if (epoch != _lockEpoch) return;   // locked or switched meanwhile: another wallet's list
            WatchAddresses.Clear();
            foreach (var row in rows) WatchAddresses.Add(row);
        }
        catch
        {
            /* ignore */
        }
    }

    private async Task SaveWatchAddressesAsync()
    {
        if (_dataKey is not { } key) return;
        try { await _watchStore.SaveAsync(key, WatchAddresses); }
        catch { /* non-fatal: the list stays as it is on screen until the next change */ }
    }

    /// <summary>
    /// Renders a branded, still-scannable receive QR (see <see cref="Controls.QrRenderer"/>): dark
    /// rounded modules on white, styled finder eyes, the Umbrella mark in the centre. Error-correction
    /// H keeps it readable under the centre mark. Falls back to a plain QR if the branded render ever
    /// throws, so the receive screen can never end up with no code at all.
    /// </summary>
    private static Bitmap? BuildQr(string payload)
    {
        // A very dark navy rather than pure black: reads as part of the app, still maximal contrast.
        var dark = Avalonia.Media.Color.FromRgb(0x0B, 0x0E, 0x17);
        try
        {
            return Controls.QrRenderer.Render(payload, dark, QrCenterMark);
        }
        catch
        {
            try
            {
                using var gen = new QRCodeGenerator();
                using var data = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
                var png = new PngByteQRCode(data);
                using var ms = new System.IO.MemoryStream(png.GetGraphic(8));
                return new Bitmap(ms);
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>The mark drawn in the middle of every receive QR — the Phobia crystals, which read on the
    /// white centre pad in their own blues. Loaded once and reused.</summary>
    private static Bitmap? QrCenterMark
    {
        get
        {
            try { return LoadAsset("phobia-mark.png"); }
            catch { return null; }
        }
    }

    /// <summary>The window (desktop) or the view's host (Android) — where the clipboard and the
    /// launcher live.</summary>
    private static TopLevel? CurrentTopLevel() => Application.Current?.ApplicationLifetime switch
    {
        IClassicDesktopStyleApplicationLifetime { MainWindow: { } window } => window,
        ISingleViewApplicationLifetime { MainView: { } view } => TopLevel.GetTopLevel(view),
        _ => null,
    };

    private async Task CopyTextAsync(string text)
    {
        if (CurrentTopLevel() is { Clipboard: { } clipboard })
        {
            await clipboard.SetTextAsync(text);
            var seconds = _uiSettings.ClipboardAutoClearSeconds;
            if (seconds > 0) ScheduleClipboardClear(clipboard, text, seconds);
        }
    }

    /// <summary>Wipes the clipboard after a delay, but only if it still holds exactly what we put
    /// there — so a later copy the user makes is never clobbered. Best-effort; never throws.</summary>
    private static void ScheduleClipboardClear(
        Avalonia.Input.Platform.IClipboard clipboard, string original, int seconds)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds));
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var current = await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(clipboard);
                    if (current == original) await clipboard.ClearAsync();
                });
            }
            catch
            {
                // Clipboard may be unavailable or held by another app — clearing is best-effort.
            }
        });
    }

    private static bool IsRealAddress(string address) =>
        !string.IsNullOrWhiteSpace(address) &&
        !address.StartsWith("Unlock", StringComparison.Ordinal) &&
        !address.StartsWith("Adapter", StringComparison.Ordinal);

    /// <summary>
    /// Resolves whatever the user typed into a chain. Accepts tickers, token-standard names and
    /// full coin names — someone linking a wallet is as likely to type "Ethereum" or "ERC20" as
    /// "ETH", and an unrecognised string silently drops the address from the portfolio entirely.
    /// </summary>
    private static ChainId? ParseChain(string symbol) => symbol.Trim().ToUpperInvariant() switch
    {
        "BTC" or "BITCOIN" or "XBT" => ChainId.Btc,
        "ETH" or "ERC20" or "ERC-20" or "ETHEREUM" => ChainId.Eth,
        "LTC" or "LITECOIN" => ChainId.Ltc,
        "DOGE" or "DOGECOIN" => ChainId.Doge,
        "TRX" or "TRON" or "TRC20" or "TRC-20" => ChainId.Tron,
        "SOL" or "SOLANA" or "SPL" => ChainId.Sol,
        "TON" or "TONCOIN" => ChainId.Ton,
        "XMR" or "MONERO" => ChainId.Xmr,
        "ADA" or "CARDANO" => ChainId.Ada,
        "BCH" or "BITCOIN CASH" or "BITCOINCASH" => ChainId.Bch,
        "ZEC" or "ZCASH" => ChainId.Zec,
        "XRP" or "RIPPLE" or "XRP LEDGER" => ChainId.Xrp,
        "XLM" or "STELLAR" or "LUMENS" => ChainId.Xlm,
        "ATOM" or "COSMOS" or "COSMOS HUB" => ChainId.Atom,
        "NEAR" or "NEAR PROTOCOL" => ChainId.Near,
        "XNO" or "NANO" => ChainId.Nano,
        "DCR" or "DECRED" => ChainId.Dcr,
        "DOT" or "POLKADOT" => ChainId.Dot,
        _ => null,
    };

    /// <summary>The right UTXO explorer for a chain: Bitcore then BlockCypher for Dogecoin and Litecoin (Litecoin's
    /// litecoinspace behind them), Haskoin for Bitcoin Cash (no Esplora instance; Blockchair rate-limits), Esplora
    /// (mempool.space and its mirrors) for BTC.</summary>
    private static Umbrella.Wallet.Core.Utxo.IUtxoExplorer UtxoExplorerFor(string symbol) =>
        symbol.Trim().ToUpperInvariant() switch
        {
            "DOGE" => FailoverUtxoExplorer.ForDogecoin(),
            "LTC" => FailoverUtxoExplorer.ForLitecoin(),
            "BTC" => FailoverUtxoExplorer.ForBitcoin(),
            "BCH" => FailoverUtxoExplorer.ForBitcoinCash(),
            _ => EsploraUtxoExplorer.For(symbol),
        };

    /// <summary>USDT-TRC20 addresses live on TRON, so a TRC20/TRON watch address may hold USDT.</summary>
    private static bool IsTronLike(string chain) =>
        chain.ToUpperInvariant() is "TRX" or "TRON" or "TRC20";

    /// <summary>
    /// The canonical ticker for a chain. Watch addresses must be priced by THIS, not by whatever
    /// the user typed — "ERC20" or "Ethereum" resolve to the right chain but would miss the price
    /// table, leaving the row at $0 and silently dropping it out of the total balance.
    /// </summary>
    /// <summary>
    /// Live USDT price, falling back to $1.00 only if the feed has no quote. Tether is normally
    /// a cent either side of a dollar, so using the real quote keeps the total honest.
    /// </summary>
    private static decimal UsdtPrice(IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices) =>
        prices.TryGetValue("USDT", out var quote) && quote.Usd > 0 ? quote.Usd : 1.0m;

    /// <summary>
    /// The ticker a watch row must be priced under, for any chain text the user might type
    /// ("ETH", "ERC20", "Ethereum"). Null when the text names no chain we support.
    /// Exposed so the regression test can pin this mapping.
    /// </summary>
    public static string? CanonicalSymbolForChain(string chainText)
    {
        var chain = ParseChain(chainText);
        return chain is null ? null : SymbolFor(chain.Value);
    }

    /// <summary>Recomputes Holdings and the total. Test hook for the watch-balance regression.</summary>
    public void RecomputeHoldingsForTest()
    {
        RefreshHoldings();
        RecalcBalance();
    }

    /// <summary>Puts a swap's payment on the Send form as the swap screen would, without a route to ask.
    /// Test hook for the rule that such a payment is exactly its quote.</summary>
    public void SetSwapPaymentForTest(string fromKey, string toKey, decimal amountIn, string depositAddress)
    {
        var from = Umbrella.Wallet.Infrastructure.Network.SwapCatalog.Find(fromKey)!;
        var to = Umbrella.Wallet.Infrastructure.Network.SwapCatalog.Find(toKey)!;
        _pendingSwap = new PendingSwap(Umbrella.Wallet.Infrastructure.Network.SwapProvider.NearIntents, from, to, amountIn, 0m,
            depositAddress, null, null);
        SendAmountInFiat = false;
        SendTo = depositAddress;
        SendAmount = amountIn.ToString("0.##################", CultureInfo.InvariantCulture);
        OnPropertyChanged(nameof(HasSwapPayment));
    }

    /// <summary>Gives the Send screen prices without a network. Test hook for the amount box.</summary>
    public void SetPricesForTest(IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices)
    {
        _priceUsd = prices;
        OnPropertyChanged(nameof(SendAmountFiat));
        OnPropertyChanged(nameof(FiatInputAvailable));
        OnPropertyChanged(nameof(SendFiatCoinEquiv));
    }

    private static string SymbolFor(ChainId chain) => chain switch
    {
        ChainId.Btc => "BTC",
        ChainId.Eth => "ETH",
        ChainId.Ltc => "LTC",
        ChainId.Doge => "DOGE",
        ChainId.Tron => "TRX",
        ChainId.Sol => "SOL",
        ChainId.Ton => "TON",
        ChainId.Xmr => "XMR",
        ChainId.Ada => "ADA",
        ChainId.Bch => "BCH",
        ChainId.Zec => "ZEC",
        ChainId.Xrp => "XRP",
        ChainId.Xlm => "XLM",
        ChainId.Atom => "ATOM",
        ChainId.Near => "NEAR",
        ChainId.Dot => "DOT",
        ChainId.Nano => "XNO",
        ChainId.Dcr => "DCR",
        _ => chain.ToString().ToUpperInvariant(),
    };

    /// <summary>
    /// The URL when it is an absolute https:// address with a host and no user name or password in it;
    /// null otherwise. The one gate every link passes before the system is asked to open it.
    /// </summary>
    public static Uri? SafeHttpsUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) &&
        u.Scheme == Uri.UriSchemeHttps && !string.IsNullOrEmpty(u.Host) && string.IsNullOrEmpty(u.UserInfo) &&
        !url.Any(char.IsControl)
            ? u
            : null;

    private static string Shorten(string address)
    {
        if (string.IsNullOrWhiteSpace(address) || address.Length < 12) return address;
        return $"{address[..6]}…{address[^4..]}";
    }

    /// <summary>Validates the password actually used to encrypt a new/imported wallet. When an additional
    /// wallet is silently reusing the one app password, that password is already valid, so we skip the
    /// on-screen confirm check; otherwise the normal two-field validation runs.</summary>
    private bool ValidateVaultPassword(string pw)
    {
        if (ReuseAppPassword)
        {
            if (string.IsNullOrEmpty(pw))
            {
                Fail("Your app password isn't available — unlock a wallet first, then add another.");
                return false;
            }
            return true;
        }

        return ValidatePasswords();
    }

    private bool ValidatePasswords()
    {
        if (Password.Length == 0)
        {
            Fail("Enter a vault password — this is what encrypts your seed on this PC.");
            return false;
        }

        if (Password.Length < MinPasswordLength)
        {
            Fail($"Password is {Password.Length} characters — {MinPasswordLength} is the minimum.");
            return false;
        }

        if (!string.Equals(Password, ConfirmPassword, StringComparison.Ordinal))
        {
            Fail("The two passwords do not match.");
            return false;
        }

        // A wallet whose password is the panic password would be erased by its own unlock.
        if (Panic.Matches(Password))
        {
            Fail(Loc.Instance["password.errTaken"]);
            return false;
        }

        return true;
    }

    /// <summary>Errors go next to the form, not only to the title bar where nobody sees them.</summary>
    private void Fail(string message)
    {
        FormError = message;
        StatusMessage = message;
        ShowToast(message, isError: true);
    }

    // --- Centered top toast: surfaces errors and key notices where the user actually looks ---
    [ObservableProperty] private string _toast = string.Empty;
    [ObservableProperty] private bool _toastVisible;
    [ObservableProperty] private bool _toastIsError;
    private Avalonia.Threading.DispatcherTimer? _toastTimer;

    public void ShowToast(string message, bool isError)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        Toast = message;
        ToastIsError = isError;
        ToastVisible = true;
        _toastTimer ??= new Avalonia.Threading.DispatcherTimer();
        _toastTimer.Stop();
        // Kept short so a toast is a quick "спливашка", not something that lingers.
        _toastTimer.Interval = TimeSpan.FromSeconds(isError ? 3.5 : 2.2);
        _toastTimer.Tick -= HideToastTick;
        _toastTimer.Tick += HideToastTick;
        _toastTimer.Start();
    }

    private void HideToastTick(object? sender, EventArgs e)
    {
        _toastTimer?.Stop();
        ToastVisible = false;
    }

    [RelayCommand]
    private void DismissToast() => ToastVisible = false;

    private async Task RunBusyAsync(Func<Task> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await action(); }
        catch (Exception error)
        {
            // These reach the user on the unlock screen, where an English sentence in a translated
            // wallet reads like a crash rather than "wrong password".
            Fail(error switch
            {
                UnauthorizedAccessException => Loc.Instance["err.badPassword"],
                ArgumentException => error.Message,
                IOException io => string.Format(Loc.Instance["err.vaultWrite"], io.Message),
                _ => string.Format(Loc.Instance["err.operationFailed"], error.Message),
            });
        }
        finally { IsBusy = false; }
    }

    private void ClearPasswordFields()
    {
        Password = string.Empty;
        UnlockPassphrase = string.Empty;
        ConfirmPassword = string.Empty;
        FormError = string.Empty;
    }
}

