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

        var slow = new List<string>();
        for (var round = 0; round < 3; round++)
        {
            foreach (var section in Sections)
            {
                var ms = Time(() => vm.ActiveSection = section);
                output.WriteLine($"round {round} {section} {ms:0} ms");
                if (round == 2 && ms > ReopenBudgetMs) slow.Add($"{section} {ms:0} ms");
            }
        }

        window!.Close();
        Assert.True(slow.Count == 0, "slow to reopen: " + string.Join(", ", slow));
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
