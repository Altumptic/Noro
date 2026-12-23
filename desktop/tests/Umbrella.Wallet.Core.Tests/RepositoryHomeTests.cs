using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// The repository moved to the Altumptic organisation. The release pipeline decides whether a build is
/// official by comparing the repository's name; with the old name left in those conditions, an official
/// release could ship an unsigned Windows build or an APK signed with a one-off key, and nothing failed.
/// </summary>
public sealed class RepositoryHomeTests
{
    // The repository is Altumptic/Noro now; the old name redirects, which is why the updater keeps reading it.
    private const string Home = "Altumptic/Noro";
    private const string UpdaterHome = "Altumptic/Phobia-Wallet";

    private static string Read(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VERSION"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName, relative));
    }

    [Fact]
    public void The_release_pipelines_official_build_checks_name_the_repository_the_updater_reads()
    {
        Assert.Equal($"https://github.com/{UpdaterHome}/releases", UpdateService.ReleasesUrl);

        var workflow = Read(".github/workflows/release.yml");
        var compared = System.Text.RegularExpressions.Regex.Matches(workflow, "\"\\$GITHUB_REPOSITORY\" = \"([^\"]+)\"")
            .Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(2, compared.Count);   // the Android key must exist, and must be the published one
        Assert.All(compared, name => Assert.Equal(Home, name));

        // Both signing scripts: the programs, and the checksum list the updater refuses a release without.
        foreach (var script in new[] { "desktop/scripts/sign-windows.ps1", "desktop/scripts/sign-checksums.ps1" })
            Assert.Contains($"$env:GITHUB_REPOSITORY -eq '{Home}'", Read(script), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://github.com/Altumptic/Phobia-Wallet/releases/download/v1.0.0/a.exe", true)]
    [InlineData("https://github.com/thefear078/Phobia-Wallet/releases/download/v1.0.0/a.exe", true)]
    [InlineData("https://github.com/thefear078/UmbrellaWallet/releases/download/v1.0.0/a.exe", true)]
    [InlineData("https://github.com/Altumptic/another-repo/releases/download/v1.0.0/a.exe", false)]
    [InlineData("https://github.com/someone/Phobia-Wallet/releases/download/v1.0.0/a.exe", false)]
    public void Downloads_are_trusted_from_the_new_and_the_former_addresses_only(string url, bool trusted) =>
        Assert.Equal(trusted, UpdateService.IsTrustedDownload(new Uri(url)));
}
