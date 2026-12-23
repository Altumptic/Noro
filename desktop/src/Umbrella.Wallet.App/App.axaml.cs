using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.App.Views;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        SpokenNames.Register();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Relocate anything an earlier version wrote to the system drive before the vault
            // is opened, so the wallet keeps working and stops growing C:.
            AppPaths.MigrateLegacyData();

            // Plain-text records from Beta 6 and older are deleted before any wallet can open
            // (PHB-2026-11): none of them can be told apart as the real wallet's or the decoy's.
            LegacyRecords.Discard();

            // Theme and language before the first window paints, so nothing flashes the
            // default palette on the way to the user's choice.
            UiSettings.LoadAndApply();

            // Show a small animated intro window first; the main window is left null so the lifetime
            // doesn't auto-show it. Stay alive while only the splash is open (OnLastWindowClose), then
            // the app exits when the main window is later closed.
            desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;

            // With animations off there is no intro at all: the wallet is the first thing on screen.
            if (!UiSettings.Load().AnimationsEnabled)
            {
                desktop.MainWindow = new MainWindow { DataContext = new MainViewModel(new WalletRegistry()) };
                desktop.MainWindow.Show();
                Warmup.Start();
                base.OnFrameworkInitializationCompleted();
                return;
            }

            var splash = new SplashWindow();
            splash.Show();

            // Let the mark draw itself, then build the main window (its view-model init runs here, on the
            // UI thread, so it waits until the lines are drawn rather than stuttering them) and reveal it.
            DispatcherTimer.RunOnce(() =>
            {
                var main = new MainWindow
                {
                    DataContext = new MainViewModel(new WalletRegistry()),
                };
                desktop.MainWindow = main;

                DispatcherTimer.RunOnce(() =>
                {
                    main.Show();
                    main.Activate();
                    splash.Close();
                }, TimeSpan.FromMilliseconds(40));
            }, TimeSpan.FromMilliseconds(360));

            // While the lock screen waits for the password: compile the vault's key derivation and the
            // address derivation once, off the UI thread, so the first unlock runs warm.
            Warmup.Start();
        }

        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            // Android: one view, the phone layout, over the same view model as the desktop.
            LegacyRecords.Discard();
            UiSettings.LoadAndApply();
            singleView.MainView = new MobileShell
            {
                DataContext = new MainViewModel(new WalletRegistry()),
            };
            Warmup.Start();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
