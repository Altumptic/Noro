using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.App.Views;
using Umbrella.Wallet.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace Umbrella.Wallet.UiTests;

/// <summary>
/// How long a person waits for each screen: the first time it is built, and every time after that.
/// Measured on the UI thread, layout and drawing included, with a wallet that has balances and history.
/// </summary>
public sealed class PageSpeedTests(ITestOutputHelper output)
{
    /// <summary>A generous ceiling for a shared CI machine; the numbers themselves are in the output.</summary>
    private const double ReopenBudgetMs = 400;

    /// <summary>Generous for a shared, cold CI machine: 0.2 to 0.4 s on the machine it was written on.</summary>
    private const double FreezeBudgetMs = 1000;

    private static readonly string[] Sections =
        ["Portfolio", "Market", "Send", "Receive", "Activity", "Swap", "Security", "Settings", "Connect"];

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_screen_opens_without_a_wait(bool phone)
    {
        UiSettings.LoadAndApply();
        var vm = new MainViewModel(new WalletRegistry());
        Window? window = null;
        output.WriteLine($"window {Time(() =>
        {
            window = phone
                ? new Window { Width = 390, Height = 844, Content = new MobileShell { DataContext = vm } }
                : new MainWindow { DataContext = vm };
            window.Show();
        }):0} ms");

        vm.Password = ScreenshotTool.Password;
        vm.ConfirmPassword = ScreenshotTool.Password;
        ScreenshotTool.Wait(vm.CreateWalletCommand.ExecuteAsync(null));
        output.WriteLine($"wallet opened {Time(() => vm.ConfirmPhraseBackupCommand.Execute(null)):0} ms");
        Assert.True(vm.IsUnlocked);
        output.WriteLine($"data {Time(() => ScreenshotTool.FillWithDemonstrationData(vm)):0} ms");

        // The better of the two reopenings: a page that is slow is slow both times, while another program
        // taking the processor for a moment is not.
        var reopened = Sections.ToDictionary(s => s, _ => double.MaxValue);
        for (var round = 0; round < 3; round++)
        {
            foreach (var section in Sections)
            {
                var ms = Time(() => vm.ActiveSection = section);
                output.WriteLine($"round {round} {section} {ms:0} ms");
                if (round > 0) reopened[section] = Math.Min(reopened[section], ms);
            }
        }

        window!.Close();
        var slow = reopened.Where(r => r.Value > ReopenBudgetMs).Select(r => $"{r.Key} {r.Value:0} ms").ToList();
        Assert.True(slow.Count == 0, "slow to reopen: " + string.Join(", ", slow));
    }

    /// <summary>
    /// From the password to the portfolio on screen (roadmap N.3). The key derivation runs off the UI thread;
    /// what a person feels as a freeze is the longest stretch in which the window cannot answer.
    /// </summary>
    [AvaloniaFact]
    public void Unlocking_does_not_freeze_the_window()
    {
        UiSettings.LoadAndApply();
        var vm = new MainViewModel(new WalletRegistry());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.Password = ScreenshotTool.Password;
        vm.ConfirmPassword = ScreenshotTool.Password;
        ScreenshotTool.Wait(vm.CreateWalletCommand.ExecuteAsync(null));
        vm.ConfirmPhraseBackupCommand.Execute(null);
        ScreenshotTool.FillWithDemonstrationData(vm);
        Time(() => { });

        var best = double.MaxValue;   // of three unlocks, for the same reason
        for (var run = 0; run < 3; run++)
        {
            Time(vm.LockVault);
            vm.Password = ScreenshotTool.Password;
            UiWork.Drain();
            var clock = Stopwatch.StartNew();
            double longest = 0;
            Task? unlock = null;
            longest = Math.Max(longest, Time(() => unlock = vm.UnlockCommand.ExecuteAsync(null)));
            while (!unlock!.IsCompleted)
            {
                Thread.Sleep(1);
                longest = Math.Max(longest, Time(() => { }));
            }

            longest = Math.Max(longest, Time(() => { }));
            output.WriteLine($"run {run + 1}: {clock.ElapsedMilliseconds} ms to the portfolio, longest freeze {longest:0} ms; " +
                             $"{UnlockTimings.Last}; {string.Join(", ", UiWork.Drain())}");
            Assert.True(vm.IsUnlocked);
            best = Math.Min(best, longest);
        }

        window.Close();
        Assert.True(best <= FreezeBudgetMs, $"the window froze for {best:0} ms");
    }

    /// <summary>The change, then everything it queued, laid out and drawn once.</summary>
    private static double Time(Action change)
    {
        var clock = Stopwatch.StartNew();
        change();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        return clock.Elapsed.TotalMilliseconds;
    }
}
