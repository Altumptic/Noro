using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;

namespace Umbrella.Wallet.App;

/// <summary>
/// Runtime colour themes, all in one house style (Altumptic): flat surfaces, hairline edges, near-black
/// or ivory type and a single accent. A theme changes the paper and the ink, never the accent or the design.
///
/// Every themed surface binds a DynamicResource key, so swapping the palette repaints the whole window
/// without a restart. The QR code's white plate is deliberately NOT themed — a QR needs dark-on-light
/// contrast to scan.
/// </summary>
public static class Theming
{
    public sealed record ThemeOption(string Id, string Name);

    public static IReadOnlyList<ThemeOption> Themes { get; } =
    [
        new("noro", "Noro"),
        new("altumptic", "Paper"),
        new("snow", "Snow"),
        new("sand", "Sand"),
        new("sage", "Sage"),
        new("altumptic-dark", "Ink"),
        new("graphite", "Graphite"),
        new("midnight", "Midnight"),
    ];

    /// <summary>The theme a fresh install opens in. A saved theme that no longer exists falls back to it.</summary>
    public const string DefaultTheme = "noro";

    /// <summary>Order matters only for readability; every theme must define every key.</summary>
    private static readonly string[] Keys =
    [
        "UmBg", "UmBgAlt", "UmCard", "UmInput", "UmCardAlt", "UmHover",
        "UmBorder", "UmBorder2", "UmBorder3",
        "UmAccent", "UmAccentBright", "UmAccentHover", "UmAccentSel", "UmAccentDim",
        "UmText", "UmTextSoft", "UmTextDim", "UmTextMuted", "UmPos",
        "UmInverse", "UmInverseHover", "UmInverseText",
    ];

    // ---- The one accent -------------------------------------------------------------------------------
    //
    // One accent at a time, and nothing else competes with it: themes change the paper and the ink, and
    // the maker's mark is drawn in ink. The default is the blue of the wallet's own logo; the user may
    // pick another. Order: accent, accent (bright), hover, selected fill, faint fill.
    private static readonly string[] AccentOnLight = ["#2457C5", "#2457C5", "#1C479F", "#DCE6FA", "#E4ECFB"];
    private static readonly string[] AccentOnDark = ["#7DB6FF", "#7DB6FF", "#A5CBFF", "#1B3556", "#16273D"];

    public const string DefaultAccent = "blue";

    private static readonly Dictionary<string, (string[] Light, string[] Dark)> Accents = new()
    {
        [DefaultAccent] = (AccentOnLight, AccentOnDark),
        ["teal"] = (["#0E636C", "#0E636C", "#0A4D54", "#D0E8EB", "#DDEFF1"], ["#6FCFD9", "#6FCFD9", "#93DCE4", "#143A3F", "#112D31"]),
        ["violet"] = (["#5B45C9", "#5B45C9", "#47359F", "#E4DFF8", "#EBE7FA"], ["#B3A4FF", "#B3A4FF", "#C8BEFF", "#2E275C", "#231E47"]),
        ["rose"] = (["#9E2A55", "#9E2A55", "#7E2144", "#F5DCE5", "#F8E6EC"], ["#F29BB8", "#F29BB8", "#F6B6CB", "#4A1F30", "#381826"]),
        ["graphite"] = (["#33363E", "#33363E", "#1F2127", "#DFE0E4", "#E8E9EC"], ["#D6D9DF", "#D6D9DF", "#EEF0F3", "#383B43", "#2A2D33"]),
    };

    public static IReadOnlyList<string> AccentIds { get; } = [DefaultAccent, "teal", "violet", "rose", "graphite"];

    public static string CurrentAccent { get; private set; } = DefaultAccent;

    /// <summary>The five colours of an accent, for the light or the dark themes.</summary>
    public static IReadOnlyList<string> AccentColours(string accent, bool light) =>
        Accents.TryGetValue(accent, out var set) ? (light ? set.Light : set.Dark) : (light ? AccentOnLight : AccentOnDark);

