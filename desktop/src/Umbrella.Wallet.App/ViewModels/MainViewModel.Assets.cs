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

/// <summary>
/// The asset-details screen: one coin's holding, capabilities and movements.
///
/// Split out of MainViewModel.cs (roadmap §8.3.1) as a partial class: the code is unchanged
/// and still one type, so nothing about behaviour moved with it — only the file it lives in.
/// </summary>
public partial class MainViewModel
{
    // ================= ASSET DETAILS =================
    // One coin, end to end: what you hold, what it is worth, which address it lives on, what this
    // wallet can and cannot do with it, and the movements that touched it. The capability lines come
    // from ChainCatalog — the same source the Send picker reads — so this page cannot promise a
    // capability the wallet does not have (roadmap §5.1).

    [ObservableProperty] private string _assetSymbol = string.Empty;
    [ObservableProperty] private string _assetName = string.Empty;
    [ObservableProperty] private string _assetNetwork = string.Empty;
    [ObservableProperty] private string _assetAddress = string.Empty;
    [ObservableProperty] private string _assetAmountLabel = string.Empty;
    [ObservableProperty] private string _assetValueLabel = string.Empty;
    [ObservableProperty] private string _assetPriceLabel = string.Empty;
    [ObservableProperty] private string _assetChangeLabel = string.Empty;
    [ObservableProperty] private string _assetChangeColor = Theming.MutedHex;
    [ObservableProperty] private string _assetStatusLabel = string.Empty;
    [ObservableProperty] private string _assetStatusColor = Theming.MutedHex;
    [ObservableProperty] private string _assetDerivation = string.Empty;
    [ObservableProperty] private string _assetPrivacyNote = string.Empty;
    /// <summary>False when the page is about a token the wallet cannot vouch for: letters, no logo.</summary>
    [ObservableProperty] private bool _assetIsVerified = true;
    private string _assetContract = string.Empty;

    /// <summary>Why a token has neither price nor logo, with its contract; empty for anything known.</summary>
    [ObservableProperty] private string _assetUnverifiedNote = string.Empty;
    [ObservableProperty] private bool _assetCanSend;
    [ObservableProperty] private bool _assetCanSwap;
    [ObservableProperty] private bool _assetHasHistory;
    [ObservableProperty] private string _assetCapabilityLine = string.Empty;
    [ObservableProperty] private bool _assetHasAddress;

    /// <summary>The movements that touched this asset — the same rows as Transactions, narrowed.</summary>
    public ObservableCollection<ActivityRowViewModel> AssetActivity { get; } = [];

    /// <summary>The coin on each network it is held on (Tether: TRON, Ethereum, Polygon…), so the one
    /// combined holding can still be read network by network.</summary>
    public ObservableCollection<AssetNetworkRow> AssetNetworks { get; } = [];

    public bool HasAssetNetworks => AssetNetworks.Count > 1;

    public bool HasAssetActivity => AssetActivity.Count > 0;

