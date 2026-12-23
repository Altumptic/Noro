using Avalonia.Controls;
using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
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
/// The market overview: movers and the local watchlist, from prices already fetched.
///
/// Split out of MainViewModel.cs (roadmap §8.3.1) as a partial class: the code is unchanged
/// and still one type, so nothing about behaviour moved with it — only the file it lives in.
/// </summary>
public partial class MainViewModel
{
    // ================= MARKET OVERVIEW =================
    // Movers and a watchlist computed from the prices the wallet has ALREADY fetched — no extra
    // endpoint, no extra request, nothing new leaving the device. A privacy wallet should not buy an
    // overview screen with more traffic.

    /// <summary>Biggest 24h risers among the coins that actually have a live price.</summary>
    public ObservableCollection<MarketRowViewModel> MarketGainers { get; } = [];

    /// <summary>Biggest 24h fallers.</summary>
    public ObservableCollection<MarketRowViewModel> MarketLosers { get; } = [];

    /// <summary>The user's starred coins, in the order the market list shows them.</summary>
    public ObservableCollection<MarketRowViewModel> MarketWatchlist { get; } = [];

    /// <summary>
    /// The page's two sections: networks' own coins, and tokens that live on somebody else's network. Each is
    /// <see cref="Market"/> without the other's rows and follows it row by row, so a price, a star or a
    /// holding written there shows here. Both sections used to be given the whole list with half of it
    /// hidden, and every coin's row was built twice.
    /// </summary>
    public ObservableCollection<MarketRowViewModel> MarketCoins { get; } = [];

    /// <summary>See <see cref="MarketCoins"/>.</summary>
    public ObservableCollection<MarketRowViewModel> MarketTokens { get; } = [];

    /// <summary>Fills the two sections from the finished list, and keeps them in step with it from then on.</summary>
    private void SplitMarket()
    {
        void All()
        {
            var rows = Market.ToArray();
            ListSync.To(MarketCoins, rows.Where(m => !m.IsToken).ToList(), m => m.Symbol);
            ListSync.To(MarketTokens, rows.Where(m => m.IsToken).ToList(), m => m.Symbol);
        }

        All();
        Market.CollectionChanged += (_, change) =>
        {
            if (change is not { Action: NotifyCollectionChangedAction.Replace, NewItems: [MarketRowViewModel now] })
            {
                All();
                return;
            }

            // One row written in place, equal to the last or not: written here too, because a repaint hands
            // over an equal row on purpose.
            var section = now.IsToken ? MarketTokens : MarketCoins;
            for (var i = 0; i < section.Count; i++)
            {
                if (section[i].Symbol != now.Symbol) continue;
                section[i] = now;
                return;
            }
        };
    }

    /// <summary>A coin's new price in the list. Its line, its star and what is held of it stay; a row that says
    /// what it said already is left alone, so the minute's refresh redraws only the coins that moved.</summary>
    private void ShowMarketPrice(MarketRowViewModel fresh)
    {
        for (var i = 0; i < Market.Count; i++)
        {
            var shown = Market[i];
            if (shown.Symbol != fresh.Symbol) continue;
            fresh = fresh with { Spark = shown.Spark, IsWatched = shown.IsWatched, Held = shown.Held };
            if (fresh != shown) Market[i] = fresh;
            return;
        }
    }

    /// <summary>Every market row drawn again: they work out their words, their price's currency and their
    /// colours when drawn, so a change of language, currency or theme has to hand the lists new ones.</summary>
    private void RepaintMarket()
    {
        for (var i = 0; i < Market.Count; i++) Market[i] = Market[i] with { Look = RowLook.Now };
        ApplyMarketHoldings();
        RebuildMarketOverview();
    }

    public bool HasMarketMovers => MarketGainers.Count > 0 || MarketLosers.Count > 0;
    public bool HasWatchlist => MarketWatchlist.Count > 0;

    private const int MoversShown = 5;

    private HashSet<string> LoadWatchlist() =>
        new((_uiSettings.Watchlist ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);

    /// <summary>Stars or unstars a coin. Local only, persisted immediately so it survives a restart.</summary>
    [RelayCommand]
    private void ToggleWatch(string? symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol)) return;
        var sym = symbol.Trim().ToUpperInvariant();

        var set = LoadWatchlist();
        if (!set.Remove(sym)) set.Add(sym);
        _uiSettings.Watchlist = string.Join(",", set.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        _uiSettings.Save();

        ApplyWatchlist();
    }

    /// <summary>Re-stamps every market row with its watch state and rebuilds the overview lists.</summary>
    private void ApplyWatchlist()
    {
        var set = LoadWatchlist();
        for (var i = 0; i < Market.Count; i++)
        {
            var watched = set.Contains(Market[i].Symbol);
            if (Market[i].IsWatched != watched) Market[i] = Market[i] with { IsWatched = watched };
        }

        RebuildMarketOverview();
    }

    /// <summary>
    /// Rebuilds movers and the watchlist from the current rows. Coins without a live price are left
    /// out entirely rather than shown as a flat 0% — an unknown price is not "unchanged".
    /// </summary>
    private void RebuildMarketOverview()
    {
        // One snapshot for all three lists: a price refresh can replace rows while this runs, and
        // enumerating the live collection twice both threw "collection was modified" and could build
        // the movers and the watchlist from two different moments.
        var rows = Market.ToList();
        var priced = rows.Where(m => m.HasPrice && m.Change24h != 0).ToList();

        ListSync.To(MarketGainers, priced.Where(m => m.Change24h > 0)
            .OrderByDescending(m => m.Change24h).Take(MoversShown).ToList(), m => m.Symbol);
        ListSync.To(MarketLosers, priced.Where(m => m.Change24h < 0)
            .OrderBy(m => m.Change24h).Take(MoversShown).ToList(), m => m.Symbol);
        ListSync.To(MarketWatchlist, rows.Where(m => m.IsWatched).ToList(), m => m.Symbol);

        OnPropertyChanged(nameof(HasMarketMovers));
        OnPropertyChanged(nameof(HasWatchlist));
        RebuildRailMarket();
    }
}