    /// <summary>The two ends of the balance card for an accent: the accent deepening on a light theme, its
    /// dark fill on a dark one. Both are dark enough for white text.</summary>
    public static (string From, string To) HeroColours(string accent, bool light)
    {
        var set = AccentColours(accent, light);
        return light ? (set[0], set[2]) : (set[3], set[4]);
    }

    /// <summary>Switches the accent and repaints. An unknown name means the default.</summary>
    public static void SetAccent(string? accent)
    {
        CurrentAccent = accent is not null && Accents.ContainsKey(accent) ? accent : DefaultAccent;
        Apply(Current);
    }

    // Every text colour is at least 4.5:1 on both the page and a card (checked by ThemingTests).
    // bg        bgAlt      card       input      cardAlt    hover      bd         bd2        bd3        accent     accentBr   accentHv   accentSel  accentDim  text       textSoft   textDim    textMut    pos        inverse    inverseHv  inverseTx
    private static readonly Dictionary<string, string[]> Palettes = new()
    {
        // Noro — the product's own look: cool graphite, one blue, serif sums.
        ["noro"] =
        [
            "#14161B", "#101216", "#1F2229", "#1F2229", "#2A2E37", "#2A2E37",
            "#23262E", "#2A2E37", "#3A3F4A",
            .. AccentOnDark,
            "#F3F4F6", "#D5D8DE", "#9AA1AD", "#9198A5", "#4FD18B",
            "#F3F4F6", "#FFFFFF", "#14161B",
        ],
        // Paper — the house itself: warm paper and near-black ink.
        ["altumptic"] =
        [
            "#ECEAE4", "#E4E1D9", "#FBF9F5", "#F4F2EC", "#EFECE5", "#E6E2D9",
            "#DDD9CF", "#CDC8BC", "#B5AFA2",
            .. AccentOnLight,
            "#141413", "#33322E", "#52504A", "#66645C", "#1B6E44",
            "#141413", "#000000", "#F4F2EC",
        ],
        // Snow — clean white.
        ["snow"] =
        [
            "#F5F6F8", "#ECEEF2", "#FFFFFF", "#F7F8FA", "#F0F2F5", "#E8EBF0",
            "#E2E5EB", "#D2D7DF", "#B6BDC9",
            .. AccentOnLight,
            "#10131A", "#2C323D", "#4A515E", "#5E6573", "#137A4B",
            "#10131A", "#000000", "#F5F6F8",
        ],
        // Sand — a warmer, deeper paper.
        ["sand"] =
        [
            "#EFE7D8", "#E7DECC", "#FAF5EA", "#F3ECDD", "#EDE5D3", "#E5DBC6",
            "#DDD2BB", "#CCBFA4", "#B3A488",
            .. AccentOnLight,
            "#1C170E", "#3A3222", "#554B37", "#665B45", "#2F6B2A",
            "#1C170E", "#000000", "#FAF5EA",
        ],
        // Sage — a quiet green-grey.
        ["sage"] =
        [
            "#E6EAE3", "#DDE2D9", "#F7F9F4", "#EEF1EA", "#E7EBE2", "#DDE3D7",
            "#D5DBCF", "#C4CCBC", "#A9B3A0",
            .. AccentOnLight,
            "#121712", "#2B332C", "#475047", "#586158", "#24713A",
            "#121712", "#000000", "#F7F9F4",
        ],
        // Ink — the house after dark: ivory on near-black.
        ["altumptic-dark"] =
        [
            "#141413", "#191917", "#1F1E1C", "#1A1A18", "#272624", "#302E2B",
            "#2E2C29", "#3B3935", "#4F4C45",
            .. AccentOnDark,
            "#F0EEE6", "#D8D5CB", "#ABA9A0", "#8F8D85", "#6FCF97",
            "#F0EEE6", "#FFFFFF", "#141413",
        ],
        // Graphite — a neutral dark.
        ["graphite"] =
        [
            "#111214", "#16171A", "#1C1E21", "#17181B", "#242629", "#2C2F33",
            "#2A2D31", "#363A40", "#4A5058",
            .. AccentOnDark,
            "#EDEFF2", "#D2D6DC", "#A6ACB5", "#8A919B", "#5FD39A",
            "#EDEFF2", "#FFFFFF", "#111214",
        ],
        // Midnight — a deep navy.
        ["midnight"] =
        [
            "#0C1020", "#111628", "#171D32", "#12172B", "#1E2540", "#262E4C",
            "#252D49", "#313B5C", "#465280",
            .. AccentOnDark,
            "#EEF0FA", "#D3D7EA", "#A7ADC8", "#8B92B0", "#56D6B0",
            "#EEF0FA", "#FFFFFF", "#0C1020",
        ],
    };