    /// <summary>
    /// Opens the detail page for one coin. Everything shown is read from state the wallet already
    /// trusts — the account row (address + balance), the live price row, and ChainCatalog for what is
    /// actually supported. A coin with no derived account still opens: it shows the honest
    /// "not available in this wallet" status rather than a blank page.
    /// </summary>
    /// <param name="which">The coin's ticker, or the holdings row that was pressed. A row matters for a
    /// token the wallet cannot vouch for: its page is about that contract, not about the coin whose
    /// ticker it uses.</param>
    [RelayCommand]
    private void OpenAssetDetails(object? which)
    {
        var row = which as HoldingRowViewModel;
        var symbol = row?.Symbol ?? which as string;
        if (string.IsNullOrWhiteSpace(symbol)) return;
        var sym = symbol.Trim().ToUpperInvariant();
        var verified = row?.IsVerified ?? true;
        var contract = verified ? string.Empty : row!.Contract;
        bool Matches(string ticker, bool rowVerified, string rowContract) =>
            string.Equals(ticker, sym, StringComparison.OrdinalIgnoreCase) && rowVerified == verified &&
            (verified || string.Equals(rowContract, contract, StringComparison.OrdinalIgnoreCase));

        // Snapshot collections — market/holdings refresh can mutate ObservableCollections on another
        // thread while we enumerate, which throws InvalidOperationException.
        var holdings = Holdings.ToArray();
        var accounts = Accounts.ToArray();
        var market = Market.ToArray();

        var holding = holdings.FirstOrDefault(h => Matches(h.Symbol, h.IsVerified, h.Contract));
        var account = accounts.FirstOrDefault(a => Matches(a.Symbol, a.IsVerified, a.Contract));
        var priceRow = !verified ? null : market.FirstOrDefault(m => string.Equals(m.Symbol, sym, StringComparison.OrdinalIgnoreCase));

        AssetSymbol = sym;
        AssetIsVerified = verified;
        _assetContract = contract;
        AssetUnverifiedNote = verified ? string.Empty : string.Format(Loc.Instance["asset.unverified"], contract);
        AssetNetworks.Clear();
        foreach (var a in accounts.Where(a => Matches(a.Symbol, a.IsVerified, a.Contract) &&
                                              a.SupportStatus is "Ready" or "Receive only" && (!verified || !a.IsSuspectedSpam) &&
                                              a.Amount > 0))
        {
            AssetNetworks.Add(new AssetNetworkRow(a.Chain,
                BalanceReadout.AmountText(a.Amount, a.Balance, a.Symbol),
                a.Balance == BalanceRead.Unknown || a.Price <= 0 ? "—" : Fx.Money(a.Amount * a.Price)));
        }
        OnPropertyChanged(nameof(HasAssetNetworks));
        AssetName = holding?.Name ?? account?.Name ?? priceRow?.Name ?? sym;
        AssetNetwork = holding?.NetworkLabel ?? account?.NetworkLabel ?? CoinNetworks.For(sym, sym);
        AssetAddress = account?.Address ?? string.Empty;
        AssetHasAddress = IsRealAddress(AssetAddress);
        AssetAmountLabel = holding?.AmountLabel ?? $"0 {sym}";
        AssetValueLabel = holding?.ValueLabel ?? Fx.Money(0);
        AssetPriceLabel = holding?.PriceLabel ?? priceRow?.PriceLabel ?? "—";
        AssetChangeLabel = holding?.ChangeLabel ?? priceRow?.ChangeLabel ?? "·";
        AssetChangeColor = holding?.ChangeColor ?? priceRow?.ChangeColor ?? Theming.MutedHex;
        AssetStatusLabel = account?.StatusLabel ?? "Not in this wallet";
        AssetStatusColor = account?.StatusColor ?? Theming.MutedHex;
        AssetDerivation = account?.Derivation ?? string.Empty;

        // Capabilities and the privacy note come from the catalog, never from this page's own opinion.
        var chain = verified ? ParseChain(sym) : null;
        var info = chain is not null ? ChainCatalog.Get(chain.Value) : null;
        // An action is only offered where there is a REAL derived address behind it: while the vault is
        // locked the account rows are placeholders ("Unlock wallet to derive address"), and offering
        // Send from one of those would be a promise the wallet cannot keep.
        // A token is not in the catalog: what it can do is what the Send picker offers for it.
        var tokenSend = info is null ? AssetSendOption() : null;
        AssetCanSend = (info?.CanSend == true || tokenSend is not null) && AssetHasAddress;
        AssetCanSwap = info?.CanSwap == true && AssetHasAddress;
        AssetHasHistory = info?.HasHistory == true;
        AssetPrivacyNote = info?.PrivacyNote ?? string.Empty;
        AssetCapabilityLine = info is null
            ? account is { Contract.Length: > 0 }
                ? string.Join(" · ", new[]
                {
                    Loc.Instance["asset.capReceive"],
                    tokenSend is not null ? Loc.Instance["asset.capSend"] : null,
                    Loc.Instance["asset.capBalance"],
                }.Where(x => x is not null))
                : Loc.Instance["asset.capNone"]
            : string.Join(" · ", new[]
            {
                info.CanReceive ? Loc.Instance["asset.capReceive"] : null,
                info.CanSend ? Loc.Instance["asset.capSend"] : null,
                info.CanSyncBalance ? Loc.Instance["asset.capBalance"] : null,
                info.HasHistory ? Loc.Instance["asset.capHistory"] : null,
                info.CanSwap ? Loc.Instance["asset.capSwap"] : null,
            }.Where(x => !string.IsNullOrEmpty(x)));

        RebuildAssetActivity(sym);
        SelectSection("Asset");
    }

