using System.Globalization;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Xunit;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// Text whose colour comes from a view model must read on a light page as well as a dark one. The market
/// list wrote what the wallet holds in near-white, which on the default light theme was invisible.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class TextColourTests
{
    private static double Contrast(string one, string other)
    {
        static double Luminance(string hex)
        {
            var h = hex.TrimStart('#')[^6..];
            double Channel(int at)
            {
                var c = int.Parse(h.AsSpan(at, 2), NumberStyles.HexNumber) / 255.0;
                return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
        }

        var (a, b) = (Luminance(one), Luminance(other));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    [Fact]
    public void The_fixed_meaning_colours_read_on_the_default_theme()
    {
        TestDataIsolation.RestoreBaselineSettings();
        var page = Theming.PaletteOf(Theming.Current)!["UmBg"];

        foreach (var colour in new[] { Theming.TextHex, Theming.OkHex, Theming.DangerHex, Theming.WarnHex, Theming.InfoHex })
            Assert.True(Contrast(colour, page) >= 4.5, $"{colour} on {page}: {Contrast(colour, page):0.0}");
    }

    [Fact]
    public void No_view_model_writes_text_in_a_pale_fixed_colour()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VERSION"))) dir = dir.Parent;
        var files = Directory.GetFiles(Path.Combine(dir!.FullName, "desktop", "src", "Umbrella.Wallet.App", "ViewModels"), "*.cs");
        Assert.True(files.Length > 50, "the view models were not found");

        foreach (var file in files)
        foreach (var pale in new[] { "#E8E8EE", "#8FB8CB", "#9AB0D6", "#5FA8D3" })
            Assert.False(File.ReadAllText(file).Contains(pale, StringComparison.Ordinal), $"{Path.GetFileName(file)} uses {pale}");
    }
}
