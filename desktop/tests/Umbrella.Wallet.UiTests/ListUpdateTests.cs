using System.Collections.Specialized;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.App.Views;
using Umbrella.Wallet.App.Views.Pages;
using Xunit;
using Xunit.Abstractions;

namespace Umbrella.Wallet.UiTests;

/// <summary>
/// The lists on screen change only where something changed. Every one of them used to be emptied and filled
/// again on every answer from the network, which rebuilt each row's controls: the page paused, and a row
/// under the pointer lost its hover and its half-made click.
///
/// The other half matters as much: rows work out their words and colours when they are drawn, so a change
/// of language, currency or theme must still redraw every one, though its numbers are the same.
/// </summary>
public sealed class ListUpdateTests(ITestOutputHelper output)
{
    [AvaloniaFact]
    public void A_refresh_that_brings_nothing_new_touches_no_asset_row()
    {
        var (vm, window) = OpenHome();
        ScreenshotTool.Wait(vm.RefreshLiveDataCommand.ExecuteAsync(null));   // offline: the rows turn "last known"
        RenderedScreensTests.Pump();
        var before = AssetRows(window);
        Assert.NotEmpty(before);

        var changes = Count(vm.Holdings);
        var home = vm.HomeAssets;
        var homeChanges = vm.HomeAssets is INotifyCollectionChanged list ? Count(list) : () => -1;
        ScreenshotTool.Wait(vm.RefreshLiveDataCommand.ExecuteAsync(null));
        RenderedScreensTests.Pump();
        var after = AssetRows(window);
        window.Close();

        output.WriteLine($"asset list events in one refresh: {changes()}");
        Assert.Equal(0, changes());
        Assert.Same(home, vm.HomeAssets);   // the phone's short list, too
        Assert.Equal(0, homeChanges());
        Assert.Equal(before, after);   // the same controls, not new ones that look the same
    }

    [AvaloniaFact]
    public void One_changed_balance_redraws_one_asset_row()
    {
        var (vm, window) = OpenHome();
        var before = AssetRows(window);
        var changes = Count(vm.Holdings);

        var at = vm.Accounts.ToList().FindIndex(a => a.Symbol == "BTC");
        vm.Accounts[at] = vm.Accounts[at] with { Amount = vm.Accounts[at].Amount + 0.01 };
        Call(vm, "RefreshHoldings");
        RenderedScreensTests.Pump();
        var after = AssetRows(window);
        window.Close();

        Assert.Equal(1, changes());
        Assert.Equal(before.Count - 1, after.Count(before.Contains));
    }