    /// <summary>Narrows the merged movement list to this asset. Empty is a normal answer, not an error.</summary>
    private void RebuildAssetActivity(string symbol)
    {
        AssetActivity.Clear();
        foreach (var row in Transactions.ToArray()
            .Where(t => string.Equals(t.Asset, symbol, StringComparison.OrdinalIgnoreCase))
            .Take(12))
        {
            AssetActivity.Add(row);
        }

        OnPropertyChanged(nameof(HasAssetActivity));
    }

    /// <summary>Receive this exact coin — jumps to Receive with the asset already selected.</summary>
    [RelayCommand]
    private void AssetReceive()
    {
        var account = Accounts.FirstOrDefault(a =>
            string.Equals(a.Symbol, AssetSymbol, StringComparison.OrdinalIgnoreCase) && IsRealAddress(a.Address) &&
            (AssetIsVerified ? a.IsVerified : string.Equals(a.Contract, _assetContract, StringComparison.OrdinalIgnoreCase)));
        if (account is null) return;
        SelectSection("Receive");
        SelectReceiveAccountCommand.Execute(account);
    }

    /// <summary>
    /// What Send offers for the coin on this page: the coin itself, or the token held on the network that has
    /// the most of it. A token nobody can vouch for is matched by its contract, never by its ticker.
    /// </summary>
    private SendOption? AssetSendOption()
    {
        if (!AssetIsVerified)
            return SendableAssetOptions.FirstOrDefault(o =>
                string.Equals(ContractFromSendKey(o.Symbol), _assetContract, StringComparison.OrdinalIgnoreCase));

        return SendableAssetOptions
            .Where(o => o.IsVerified && string.Equals(o.DisplayTicker, AssetSymbol, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(o => ContractFromSendKey(o.Symbol) is null && ParseChain(o.Symbol) is not null)
            .ThenByDescending(o => AccountForSendKey(o.Symbol)?.Amount ?? 0)
            .FirstOrDefault();
    }

    /// <summary>Send this exact coin — jumps to Send with the asset already picked.</summary>
    [RelayCommand]
    private void AssetSend()
    {
        var option = AssetSendOption();
        SelectSection("Send");
        if (option is not null) SelectedSendAsset = option;
    }

    /// <summary>Swap this exact coin — opens Swap paying with it, or, for a coin this wallet receives only
    /// through a swap (Decred), buying it with the first coin that can.</summary>
    [RelayCommand]
    private void AssetSwap()
    {
        if (Umbrella.Wallet.Infrastructure.Network.SwapCatalog.Find(AssetSymbol) is { } asset)
        {
            RebuildSwapOptions();
            if (SwapFromOptions.Contains(asset))
            {
                SwapFromSymbol = asset.Key;
            }
            else if (SwapFromOptions.FirstOrDefault(from =>
                         Umbrella.Wallet.Infrastructure.Network.SwapCatalog.CanSwap(from, asset)) is { } payer)
            {
                SwapFromSymbol = payer.Key;
                if (SwapToOptions.Contains(asset)) SwapToSymbol = asset.Key;
            }
        }
        SelectSection("Swap");
    }

    /// <summary>Opens this coin's chart on the Market page.</summary>
    [RelayCommand]
    private async Task AssetChartAsync() => await OpenAssetChartAsync(AssetSymbol);
}
