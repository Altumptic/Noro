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

/// <summary>The list of holdings, the total and the breakdown.</summary>
public partial class MainViewModel
{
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
            });
        }

        return result;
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
            a.Change24h, a.Address, a.SupportStatus, a.Balance, a.UnreadNote));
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
}
