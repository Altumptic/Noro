using System.Xml.Linq;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// Avalonia's build packages report each compile to Avalonia's servers (a machine GUID, hashed machine and
/// project names, the OS, the IDE, whether the build runs in CI). desktop/Directory.Build.targets replaces
/// that target with an empty one so no build of this tree reports anything: CI, release signing, a
/// contributor, or someone checking a reproducible build. Measured on 23 December 2026: a clean build
/// without the file tried to reach av-build-tel-api-v1.avaloniaui.net 20 times; with it, none.
/// </summary>
public sealed class BuildTelemetryTests
{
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

    [Fact]
    public void The_avalonia_build_telemetry_target_is_replaced_with_an_empty_one()
    {
        var file = Path.Combine(RepoRoot(), "desktop", "Directory.Build.targets");
        Assert.True(File.Exists(file), "desktop/Directory.Build.targets is missing: builds would report to Avalonia again");

        var target = XDocument.Load(file).Root!.Elements("Target")
            .SingleOrDefault(t => (string?)t.Attribute("Name") == "AvaloniaStats");
        Assert.NotNull(target);
        Assert.Empty(target!.Elements());
        Assert.Null(target.Attribute("DependsOnTargets"));
    }
}
