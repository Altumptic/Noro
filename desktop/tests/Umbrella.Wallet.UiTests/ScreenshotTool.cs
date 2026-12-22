using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.App.Views;
using Umbrella.Wallet.Infrastructure;
using Xunit;

namespace Umbrella.Wallet.UiTests;

/// <summary>
/// Not a test: a review tool. With NORO_SHOTS_DIR set it draws the wallet's screens off-screen and saves
/// them as PNGs (desktop 1440×900, phone 390×844) for the documentation and the design review. Without
/// the variable it does nothing, so the normal run is unchanged.
/// </summary>
public sealed class ScreenshotTool
{
    private const string Password = "phobia-ui-tests-vault-2026";

    [AvaloniaFact]
    public void Draw_the_screens_when_asked()
    {
        var dir = Environment.GetEnvironmentVariable("NORO_SHOTS_DIR");
        if (string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);

        UiSettings.LoadAndApply();
        var vm = new MainViewModel(new WalletRegistry()) { Password = Password, ConfirmPassword = Password };
        Wait(vm.CreateWalletCommand.ExecuteAsync(null));
        vm.ConfirmPhraseBackupCommand.Execute(null);
        Pump();
        Assert.True(vm.IsUnlocked);

        var desktop = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        desktop.Show();
        Pump();
        foreach (var section in new[] { "Portfolio", "Market", "Send", "Receive", "Activity", "Swap", "Nfts", "Settings" })
        {
            vm.ActiveSection = section;
            Pump();
            Save(desktop, Path.Combine(dir, $"desktop-{section.ToLowerInvariant()}.png"));
        }

        desktop.Close();

        var phone = new Window { Width = 390, Height = 844, Content = new MobileShell { DataContext = vm } };
        phone.Show();
        Pump();
        foreach (var section in new[] { "Portfolio", "Market", "Send", "Receive", "Activity", "Swap", "Nfts", "Settings" })
        {
            vm.ActiveSection = section;
            Pump();
            Save(phone, Path.Combine(dir, $"phone-{section.ToLowerInvariant()}.png"));
        }

        phone.Close();

        // The review, with figures that are demonstration data only (for the documentation).
        vm.SendReviewAmount = "500 USDC";
        vm.SendReviewFiat = "Marko receives $500.00";
        vm.SendReviewTo = "0x4B2c9f1A7d03e8b6C5a2D4f9E1b07c3A88d4f5d2";
        vm.SendSimulationRows.Add(new SendSimulationRow("USDC", "−500.00 USDC", string.Empty, false, true));
        vm.SendSimulationRows.Add(new SendSimulationRow("ETH for the fee", "−0.00001 ETH · $0.04", string.Empty, false, true));
        vm.SendSimulationRows.Add(new SendSimulationRow("Balance afterwards", "2 710.00 USDC", string.Empty, true));
        vm.HasSendQuote = true;
        var reviewDesktop = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        reviewDesktop.Show();
        Pump();
        Save(reviewDesktop, Path.Combine(dir, "desktop-review.png"));
        reviewDesktop.Close();
        var reviewPhone = new Window { Width = 390, Height = 844, Content = new MobileShell { DataContext = vm } };
        reviewPhone.Show();
        Pump();
        Save(reviewPhone, Path.Combine(dir, "phone-review.png"));
        reviewPhone.Close();
    }

    private static void Save(Window window, string path)
    {
        Pump();
        window.CaptureRenderedFrame()?.Save(path);
    }

    private static void Pump()
    {
        for (var i = 0; i < 12; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static void Wait(Task task)
    {
        var until = DateTime.UtcNow.AddSeconds(90);
        while (!task.IsCompleted && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }

        Assert.True(task.IsCompleted, "timed out");
        Pump();
    }
}
