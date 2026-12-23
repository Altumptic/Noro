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

/// <summary>The Receive screen: address, QR code, amount and history.</summary>
public partial class MainViewModel
{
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
}
