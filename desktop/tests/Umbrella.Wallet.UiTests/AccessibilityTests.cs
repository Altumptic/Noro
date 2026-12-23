using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.App.Views;
using Xunit;

namespace Umbrella.Wallet.UiTests;

/// <summary>
/// WCAG 2.2 AA on the drawn screens (roadmap M.2). The palettes are checked pair by pair elsewhere; this reads the
/// colours a text and what lies behind it really got, with every style, tint and opacity applied.
/// </summary>
public sealed class AccessibilityTests
{
    private static readonly string[] Critical = ["Portfolio", "Send", "Receive", "Security", "Settings", "Activity", "Staking", "Swap", "Market"];

    [AvaloniaFact]
    public void Text_on_the_critical_screens_is_readable_in_every_theme()
    {
        var vm = RenderedScreensTests.OpenWallet();
        var theme = vm.ThemeId;
        try
        {
            CheckText(vm, new MainWindow { DataContext = vm, Width = 1320, Height = 900 });
            CheckText(vm, new Window { Width = 390, Height = 844, Content = new MobileShell { DataContext = vm } });
        }
        finally { vm.ThemeId = theme; }
    }

    private static void CheckText(MainViewModel vm, Window window)
    {
        window.Show();
        var faint = new SortedSet<string>(StringComparer.Ordinal);
        var read = 0;
        foreach (var theme in Theming.Themes)
        {
            vm.ThemeId = theme.Id;   // switched on an open wallet, as a person does it
            foreach (var section in Critical)
            {
                vm.ActiveSection = section;
                Settle(window);
                foreach (var text in window.GetVisualDescendants().OfType<TextBlock>())
                {
                    if (Ratio(text) is not { } ratio) continue;
                    read++;
                    var need = text.FontSize >= 24 || (text.FontSize >= 18.66 && text.FontWeight >= FontWeight.Bold) ? 3.0 : 4.5;
                    if (ratio < need - 0.01) faint.Add($"{section} [{theme.Id}] {ratio:0.0} \"{text.Text}\" {Where(text)}");
                }
            }
        }
        window.Close();
        Assert.True(read > 500, $"only {read} texts read: the search is broken");
        Assert.True(faint.Count == 0, $"{faint.Count} texts too faint:\n" + string.Join("\n", faint));
    }

