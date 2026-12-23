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
using Umbrella.Wallet.Core.Polkadot;
using Umbrella.Wallet.Core.Amounts;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Core.Seed;
using Umbrella.Wallet.Core.Utxo;
using Umbrella.Wallet.Infrastructure;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>
/// Sending: optional coin control, the Review quote, and the Confirm/broadcast pipeline.
///
/// Split out of MainViewModel.cs (roadmap §8.3.1) as a partial class: the code is unchanged
/// and still one type, so nothing about behaviour moved with it — only the file it lives in.
/// </summary>
public partial class MainViewModel
{
    // ---- Transport gate (roadmap P0.7) ------------------------------------------------------------

    /// <summary>
    /// The live routing state, as the gate wants it: what the user asked for beside what the network
    /// layer is actually doing. <see cref="PublicHttp.ActiveProxy"/> is the live value, not a setting,
    /// which is the whole point — a setting cannot tell you Tor died five minutes ago.
    /// </summary>
    private SendTransportState CurrentTransportState() => new(
        TorRequested: TorEnabled,
        TorConnected: _tor.IsRunning && _tor.BootstrapPercent >= 100,
        KillSwitchOn: TorOnly,
        TorProxy: _tor.ProxyUri,
        CustomProxyRequested: CustomProxyEnabled,
        RequestedProxy: EffectiveCustomProxy(),
        ActiveProxy: PublicHttp.ActiveProxy);

    /// <summary>
    /// Null when this send may proceed; otherwise the reason it may not, in the user's language.
    ///
    /// Refusing is the point. A mismatch here means somebody is about to publish a transaction from
    /// an IP they believe is hidden — the one privacy failure in this wallet that cannot be undone
    /// afterwards, because the broadcast is permanent and the observer is somebody else's server.
    /// </summary>
    private string? TransportGateError()
    {
        var check = SendTransportGate.Evaluate(CurrentTransportState());
        if (check.Allowed) return null;

        return Loc.Instance[check.Reason switch
        {
            SendTransportReason.TorNotConnected => "gate.torNotConnected",
            SendTransportReason.TorNotInUse => "gate.torNotInUse",
            SendTransportReason.KillSwitchWithoutProxy => "gate.killNoProxy",
            SendTransportReason.CustomProxyNotInUse => "gate.proxyNotInUse",
            _ => "gate.torNotConnected",
        }];
    }

    // ---- Coin control (roadmap §3.4) --------------------------------------------------------------
    // Opt-in manual UTXO selection on every UTXO chain. OFF by default, and while off the send path is
    // byte-identical to automatic selection. When on, only the coins the user ticks may fund the
    // spend: the planner is handed exactly that subset and never reaches outside it, so a spend can
    // avoid pulling in (and thus publicly linking) coins that belong to a different identity.

    /// <summary>True only while the send picker is on a UTXO chain — drives the panel's visibility.</summary>
    [ObservableProperty] private bool _coinControlAvailable;

    /// <summary>The opt-in switch. Turning it on loads the coins for the current chain.</summary>
    [ObservableProperty] private bool _coinControlOn;

    [ObservableProperty] private bool _coinControlLoading;

    [ObservableProperty] private string _coinControlSummary = string.Empty;

    /// <summary>The coins offered for the currently-selected UTXO send chain.</summary>
    public ObservableCollection<CoinControlUtxoVm> CoinControlUtxos { get; } = new();

    // The chain the loaded coin list belongs to, so a stale list is never applied to another chain.
    private string? _coinControlChain;

    /// <summary>
    /// The UTXO chains, as ONE list (roadmap P1.5).
    ///
    /// There were three of these, and they had drifted: the balance scan walked BTC/LTC/BCH/DOGE, the
    /// fee selector offered all four, and coin control — plus the private-send plan that reads it —
    /// quietly left Bitcoin Cash out. So on BCH the panel that lets you avoid linking your addresses
    /// was simply absent, and the privacy checklist did not mention linkage at all, on a chain where
    /// it is exactly as real as on Bitcoin.
    ///
    /// They all mean the same thing, so they are now the same list: the chains this wallet scans
    /// across every address and can spend from.
    /// </summary>
    private static bool IsUtxoSendChain(string s) =>
        UtxoScanChains.Contains(s, StringComparer.OrdinalIgnoreCase);

    // ---- Fee level (network speed) ----------------------------------------------------------------
    // A slow/standard/fast selector for the UTXO chains. Standard is exactly the
    // economical rate the wallet has always used, so an untouched selector never changes the fee. Only
    // the sat/vB handed to PlanSpend changes — the signing/broadcast path is completely unaffected, and
    // every level stays inside the chain's safe fee band (never below the relay floor). See FeeLevels.

    /// <summary>True only while the send picker is on a UTXO chain — drives the fee selector's visibility.</summary>
    [ObservableProperty] private bool _feeLevelAvailable;

    /// <summary>0 = Economy, 1 = Standard, 2 = Priority. Standard by default, which equals today's fee.</summary>
    [ObservableProperty] private int _feeLevelIndex = 1;

    private static bool IsUtxoFeeChain(string s) => IsUtxoSendChain(s);

    private FeeLevel SelectedFeeLevel => FeeLevelIndex switch
    {
        0 => FeeLevel.Economy,
        2 => FeeLevel.Priority,
        _ => FeeLevel.Standard,
    };

    /// <summary>Which fee tier is selected — for the segmented selector's checked state.</summary>
    public bool IsFeeEconomy => FeeLevelIndex == 0;
    public bool IsFeeStandard => FeeLevelIndex == 1;
    public bool IsFeePriority => FeeLevelIndex == 2;

    /// <summary>Sets the fee tier from the segmented selector ("0"/"1"/"2").</summary>
    [RelayCommand]
    private void SetFeeLevel(string? index)
    {
        if (int.TryParse(index, out var i) && i is >= 0 and <= 2) FeeLevelIndex = i;
    }

