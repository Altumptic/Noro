using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>A theme offered as a swatch on the home screen.</summary>
public sealed record ThemeSwatch(string Id, string Name, IBrush Fill, IBrush Accent, bool IsActive)
{
    /// <summary>The outline: the theme's own accent on the theme in use, a faint hairline otherwise.</summary>
    public IBrush Edge => IsActive ? Accent : new SolidColorBrush(Color.Parse("#2EFFFFFF"));
}

/// <summary>
/// The home screen: the Market card's tabs, the theme swatches, and whether the window is wide enough to
/// put the assets and the market side by side.
/// </summary>
public partial class MainViewModel
{
    // ================= layout =================

    /// <summary>The window's width, reported by the view. Only layout reads it.</summary>
    [ObservableProperty] private double _windowWidth = 1240;

    /// <summary>Two columns once there is room (Receive's list of coins), one otherwise.</summary>
    public int HomeColumns => WindowWidth >= 1240 && !MobileMode ? 2 : 1;

    partial void OnWindowWidthChanged(double value)
    {
        OnPropertyChanged(nameof(HomeColumns));
        OnPropertyChanged(nameof(ShowHomeRail));
    }

    // ================= the Market card =================

    /// <summary>Top (the market list's own order), Gainers or Losers.</summary>
    [ObservableProperty] private string _railMarketTab = "Top";

    public ObservableCollection<MarketRowViewModel> RailMarketRows { get; } = [];

    private const int RailMarketShown = 6;

    [RelayCommand]
    private void SetRailMarketTab(string? tab)
    {
        if (string.IsNullOrWhiteSpace(tab)) return;
        RailMarketTab = tab;
        RebuildRailMarket();
    }

    private void RebuildRailMarket()
    {
        // Snapshot — market refresh / watchlist toggles can mutate ObservableCollections while we build.
        var market = Market.ToArray();
        var gainers = MarketGainers.ToArray();
        var losers = MarketLosers.ToArray();
        var rows = RailMarketTab switch
        {
            "Gainers" => gainers,
            "Losers" => losers,
            _ => market.Where(m => m.HasPrice).Take(RailMarketShown).ToArray(),
        };

        ListSync.To(RailMarketRows, rows.Take(RailMarketShown).ToList(), m => m.Symbol);
    }

    // ================= theme swatches =================

    /// <summary>The four themes offered on the home screen — Phobia's own blue first; every other one is
    /// in Settings.</summary>
    private static readonly string[] SwatchThemes = ["altumptic", "snow", "altumptic-dark", "midnight"];

    public IReadOnlyList<ThemeSwatch> ThemeSwatches => SwatchThemes
        .Where(Theming.IsKnown)
        .Select(id =>
        {
            var p = Theming.PaletteOf(id)!;
            var fill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse(p["UmAccentDim"]), 0),
                    new GradientStop(Color.Parse(p["UmBg"]), 0.75),
                },
            };
            var name = Theming.Themes.First(t => t.Id == id).Name;
            return new ThemeSwatch(id, name, fill, new SolidColorBrush(Color.Parse(p["UmAccentBright"])), id == ThemeId);
        })
        .ToList();

    [RelayCommand]
    private void SelectThemeSwatch(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        ThemeId = id;
        OnPropertyChanged(nameof(ThemeSwatches));
    }
}