    public static string Current { get; private set; } = DefaultTheme;

    // The colours that mean something, readable on the page they are on: pale on the dark themes,
    // deep on the light ones.
    public static string WarnHex => IsLightTheme(Current) ? "#7A5200" : Current == "noro" ? "#FFA05A" : "#E7CA83";
    public static string DangerHex => IsLightTheme(Current) ? "#A12622" : Current == "noro" ? "#FF8A70" : "#E09A9A";
    public static string OkHex => IsLightTheme(Current) ? "#1B6E44" : Current == "noro" ? "#4FD18B" : "#8FCB9B";
    public static string InfoHex => IsLightTheme(Current) ? "#1B5E7E" : "#8FB8CB";
    public static string MutedHex => PaletteOf(Current)![Keys[17]];
    /// <summary>The state colours of the current theme, always in the same order.</summary>
    public static IReadOnlyList<string> StateHexes() => [WarnHex, DangerHex, OkHex, InfoHex, MutedHex];
    public static string TextHex => PaletteOf(Current)!["UmText"];

    /// <summary>Light themes need dark artwork. Decided from the palette's own background.</summary>
    public static bool IsLightTheme(string id) =>
        Palettes.TryGetValue(id, out var palette) && Luminance(Color.Parse(palette[0])) > 0.5;

    public static bool IsKnown(string id) => Palettes.ContainsKey(id);

    /// <summary>
    /// A theme's raw colours keyed by resource name, or null for an unknown id. Exposed so the palettes
    /// can be checked offline — contrast, distinctness, completeness.
    /// </summary>
    public static IReadOnlyDictionary<string, string>? PaletteOf(string id) =>
        Palettes.TryGetValue(id, out var palette)
            ? Keys.Select((k, i) => (k, palette[i])).ToDictionary(x => x.k, x => x.Item2, StringComparer.Ordinal)
            : null;

    /// <summary>Near-black, the dark option for a label sitting on an accent fill.</summary>
    private static readonly Color AccentTextDark = Color.Parse("#0A0A0B");

    /// <summary>The label colour on an accent fill: whichever of near-black or white reads better.</summary>
    public static Color AccentTextFor(Color accent) =>
        WcagContrast(AccentTextDark, accent) >= WcagContrast(Colors.White, accent) ? AccentTextDark : Colors.White;

