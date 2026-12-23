using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.App.Views;
using Umbrella.Wallet.Infrastructure;
using Umbrella.Wallet.Infrastructure.Network;
using Xunit;

namespace Umbrella.Wallet.UiTests;

/// <summary>
/// Not a test: a review tool. With NORO_SHOTS_DIR set it draws the wallet's screens off-screen and saves
/// them as PNGs (desktop 1440x900 and phone 390x844, twice the pixels) under the names docs/assets uses:
///   NORO_SHOTS_DIR=docs/assets dotnet test desktop/tests/Umbrella.Wallet.UiTests --filter ScreenshotTool
/// Without the variable it does nothing, so the normal run is unchanged.
///
/// The screens are the app's own, drawn by the app. What they show is a demonstration wallet: a new phrase
/// that never held anything, with made-up balances, transfers, prices and connection state put into the
/// view model, because the run is offline. Every page that uses the pictures says so.
/// </summary>
public sealed class ScreenshotTool
{
    internal const string Password = "phobia-ui-tests-vault-2026";
    private const int Scale = 2;

    /// <summary>Symbol, price, change over a day, amount held.</summary>
    private static readonly (string Symbol, double Price, double Change, double Amount)[] Demo =
    [
        ("BTC", 83910.20, -2.41, 0.1482), ("ETH", 2608.42, 3.94, 2.315), ("XMR", 318.60, 1.72, 14.2),
        ("SOL", 111.30, 0.50, 21.4), ("LTC", 67.46, -3.43, 6.8), ("TRX", 0.33, -1.00, 1840),
        ("DOGE", 0.09, 4.91, 0), ("TON", 3.12, 0.84, 0), ("ADA", 0.61, -0.72, 0), ("ZEC", 412.5, 2.10, 1.05),
        ("XRP", 1.94, 0.33, 0), ("XLM", 0.27, -0.41, 0), ("ATOM", 4.05, 1.12, 0), ("NEAR", 2.31, -1.25, 0),
        ("DOT", 3.88, 0.47, 0), ("XNO", 0.92, 0.18, 0), ("DCR", 24.7, 2.66, 0), ("BCH", 486.2, 0.95, 0),
    ];