    [AvaloniaFact]
    public void A_language_or_theme_change_still_redraws_every_asset_row()
    {
        var (vm, window) = OpenHome();
        var theme = vm.ThemeId;
        try
        {
            foreach (var change in new Action[]
                     {
                         () => vm.LanguageCode = "uk",
                         () => vm.ThemeId = Theming.IsLightTheme(theme) ? "midnight" : "altumptic",
                     })
            {
                change();
                RenderedScreensTests.Pump();
                foreach (var row in vm.Holdings)
                {
                    var shown = window.GetVisualDescendants().OfType<TextBlock>()
                        .Where(t => ReferenceEquals(t.DataContext, row)).ToList();
                    Assert.Contains(shown, t => t.Text == row.ValueLabel);
                    var move = Assert.Single(shown, t => t.Text == row.ChangeLabel);
                    Assert.Equal(Color.Parse(row.ChangeColor), Assert.IsAssignableFrom<ISolidColorBrush>(move.Foreground).Color);
                }
            }
        }
        finally
        {
            vm.LanguageCode = "en";
            vm.ThemeId = theme;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Opening_Security_again_rebuilds_nothing_and_a_changed_setting_redraws_its_own_row()
    {
        var (vm, window) = OpenHome();
        vm.ActiveSection = "Security";
        RenderedScreensTests.Pump();
        var changes = Count(vm.SecurityChecks);
        var findings = Count(vm.PrivacyFindings);

        vm.ActiveSection = "Portfolio";
        vm.ActiveSection = "Security";
        RenderedScreensTests.Pump();
        Assert.Equal(0, changes());
        Assert.Equal(0, findings());

        vm.LockOnMinimize = !vm.LockOnMinimize;
        vm.RefreshSecurityCommand.Execute(null);
        Assert.Equal(1, changes());

        vm.LanguageCode = "uk";
        try
        {
            vm.RefreshSecurityCommand.Execute(null);
            Assert.Equal(Loc.Instance["sec.vault"], vm.SecurityChecks[0].Title);
        }
        finally
        {
            vm.LanguageCode = "en";
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Market_builds_each_coin_once_and_a_refresh_with_the_same_prices_redraws_nothing()
    {
        var (vm, window) = OpenHome();
        GivePrices(vm, 1);
        ScreenshotTool.Wait(vm.RefreshMarketCommand.ExecuteAsync(null));
        vm.ActiveSection = "Market";
        RenderedScreensTests.Pump();

        var page = Assert.Single(window.GetVisualDescendants().OfType<MarketPage>());
        List<Button> Rows() => page.GetVisualDescendants().OfType<Button>()
            .Where(b => ReferenceEquals(b.Command, vm.SelectMarketCoinCommand)
                        && b.GetVisualAncestors().OfType<Border>().All(a => !a.Classes.Contains("mkMover")))   // not the movers' cards
            .ToList();
        var before = Rows();
        output.WriteLine($"coins {vm.Market.Count}, rows built {before.Count}");
        Assert.Equal(vm.Market.Count, before.Count);

        var changes = Count(vm.Market);
        GivePrices(vm, 1);
        ScreenshotTool.Wait(vm.RefreshMarketCommand.ExecuteAsync(null));
        RenderedScreensTests.Pump();
        output.WriteLine($"market events in a refresh with the same prices: {changes()}");
        Assert.Equal(0, changes());
        Assert.Equal(before, Rows());

        // One price moves: one row, on the page as well as in the list.
        GivePrices(vm, 1, ("ETH", 2700m));
        ScreenshotTool.Wait(vm.RefreshMarketCommand.ExecuteAsync(null));
        RenderedScreensTests.Pump();
        Assert.Equal(before.Count - 1, Rows().Count(before.Contains));
        var eth = vm.Market.First(m => m.Symbol == "ETH");
        Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == eth.PriceLabel);

        // The star and the holding reach the page's row too.
        vm.ToggleWatchCommand.Execute("USDT");
        RenderedScreensTests.Pump();
        try
        {
            var star = Assert.Single(Rows(), b => (b.DataContext as MarketRowViewModel)?.Symbol == "USDT");
            Assert.True(((MarketRowViewModel)star.DataContext!).IsWatched);
        }
        finally
        {
            vm.ToggleWatchCommand.Execute("USDT");
            window.Close();
        }
    }

    private static (MainViewModel, MainWindow) OpenHome()
    {
        var vm = RenderedScreensTests.OpenWallet();
        ScreenshotTool.FillWithDemonstrationData(vm);
        var window = new MainWindow { DataContext = vm, Width = 1320, Height = 900 };
        window.Show();
        vm.ActiveSection = "Portfolio";
        RenderedScreensTests.Pump();
        return (vm, window);
    }

    /// <summary>The controls each asset row is drawn with.</summary>
    private static List<Control> AssetRows(Window window) =>
        window.GetVisualDescendants().OfType<ContentPresenter>()
            .Where(p => p.Content is HoldingRowViewModel).Cast<Control>().ToList();

    private static Func<int> Count(INotifyCollectionChanged list)
    {
        var n = 0;
        list.CollectionChanged += (_, _) => n++;
        return () => n;
    }

    /// <summary>An answer from the price sources, as if it had just been read: the run is offline.</summary>
    private static void GivePrices(MainViewModel vm, decimal change, params (string Symbol, decimal Price)[] moved)
    {
        IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> map = vm.Market
            .ToDictionary(m => m.Symbol, m => (moved.FirstOrDefault(x => x.Symbol == m.Symbol) is { Price: > 0 } x ? x.Price : 100m, change),
                StringComparer.OrdinalIgnoreCase);
        typeof(MainViewModel).GetField("_pricesLast", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(vm, (DateTimeOffset.UtcNow, map));
    }

    private static void Call(MainViewModel vm, string method) =>
        typeof(MainViewModel).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic, [])!.Invoke(vm, null);
}
