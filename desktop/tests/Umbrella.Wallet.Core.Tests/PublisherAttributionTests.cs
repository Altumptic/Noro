using System.Reflection;
using Umbrella.Wallet.App.ViewModels;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// The build has to say whose it is.
///
/// Users of a self-custody wallet are told — correctly — to check what they downloaded. That check
/// only means something if the real build states its publisher somewhere the user can read it: the
/// file properties, the installer, the About screen. A look-alike that keeps the name "Umbrella" and
/// changes the money path is the attack the TRADEMARK_POLICY and honest About attribution exist to
/// make actionable, and attribution that lives only in a markdown file is attribution the user never sees.
///
/// Assembly Company / Copyright / Product metadata is pinned here so a refactor cannot silently
/// strip the publisher the user is meant to verify.
/// </summary>
public sealed class PublisherAttributionTests
{
    private static readonly Assembly App = typeof(MainViewModel).Assembly;

    [Fact]
    public void The_assembly_names_the_fear_as_publisher()
    {
        var company = App.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company;
        Assert.Equal("Altumptic", company);   // the brand; the copyright below names who holds the rights

        // The view model reads the same metadata rather than hardcoding a second copy that could drift.
        Assert.Equal(company, MainViewModel.Publisher);
    }

    [Fact]
    public void The_assembly_carries_the_copyright_line()
    {
        var copyright = App.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "";
        Assert.Contains("Altumptic", copyright);
    }

    [Fact]
    public void The_product_is_noro()
    {
        // Phobia Wallet became Noro in the redesign (Umbrella Wallet before 4.10.0); the publisher, the AppId,
        // the data folder, the package id and the update file names stayed, so existing installs keep updating.
        var product = App.GetCustomAttribute<AssemblyProductAttribute>()?.Product;
        Assert.Equal("Noro", product);
    }

    /// <summary>
    /// The welcome screen's maker's mark is the one piece of attribution a user sees before they
    /// have a wallet at all — the moment they are deciding whether this build is the real one.
    /// </summary>
    [Fact]
    public void The_welcome_screen_still_carries_the_makers_mark()
    {
        var views = Path.Combine(RepoRoot(), "desktop", "src", "Umbrella.Wallet.App", "Views");
        var xaml = File.ReadAllText(Path.Combine(views, "MainWindow.axaml"))
                   + File.ReadAllText(Path.Combine(views, "Pages", "OnboardingView.axaml"))
                   + File.ReadAllText(Path.Combine(views, "Pages", "SettingsPage.axaml"));

        Assert.Contains("Altumptic", xaml, StringComparison.Ordinal);
        Assert.Contains("AltumpticMark", xaml, StringComparison.Ordinal);

        // And Settings carries the About card, which states the publisher from assembly metadata
        // rather than from a literal somebody could edit in one place and forget in the other.
        Assert.Contains("AboutPublisherLine", xaml, StringComparison.Ordinal);
    }

    /// <summary>
    /// The project's GitHub account was renamed (kiurakku → thefear078, matching the brand and the
    /// TikTok handle). GitHub redirects the old URLs, which is exactly why a stale one survives
    /// unnoticed: every link still works, and every link is wrong — including the ones the app opens
    /// from the About card and the first-run screen, where "is this the real project?" is the
    /// question being asked.
    /// </summary>
    [Fact]
    public void No_file_still_points_at_the_old_account_name()
    {
        var root = RepoRoot();
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file);
            if (relative.Split(Path.DirectorySeparatorChar)
                .Any(part => part is ".git" or "bin" or "obj" or "node_modules" or "dist")) continue;

            // This file is ABOUT the old name, so it says it out loud. Named rather than pattern-
            // matched around, so the exception is visible instead of hidden in a cleverer rule.
            if (relative.EndsWith("PublisherAttributionTests.cs", StringComparison.Ordinal)) continue;

            string text;
            try { text = File.ReadAllText(file); }
            catch { continue; }   // binary or locked: not a place a URL hides

            if (text.Contains("kiurakku", StringComparison.OrdinalIgnoreCase)) offenders.Add(relative);
        }

        Assert.Empty(offenders);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "desktop", "src"))) return dir.FullName;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("repo root not found from " + AppContext.BaseDirectory);
    }
}
