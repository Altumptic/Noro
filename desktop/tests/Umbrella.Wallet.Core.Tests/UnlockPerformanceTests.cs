using System.Diagnostics;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.Infrastructure;
using Xunit.Abstractions;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// How long unlocking takes, step by step (roadmap N.3, PRODUCT-QUALITY §4).
///
/// The key derivation (Argon2id, 128 MiB, three passes for a new vault) is a deliberate cost and runs off the UI thread.
/// Everything after it ran on the UI thread, and that is the part a person feels as the window freezing
/// after the password. This test holds that part to its target.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class UnlockPerformanceTests(ITestOutputHelper output) : IDisposable
{
    private const string Password = "umbrella-unlock-timing-2026";

    /// <summary>The UI-thread work after the key is derived. The target is one second on a typical
    /// desktop; CI runners are slower and shared, so the test allows twice that.</summary>
    private const double UiThreadBudgetMs = 2000;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"umbrella-unlock-perf-{Guid.NewGuid():N}");

    public void Dispose()
    {
        TestDataIsolation.RestoreBaselineSettings();
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch { /* best effort */ }
    }

    [Fact]
    public async Task The_window_is_handed_back_quickly_after_the_key_is_derived()
    {
        TestDataIsolation.RestoreBaselineSettings();
        var vm = new MainViewModel(new EncryptedFileSeedVault(Path.Combine(_dir, "vault.json")));
        vm.Password = Password;
        vm.ConfirmPassword = Password;
        await vm.CreateWalletCommand.ExecuteAsync(null);
        vm.ConfirmPhraseBackupCommand.Execute(null);
        await BackgroundRefresh.SettleAsync(vm);

        // The first unlock pays for loading code; the second is what a person sees every day.
        double? derive = null;
        UnlockTimings? timings = null;
        for (var run = 0; run < 2; run++)
        {
            vm.LockVault();
            vm.Password = Password;
            var clock = Stopwatch.StartNew();
            await vm.UnlockCommand.ExecuteAsync(null);
            var total = clock.Elapsed.TotalMilliseconds;
            timings = UnlockTimings.Last!;
            derive = timings.Steps.TakeWhile(s => s.Step != "busy").Sum(s => s.Ms)
                     + timings.Steps.Where(s => s.Step == "vault-opened").Sum(s => s.Ms);
            output.WriteLine($"run {run + 1}: total {total:0} ms; panic check and key derivation (off the UI thread) {derive:0} ms; steps: {timings}");
            await BackgroundRefresh.SettleAsync(vm);
        }

        Assert.True(vm.IsUnlocked);
        var uiThread = timings!.Steps.SkipWhile(s => s.Step != "vault-opened").Skip(1).Sum(s => s.Ms);
        Assert.True(uiThread < UiThreadBudgetMs, $"UI-thread unlock work took {uiThread:0} ms: {timings}");
    }
}