    private static double RelativeLuminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));
    }

    private static double WcagContrast(Color a, Color b)
    {
        var la = RelativeLuminance(a);
        var lb = RelativeLuminance(b);
        var (hi, lo) = la > lb ? (la, lb) : (lb, la);
        return (hi + 0.05) / (lo + 0.05);
    }

    private static double Luminance(Color c) => ((0.299 * c.R) + (0.587 * c.G) + (0.114 * c.B)) / 255.0;

    public static void Apply(string id)
    {
        if (!Palettes.TryGetValue(id, out var stored)) return;
        var app = Application.Current?.Resources;
        // The chosen accent goes where the theme's own sits.
        var palette = (string[])stored.Clone();
        var chosen = AccentColours(CurrentAccent, IsLightTheme(id));
        for (var i = 0; i < chosen.Count; i++) palette[Array.IndexOf(Keys, "UmAccent") + i] = chosen[i];
        if (app is null) return;

        // Built off to the side and swapped in whole: writing the keys one at a time made every control
        // re-read its resources dozens of times and froze the window for most of a second.
        var resources = new Avalonia.Controls.ResourceDictionary();
        for (var i = 0; i < Keys.Length; i++)
        {
            resources[Keys[i]] = new SolidColorBrush(Color.Parse(palette[i]));
        }

        Color C(string key) => Color.Parse(palette[Array.IndexOf(Keys, key)]);
        IBrush Solid(string key) => new SolidColorBrush(C(key));
        var light = IsLightTheme(id);
        var accent = C("UmAccentBright");
        var card = C("UmCard");
        var bg = C("UmBg");
        var clear = Color.FromArgb(0, accent.R, accent.G, accent.B);

        resources["UmAccentText"] = new SolidColorBrush(AccentTextFor(accent));
        resources["UmAccentWash"] = new SolidColorBrush(accent) { Opacity = 0.10 };

        // Cards are one flat colour on a hairline edge, lifted off the page by a soft shadow.
        resources["UmCardTop"] = card;
        resources["UmCardBottom"] = card;
        resources["UmCardEdge"] = Solid("UmBorder");
        resources["UmCardShadow"] = BoxShadows.Parse(light ? "0 12 32 -20 #331A1712" : "0 14 34 -20 #99000000");
        resources["UmPanelShadow"] = BoxShadows.Parse(light ? "0 8 22 -16 #2B1A1712" : "0 10 24 -16 #8C000000");

        // The one surface that carries the accent: the balance. White on it reads on every theme.
        var (from, to) = HeroColours(CurrentAccent, light);
        var glow = Color.Parse(from);
        resources["UmBalanceFill"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(glow, 0), new GradientStop(Color.Parse(to), 1) },
        };
        resources["UmBalanceShadow"] = new BoxShadows(new BoxShadow
        {
            OffsetY = 18, Blur = 38, Spread = -22,
            Color = light ? Color.FromArgb(0xB0, glow.R, glow.G, glow.B) : Color.FromArgb(0xA0, 0, 0, 0),
        });
        resources["UmHeroCardShadow"] = BoxShadows.Parse("0 0 0 0 #00000000");

        resources["UmHeroGradient"] = new SolidColorBrush(card);
        resources["UmHeroSurface"] = new SolidColorBrush(card);
        resources["UmHeroWash"] = Brushes.Transparent;
        resources["UmHeroEdge"] = Solid("UmBorder");
        resources["UmHeroText"] = Solid("UmText");
        resources["UmHeroTextSoft"] = Solid("UmTextDim");
        resources["UmHeroAccent"] = Solid("UmAccentBright");
        resources["UmHeroUnderlay"] = Brushes.Transparent;
        resources["UmHeroShade"] = Colors.Transparent;
        resources["UmHeroShadeClear"] = Colors.Transparent;

        resources["UmDiscFill"] = Solid("UmCard");
        resources["UmDiscEdge"] = Solid("UmBorder2");
        resources["UmDiscIcon"] = Solid("UmAccentBright");
        resources["UmDiscFillHover"] = Solid("UmCardAlt");
        resources["UmDiscEdgeHover"] = Solid("UmBorder3");
        resources["UmDiscIconHover"] = Solid("UmAccentHover");

        resources["UmNavActiveFill"] = new SolidColorBrush(accent) { Opacity = 0.12 };
        resources["UmNavActiveIcon"] = Solid("UmAccentBright");
        resources["UmNavActiveText"] = Solid("UmText");

        resources["UmPrimaryFill"] = Solid("UmAccentBright");
        resources["UmPrimaryFillHover"] = Solid("UmAccentHover");
        resources["UmPrimaryGlow"] = BoxShadows.Parse("0 0 0 0 #00000000");
        resources["UmAccent2"] = Solid("UmAccentHover");
        resources["UmTileEdge"] = Solid("UmBorder2");
        resources["UmTileGlow"] = BoxShadows.Parse("0 0 0 0 #00000000");
        resources["UmMarkFill"] = Solid("UmAccentBright");

        // The one gradient left: a faint wash under a chart line.
        var chartArea = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        chartArea.GradientStops.Add(new GradientStop(Color.FromArgb(0x24, accent.R, accent.G, accent.B), 0.0));
        chartArea.GradientStops.Add(new GradientStop(clear, 1.0));
        resources["UmChartArea"] = chartArea;

        // No glows and no scenery; the wallet's logo keeps its own blues.
        resources["UmGlow"] = accent;
        resources["UmGlowSoft"] = clear;
        resources["UmGlowFaint"] = clear;
        resources["UmGlowClear"] = clear;
        resources["UmBgClear"] = Color.FromArgb(0, bg.R, bg.G, bg.B);
        resources["UmCrystalTint"] = Colors.Transparent;
        resources["UmScenery"] = 0.0;
        resources["UmHouseArt"] = 0.0;
        resources["UmIsHouse"] = true;
        resources["UmIsScenic"] = false;

        var noro = id == "noro";
        resources["UmWarn"] = new SolidColorBrush(Color.Parse(light ? "#7A5200" : noro ? "#FFA05A" : "#E7CA83"));
        resources["UmWarnEdge"] = new SolidColorBrush(Color.Parse(light ? "#D3AE55" : noro ? "#6B4A2E" : "#7A6230"));
        resources["UmWarnBg"] = new SolidColorBrush(Color.Parse(light ? "#F7EBCB" : noro ? "#3A2C25" : "#2A2418"));
        resources["UmDanger"] = new SolidColorBrush(Color.Parse(light ? "#A12622" : noro ? "#FF8A70" : "#E09A9A"));
        resources["UmDangerEdge"] = new SolidColorBrush(Color.Parse(light ? "#D9948F" : noro ? "#6B3A33" : "#7A3034"));
        resources["UmDangerBg"] = new SolidColorBrush(Color.Parse(light ? "#F7DEDB" : noro ? "#3A2326" : "#2A1618"));
        resources["UmOk"] = new SolidColorBrush(Color.Parse(light ? "#1B6E44" : noro ? "#4FD18B" : "#8FCB9B"));
        resources["UmOkBg"] = new SolidColorBrush(Color.Parse(light ? "#DDF1E4" : noro ? "#1C302B" : "#17291F"));
        resources["UmOkEdge"] = new SolidColorBrush(Color.Parse(light ? "#9CCDB0" : noro ? "#2C5A48" : "#2C5A48"));
        resources["UmInactiveIcon"] = new SolidColorBrush(Color.Parse(noro ? "#7C8390" : light ? "#66645C" : "#8F8D85"));
        if (noro)
        {
            // The main action: blue with white type, as a pill. Links and active tabs use the light blue.
            resources["UmPrimaryFill"] = new SolidColorBrush(Color.Parse("#136FE4"));
            resources["UmPrimaryFillHover"] = new SolidColorBrush(Color.Parse("#0F62CC"));
            resources["UmAccentText"] = new SolidColorBrush(Colors.White);
            resources["UmNavActiveFill"] = new SolidColorBrush(Color.FromArgb(0x29, 125, 182, 255));
        }

        // The application's own defaults for these keys (App.axaml) would win over a merged dictionary,
        // so they step aside the first time; from then on the theme lives only in its dictionary.
        foreach (var key in resources.Keys.ToList())
        {
            if (app.ContainsKey(key)) app.Remove(key);
        }

        var at = _applied is null ? -1 : app.MergedDictionaries.IndexOf(_applied);
        if (at >= 0) app.MergedDictionaries[at] = resources;
        else app.MergedDictionaries.Add(resources);
        _applied = resources;

        // The toolkit's own controls (check boxes, pop-ups, scroll bars) follow the page.
        Application.Current!.RequestedThemeVariant = light
            ? Avalonia.Styling.ThemeVariant.Light
            : Avalonia.Styling.ThemeVariant.Dark;

        Current = id;
        Applied?.Invoke();
    }

    /// <summary>Raised after a theme is applied; the phone repaints its system bars.</summary>
    public static event Action? Applied;

    /// <summary>The theme dictionary in use, replaced whole by the next <see cref="Apply"/>.</summary>
    private static Avalonia.Controls.ResourceDictionary? _applied;

    /// <summary>Seeds the default palette before the first window is shown.</summary>
    public static void ApplyDefaults() => Apply(Current);

    public static string NameOf(string id) =>
        Themes.FirstOrDefault(t => t.Id == id)?.Name ?? id;
}