    [AvaloniaFact]
    public void Draw_the_screens_when_asked()
    {
        var dir = Environment.GetEnvironmentVariable("NORO_SHOTS_DIR");
        if (string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        string Desktop(string name) => Path.Combine(dir, $"noro-desktop-{name}.png");
        string Phone(string name) => Path.Combine(dir, $"noro-phone-{name}.png");

        UiSettings.LoadAndApply();
        var vm = new MainViewModel(new WalletRegistry());
        var desktop = DesktopWindow(vm);
        Save(desktop, Desktop("welcome"));

        vm.Password = Password;
        vm.ConfirmPassword = Password;
        Wait(vm.CreateWalletCommand.ExecuteAsync(null));
        vm.ConfirmPhraseBackupCommand.Execute(null);
        Pump();
        Assert.True(vm.IsUnlocked);
        FillWithDemonstrationData(vm);

        foreach (var (section, name) in new[]
                 {
                     ("Portfolio", "wallet"), ("Market", "market"), ("Send", "send"), ("Receive", "receive"),
                     ("Activity", "history"), ("Swap", "swap"), ("Security", "security"), ("Settings", "settings"),
                     ("Connect", "connect"),
                 })
        {
            vm.ActiveSection = section;
            Save(desktop, Desktop(name));
        }

        ShowDemonstrationChart(vm);
        vm.ActiveSection = "Market";
        Save(desktop, Desktop("chart"));
        vm.HasChart = false;

        vm.ActiveSection = "Portfolio";
        var theme = vm.ThemeId;
        foreach (var id in new[] { "altumptic", "snow", "sand", "sage", "altumptic-dark", "graphite", "midnight" })
        {
            vm.ThemeId = id;
            Repaint(vm);
            Save(desktop, Path.Combine(dir, $"noro-theme-{id}.png"));
        }
        vm.ThemeId = theme;
        Repaint(vm);

        // The Ukrainian guide shows the Ukrainian app.
        vm.ActiveSection = "Portfolio";
        vm.LanguageCode = "uk";
        Repaint(vm);
        desktop.Close();
        desktop = DesktopWindow(vm);
        foreach (var (section, name) in new[]
                 {
                     ("Portfolio", "wallet"), ("Receive", "receive"), ("Send", "send"), ("Swap", "swap"),
                     ("Activity", "history"), ("Settings", "settings"),
                 })
        {
            vm.ActiveSection = section;
            Save(desktop, Path.Combine(dir, $"noro-uk-{name}.png"));
        }
        vm.LanguageCode = "en";
        Repaint(vm);
        desktop.Close();

        var phone = PhoneWindow(vm);
        foreach (var (section, name) in new[]
                 {
                     ("Portfolio", "wallet"), ("Market", "market"), ("Send", "send"), ("Receive", "receive"),
                     ("Activity", "history"), ("Swap", "swap"), ("Settings", "settings"),
                 })
        {
            vm.ActiveSection = section;
            Save(phone, Phone(name));
        }

        vm.ActiveSection = "Portfolio";
        vm.ToggleQuickSheetCommand.Execute(null);
        Save(phone, Phone("quick"));
        vm.ToggleQuickSheetCommand.Execute(null);
        phone.Close();

        // The review of a transfer, over the wallet home.
        vm.ActiveSection = "Portfolio";
        vm.SelectedSendAsset = vm.SendableAssetOptions.First(o => o.Symbol == "ETH");
        vm.SendReviewAmount = "0.25 ETH";
        vm.SendReviewFiat = "$652.11";
        vm.SendReviewTo = "0x4B2c9f1A7d03e8b6C5a2D4f9E1b07c3A88d4f5d2";
        vm.SendSimulationRows.Add(new SendSimulationRow("ETH", "−0.25 ETH", string.Empty, false, true));
        vm.SendSimulationRows.Add(new SendSimulationRow("Network fee", "−0.00001 ETH · $0.03", string.Empty, false, true));
        vm.SendSimulationRows.Add(new SendSimulationRow("Balance afterwards", "2.06499 ETH", string.Empty, true));
        vm.HasSendQuote = true;
        phone = PhoneWindow(vm);
        Save(phone, Phone("review"));
        phone.Close();

        var review = DesktopWindow(vm);
        Save(review, Desktop("review"));
        vm.HasSendQuote = false;
        vm.LockVault();
        Save(review, Desktop("unlock"));
        review.Close();

        // Several wallets, each with its own picture: the list in Settings with the picker open, and the
        // phone's wallet sheet.
        var accounts = DesktopWindow(vm);
        vm.Password = Password;
        Wait(vm.UnlockCommand.ExecuteAsync(null));
        var main = vm.Wallets.Single().Id;
        foreach (var label in new[] { "Savings", "Holiday" })
        {
            vm.NewWalletLabel = label;
            vm.BeginAddWalletCommand.Execute(null);
            Wait(vm.CreateWalletCommand.ExecuteAsync(null));
            vm.ConfirmPhraseBackupCommand.Execute(null);
        }

        vm.EditAvatarCommand.Execute(main);
        vm.ChooseAvatarCommand.Execute("art:peaks");
        vm.EditAvatarCommand.Execute(vm.Wallets.Single(w => w.Label == "Savings").Id);
        vm.ChooseAvatarCommand.Execute("art:moon");
        vm.SetAvatarColorCommand.Execute("#E7CA83");
        vm.OpenWalletsCommand.Execute(null);
        Save(accounts, Desktop("accounts"));
        vm.CloseAvatarEditorCommand.Execute(null);
        accounts.Close();

        vm.ActiveSection = "Portfolio";
        var sheet = PhoneWindow(vm);
        vm.ToggleWalletSheetCommand.Execute(null);
        Save(sheet, Phone("accounts"));
        sheet.Close();
    }

    /// <summary>Laid out at its real size and drawn with twice the pixels.</summary>
    private static LayoutTransformControl Enlarged(Control content) =>
        new() { LayoutTransform = new ScaleTransform(Scale, Scale), Child = content };

    private static MainWindow DesktopWindow(MainViewModel vm)
    {
        var window = new MainWindow { DataContext = vm };
        window.Show();
        // The host the interface-size setting scales.
        window.FindControl<LayoutTransformControl>("ScaleHost")!.LayoutTransform = new ScaleTransform(Scale, Scale);
        window.Width = 1440 * Scale;    // the window restores its own size when it opens
        window.Height = 900 * Scale;
        return window;
    }

    private static Window PhoneWindow(MainViewModel vm)
    {
        var window = new Window
        {
            Width = 390 * Scale, Height = 844 * Scale, Content = Enlarged(new MobileShell { DataContext = vm }),
        };
        window.Show();
        return window;
    }

    internal static void FillWithDemonstrationData(MainViewModel vm)
    {
        foreach (var (symbol, price, change, amount) in Demo)
        {
            for (var i = 0; i < vm.Accounts.Count; i++)
                if (vm.Accounts[i].Symbol == symbol)
                    vm.Accounts[i] = vm.Accounts[i] with { Price = price, Change24h = change, Amount = amount, Balance = BalanceRead.Live };
        }
        // Monero reads "Receive only" until its local service has synced; here it has.
        for (var i = 0; i < vm.Accounts.Count; i++)
            if (vm.Accounts[i].Symbol == "XMR") vm.Accounts[i] = vm.Accounts[i] with { SupportStatus = "Ready" };
        // What the list above does not name (tokens, rollups) was read too, and is empty.
        for (var i = 0; i < vm.Accounts.Count; i++)
            if (vm.Accounts[i].Balance == BalanceRead.Unknown)
                vm.Accounts[i] = vm.Accounts[i] with { Amount = 0, Balance = BalanceRead.Live };

        var now = DateTimeOffset.Now;
        vm.AnimationsEnabled = false;   // the total stands still
        vm.TorEnabled = true;
        vm.LockOnMinimize = true;
        vm.Activity.Clear();            // the rows those switches wrote
        void Transfer(string kind, string asset, string amount, string other, double hoursAgo) =>
            vm.Activity.Add(new ActivityRowViewModel(kind, asset, amount, other, now.AddHours(-hoursAgo).ToString("MMM d · HH:mm"),
                UnixMs: now.AddHours(-hoursAgo).ToUnixTimeMilliseconds()));
        Transfer("Received", "ETH", "+0.8", "0x91c4…7Be2", 3.2);
        Transfer("Sent", "BTC", "-0.0125", "bc1q8k…x4tz", 27);
        Transfer("Received", "XMR", "+4.2", "Private sender", 31);
        Transfer("Swap", "LTC", "-2.5", "to ZEC · THORChain", 74);
        Transfer("Received", "SOL", "+12", "7Yq2…Vn9d", 122);

        Call(vm, "RefreshHoldings");
        Call(vm, "RecalcBalance");
        Call(vm, "RebuildActivityAssets");
        Call(vm, "RebuildFilteredActivity");
        ShowTorRoute(vm);
        Pump();
    }

    /// <summary>Rows take the theme's gain and loss colours when they are built, on the next refresh.</summary>
    private static void Repaint(MainViewModel vm)
    {
        Call(vm, "RefreshHoldings");
        Call(vm, "RecalcBalance");
        for (var i = 0; i < vm.RailMarketRows.Count; i++) vm.RailMarketRows[i] = vm.RailMarketRows[i] with { };
        ShowTorRoute(vm);
        Pump();
    }

    private static void ShowTorRoute(MainViewModel vm)
    {
        vm.MarketStatus = string.Format(Loc.Instance["market.live"], Demo.Length, DateTime.Now.ToString("HH:mm"));
        vm.TorStatus = Loc.Instance["conn.tor"];
        vm.ConnectionChipLabel = Loc.Instance["conn.tor"];
        vm.ConnectionChipColor = Theming.OkHex;
        vm.ConnectionChipTooltip = Loc.Instance["conn.torHint"];
    }

    private static void ShowDemonstrationChart(MainViewModel vm)
    {
        // A fixed walk that ends at the demonstration price: the same picture on every run.
        var random = new Random(20261223);
        var closes = new List<double> { 83910.20 };
        for (var i = 0; i < 95; i++) closes.Insert(0, closes[0] * (1 + ((random.NextDouble() - 0.485) * 0.006)));
        var candles = new List<PriceCandle>();
        for (var i = 1; i < closes.Count; i++)
        {
            double open = closes[i - 1], close = closes[i], swing = open * 0.0016 * random.NextDouble();
            candles.Add(new PriceCandle(open, Math.Max(open, close) + swing, Math.Min(open, close) - swing, close, 2e6 + (random.NextDouble() * 9e6)));
        }

        var bitcoin = vm.Market.First(m => m.Symbol == "BTC");
        vm.SelectedMarketSymbol = bitcoin.Symbol;
        vm.SelectedMarketName = bitcoin.Name;
        vm.SelectedMarketPriceLabel = bitcoin.PriceLabel;
        vm.ChartViewMode = "Candles";
        vm.HasChart = true;
        vm.IsChartLoading = false;
        vm.ChartUnavailableText = null;
        Call(vm, "BuildDetailChart", candles);
    }

    /// <summary>The view model's own recalculation, which the app runs after a balance read.</summary>
    private static void Call(MainViewModel vm, string method, params object[] arguments) =>
        (typeof(MainViewModel).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
         ?? throw new MissingMethodException(nameof(MainViewModel), method)).Invoke(vm, arguments);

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

    internal static void Wait(Task task)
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