    /// <summary>Draws until the page has faded in: the fade runs by the clock, so a fixed number of frames is not enough.</summary>
    private static void Settle(Window window)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        do RenderedScreensTests.Pump();
        while (clock.Elapsed < TimeSpan.FromSeconds(3) &&
               window.GetVisualDescendants().OfType<Control>().Any(c => c.Classes.Contains("page") && c.IsEffectivelyVisible &&
                   c.GetSelfAndVisualAncestors().Any(v => v.Opacity < 1)));
    }

    /// <summary>Everything that can be pressed or typed into on a critical screen is reached with Tab alone (2.1.1).</summary>
    [AvaloniaFact]
    public void Tab_reaches_every_control_on_the_critical_screens()
    {
        var vm = RenderedScreensTests.OpenWallet();
        var window = new MainWindow { DataContext = vm, Width = 1320, Height = 900 };
        window.Show();
        var missed = new List<string>();
        foreach (var section in Critical)
        {
            vm.ActiveSection = section;
            RenderedScreensTests.Pump();
            var reached = new HashSet<object>(ReferenceEqualityComparer.Instance);
            for (var i = 0; i < 600; i++)
            {
                window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                if (window.FocusManager?.GetFocusedElement() is not { } focused) continue;
                if (!reached.Add(focused) && i > 5 && reached.Count > 1 && ReferenceEquals(focused, reached.First())) break;
            }
            Assert.True(reached.Count > 15, $"{section}: Tab reached only {reached.Count}");
            missed.AddRange(window.GetVisualDescendants().OfType<Control>()
                .Where(c => c is Button or TextBox or ComboBox && c.TemplatedParent is null && c.IsEffectivelyVisible && c.IsEffectivelyEnabled && !reached.Contains(c))
                .Select(c => $"{section}: {c.GetType().Name} {string.Join('.', c.Classes)} \"{Avalonia.Automation.AutomationProperties.GetName(c) ?? (c as Button)?.Content as string}\""));
        }
        window.Close();
        Assert.True(missed.Count == 0, $"{missed.Count} controls Tab does not reach:\n" + string.Join("\n", missed.Distinct()));
    }

    /// <summary>A screen reader has something to say for everything that can be pressed or typed into (4.1.2):
    /// a name, not nothing and not the name of the class that draws it.</summary>
    [AvaloniaFact]
    public void Every_control_on_the_critical_screens_has_a_name_to_be_read_out()
    {
        var vm = RenderedScreensTests.OpenWallet();
        var unnamed = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var window in new[]
                 {
                     new MainWindow { DataContext = vm, Width = 1320, Height = 900 },
                     new Window { Width = 390, Height = 844, Content = new MobileShell { DataContext = vm } },
                 })
        {
            window.Show();
            foreach (var section in Critical)
            {
                vm.ActiveSection = section;
                RenderedScreensTests.Pump();
                foreach (var control in window.GetVisualDescendants().OfType<Control>().Where(c =>
                             c is Button or TextBox or ComboBox or Slider && c.TemplatedParent is null && c.IsEffectivelyVisible))
                {
                    var name = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(control).GetName();
                    if (string.IsNullOrWhiteSpace(name) || name.StartsWith("Avalonia.", StringComparison.Ordinal) ||
                        name.StartsWith("Umbrella.", StringComparison.Ordinal) ||
                        !name.Any(control is Button ? char.IsLetterOrDigit : char.IsLetter))
                        unnamed.Add($"{section}: {control.GetType().Name}.{string.Join('.', control.Classes)} [{name}] " +
                                    $"text: {string.Join(" | ", control.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text))} " +
                                    $"tip: {ToolTip.GetTip(control)} hint: {(control as TextBox)?.Watermark}");
                }
            }
            window.Close();
        }

        Assert.True(unnamed.Count == 0, $"{unnamed.Count} controls with nothing to read out:\n" + string.Join("\n", unnamed));
    }

    [AvaloniaFact]
    public void A_spoken_name_is_what_the_screen_shows_and_follows_the_language()
    {
        var vm = RenderedScreensTests.OpenWallet();
        var language = vm.LanguageCode;
        var window = new MainWindow { DataContext = vm, Width = 1320, Height = 900 };
        window.Show();
        try
        {
            foreach (var code in new[] { "en", "uk" })
            {
                vm.LanguageCode = code;
                vm.ActiveSection = "Activity";
                Settle(window);
                var pickers = window.GetVisualDescendants().OfType<ComboBox>().Where(c => c.IsEffectivelyVisible)
                    .Select(c => Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(c).GetName()).ToList();
                foreach (var key in new[] { "activity.filterType", "activity.filterAsset", "activity.filterStatus", "activity.filterDate" })
                    Assert.Contains(Loc.Instance[key], pickers);

                vm.ActiveSection = "Swap";
                Settle(window);
                var swap = window.GetVisualDescendants().OfType<ComboBox>().Where(c => c.IsEffectivelyVisible)
                    .Select(c => Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(c).GetName()).ToList();
                Assert.Equal(2, swap.Distinct().Count());
                Assert.Contains(Loc.Instance["swap.to"], swap);
            }
        }
        finally
        {
            vm.LanguageCode = language;
            window.Close();
        }
    }

    /// <summary>The contrast of a visible, enabled text; null when it is not one, or lies on something with no single colour.</summary>
    private static double? Ratio(TextBlock text)
    {
        if (!text.IsEffectivelyVisible || !text.IsEffectivelyEnabled || string.IsNullOrWhiteSpace(text.Text) || !text.Text.Any(char.IsLetterOrDigit) ||
            text.Foreground is not ISolidColorBrush fore) return null;
        var behind = new List<Color>();
        var opacity = fore.Opacity;
        for (Visual? v = text; v is not null; v = v.GetVisualParent())
        {
            opacity *= v.Opacity;
            var brush = v switch
            {
                TextBlock t => t.Background, Border b => b.Background, Panel p => p.Background, ContentPresenter c => c.Background, _ => null,
            };
            if (brush is null) continue;
            if (brush is not ISolidColorBrush solid) return null;
            var colour = Fade(solid.Color, solid.Opacity * v.Opacity);
            behind.Add(colour);
            if (colour.A == 255) break;
        }
        if (behind.Count == 0 || behind[^1].A != 255 || opacity <= 0.01) return null;
        var back = behind[^1];
        for (var i = behind.Count - 2; i >= 0; i--) back = Over(behind[i], back);
        return Contrast(Over(Fade(fore.Color, opacity), back), back);
    }

    /// <summary>The nearest styled parents, to find the text in the markup.</summary>
    private static string Where(TextBlock text) => string.Join(" < ", text.GetVisualAncestors().OfType<Control>()
        .Where(c => c.Classes.Count > 0 || c.Name is not null).Take(4).Select(c => $"{c.GetType().Name}#{c.Name}.{string.Join('.', c.Classes)}"));

    private static Color Fade(Color c, double opacity) => new((byte)Math.Round(c.A * opacity), c.R, c.G, c.B);

    private static Color Over(Color top, Color under)
    {
        var a = top.A / 255.0;
        byte Mix(byte t, byte u) => (byte)Math.Round(t * a + u * (1 - a));
        return new Color(255, Mix(top.R, under.R), Mix(top.G, under.G), Mix(top.B, under.B));
    }

    private static double Contrast(Color a, Color b)
    {
        static double Channel(byte c) { var s = c / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        static double Light(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var (x, y) = (Light(a), Light(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
