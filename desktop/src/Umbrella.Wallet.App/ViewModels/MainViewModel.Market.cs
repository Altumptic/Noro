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

/// <summary>The Markets screen: prices, one coin's chart and the small charts.</summary>
public partial class MainViewModel
{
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
}