    partial void OnFeeLevelIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsFeeEconomy));
        OnPropertyChanged(nameof(IsFeeStandard));
        OnPropertyChanged(nameof(IsFeePriority));
        // Re-quote only when a quote is already on screen, so touching the selector before Review just
        // sets the level for the next quote (and never fires a "fill in the fields" error on its own).
        if (HasSendQuote) _ = PrepareSendAsync();
    }

    partial void OnCoinControlOnChanged(bool value)
    {
        if (value) _ = LoadCoinControlAsync();
        else ClearCoinControl();
    }

    private void ClearCoinControl()
    {
        foreach (var r in CoinControlUtxos) r.PropertyChanged -= OnCoinControlRowChanged;
        CoinControlUtxos.Clear();
        _coinControlChain = null;
        UpdateCoinControlSummary();
    }

    /// <summary>Reset coin control whenever the send asset changes (called from the picker hook).</summary>
    private void ResetCoinControl()
    {
        var sym = SendChain.Trim().ToUpperInvariant();
        CoinControlAvailable = IsUtxoSendChain(sym);
        FeeLevelAvailable = IsUtxoFeeChain(sym);
        if (CoinControlOn) CoinControlOn = false; // OnCoinControlOnChanged clears the list
        else ClearCoinControl();
    }

    /// <summary>Loads the confirmed coins for the current UTXO chain into the selection panel, reusing
    /// the cached balance scan when present. Every coin starts selected, so an untouched panel behaves
    /// exactly like automatic selection; ticks are preserved across a reload.</summary>
    /// <summary>Where a spend's scan is asked; a test replaces it, having no network.</summary>
    private Func<string, IUtxoExplorer> _spendExplorer = UtxoExplorerFor;

    /// <summary>
    /// The coins a spend is planned from: the balance refresh's scan of every external and internal
    /// address. Walked again when there is none yet, or when the one kept is partial — a refresh keeps
    /// a partial scan when it has nothing better, and it must not block sending until the next one.
    /// </summary>
    private async Task<UtxoScanResult> ScanForSpendingAsync(string chain, ChainId chainId, WalletDataKey dataKey)
    {
        if (_utxoScans.TryGetValue(chain, out var kept) && kept is { Partial: false }) return kept;

        var scan = await _utxoScanner.ScanAsync(
            _unlockedMnemonic!, chainId, _spendExplorer(chain), _addrIndex.FloorsFor(dataKey, chain));
        if (!scan.Partial) _utxoScans[chain] = scan;
        return scan;
    }

    [RelayCommand]
    private async Task LoadCoinControlAsync()
    {
        if (RefuseWatchOnly()) return;   // nothing here can sign (H.5)
        var chain = SendChain.Trim().ToUpperInvariant();
        if (!IsUtxoSendChain(chain)) return;
        if (_unlockedMnemonic is null) { SendError = Loc.Instance["send.errUnlock"]; CoinControlOn = false; return; }

        var chainId = ParseChain(chain);
        if (chainId is null) return;
        var dataKey = OpenDataKey;

        CoinControlLoading = true;
        try
        {
            var scan = await ScanForSpendingAsync(chain, chainId.Value, dataKey);
            if (scan.Partial)
            {
                SendError = Loc.Instance["send.errNotSyncedCoins"];
                CoinControlOn = false;
                return;
            }

            // Preserve any prior ticks across a reload (match by coin identity).
            var prior = new HashSet<(string, int)>(
                CoinControlUtxos.Where(x => x.IsSelected).Select(x => (x.TxId, x.Vout)));
            var hadSelection = prior.Count > 0;

            ClearCoinControl();
            foreach (var u in scan.Utxos.Where(u => u.Confirmed).OrderByDescending(u => u.ValueSat))
            {
                var sel = !hadSelection || prior.Contains((u.TxId, u.Vout));
                var row = new CoinControlUtxoVm(u, chain, sel);
                row.PropertyChanged += OnCoinControlRowChanged;
                CoinControlUtxos.Add(row);
            }

            _coinControlChain = chain;
            UpdateCoinControlSummary();
            if (CoinControlUtxos.Count == 0)
                SendError = Loc.Instance["send.errNoCoins"];
        }
        catch (Exception ex)
        {
            SendError = string.Format(Loc.Instance["send.errLoadCoins"], ex.Message);
            CoinControlOn = false;
        }
        finally
        {
            CoinControlLoading = false;
        }
    }

    private void OnCoinControlRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CoinControlUtxoVm.IsSelected)) UpdateCoinControlSummary();
    }

    [RelayCommand] private void CoinControlSelectAll() { foreach (var r in CoinControlUtxos) r.IsSelected = true; }

    [RelayCommand] private void CoinControlSelectNone() { foreach (var r in CoinControlUtxos) r.IsSelected = false; }

    private void UpdateCoinControlSummary()
    {
        var chosen = CoinControlUtxos.Where(r => r.IsSelected).ToList();
        if (chosen.Count == 0)
        {
            CoinControlSummary = CoinControlUtxos.Count == 0
                ? string.Empty
                : "No coins selected — pick at least one to fund the send.";
            return;
        }

        var sym = _coinControlChain ?? SendChain.Trim().ToUpperInvariant();
        var total = chosen.Sum(r => r.ValueSat) / 100_000_000m;
        CoinControlSummary = $"{chosen.Count} of {CoinControlUtxos.Count} coins · {Fmt(total)} {sym} available to spend";
    }

    /// <summary>
    /// Step 1 of the send flow: validate, fetch live nonce/gas/balance, and show a quote.
    /// Nothing is signed here. ETH only — other chains refuse honestly.
    /// </summary>
    [RelayCommand]
    private async Task PrepareSendAsync()
    {
        if (RefuseWatchOnly()) return;   // nothing here can sign (H.5)
        SendError = string.Empty;
        SendSuccess = string.Empty;
        SendReceipt = null;
        _reviewFeeText = string.Empty;
        HasSendQuote = false;
        ClearSendSimulation();
        HasSendPrivacy = false;
        _sendQuote = null;
        _tonQuote = null;
        _splQuote = null;
        _dotQuote = null;
        _sendTokenSymbol = null;
        _sendTokenAmount = 0m;
        _payjoinPlanned = false;

        // A plan belongs to the review that made it. Left over from an earlier one, it could be
        // exported as a PSBT beside a quote for a different chain or amount.
        _btcQuote = null;
        _btcPlan = null;
        _btcRequest = null;
        _btcPlanSymbol = null;

        if (!IsUnlocked || _unlockedMnemonic is null)
        {
            SendError = Loc.Instance["send.errUnlock"];
            return;
        }

        if (string.IsNullOrWhiteSpace(SendTo) || string.IsNullOrWhiteSpace(SendAmount))
        {
            SendError = Loc.Instance["send.errFields"];
            return;
        }

        // AmountInput, not decimal.TryParse: with group separators allowed, "0,5" silently parses as
        // FIVE (see AmountInputTests), which in a send field is a tenfold overspend.
        if (!AmountInput.TryParsePositive(SendAmount, out var amount))
        {
            SendError = Loc.Instance["send.errAmount"];
            return;
        }

        // Paying a swap: the route quoted exactly this amount to exactly this address. A smaller payment
        // is not a smaller swap — it sits at the route's address until the deadline and is then sent
        // back. On 2026-10-10 that is what "Max" on this screen did to a swap of the whole balance.
        if (HasSwapPayment && _pendingSwap is { } paying && amount != paying.AmountIn)
        {
            SendAmount = paying.AmountIn.ToString("0.##################", CultureInfo.InvariantCulture);
            SendError = string.Format(Loc.Instance["swap.err.exactAmount"], Fmt(paying.AmountIn), paying.From.Symbol);
            return;
        }

        // An ERC-20 picker entry carries its contract, not a ticker, so it branches before any of
        // the chain-name normalisation below can mangle it (roadmap N.1).
        if (ContractFromSendKey(SendChain.Trim()) is not null)
        {
            await PrepareTokenSendAsync(SendChain.Trim(), amount);
            return;
        }

        var chain = SendChain.Trim().ToUpperInvariant();
        if (chain == "ETHEREUM") chain = "ETH";
        if (chain == "BITCOIN") chain = "BTC";
        if (chain == "LITECOIN") chain = "LTC";
        if (chain == "SOLANA") chain = "SOL";

        if (chain == "MONERO") chain = "XMR";

        // The coin actually debited. For the EVM L2 rollups (ARB/BASE/OP) the picker value names a
        // NETWORK but the coin is ETH — resolve it so the review shows "ETH", not the network key, and
        // the fiat estimate looks up the right price. For every other chain this is the symbol itself.
        var displayCoin = EthTransactionSender.Chains.TryGetValue(chain, out var evmInfo) ? evmInfo.Symbol : chain;

        // Uniform review fields (§4): full destination (never truncated — the user must verify every
        // character), the amount with its fiat estimate, and a plain statement of the total debit kept
        // separate from the network fee line.
        SendReviewTo = SendTo.Trim();
        SendReviewAmount = $"{Fmt(amount)} {displayCoin}";
        SendReviewFiat = FiatEquivalentLabel(displayCoin, amount);
        SendReviewDebit = chain is "USDT" or "USDC"
            ? string.Format(Loc.Instance["send.debitToken"], SendReviewAmount)
            : string.Format(Loc.Instance["send.debitNative"], SendReviewAmount);

        if (chain == "XMR")
        {
            if (!_monero.IsRunning)
            {
                SendError = Loc.Instance["send.errMoneroOff"];
                return;
            }

            if (!MoneroKeys.TryDecodeAddress(SendTo.Trim(), out _, out _, out _))
            {
                SendError = Loc.Instance["send.errMoneroAddr"];
                return;
            }

            _sendSymbol = "XMR";
            _moneroAmount = amount;
            _moneroTo = SendTo.Trim();

            // Developer fee as a second destination. Only kept if its address is a valid Monero
            // address — otherwise the whole transfer would fail, so the user's send comes first.
            _moneroFeeTo = null;
            _moneroFeeAmount = 0m;
            var xmrFee = _devFee.QuoteFee("XMR", amount);
            if (xmrFee is { } f && MoneroKeys.TryDecodeAddress(f.Address, out _, out _, out _))
            {
                _moneroFeeTo = f.Address;
                _moneroFeeAmount = f.Amount;
            }

            HasSendQuote = true;
            SendQuoteSummary = $"Send {Fmt(amount)} XMR  →  {Shorten(_moneroTo)}";
            SendQuoteFee = _moneroFeeTo is not null
                ? $"Network fee is set by Monero at broadcast · service fee {_devFee.FeePercent:0.##}% ≈ " +
                  $"{Fmt(_moneroFeeAmount)} XMR to the developer (same transaction)."
                : "Fee is set by the Monero network at broadcast (priority: normal).";
            StatusMessage = Loc.Instance["status.reviewTransfer"];
            return;
        }

        if (chain is "TRX" or "TRON" or "USDT" or "TRC20")
        {
            var symbol = chain is "USDT" or "TRC20" ? "USDT" : "TRX";
            var tronAccount = Accounts.FirstOrDefault(a => a.Symbol == "TRX" && a.SupportStatus == "Ready");
            if (tronAccount is null || !IsRealAddress(tronAccount.Address))
            {
                SendError = string.Format(Loc.Instance["send.errNoAccount"], "TRON");
                return;
            }

            // The last thing before the network: is the route the user chose the route that exists?
            // Preparing already hands a public server this wallet's address (roadmap P0.7).
            if (TransportGateError() is { } tronRouteError)
            {
                SendError = tronRouteError;
                return;
            }

            _sendSymbol = symbol;
            await RunBusyAsync(async () =>
            {
                StatusMessage = Loc.Instance["status.buildingTron"];
                var (quote, error) = await _tronSender.PrepareAsync(
                    symbol, tronAccount.Address, SendTo.Trim(), amount);
                if (quote is null) { SendError = error ?? Loc.Instance["send.errPrepareFailed"]; return; }

                _tronQuote = quote;
                HasSendQuote = true;
                SendQuoteSummary = $"Send {Fmt(amount)} {symbol}  →  {quote.To}";
                SendQuoteFee = symbol == "USDT"
                    ? "USDT moves on the TRON network — the fee is paid in TRX (energy/bandwidth). Keep a little TRX on this address."
                    : "Fee is paid in TRX bandwidth.";
                StatusMessage = Loc.Instance["status.reviewTransfer"];
            });
            return;
        }

        // XMR / TRON / USDT were handled and returned above; anything reaching here must be a symbol
        // with a real send branch below. Drive that off the single capability set, not a hand-kept
        // list — this is exactly what let the picker offer ADA/EVM while the guard rejected them.
        if (!SendableSymbols.Contains(chain))
        {
            SendError = string.Format(Loc.Instance["send.notSupported"], chain);
            return;
        }

        var from = Accounts.FirstOrDefault(a => a.Symbol == chain && a.SupportStatus == "Ready");
        // EVM side-chains (BNB/MATIC/…) share the Ethereum key and address; if their row hasn't been
        // added by a balance refresh yet, fall back to the Ethereum account so the send still works.
        if (from is null && EthTransactionSender.Chains.ContainsKey(chain))
            from = Accounts.FirstOrDefault(a => a.Symbol == "ETH" && a.SupportStatus == "Ready");
        if (from is null || !IsRealAddress(from.Address))
        {
            SendError = string.Format(Loc.Instance["send.errNoAccount"], chain);
            return;
        }

        // The last thing before the network. Local problems — a malformed address, a coin this
        // build cannot send — are reported as themselves above; from here on the wallet is about to
        // talk to somebody, so the route has to be the one that was chosen (roadmap P0.7).
        if (TransportGateError() is { } routeError)
        {
            SendError = routeError;
            return;
        }

        _sendSymbol = chain;
        await RunBusyAsync(async () =>
        {
            // Anything that throws in here - an explorer that will not answer, a malformed response,
            // a destination the chain library rejects outright - has to surface ON THE SEND SCREEN.
            // RunBusyAsync catches for the whole app and reports through StatusMessage in the title
            // bar, which for a send means the user presses Review, sees nothing change, and has no
            // idea why. SendError is where they are looking.
            try
            {
                await PrepareSendCoreAsync(chain, displayCoin, amount, from);
            }
            catch (Exception ex)
            {
                HasSendQuote = false;
                SendError = string.Format(Loc.Instance["err.operationFailed"], ex.Message);
            }
        });
    }

    /// <summary>
    /// The per-chain half of Prepare, split out so every failure inside it can be turned into a
    /// message on the Send screen rather than a line in the title bar. Nothing about the quoting or
    /// signing moved with it.
    /// </summary>
    private async Task PrepareSendCoreAsync(
        string chain, string displayCoin, decimal amount, WalletAccountViewModel from)
    {
        {
            StatusMessage = Loc.Instance["status.fetchingFees"];
            switch (chain)
            {
                case "ETH":
                case "BNB":
                case "MATIC":
                case "AVAX":
                case "FTM":
                case "CRO":
                case "ARB":
                case "BASE":
                case "OP":
                {
                    var evm = EthTransactionSender.Chains[chain];
                    var (quote, error) = await _ethSender.PrepareAsync(from.Address, SendTo.Trim(), amount, evm);
                    if (quote is null) { SendError = error ?? Loc.Instance["send.errPrepareFailed"]; return; }
                    _sendQuote = quote;
                    SendQuoteSummary = $"Send {Fmt(quote.AmountEth)} {quote.Symbol}  →  {quote.To}";
                    SendQuoteFee =
                        $"Network fee ≈ {Fmt(quote.MaxFeeEth)} {quote.Symbol} · {evm.Name} · nonce {quote.Nonce} · via {new Uri(quote.Rpc).Host}";
                    break;
                }

                case "BTC":
                case "LTC":
                case "DOGE":
                case "BCH":
                {
                    if (_unlockedMnemonic is null) { SendError = Loc.Instance["send.errUnlock"]; return; }
                    var dataKey = OpenDataKey;

                    var scan = await ScanForSpendingAsync(chain, ParseChain(chain)!.Value, dataKey);
                    if (scan.Partial)
                    {
                        SendError = Loc.Instance["send.errNotSynced"];
                        return;
                    }

                    // Coin control (§3.4): if it's on for THIS chain, fund the spend only from the
                    // coins the user ticked. The planner is handed exactly that subset and can never
                    // reach a coin outside it; off, it sees the full scan exactly as before.
                    IReadOnlyList<OwnedUtxo> spendable = scan.Utxos;
                    if (CoinControlOn && _coinControlChain == chain)
                    {
                        var picked = new HashSet<(string, int)>(
                            CoinControlUtxos.Where(x => x.IsSelected).Select(x => (x.TxId, x.Vout)));
                        if (picked.Count == 0)
                        {
                            SendError = Loc.Instance["send.errCoinControlNone"]; return;
                        }
                        spendable = scan.Utxos.Where(u => picked.Contains((u.TxId, u.Vout))).ToList();
                        if (spendable.Count == 0)
                        {
                            SendError = Loc.Instance["send.errCoinControlStale"]; return;
                        }
                    }

                    var devFee = _devFee.QuoteFee(chain, amount);
                    var (quote, plan, request, error) = await _btcSender.PrepareHdAsync(
                        chain, spendable, from.Address, SendTo.Trim(), amount, devFee?.Address, devFee?.Amount ?? 0m,
                        feeLevel: SelectedFeeLevel);
                    if (quote is null || plan is null || request is null)
                    {
                        SendError = error ?? Loc.Instance["send.errPrepareFailed"]; return;
                    }

                    _btcQuote = quote;
                    _btcPlan = plan;
                    _btcRequest = request;
                    _btcPlanSymbol = chain;
                    SendQuoteSummary = $"Send {Fmt(quote.Amount)} {chain}  →  {quote.To}";
                    // Disclosure is driven off the plan (the source of truth for what is actually sent).
                    SendQuoteFee = quote.DevFeeSat > 0
                        ? $"Network fee ≈ {Fmt(quote.FeeAmount)} {chain} · service fee {_devFee.FeePercent:0.##}% ≈ " +
                          $"{Fmt(quote.DevFeeSat / 100_000_000m)} {chain} to the developer · {quote.InputCount} input(s) · change to a fresh internal address"
                        : $"Network fee ≈ {Fmt(quote.FeeAmount)} {chain} · {quote.InputCount} input(s) · change returns to a fresh internal address";
                    if (CoinControlOn && _coinControlChain == chain)
                        SendQuoteFee += $" · coin control: funded from {plan.Inputs.Count} of your selected coin(s)";

                    // PayJoin (P2.2): said here, with its upper bound, so Confirm never does something
                    // the review did not describe.
                    if (HdUtxoSpender.IsSilent(request)) SendQuoteFee += "\n" + Loc.Instance["send.silentReview"];
                    if (PayjoinEndpointFor(chain) is not null)
                    {
                        if (BitcoinTransactionSender.CanAttemptPayjoin(chain, plan, request))
                        {
                            _payjoinPlanned = true;
                            SendQuoteFee += "\n" + string.Format(
                                Loc.Instance["send.payjoinReview"],
                                BitcoinTransactionSender.PayjoinOfferCapSat(plan, request));
                        }
                        else
                        {
                            SendQuoteFee += "\n" + Loc.Instance["send.payjoinNotAttempted"];
                        }
                    }

                    // "What will happen", from the plan rather than the request: the plan is the source
                    // of truth for what is actually signed, including the change coming back to us.
                    var utxoSpendable = _utxoScans.TryGetValue(chain, out var scanForSim)
                        ? scanForSim.TotalSat / 100_000_000m
                        : quote.Amount + quote.FeeAmount;
                    BuildSendSimulation(
                        balance: utxoSpendable,
                        amount: quote.Amount,
                        networkFee: quote.FeeAmount,
                        symbol: chain,
                        changeReturned: plan.ChangeSat / 100_000_000m,
                        dustThreshold: 0.00000546m);   // the standard relay dust limit

                    // Privacy Radar (local): the plan's inputs are the addresses this spend links on-chain.
                    ApplySendPrivacy(plan.Inputs.Select(i => i.Address));
                    // Now that inputs are chosen, the private-send plan can name the real
                    // number of addresses this spend links rather than the safe floor of one.
                    RefreshPrivateSendPlan();
                    break;
                }

                case "SOL":
                {
                    var devFee = _devFee.QuoteFee("SOL", amount);
                    var (quote, error) = await _solSender.PrepareAsync(
                        from.Address, SendTo.Trim(), amount, devFee?.Address, devFee?.Amount ?? 0m);
                    if (quote is null) { SendError = error ?? Loc.Instance["send.errPrepareFailed"]; return; }
                    _solQuote = quote;
                    SendQuoteSummary = $"Send {Fmt(quote.AmountSol)} SOL  →  {quote.To}";
                    SendQuoteFee = quote.DevFeeLamports > 0
                        ? $"Network fee ≈ {Fmt(quote.FeeSol)} SOL · service fee {_devFee.FeePercent:0.##}% ≈ " +
                          $"{Fmt(quote.DevFeeLamports / 1_000_000_000m)} SOL to the developer (same transaction)"
                        : $"Network fee ≈ {Fmt(quote.FeeSol)} SOL";
                    BuildSendSimulation(
                        balance: (decimal)from.Amount,
                        amount: quote.AmountSol,
                        networkFee: quote.FeeSol,
                        symbol: "SOL");
                    break;
                }

                case "TON":
                {
                    var (quote, error) = await _tonSender.PrepareAsync(from.Address, SendTo.Trim(), amount);
                    if (quote is null) { SendError = error ?? Loc.Instance["send.errPrepareFailed"]; return; }
                    _tonQuote = quote;
                    SendQuoteSummary = $"Send {Fmt(quote.AmountTon)} TON  →  {quote.To}";
                    SendQuoteFee = quote.Deploy
                        ? $"Network fee ≈ {Fmt(quote.FeeTon)} TON · first send also deploys your wallet (seqno 0)"
                        : $"Network fee ≈ {Fmt(quote.FeeTon)} TON · seqno {quote.Seqno}";
                    break;
                }

                case "XLM":
                {
                    // Everything that can refuse — the address, the memo, an unfunded account, a
                    // destination that is not an account yet, the reserve the account must keep — is
                    // checked by the sender before anything is signed (roadmap N.5).
                    var (quote, error) = await _xlmSender.PrepareAsync(from.Address, SendTo.Trim(), amount, SendMemo);
                    if (quote is null) { SendError = error ?? Loc.Instance["send.errPrepareFailed"]; return; }
                    _xlmQuote = quote;
                    SendQuoteSummary = $"Send {Fmt(quote.AmountXlm)} XLM  →  {quote.To}";
                    SendQuoteFee = quote.CreatesAccount
                        ? string.Format(Loc.Instance["send.xlmFeeCreates"], Fmt(quote.FeeXlm))
                        : string.Format(Loc.Instance["send.xlmFee"], Fmt(quote.FeeXlm));
                    SendReviewMemoCaption = Loc.Instance["send.memoLabel"];
                    SendReviewMemo = quote.Memo.Type == StellarMemoType.None
                        ? Loc.Instance["send.reviewNoMemo"]
                        : string.Format(Loc.Instance["send.reviewMemo"], quote.Memo);
                    BuildSendSimulation(
                        balance: (decimal)from.Amount,
                        amount: quote.AmountXlm,
                        networkFee: quote.FeeXlm,
                        symbol: "XLM");
                    break;
                }

                case "XNO":
                {
                    // The account's chain and what was sent to it are read from the node; nothing is signed
                    // until the user confirms. No fee: the proof of work is computed on this computer.
                    var (quote, error) = await _nanoSender.PrepareAsync(from.Address, SendTo.Trim(), amount);
                    if (quote is null) { SendError = error ?? Loc.Instance["send.errPrepareFailed"]; return; }
                    _nanoQuote = quote;
                    SendQuoteSummary = $"Send {Fmt(quote.Amount)} XNO  →  {quote.To}";
                    SendQuoteFee = quote.ToPocket > 0
                        ? string.Format(Loc.Instance["send.xnoFeePocket"], quote.ToPocket)
                        : Loc.Instance["send.xnoFee"];
                    BuildSendSimulation(balance: (decimal)from.Amount, amount: quote.Amount, networkFee: 0m, symbol: "XNO");
                    break;
                }

                case "DOT":
                {
                    // The running runtime's metadata says how the transfer is built; the account, its nonce,
                    // the existential deposit and the fee are read from Asset Hub before anything is signed
                    // (roadmap N.8).
                    var (quote, error) = await _dotSender.PrepareAsync(from.Address, SendTo.Trim(), amount);
                    if (quote is null) { SendError = error ?? Loc.Instance["send.errPrepareFailed"]; return; }
                    _dotQuote = quote;
                    SendQuoteSummary = $"Send {Fmt(quote.AmountDot)} DOT  →  {quote.To}";
                    SendQuoteFee = quote.CreatesAccount
                        ? string.Format(Loc.Instance["send.dotFeeCreates"], Fmt(quote.FeeDot), Fmt(quote.ExistentialDepositDot))
                        : string.Format(Loc.Instance["send.dotFee"], Fmt(quote.FeeDot));
                    BuildSendSimulation(
                        balance: (decimal)from.Amount,
                        amount: quote.AmountDot,
                        networkFee: quote.FeeDot,
                        symbol: "DOT");
                    break;
                }

                case "ATOM":
                {
                    // The node's chain id, the account, its balance and the fee market are read, and the
                    // node simulates the transfer for its gas, before anything is signed (roadmap N.6).
                    var publicKey = _deriver.DeriveCosmosPublicKey(_unlockedMnemonic!).ToBytes();
                    var (quote, error) = await _atomSender.PrepareAsync(from.Address, publicKey, SendTo.Trim(), amount, SendMemo);
                    if (quote is null) { SendError = error ?? Loc.Instance["send.errPrepareFailed"]; return; }
                    _atomQuote = quote;
                    SendQuoteSummary = $"Send {Fmt(quote.AmountAtom)} ATOM  →  {quote.To}";
                    SendQuoteFee = string.Format(Loc.Instance["send.atomFee"], Fmt(quote.FeeAtom));
                    SendReviewMemoCaption = Loc.Instance["send.memoLabel"];
                    SendReviewMemo = quote.Memo.Length == 0 ? Loc.Instance["send.reviewNoMemo"] : quote.Memo;
                    BuildSendSimulation(
                        balance: (decimal)from.Amount,
                        amount: quote.AmountAtom,
                        networkFee: quote.FeeAtom,
                        symbol: "ATOM");
                    break;
                }

                case "XRP":
                {
                    // The address, the tag, an unactivated account, a destination that demands a tag or is
                    // not an account yet, and the reserve this account must keep are all checked by the
                    // sender before anything is signed (roadmap N.4).
                    var (quote, error) = await _xrpSender.PrepareAsync(from.Address, SendTo.Trim(), amount, SendMemo);
                    if (quote is null) { SendError = error ?? Loc.Instance["send.errPrepareFailed"]; return; }
                    _xrpQuote = quote;
                    SendQuoteSummary = $"Send {Fmt(quote.AmountXrp)} XRP  →  {quote.To}";
                    SendQuoteFee = quote.CreatesAccount
                        ? string.Format(Loc.Instance["send.xrpFeeCreates"], Fmt(quote.FeeXrp), Fmt(quote.ReserveXrp))
                        : string.Format(Loc.Instance["send.xrpFee"], Fmt(quote.FeeXrp));
                    SendReviewMemoCaption = Loc.Instance["send.tagLabel"];
                    SendReviewMemo = quote.DestinationTag is { } tag
                        ? tag.ToString(CultureInfo.InvariantCulture)
                        : Loc.Instance["send.reviewNoTag"];
                    BuildSendSimulation(
                        balance: (decimal)from.Amount,
                        amount: quote.AmountXrp,
                        networkFee: quote.FeeXrp,
                        symbol: "XRP");
                    break;
                }

                case "NEAR":
                {
                    // The implicit account IS the public key in hex; the sender checks the account, its
                    // access key and the destination before anything is signed (roadmap N.7).
                    byte[] publicKey;
                    try { publicKey = Convert.FromHexString(from.Address); }
                    catch { SendError = Loc.Instance["send.errPrepareFailed"]; return; }

                    var (quote, error) = await _nearSender.PrepareAsync(from.Address, publicKey, SendTo.Trim(), amount);
                    if (quote is null) { SendError = error ?? Loc.Instance["send.errPrepareFailed"]; return; }
                    _nearQuote = quote;
                    SendQuoteSummary = $"Send {Fmt(quote.AmountNear)} NEAR  →  {quote.To}";
                    SendQuoteFee = quote.CreatesAccount
                        ? string.Format(Loc.Instance["send.nearFeeCreates"], Fmt(quote.FeeCapNear))
                        : string.Format(Loc.Instance["send.nearFee"], Fmt(quote.FeeCapNear));
                    BuildSendSimulation(
                        balance: (decimal)from.Amount,
                        amount: quote.AmountNear,
                        networkFee: quote.FeeCapNear,
                        symbol: "NEAR");
                    break;
                }

                case "ADA":
                {
                    var (quote, error) = await _adaSender.PrepareAsync(from.Address, SendTo.Trim(), amount);
                    if (quote is null) { SendError = error ?? Loc.Instance["send.errPrepareFailed"]; return; }
                    _adaQuote = quote;
                    SendQuoteSummary = $"Send {Fmt(quote.Amount)} ADA  →  {quote.To}";
                    SendQuoteFee = $"Network fee ≈ {Fmt(quote.Fee / 1_000_000m)} ADA · {quote.Inputs.Count} input(s) · change returns to you";
                    break;
                }

                case "ZEC":
                {
                    // Transparent Zcash (roadmap N.8): the coins and the chain tip are read, the
                    // ZIP-317 fee follows from how many coins fund the spend, and the signature will be
                    // bound to the consensus branch id at the height this expires under.
                    var (quote, error) = await _zecSender.PrepareAsync(from.Address, SendTo.Trim(), amount);
                    if (quote is null) { SendError = error ?? Loc.Instance["send.errPrepareFailed"]; return; }
                    _zecQuote = quote;
                    SendQuoteSummary = $"Send {Fmt(quote.Amount)} ZEC  →  {quote.To}";
                    SendQuoteFee = string.Format(
                        Loc.Instance[quote.ChangeSweptToFee ? "send.zecFeeNoChange" : "send.zecFee"],
                        Fmt(quote.FeeZec), quote.InputCount);
                    BuildSendSimulation(
                        balance: (decimal)from.Amount,
                        amount: quote.Amount,
                        networkFee: quote.FeeZec,
                        symbol: "ZEC");
                    break;
                }

                case "DCR":
                {
                    // Decred (roadmap N.12): the coins are read with the block height and position each
                    // input must repeat, the fee follows from how many coins fund the payment, and the
                    // signature hash is Decred's own (BLAKE-256 over the prefix and the signing witness).
                    var (quote, error) = await _dcrSender.PrepareAsync(from.Address, SendTo.Trim(), amount);
                    if (quote is null) { SendError = error ?? Loc.Instance["send.errPrepareFailed"]; return; }
                    _dcrQuote = quote;
                    SendQuoteSummary = $"Send {Fmt(quote.Amount)} DCR  →  {quote.To}";
                    SendQuoteFee = string.Format(
                        Loc.Instance[quote.ChangeSweptToFee ? "send.dcrFeeNoChange" : "send.dcrFee"],
                        Fmt(quote.FeeDcr), quote.InputCount);
                    BuildSendSimulation(
                        balance: (decimal)from.Amount,
                        amount: quote.Amount,
                        networkFee: quote.FeeDcr,
                        symbol: "DCR");
                    break;
                }
            }

            HasSendQuote = true;
            StatusMessage = Loc.Instance["status.reviewTransfer"];
        }
    }

    /// <summary>
    /// Refreshes BTC/LTC balances by scanning every derived address (external + internal) and
    /// aggregating their UTXOs, caching the scan for the send path. A transient explorer error keeps
    /// the last good balance rather than showing a lower, wrong number (roadmap §1.10, §3.2).
    /// </summary>
    /// <summary>
    /// The UTXO chains whose balance comes from a full HD scan across every address rather than from
    /// one address, and therefore the chains on which handing out a fresh receive address is safe.
    ///
    /// These are the same list on purpose. The cardinal rule of this wallet is that it must never
    /// issue an address it cannot then find and spend — an address the scan does not walk is money the
    /// user can see arrive and never move. <c>ReceiveRotationTests</c> pins that.
    /// </summary>
    public static readonly string[] UtxoScanChains = ["BTC", "LTC", "BCH", "DOGE"];

    /// <summary>When each chain last completed a full scan, so a rate-limited explorer is not walked
    /// on every sixty-second refresh.</summary>
    private readonly Dictionary<string, DateTimeOffset> _lastUtxoScan = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The shortest gap between full gap-limit walks of a chain.
    ///
    /// A walk is one request per address, so the cost is set by whoever answers them. Esplora
    /// (BTC/LTC) tolerates a walk a minute and always has. BlockCypher's keyless tier does not —
    /// walking DOGE every minute would exhaust the hourly allowance within a few refreshes and leave
    /// the user with no balance at all, which is worse than a balance that is a few minutes old.
    ///
    /// This only delays noticing money that ARRIVED. Money that left is reflected immediately: a send
    /// drops the cached scan and clears this stamp, so the change address is picked up on the very
    /// next refresh.
    /// </summary>
    private static TimeSpan UtxoScanCooldown(string symbol) => symbol.ToUpperInvariant() switch
    {
        "DOGE" => TimeSpan.FromMinutes(15),   // BlockCypher, keyless: ~100 requests an hour
        "BCH" => TimeSpan.FromMinutes(4),     // Haskoin, more generous but still somebody's server
        // Esplora. Every sixty seconds was enough for Blockstream to start answering 429 — and a
        // rate-limited explorer is an unreadable balance on the user's screen.
        _ => TimeSpan.FromMinutes(2),
    };

    /// <summary>When each chain last had a FULL gap-limit walk, as opposed to a refresh.</summary>
    private readonly Dictionary<string, DateTimeOffset> _lastFullUtxoScan = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// How often a chain gets a full gap-limit walk. In between, a refresh re-reads every address the
    /// wallet has issued or seen used plus <see cref="UtxoAccountScanner.RefreshGapLimit"/> past them —
    /// roughly a fifth of the requests. The first scan after unlock is always full.
    /// </summary>
    private static TimeSpan FullUtxoScanInterval(string symbol) =>
        symbol.Equals("DOGE", StringComparison.OrdinalIgnoreCase) ? TimeSpan.FromHours(2) : TimeSpan.FromMinutes(30);

    private bool DueForFullUtxoScan(string symbol) =>
        !_lastFullUtxoScan.TryGetValue(symbol, out var last) ||
        DateTimeOffset.UtcNow - last >= FullUtxoScanInterval(symbol);

    /// <summary>True when this chain should be walked now. Always true until it has been walked once:
    /// a cooldown must never be the reason a balance has never been read at all.</summary>
    private bool DueForUtxoScan(string symbol)
    {
        if (!_utxoScans.ContainsKey(symbol)) return true;
        if (!_lastUtxoScan.TryGetValue(symbol, out var last)) return true;
        return DateTimeOffset.UtcNow - last >= UtxoScanCooldown(symbol);
    }

    private async Task RefreshUtxoWalletsAsync(
        IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices, CancellationToken ct)
    {
        if (_unlockedMnemonic is null) return;
        var dataKey = OpenDataKey;

        // Every UTXO chain the wallet spends from, scanned across ALL its addresses rather than just
        // the first one. BCH and DOGE used to be read by a single-address balance call, which meant the
        // change from a send — which lands on an internal address by design — simply vanished from the
        // shown balance until the next send re-scanned. The money was never lost; the number was wrong,
        // which on a wallet is nearly as bad.
        //
        // The scans run CONCURRENTLY: one after the other meant waiting for the sum of four full
        // gap-limit walks. Only the network phase overlaps; results are applied one at a time below, so
        // Accounts and the address index are never mutated from two places at once.
        var targets = new List<(string Symbol, WalletAccountViewModel Account, ChainId Chain)>();
        foreach (var symbol in UtxoScanChains)
        {
            if (!DueForUtxoScan(symbol)) continue;

            // The coin's own row: a token calling itself "BTC" must not be handed the wallet's scan.
            var account = Accounts.FirstOrDefault(a =>
                a.Symbol == symbol && a.Contract.Length == 0 && a.SupportStatus == "Ready" && IsRealAddress(a.Address));
            if (account is null) continue;

            var chain = ParseChain(symbol);
            if (chain is null) continue;

            targets.Add((symbol, account, chain.Value));
        }

        var fullWalk = targets.ToDictionary(t => t.Symbol, t => DueForFullUtxoScan(t.Symbol), StringComparer.OrdinalIgnoreCase);

        // Which servers are answering is asked first, with a question that names no address — so a scan
        // does not spend fifteen seconds through Tor finding out that its first server hangs.
        if (targets.Count > 0) await ExplorerWarmUp.EnsureAsync(ct);

        async Task<UtxoScanResult?> ScanOrNullAsync(string symbol, ChainId chain)
        {
            try
            {
                return await _utxoScanner.ScanAsync(
                    _unlockedMnemonic!, chain, UtxoExplorerFor(symbol),
                    _addrIndex.FloorsFor(dataKey, symbol), ct: ct,
                    gapLimit: fullWalk[symbol] ? null : UtxoAccountScanner.RefreshGapLimit);
            }
            // Only our own cancel ends the refresh. A request that timed out used to arrive here as a
            // cancel too, and rethrowing it aborted every other chain's refresh along with this one.
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch
            {
                // Leave the prior amount in place; the next refresh retries.
                return null;
            }
        }

        // Each chain is shown the moment ITS walk finishes: waiting for all of them held a fast Litecoin
        // scan back behind a slow Bitcoin one. Continuations resume on the UI thread one at a time, so
        // Accounts and the address index are still never written from two places at once.
        async Task ScanAndShowAsync((string Symbol, WalletAccountViewModel Account, ChainId Chain) target)
        {
            var scan = await ScanOrNullAsync(target.Symbol, target.Chain);
            if (ct.IsCancellationRequested) return;   // scanned for a wallet that may no longer be open
            ApplyUtxoScan(target.Symbol, target.Account, scan, fullWalk[target.Symbol], dataKey, prices);
            RefreshHoldings();
            RecalcBalance();
        }

        await Task.WhenAll(targets.Select(ScanAndShowAsync));
        ct.ThrowIfCancellationRequested();
    }

    private void ApplyUtxoScan(string symbol, WalletAccountViewModel account, UtxoScanResult? scan, bool fullWalk,
        WalletDataKey dataKey, IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices)
    {
        var at = IndexOfAccount(account);
        if (at < 0) return;
        var current = Accounts[at];
        if (scan is null)
        {
            // The walk failed outright. Whatever is on the row is the last thing we knew, and it
            // must stop presenting itself as current — a rate-limited explorer is not a zero
            // balance (MANIFESTO §4 / P0.6).
            var (_, failedState) = BalanceReadout.Apply(null, current.Amount, current.Balance);
            Accounts[at] = current with { Balance = failedState };
            return;
        }

        // An address seen used is used, whatever else went unanswered.
        _addrIndex.RecordScan(dataKey, symbol, scan);
        var total = (double)(scan.TotalSat / 100_000_000m);

        if (scan.Partial)
        {
            // Some addresses answered and others did not (or none did: every server refusing, Tor down in
            // Tor-only mode). The figure is a floor, so it never lowers what the row already says — least
            // of all to zero. While a send is still taken off the row, what such a scan finds may well be
            // the coins just spent, so it does not raise the row either.
            //
            // Not kept for the Send screen: with a stored scan it does not look again, and a stored half
            // left it answering "not synced" until a later refresh happened to succeed.
            var sent = _pendingDebits.TryGetValue(RowKey(current), out var pending) && pending.Until > DateTimeOffset.UtcNow;
            var (known, state) = BalanceReadout.ApplyPartial(sent ? 0 : total, current.Amount, current.Balance);
            Accounts[at] = WithPrice(current with { Amount = known, Balance = state }, prices);
            return;
        }

        _lastUtxoScan[symbol] = DateTimeOffset.UtcNow;
        if (fullWalk) _lastFullUtxoScan[symbol] = DateTimeOffset.UtcNow;
        _utxoScans[symbol] = scan;

        Accounts[at] = WithPrice(current with
        {
            Amount = WithPendingDebit(current, total),
            Balance = BalanceRead.Live,
        }, prices);
    }

    private static string Fmt(decimal value) =>
        value.ToString("0.########", CultureInfo.InvariantCulture);

    /// <summary>
    /// Quotes an ERC-20 transfer: to the token's contract, carrying no ether, with the recipient and
    /// amount in the calldata (roadmap N.1).
    ///
    /// Everything fund-critical is read rather than assumed — the contract from the holdings row, the
    /// decimals that contract reported, and the token balance from the contract itself at quote time.
    /// A row whose decimals were never read is refused: a guess there is wrong by powers of ten.
    /// </summary>
    private async Task PrepareTokenSendAsync(string sendKey, decimal amount)
    {
        var token = TokenAccountFor(sendKey);
        if (token is null)
        {
            SendError = Loc.Instance["send.errTokenGone"];
            return;
        }

        var onTron = IsTronTokenKey(sendKey);
        var onTon = IsJettonKey(sendKey);
        var onSolana = IsSplKey(sendKey);
        var fundingSymbol = onSolana ? "SOL" : onTon ? "TON" : onTron ? "TRX" : "ETH";
        var fundingChain = onSolana ? "Solana" : onTon ? "TON" : onTron ? "TRON" : "Ethereum";

        var from = Accounts.FirstOrDefault(a => a.Symbol == fundingSymbol && a.SupportStatus is "Ready" or "Receive only");
        if (from is null || !IsRealAddress(from.Address))
        {
            SendError = string.Format(Loc.Instance["send.errNoAccount"], fundingChain);
            return;
        }

        // The review says what will happen before anything is signed: the token amount, and that the
        // fee comes out of ETH rather than out of the token being sent.
        SendReviewTo = SendTo.Trim();
        SendReviewAmount = $"{Fmt(amount)} {token.Symbol}";
        SendReviewFiat = FiatEquivalentLabel(token.Symbol, amount);
        SendReviewDebit = string.Format(Loc.Instance["send.debitToken"], SendReviewAmount);

        if (TransportGateError() is { } routeError)
        {
            SendError = routeError;
            return;
        }

        _sendSymbol = token.Symbol;
        await RunBusyAsync(async () =>
        {
            StatusMessage = Loc.Instance["status.reviewTransfer"];

            if (onSolana)
            {
                // Everything the transfer depends on — the mint's program and decimals, the balance in
                // this wallet's token account, what the destination is and whether its token account
                // exists — is read from the chain by the sender, not taken from the holdings row.
                var (splQuote, splError) = await _splSender.PrepareAsync(
                    from.Address, token.Contract, token.Symbol, SendTo.Trim(), amount);

                if (splQuote is null)
                {
                    SendError = splError ?? Loc.Instance["send.errPrepareFailed"];
                    return;
                }

                _splQuote = splQuote;
                _sendTokenAmount = amount;
                HasSendQuote = true;
                SendQuoteSummary = $"Send {Fmt(amount)} {token.Symbol}  →  {SendTo.Trim()}";
                SendQuoteFee = splQuote.CreatesAccount
                    ? string.Format(Loc.Instance["send.splFeeCreates"], Fmt(splQuote.FeeSol), Fmt(splQuote.RentSol), token.Symbol)
                    : string.Format(Loc.Instance["send.splFee"], Fmt(splQuote.FeeSol));
                // A token whose issuer can freeze or seize it says so here, before it is sent.
                if (splQuote.IssuerPowers is { Length: > 0 } powers) SendQuoteFee += $"  ·  {powers}";
                StatusMessage = Loc.Instance["status.reviewTransfer"];
                return;
            }

            if (onTon)
            {
                // The message goes to the sender's OWN jetton wallet with TON attached for gas; that
                // contract credits the recipient's jetton wallet. Two addresses, not one.
                var (jettonQuote, jettonError) = await _tonSender.PrepareJettonAsync(
                    from.Address, token.TokenWallet, SendTo.Trim(), amount, token.TokenDecimals, token.Symbol);

                if (jettonQuote is null)
                {
                    SendError = jettonError ?? Loc.Instance["send.errPrepareFailed"];
                    return;
                }

                _tonQuote = jettonQuote;
                _sendTokenAmount = amount;
                HasSendQuote = true;
                SendQuoteSummary = $"Send {Fmt(amount)} {token.Symbol}  →  {SendTo.Trim()}";
                SendQuoteFee = Loc.Instance["send.jettonFee"];
                StatusMessage = Loc.Instance["status.reviewTransfer"];
                return;
            }

            if (onTron)
            {
                // TRON builds the unsigned transaction server-side and the wallet signs its txID;
                // the fee comes out of TRX energy/bandwidth, never out of the token.
                var (tronQuote, tronError) = await _tronSender.PrepareTokenAsync(
                    from.Address, token.Contract, SendTo.Trim(), amount, token.TokenDecimals, token.Symbol);

                if (tronQuote is null)
                {
                    SendError = tronError ?? Loc.Instance["send.errPrepareFailed"];
                    return;
                }

                _tronQuote = tronQuote;
                _sendTokenAmount = amount;
                HasSendQuote = true;
                SendQuoteSummary = $"Send {Fmt(amount)} {token.Symbol}  →  {SendTo.Trim()}";
                SendQuoteFee = Loc.Instance["send.trc20Fee"];
                StatusMessage = Loc.Instance["status.reviewTransfer"];
                return;
            }

            // The network the token lives on: Ethereum, or the one an EVMTOKEN key names (the fee is that
            // network's native coin — BNB, POL, ETH on a rollup — at the same 0x address).
            var (quote, error) = await _ethSender.PrepareTokenAsync(
                from.Address, token.Contract, SendTo.Trim(), amount, token.TokenDecimals, EvmChainForSendKey(sendKey));

            if (quote is null)
            {
                SendError = error ?? Loc.Instance["send.errPrepareFailed"];
                return;
            }

            _sendQuote = quote;
            _sendTokenSymbol = token.Symbol;
            _sendTokenAmount = amount;
            HasSendQuote = true;
            SendQuoteSummary = $"Send {Fmt(amount)} {token.Symbol}  →  {SendTo.Trim()}";
            SendQuoteFee = string.Format(
                Loc.Instance["send.erc20Fee"], Fmt(quote.MaxFeeEth), new Uri(quote.Rpc).Host);
            StatusMessage = Loc.Instance["status.reviewTransfer"];
        });
    }

    /// <summary>The ticker of the ERC-20 being sent, so Confirm can route the quote to the contract
    /// path and the activity row can name the token rather than "ETH".</summary>
    private string? _sendTokenSymbol;

    /// <summary>The token amount the review showed. The transaction itself carries zero ether, so
    /// this is the only place the real figure survives to the activity feed.</summary>
    private decimal _sendTokenAmount;

    /// <summary>
    /// Step 2: the user explicitly confirms — derive the key, sign locally, broadcast, zero the key.
    /// </summary>
    [RelayCommand]
    private async Task ConfirmSendAsync()
    {
        if (RefuseWatchOnly()) return;   // nothing here can sign (H.5)
        var haveQuote = _sendQuote is not null || _btcQuote is not null || _solQuote is not null
                        || _tonQuote is not null || _tronQuote is not null || _adaQuote is not null
                        || _splQuote is not null
                        || _xlmQuote is not null || _nearQuote is not null || _xrpQuote is not null
                        || _atomQuote is not null || _dotQuote is not null || _zecQuote is not null
                        || _nanoQuote is not null || _dcrQuote is not null
                        || (_sendSymbol == "XMR" && _moneroAmount > 0);
        if (_unlockedMnemonic is null || !haveQuote)
        {
            SendError = Loc.Instance["send.errPrepareFirst"];
            return;
        }

        // Checked AGAIN at the last moment, not only at Review: Tor can drop, or the proxy can be
        // changed, between reading a quote and confirming it. A broadcast is the one request that
        // ties an IP to specific coins permanently, so it fails closed (roadmap P0.7).
        if (TransportGateError() is { } routeError)
        {
            SendError = routeError;
            return;
        }

        // The password again, when asked for: the vault is opened with it and must give back THIS
        // wallet's phrase — a duress password opens the decoy and does not confirm a send from the real
        // wallet, nor the other way round. Nothing is signed before this passes.
        if (RequirePasswordForSend)
        {
            var typed = SendConfirmPassword ?? string.Empty;
            SendConfirmPassword = string.Empty;
            if (typed.Length == 0)
            {
                SendError = Loc.Instance["send.passwordNeeded"];
                return;
            }

            string opened;
            try
            {
                StatusMessage = Loc.Instance["send.passwordChecking"];
                opened = await _vault.UnlockAsync(typed);
            }
            catch
            {
                SendError = Loc.Instance["send.passwordWrong"];
                return;
            }

            if (!string.Equals(opened.Trim(), _unlockedMnemonic.Trim(), StringComparison.Ordinal))
            {
                SendError = Loc.Instance["send.passwordWrong"];
                return;
            }
        }

        await RunSendAsync(async () =>
        {
            StatusMessage = Loc.Instance["status.signingBroadcast"];
            switch (_sendSymbol)
            {
                // An ERC-20 transfer, matched FIRST: its quote carries calldata and goes to the
                // token contract, so it must never fall into the native-send case below, which would
                // sign a plain transfer to the contract address and burn the fee for nothing.
                case not null when _sendTokenSymbol is not null && _sendQuote is not null:
                {
                    var quote = _sendQuote;
                    var token = _sendTokenSymbol;
                    var priv = _deriver.DeriveEthereumPrivateKey(_unlockedMnemonic!);
                    try
                    {
                        var result = await _ethSender.SignAndBroadcastContractAsync(quote, priv);
                        var explorer = EthTransactionSender.ExplorerTxForChainId(quote.ChainId) + result.TxHash;

                        // The activity row names the TOKEN and its amount — the transaction's own
                        // value is zero ether, which would otherwise be recorded as a 0 ETH send.
                        await FinishEvmSendAsync(result, token, _sendTokenAmount, SendReviewTo, explorer);
                    }
                    finally
                    {
                        System.Security.Cryptography.CryptographicOperations.ZeroMemory(priv);
                    }

                    break;
                }

                // Every EVM network in the sender's own registry, matched against that registry rather
                // than a list repeated here — which is how Linea came to be offered in the picker and
                // then refused at confirm time with "prepare first".
                case not null when _sendQuote is not null && EthTransactionSender.Chains.ContainsKey(_sendSymbol):
                {
                    var quote = _sendQuote;
                    // Every EVM chain (mainnet, side-chains and L2 rollups) shares the same Ethereum key
                    // and 0x address.
                    var priv = _deriver.DeriveEthereumPrivateKey(_unlockedMnemonic!);
                    try
                    {
                        var result = await _ethSender.SignAndBroadcastAsync(quote, priv);
                        // The L2 rollups all report Symbol "ETH", so the explorer is resolved by the
                        // quote's chain id, not its symbol — otherwise an Arbitrum tx would link to
                        // etherscan (mainnet) instead of arbiscan.
                        var explorer = EthTransactionSender.ExplorerTxForChainId(quote.ChainId) + result.TxHash;
                        await FinishEvmSendAsync(result, quote.Symbol, quote.AmountEth, quote.To, explorer);
                    }
                    finally
                    {
                        System.Security.Cryptography.CryptographicOperations.ZeroMemory(priv);
                    }

                    break;
                }

                case "BTC" or "LTC" or "DOGE" or "BCH" when _btcQuote is not null && _btcPlan is not null && _btcRequest is not null:
                {
                    var quote = _btcQuote;
                    var dataKey = OpenDataKey;
                    var spentSymbol = _btcPlanSymbol ?? quote.Symbol;

                    bool ok;
                    string? txid, error;
                    // True when the network never said whether it took the transaction.
                    var unclear = false;
                    string? payjoinNote = null;

                    if (_payjoinPlanned && PayjoinEndpointFor(spentSymbol) is { } endpoint)
                    {
                        var outcome = await _btcSender.SignAndBroadcastPayjoinAsync(
                            _unlockedMnemonic!, dataKey, _addrIndex, spentSymbol, _btcPlan, _btcRequest, endpoint);
                        (ok, txid, error) = (outcome.Ok, outcome.TxId, outcome.Error);

                        if (!ok && outcome.OriginalLeftDevice)
                        {
                            // The receiver holds a signed copy: this is NOT a send that never left, and
                            // it must not be offered as a retry — that could pay twice.
                            _utxoScans.Remove(spentSymbol);
                            _lastUtxoScan.Remove(spentSymbol);
                            ClearSendQuotes();
                            SendTo = string.Empty;
                            SendAmount = string.Empty;
                            SendError = string.Format(Loc.Instance["send.payjoinOriginalOut"], error);
                            StatusMessage = Loc.Instance["status.broadcastFailed"];
                            break;
                        }

                        payjoinNote = outcome.UsedPayjoin
                            ? string.Format(Loc.Instance["send.payjoinDone"], outcome.FeeContributionSat)
                            : outcome.PayjoinFailure is { } why
                                ? string.Format(Loc.Instance["send.payjoinFellBack"], why)
                                : null;
                    }
                    else
                    {
                        // Signs across every input address in the plan and reserves the internal change
                        // index (persisted before broadcast) — no key #0 assumption.
                        (ok, txid, error, unclear) = await _btcSender.SignAndBroadcastHdAsync(
                            _unlockedMnemonic!, dataKey, _addrIndex, spentSymbol, _btcPlan, _btcRequest);
                    }

                    // Force a fresh scan next time so the spent inputs and new change are reflected.
                    // The cooldown stamp goes with it: change landing on an internal address is exactly
                    // the case the user must not have to wait ten minutes to see.
                    _utxoScans.Remove(spentSymbol);
                    _lastUtxoScan.Remove(spentSymbol);
                    var explorer = _sendSymbol switch
                    {
                        "BTC" => $"mempool.space/tx/{txid}",
                        "DOGE" => $"live.blockcypher.com/doge/tx/{txid}",
                        "BCH" => $"blockchair.com/bitcoin-cash/transaction/{txid}",
                        _ => $"live.blockcypher.com/ltc/tx/{txid}",
                    };
                    if (unclear)
                    {
                        // The network never said whether it took it. Recorded as Pending against the
                        // transaction id that was signed, and never offered as a retry: a second send
                        // would choose different coins and pay twice.
                        ShowSendReceipt(SendReceiptState.Unclear, quote.Symbol, quote.Amount, quote.To,
                            txid, txid is null ? null : explorer, error ?? Loc.Instance["send.errBroadcast"]);
                        ClearSendQuotes();
                        SendTo = string.Empty;
                        SendAmount = string.Empty;
                        StatusMessage = Loc.Instance["status.broadcastFailed"];
                        PushActivity("Sent", quote.Symbol, $"-{Fmt(quote.Amount)}", quote.To, "now",
                            txid is null ? null : $"https://{explorer}", "Pending");
                        break;
                    }

                    await FinishSendAsync(ok, txid, error, quote.Symbol, quote.Amount, quote.To, explorer);
                    if (ok && payjoinNote is not null) SendSuccess += "\n" + payjoinNote;
                    break;
                }

                case "SOL" when _solQuote is not null:
                {
                    var quote = _solQuote;
                    var priv = _deriver.DeriveSolanaPrivateKey(_unlockedMnemonic!);
                    try
                    {
                        var outcome = await _solSender.SignAndBroadcastAsync(quote, priv);
                        var explorer = outcome.Signature is null ? "" : $"solscan.io/tx/{outcome.Signature}";

                        if (outcome.Outcome is SolSubmitOutcome.Unknown or SolSubmitOutcome.Pending)
                        {
                            // It may still land until its blockhash expires. Never offered as a retry: the
                            // transaction id is known, and a fresh send could pay twice.
                            ShowSendReceipt(SendReceiptState.Unclear, "SOL", quote.AmountSol, quote.To,
                                outcome.Signature, explorer, outcome.Message ?? Loc.Instance["send.errBroadcast"]);
                            ClearSendQuotes();
                            SendTo = string.Empty;
                            SendAmount = string.Empty;
                            StatusMessage = Loc.Instance["status.broadcastFailed"];
                            PushActivity("Sent", "SOL", $"-{Fmt(quote.AmountSol)}", quote.To, "now",
                                explorer.Length > 0 ? $"https://{explorer}" : null, "Pending");
                            break;
                        }

                        // Included means a confirmed block holds it. A failure in a block cost only the
                        // fee and moved nothing, so it is a failed send like any other.
                        await FinishSendAsync(outcome.Outcome == SolSubmitOutcome.Included, outcome.Signature,
                            outcome.Message, "SOL", quote.AmountSol, quote.To, explorer, confirmed: true);
                    }
                    finally
                    {
                        System.Security.Cryptography.CryptographicOperations.ZeroMemory(priv);
                    }

                    break;
                }

                // Any TRON quote — native TRX or a TRC-20 of any ticker (roadmap N.2). Matching on
                // the quote rather than on a list of symbols is what stops a newly-sendable token
                // from falling through to "prepare first" with a perfectly good quote in hand.
                case not null when _tronQuote is not null:
                {
                    var quote = _tronQuote;
                    var key = _deriver.DeriveTronKey(_unlockedMnemonic!);
                    var (ok, txId, error, unclear) = await _tronSender.SignAndBroadcastAsync(quote, key);
                    await FinishSendAsync(ok, txId, error, unclear, quote.Symbol, quote.Amount, quote.To,
                        txId is null ? "" : $"tronscan.org/#/transaction/{txId}");
                    break;
                }

                // An SPL token (roadmap N.3), matched on the quote like the other tokens.
                case not null when _splQuote is not null:
                {
                    var quote = _splQuote;
                    var priv = _deriver.DeriveSolanaPrivateKey(_unlockedMnemonic!);
                    try
                    {
                        var outcome = await _splSender.SignAndBroadcastAsync(quote, priv);
                        var explorer = outcome.Signature is null ? "" : $"solscan.io/tx/{outcome.Signature}";

                        if (outcome.Outcome is SolSubmitOutcome.Unknown or SolSubmitOutcome.Pending)
                        {
                            // It may still land until its blockhash expires. Never offered as a retry.
                            ClearSendQuotes();
                            SendTo = string.Empty;
                            SendAmount = string.Empty;
                            SendError = outcome.Message ?? Loc.Instance["send.errBroadcast"];
                            StatusMessage = Loc.Instance["status.broadcastFailed"];
                            PushActivity("Sent", quote.Symbol, $"-{Fmt(quote.Amount)}", quote.To, "now",
                                explorer.Length > 0 ? $"https://{explorer}" : null, "Pending");
                            break;
                        }

                        await FinishSendAsync(outcome.Outcome == SolSubmitOutcome.Included, outcome.Signature,
                            outcome.Message, quote.Symbol, quote.Amount, quote.To, explorer);
                    }
                    finally
                    {
                        System.Security.Cryptography.CryptographicOperations.ZeroMemory(priv);
                    }

                    break;
                }

                // Any TON quote — native TON or a jetton (roadmap N.3). Matching on the quote rather
                // than on the ticker is what lets a jetton of any symbol reach its own signer instead
                // of falling through to "prepare first" with a good quote in hand.
                case not null when _tonQuote is not null:
                {
                    var quote = _tonQuote;
                    // A TON-native wallet signs with the TON-mnemonic seed; a BIP39 wallet uses its
                    // m/44'/607'/0' key. Both are the 32-byte ed25519 seed the sender expects.
                    var priv = _isTonWallet
                        ? TonMnemonic.ToSeed(_unlockedMnemonic!)
                        : _deriver.DeriveTonPrivateKey(_unlockedMnemonic!);
                    try
                    {
                        // A jetton quote carries the token's own wallet and units, and signs a
                        // different message; the TON amount on it is gas, not the transfer.
                        var isJetton = quote.JettonWallet is not null;
                        var (ok, _, error, unclear) = isJetton
                            ? await _tonSender.SignAndBroadcastJettonAsync(quote, priv)
                            : await _tonSender.SignAndBroadcastAsync(quote, priv);

                        await FinishSendAsync(ok, ok ? quote.To : null, error, unclear,
                            isJetton ? quote.JettonSymbol ?? "TON" : "TON",
                            isJetton ? _sendTokenAmount : quote.AmountTon,
                            quote.To, $"tonviewer.com/{quote.From}");
                    }
                    finally
                    {
                        System.Security.Cryptography.CryptographicOperations.ZeroMemory(priv);
                    }

                    break;
                }

                case "XLM" when _xlmQuote is not null:
                {
                    var quote = _xlmQuote;
                    var seed = _deriver.DeriveStellarPrivateKey(_unlockedMnemonic!);
                    try
                    {
                        var outcome = await _xlmSender.SignAndBroadcastAsync(quote, seed);
                        var explorer = outcome.Hash is null ? "" : $"stellar.expert/explorer/public/tx/{outcome.Hash}";

                        if (outcome.Outcome == StellarSubmitOutcome.Unknown)
                        {
                            // It may be in a ledger. Never offered as a retry: a fresh send would take the
                            // next sequence number and pay twice. The transaction's own five-minute window
                            // is what settles it, and the message says until when.
                            ClearSendQuotes();
                            SendTo = string.Empty;
                            SendAmount = string.Empty;
                            SendMemo = string.Empty;
                            SendError = outcome.Message ?? Loc.Instance["send.errBroadcast"];
                            StatusMessage = Loc.Instance["status.broadcastFailed"];
                            PushActivity("Sent", "XLM", $"-{Fmt(quote.AmountXlm)}", quote.To, "now",
                                explorer.Length > 0 ? $"https://{explorer}" : null, "Pending");
                            break;
                        }

                        await FinishSendAsync(outcome.Outcome == StellarSubmitOutcome.Included, outcome.Hash,
                            outcome.Message, "XLM", quote.AmountXlm, quote.To, explorer);
                    }
                    finally
                    {
                        System.Security.Cryptography.CryptographicOperations.ZeroMemory(seed);
                    }

                    break;
                }

                case "XNO" when _nanoQuote is not null:
                {
                    var quote = _nanoQuote;
                    var key = _deriver.DeriveNanoPrivateKey(_unlockedMnemonic!);
                    try
                    {
                        var progress = new Progress<(string Step, int Index, int Count)>(p => StatusMessage = p.Step switch
                        {
                            "pocket" => string.Format(Loc.Instance["status.nanoPocket"], p.Index, p.Count),
                            "work" => Loc.Instance["status.nanoWork"],
                            _ => Loc.Instance["status.nanoPublish"],
                        });
                        var result = await _nanoSender.SendAsync(key, quote, progress);
                        var explorer = result.Hash is null ? "" : $"nanolooker.com/block/{result.Hash}";
                        await FinishSendAsync(result.Ok, result.Hash, result.Error, result.Unclear, "XNO", quote.Amount, quote.To, explorer);
                    }
                    finally
                    {
                        System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
                    }
                    break;
                }

                case "DOT" when _dotQuote is not null:
                {
                    var quote = _dotQuote;
                    using var key = _deriver.DeriveDotKeypair(_unlockedMnemonic!);
                    var outcome = await _dotSender.SignAndBroadcastAsync(quote, key);
                    var explorer = outcome.Hash is null ? "" : $"assethub-polkadot.subscan.io/extrinsic/{outcome.Hash}";

                    if (outcome.Outcome == DotSubmitOutcome.Unknown)
                    {
                        // It may still be included until its era ends. Never offered as a retry: a fresh
                        // send would take the next nonce and could pay twice.
                        ClearSendQuotes();
                        SendTo = string.Empty;
                        SendAmount = string.Empty;
                        SendError = outcome.Message ?? Loc.Instance["send.errBroadcast"];
                        StatusMessage = Loc.Instance["status.broadcastFailed"];
                        PushActivity("Sent", "DOT", $"-{Fmt(quote.AmountDot)}", quote.To, "now",
                            explorer.Length > 0 ? $"https://{explorer}" : null, "Pending");
                        break;
                    }

                    // Included means a finalized block holds it and its events say it succeeded. A failure
                    // there cost only the fee and moved nothing, so it is a failed send like any other.
                    await FinishSendAsync(outcome.Outcome == DotSubmitOutcome.Included, outcome.Hash,
                        outcome.Message, "DOT", quote.AmountDot, quote.To, explorer);
                    break;
                }

                case "ATOM" when _atomQuote is not null:
                {
                    var quote = _atomQuote;
                    using var key = _deriver.DeriveCosmosKey(_unlockedMnemonic!);
                    var outcome = await _atomSender.SignAndBroadcastAsync(quote, key);
                    var explorer = outcome.Hash is null ? "" : $"www.mintscan.io/cosmos/tx/{outcome.Hash}";

                    if (outcome.Outcome is CosmosSubmitOutcome.Unknown or CosmosSubmitOutcome.Pending)
                    {
                        // It may still land in a block until its timeout height. Never offered as a retry:
                        // a fresh send would take the next sequence number and could pay twice.
                        ClearSendQuotes();
                        SendTo = string.Empty;
                        SendAmount = string.Empty;
                        SendMemo = string.Empty;
                        SendError = outcome.Message ?? Loc.Instance["send.errBroadcast"];
                        StatusMessage = Loc.Instance["status.broadcastFailed"];
                        PushActivity("Sent", "ATOM", $"-{Fmt(quote.AmountAtom)}", quote.To, "now",
                            explorer.Length > 0 ? $"https://{explorer}" : null, "Pending");
                        break;
                    }

                    // Included means a block holds it. A failure in a block cost only the fee and paid
                    // nothing, so it is a failed send like any other.
                    await FinishSendAsync(outcome.Outcome == CosmosSubmitOutcome.Included, outcome.Hash,
                        outcome.Message, "ATOM", quote.AmountAtom, quote.To, explorer);
                    break;
                }

                case "XRP" when _xrpQuote is not null:
                {
                    var quote = _xrpQuote;
                    using var key = _deriver.DeriveXrpKey(_unlockedMnemonic!);
                    var outcome = await _xrpSender.SignAndBroadcastAsync(quote, key);
                    var explorer = outcome.Hash is null ? "" : $"livenet.xrpl.org/transactions/{outcome.Hash}";

                    if (outcome.Outcome == XrpSubmitOutcome.Unknown)
                    {
                        // It may still be in a ledger until its last one. Never offered as a retry: a
                        // fresh send would take the next sequence number and could pay twice.
                        ClearSendQuotes();
                        SendTo = string.Empty;
                        SendAmount = string.Empty;
                        SendMemo = string.Empty;
                        SendError = outcome.Message ?? Loc.Instance["send.errBroadcast"];
                        StatusMessage = Loc.Instance["status.broadcastFailed"];
                        PushActivity("Sent", "XRP", $"-{Fmt(quote.AmountXrp)}", quote.To, "now",
                            explorer.Length > 0 ? $"https://{explorer}" : null, "Pending");
                        break;
                    }

                    // Included means a validated ledger holds it — final, not a forecast. A failure that
                    // cost the fee is final too, and nothing was paid, so it is a failed send like any other.
                    await FinishSendAsync(outcome.Outcome == XrpSubmitOutcome.Included, outcome.Hash,
                        outcome.Message, "XRP", quote.AmountXrp, quote.To, explorer);
                    break;
                }

                case "NEAR" when _nearQuote is not null:
                {
                    var quote = _nearQuote;
                    var seed = _deriver.DeriveNearPrivateKey(_unlockedMnemonic!);
                    try
                    {
                        var outcome = await _nearSender.SignAndBroadcastAsync(quote, seed);
                        var explorer = outcome.Hash is null ? "" : $"nearblocks.io/txns/{outcome.Hash}";

                        if (outcome.Outcome == NearSubmitOutcome.Unknown)
                        {
                            // It may still execute (a NEAR transaction stays valid for about a day), so it
                            // is never offered as a retry: a fresh send could pay twice.
                            ClearSendQuotes();
                            SendTo = string.Empty;
                            SendAmount = string.Empty;
                            SendError = outcome.Message ?? Loc.Instance["send.errBroadcast"];
                            StatusMessage = Loc.Instance["status.broadcastFailed"];
                            PushActivity("Sent", "NEAR", $"-{Fmt(quote.AmountNear)}", quote.To, "now",
                                explorer.Length > 0 ? $"https://{explorer}" : null, "Pending");
                            break;
                        }

                        await FinishSendAsync(outcome.Outcome == NearSubmitOutcome.Included, outcome.Hash,
                            outcome.Message, "NEAR", quote.AmountNear, quote.To, explorer);
                    }
                    finally
                    {
                        System.Security.Cryptography.CryptographicOperations.ZeroMemory(seed);
                    }

                    break;
                }

                case "ADA" when _adaQuote is not null:
                {
                    var quote = _adaQuote;
                    var extendedKey = AdaKeys.PaymentKey(_unlockedMnemonic!);
                    try
                    {
                        var (ok, txId, error, unclear) = await _adaSender.SignAndBroadcastAsync(quote, extendedKey);
                        await FinishSendAsync(ok, txId, error, unclear, "ADA", quote.Amount, quote.To,
                            txId is null ? "" : $"cardanoscan.io/transaction/{txId}");
                    }
                    finally
                    {
                        System.Security.Cryptography.CryptographicOperations.ZeroMemory(extendedKey);
                    }

                    break;
                }

                case "ZEC" when _zecQuote is not null:
                {
                    var quote = _zecQuote;
                    using var key = _deriver.DeriveZcashKey(_unlockedMnemonic!);
                    var result = await _zecSender.SignAndBroadcastAsync(quote, key);
                    await FinishSendAsync(result.Ok, result.TxId, result.Error, result.Unclear,
                        "ZEC", quote.Amount, quote.To,
                        result.TxId is null ? "" : ZcashTransactionSender.ExplorerFor(result.TxId));
                    break;
                }

                case "DCR" when _dcrQuote is not null:
                {
                    var quote = _dcrQuote;
                    using var key = _deriver.DeriveDecredKey(_unlockedMnemonic!);
                    var result = await _dcrSender.SignAndBroadcastAsync(quote, key);
                    await FinishSendAsync(result.Ok, result.TxId, result.Error, result.Unclear,
                        "DCR", quote.Amount, quote.To,
                        result.TxId is null ? "" : DecredTransactionSender.ExplorerFor(result.TxId));
                    break;
                }

                case "XMR":
                {
                    // monero-wallet-rpc builds, signs and relays the RingCT transaction itself.
                    // The developer fee (if any) rides along as a second destination — disclosed above.
                    var result = await _monero.SendAsync(_moneroTo, _moneroAmount, _moneroFeeTo, _moneroFeeAmount);
                    await FinishSendAsync(result.Ok, result.TxHash, result.Error, result.Unclear,
                        "XMR", _moneroAmount, _moneroTo,
                        result.TxHash is null ? "" : $"xmrchain.net/tx/{result.TxHash}");
                    if (result.Ok)
                    {
                        _moneroAmount = 0;
                        _moneroTo = string.Empty;
                        _moneroFeeTo = null;
                        _moneroFeeAmount = 0m;
                        await RefreshMoneroAsync();
                    }

                    break;
                }

                default:
                    SendError = Loc.Instance["send.errPrepareFirst"];
                    break;
            }
        });
    }

    /// <summary>
    /// Finishes an EVM send. An answer the network never gave is recorded as Pending against the hash
    /// that was signed — never as a failure with a retry, which would send again with the next nonce.
    /// </summary>
    private Task FinishEvmSendAsync(EthSendResult result, string symbol, decimal amount, string to, string explorer) =>
        FinishSendAsync(result.Ok, result.TxHash, result.Error, result.Unclear, symbol, amount, to, explorer);

    /// <summary>
    /// Finishes a send whose network answer may be unclear. Unclear is not failure: the transaction was
    /// signed and may be on its way, so it is recorded as Pending against its own id and never offered
    /// as a retry — every chain here would pay twice if the same money were sent again.
    /// </summary>
    private async Task FinishSendAsync(
        bool ok, string? reference, string? error, bool unclear, string symbol, decimal amount, string to, string explorer)
    {
        if (!unclear)
        {
            await FinishSendAsync(ok, reference, error, symbol, amount, to, explorer);
            return;
        }

        OnSwapPaymentSent(reference, to, amount);   // it may have gone: a swap paid this way is followed, not retried
        // Said on a receipt, with the id to check — not as a red line under a form that has just emptied.
        ShowSendReceipt(SendReceiptState.Unclear, symbol, amount, to, reference, explorer,
            error ?? Loc.Instance["send.errBroadcast"]);
        ClearSendQuotes();
        SendTo = string.Empty;
        SendAmount = string.Empty;
        SendMemo = string.Empty;
        StatusMessage = Loc.Instance["status.broadcastFailed"];
        var link = string.IsNullOrWhiteSpace(explorer) ? null
            : explorer.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? explorer : $"https://{explorer}";
        PushActivity("Sent", symbol, $"-{Fmt(amount)}", to, "now", link, "Pending");
    }

    /// <param name="confirmed">True only when the sender itself followed the transaction into a
    /// confirmed block (Solana does). Everything else is "broadcast", and is recorded as Pending.</param>
    private Task FinishSendAsync(
        bool ok, string? reference, string? error, string symbol, decimal amount, string to, string explorer,
        bool confirmed = false)
    {
        if (ok && reference is not null)
        {
            // Built BEFORE the quotes are cleared: the plan is what knows how many of the user's own
            // addresses funded this spend, and it is about to be thrown away (roadmap P1.12).
            BuildSendLeakReport(symbol, reference);
            ShowSendReceipt(confirmed ? SendReceiptState.Confirmed : SendReceiptState.Broadcast,
                symbol, amount, to, reference, explorer);
            var spentFrom = SelectedSendAsset?.Symbol;   // read before the form is cleared
            OnSwapPaymentSent(reference, to, amount);   // the payment of a swap: the swap is now under way
            ClearSendQuotes();
            SendTo = string.Empty;
            SendAmount = string.Empty;
            SendMemo = string.Empty;
            SendSuccess = $"Broadcast ✓  {reference}\nTrack it: {explorer}";
            StatusMessage = Loc.Instance["status.txBroadcast"];
            var link = string.IsNullOrWhiteSpace(explorer) ? null
                : explorer.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? explorer : $"https://{explorer}";
            // Pending until a block is known to hold it, so the feed never says more than the wallet saw.
            PushActivity("Sent", symbol, $"-{Fmt(amount)}", to, "now", link, confirmed ? "Confirmed" : "Pending");
            // What left is known now: the row it came from shows it at once.
            ShowDebitNow(spentFrom, amount);
            // The receipt is on screen now. Reading every balance again took the better part of a
            // minute over Tor, and the send stayed "busy" for all of it — so it happens behind the
            // receipt, and once more a little later for the chains whose explorers lag a block.
            RefreshAfterSend(spentFrom);
        }
        else
        {
            SendError = error ?? Loc.Instance["send.errBroadcast"];
            StatusMessage = Loc.Instance["status.broadcastFailed"];
            // A failed broadcast never left this device, so record it as retryable (full destination and
            // amount kept in retry context, not shown, so Retry can safely re-open a pre-filled send).
            PushActivity("Sent", symbol, $"-{Fmt(amount)}", to, "now", null, "Failed",
                retryTo: to, retryAmount: amount.ToString(CultureInfo.InvariantCulture), retryChain: symbol);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Balances after a send, behind the receipt: everything once, then the one row the money left —
    /// read by itself at short intervals until an explorer shows the send (see FollowBalanceAsync).
    /// </summary>
    private void RefreshAfterSend(string? spentFrom)
    {
        _ = RefreshLiveDataAsync();
        _ = FollowBalanceAsync(spentFrom);
    }

    /// <summary>Runs a confirmed send with the sheet showing it in flight, whatever way it ends.</summary>
    private async Task RunSendAsync(Func<Task> send)
    {
        SendError = string.Empty;
        IsSendingNow = true;
        try { await RunBusyAsync(send); }
        finally { IsSendingNow = false; }
    }

    private void ClearSendQuotes()
    {
        HasSendQuote = false;
        _payjoinPlanned = false;
        ClearSendSimulation();
        _sendQuote = null;
        _btcQuote = null;
        _solQuote = null;
        _tronQuote = null;
        _tonQuote = null;
        _splQuote = null;
        _dotQuote = null;
        _adaQuote = null;
        _xlmQuote = null;
        _nanoQuote = null;
        _nearQuote = null;
        _xrpQuote = null;
        _atomQuote = null;
        _zecQuote = null;
        _dcrQuote = null;
        SendReviewMemo = string.Empty;
        // Cleared with the rest: a stale token marker would route the NEXT quote — possibly a plain
        // ETH send — down the contract-call path.
        _sendTokenSymbol = null;
        _sendTokenAmount = 0m;
    }

    [RelayCommand]
    private void CancelSendQuote()
    {
        ClearSendQuotes();
        SendError = string.Empty;
        StatusMessage = Loc.Instance["status.transferCancelled"];
    }
}
