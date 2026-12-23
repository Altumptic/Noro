using Avalonia.Platform.Storage;
using System;
using System.Linq;
using Avalonia;
using Avalonia.VisualTree;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Umbrella.Wallet.App.ViewModels;

namespace Umbrella.Wallet.App.Views;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _autoLockTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    private MainViewModel? _observed;

    // SetWindowDisplayAffinity: WDA_EXCLUDEFROMCAPTURE (0x11) makes the window render black in
    // screenshots and screen-share while the seed phrase is visible. WDA_NONE (0) turns it off.
    private const uint WdaNone = 0x00;
    private const uint WdaExcludeFromCapture = 0x11;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    /// <summary>
    /// Closes the wallet switcher once a choice is made — a flyout does not close on its own when a
    /// button inside it is pressed. Deferred: Click is raised BEFORE the button runs its command, and
    /// tearing the flyout down right here could clear that command's binding first, so the click would
    /// close the menu without switching.
    /// </summary>
    private void WalletSwitcherItem_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (Resources.TryGetValue("WalletSwitcherFlyout", out var flyout) && flyout is Avalonia.Controls.Primitives.FlyoutBase switcher)
                switcher.Hide();
        }, DispatcherPriority.Background);
    }

    public MainWindow()
    {
        InitializeComponent();
        _autoLockTimer.Tick += (_, _) =>
        {
            if (DataContext is MainViewModel viewModel)
            {
                viewModel.LockVault();
            }
        };
        PointerPressed += OnUserActivity;
        KeyDown += OnUserActivity;
        Opened += (_, _) => ResetAutoLock();
        // Back in the window: balances that may have moved meanwhile are read now, not at the next tick.
        Activated += (_, _) => (DataContext as MainViewModel)?.OnWindowActivated();
        // Privacy: lock the vault the instant the window is minimized, if the user opted in.
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty
                && (WindowState)e.NewValue! == WindowState.Minimized
                && DataContext is MainViewModel { IsUnlocked: true, LockOnMinimize: true } vm)
            {
                vm.LockVault();
            }
        };
        // NOTE: the file dialogs are wired in OnDataContextChanged, NOT here — the window is created
        // with `new MainWindow { DataContext = vm }`, so DataContext is still null in the constructor.

        Closed += (_, _) =>
        {
            _autoLockTimer.Stop();
            // Never leave the bundled Tor / Monero processes running after the wallet closes.
            if (DataContext is MainViewModel vm)
            {
                vm.ShutdownTor();
                vm.ShutdownMonero();
            }
        };
        DataContextChanged += OnDataContextChanged;

        // The home screen puts assets and transactions side by side only when the window has room.
        SizeChanged += (_, e) =>
        {
            if (DataContext is MainViewModel vm) vm.WindowWidth = e.NewSize.Width;
        };

        // "Back to top" fades in once a page is scrolled far down.
        PageScroll.ScrollChanged += (_, _) => UpdateScrollTopButton();
    }

    // --- Settings search: the card a result names ---------------------------

    /// <summary>
    /// Scrolls the Settings card whose text is <paramref name="title"/> to just under the top of the page
    /// and lights its edge for a moment. Posted: the pane the result is on has only just been shown.
    /// </summary>
    private void FocusSettingsCard(string title)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (PageScroll.Content is not Visual content) return;
            var text = content.GetVisualDescendants()
                .OfType<TextBlock>()
                .FirstOrDefault(t => t.IsEffectivelyVisible && string.Equals(t.Text, title, StringComparison.Ordinal));
            if (text is null) return;

            var card = text.GetVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("card")) as Visual ?? text;
            if (card.TranslatePoint(new Point(0, 0), content) is { } at)
                PageScroll.Offset = PageScroll.Offset.WithY(Math.Max(0, at.Y - 24));

            if (card is Border border)
            {
                border.Classes.Add("found");
                DispatcherTimer.RunOnce(() => border.Classes.Remove("found"), TimeSpan.FromSeconds(1.6));
            }
        }, DispatcherPriority.Loaded);
    }

    // --- Back to top ---------------------------------------------------------
    private DispatcherTimer? _scrollGlide;

    /// <summary>How far down a page has to be before the button shows: well past the first screen.</summary>
    private double ScrollTopThreshold => Math.Max(700, PageScroll.Viewport.Height * 1.25);

    private void UpdateScrollTopButton()
    {
        var show = _observed?.ScrollToTopEnabled != false && PageScroll.Offset.Y > ScrollTopThreshold;
        ScrollTopButton.Classes.Set("shown", show);
    }

    /// <summary>Glides back to the top in a short ease-out — or jumps, with motion turned off.</summary>
    private void OnScrollTopClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var from = PageScroll.Offset.Y;
        if (from <= 0) return;
        _scrollGlide?.Stop();
        if (_observed?.AnimationsEnabled == false)
        {
            PageScroll.Offset = PageScroll.Offset.WithY(0);
            return;
        }

        var started = DateTime.UtcNow;
        var duration = Math.Clamp(from / 6, 280, 520);   // a long page takes a little longer, never slow
        _scrollGlide = new DispatcherTimer(TimeSpan.FromMilliseconds(12), DispatcherPriority.Render, (_, _) =>
        {
            var t = Math.Min(1, (DateTime.UtcNow - started).TotalMilliseconds / duration);
            var eased = 1 - Math.Pow(1 - t, 3);
            PageScroll.Offset = PageScroll.Offset.WithY(from * (1 - eased));
            if (t >= 1) _scrollGlide?.Stop();
        });
        _scrollGlide.Start();
    }

    // --- Title-bar dragging (custom chrome) ----------------------------------
    private void OnTitleBarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }
        else
        {
            BeginMoveDrag(e);
        }
    }

    // --- Screenshot protection while the seed phrase is on screen -------------
    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_observed is not null)
        {
            _observed.PropertyChanged -= OnViewModelPropertyChanged;
            _observed.SettingsFocusRequested -= FocusSettingsCard;
        }

        _observed = DataContext as MainViewModel;
        if (_observed is not null)
        {
            _observed.PropertyChanged += OnViewModelPropertyChanged;
            _observed.SettingsFocusRequested += FocusSettingsCard;
            Classes.Set("nostickers", !_observed.StickersEnabled);
            ApplyUiScale();
            UpdateCaptureProtection();
            ApplyMobileMode();
            PlatformFiles.Wire(_observed, () => this);
        }
    }

    /// <summary>Resizes the window to a phone shape (and back) when the mobile-layout setting flips.
    /// The layout itself — bottom tab bar and narrow column — is driven by the view-model.</summary>
    private void ApplyMobileMode()
    {
        if (_observed is null) return;
        if (_observed.MobileMode)
        {
            WindowState = WindowState.Normal;
            MinWidth = 360;
            MinHeight = 640;
            Width = 430;
            Height = 900;
        }
        else
        {
            MinWidth = 1000;
            MinHeight = 700;
            Width = 1240;
            Height = 820;
        }
        CenterOnScreen();
    }

    private void CenterOnScreen()
    {
        try
        {
            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (screen is null) return;
            var area = screen.WorkingArea;
            var scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
            var w = Width * scale;
            var h = Height * scale;
            Position = new Avalonia.PixelPoint(
                area.X + (int)Math.Max(0, (area.Width - w) / 2),
                area.Y + (int)Math.Max(0, (area.Height - h) / 2));
        }
        catch
        {
            // Positioning is cosmetic — never let it throw.
        }
    }

    private void ApplyUiScale()
    {
        if (_observed is null || this.FindControl<LayoutTransformControl>("ScaleHost") is not { } host) return;
        host.LayoutTransform = Math.Abs(_observed.UiScale - 1) < 0.001
            ? null
            : new Avalonia.Media.ScaleTransform(_observed.UiScale, _observed.UiScale);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.UiScale)) ApplyUiScale();

        if (e.PropertyName is nameof(MainViewModel.WalletSwitches) && _observed?.AnimationsEnabled == true)
        {
            SwitchFade.Run(PageScroll.Content);
        }

        // Every section shares one scroll view. Without this a page opened wherever the previous page
        // had been scrolled to — Security opened halfway down, below its own summary.
        if (e.PropertyName is nameof(MainViewModel.ActiveSection))
        {
            _scrollGlide?.Stop();
            PageScroll.Offset = default;
        }

        if (e.PropertyName is nameof(MainViewModel.ScrollToTopEnabled))
        {
            UpdateScrollTopButton();
        }

        // A staking action opened from a card further down: bring its panel into sight.
        if (e.PropertyName is nameof(MainViewModel.StakeActionOpen) && _observed?.StakeActionOpen == true)
        {
            Dispatcher.UIThread.Post(() =>
            {
                // The panel lives in the Staking page (Views/Pages), so it is found by name.
                if (PageScroll.Content is Visual content &&
                    content.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "StakePanel") is { } panel &&
                    panel.TranslatePoint(new Point(0, 0), content) is { } at)
                    PageScroll.Offset = PageScroll.Offset.WithY(Math.Max(0, at.Y - 24));
            }, DispatcherPriority.Loaded);
        }

        if (e.PropertyName is nameof(MainViewModel.StickersEnabled) && _observed is not null)
        {
            Classes.Set("nostickers", !_observed.StickersEnabled);
        }

        if (e.PropertyName is nameof(MainViewModel.IsBackupStage)
            or nameof(MainViewModel.IsSettingsPhraseVisible)
            or nameof(MainViewModel.IsMoneroKeysVisible))
        {
            UpdateCaptureProtection();
        }

        // Re-arm the idle timer when the user changes the auto-lock preference.
        if (e.PropertyName is nameof(MainViewModel.AutoLockMinutes))
        {
            ResetAutoLock();
        }

        // Reshape the window when the mobile-layout setting is toggled.
        if (e.PropertyName is nameof(MainViewModel.MobileMode))
        {
            ApplyMobileMode();
        }

        // Focus the command-palette search the instant it opens, so the user just starts typing.
        // Posted so it runs after the overlay becomes visible and is laid out.
        if (e.PropertyName is nameof(MainViewModel.IsCommandPaletteOpen) && _observed?.IsCommandPaletteOpen == true)
        {
            Dispatcher.UIThread.Post(() => this.FindControl<TextBox>("PaletteSearch")?.Focus());
        }

        // Keep the ↑/↓ highlight visible: the results list scrolls, so walking past the fold has to
        // bring the highlighted row along or the keyboard selection disappears off-screen.
        if (e.PropertyName is nameof(MainViewModel.PaletteSelectedIndex))
        {
            Dispatcher.UIThread.Post(BringPaletteSelectionIntoView);
        }
    }

    private void BringPaletteSelectionIntoView()
    {
        if (_observed is null || !_observed.IsCommandPaletteOpen) return;

        var list = this.FindControl<ItemsControl>("PaletteList");
        var index = _observed.PaletteSelectedIndex;
        if (list is null || index < 0 || index >= list.ItemCount) return;

        (list.ContainerFromIndex(index) as Control)?.BringIntoView();
    }

    private void UpdateCaptureProtection()
    {
        if (_observed is null || !OperatingSystem.IsWindows())
        {
            return;
        }

        var handle = TryGetHandle();
        if (handle == IntPtr.Zero)
        {
            return;
        }

        // Any on-screen secret (seed phrase or Monero spend key) blocks screen capture.
        var secretVisible = _observed.IsBackupStage
            || _observed.IsSettingsPhraseVisible
            || _observed.IsMoneroKeysVisible;
        SetWindowDisplayAffinity(handle, secretVisible ? WdaExcludeFromCapture : WdaNone);
    }

    private IntPtr TryGetHandle()
    {
        try
        {
            return TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    // --- Parallax hero: the backdrop drifts a few px opposite the cursor, easing via the transform's
    // own transitions, and settles back when the pointer leaves. ---
    private Avalonia.Media.TranslateTransform? _heroShift;

    private void OnHeroPointerMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not Control card) return;
        _heroShift ??= this.FindControl<Image>("HeroBg")?.RenderTransform as Avalonia.Media.TranslateTransform;
        if (_heroShift is null) return;
        var p = e.GetPosition(card);
        var nx = (p.X / Math.Max(1, card.Bounds.Width)) - 0.5;
        var ny = (p.Y / Math.Max(1, card.Bounds.Height)) - 0.5;
        _heroShift.X = -nx * 14;
        _heroShift.Y = -ny * 10;
    }

    private void OnHeroPointerExited(object? sender, PointerEventArgs e)
    {
        if (_heroShift is null) return;
        _heroShift.X = 0;
        _heroShift.Y = 0;
    }


    private void OnUserActivity(object? sender, EventArgs eventArgs) => ResetAutoLock();

    private void ResetAutoLock()
    {
        _autoLockTimer.Stop();
        // 0 = the user disabled auto-lock; leave the timer stopped so the vault never locks on idle.
        var minutes = (DataContext as MainViewModel)?.AutoLockMinutes ?? 5;
        if (minutes <= 0) return;
        _autoLockTimer.Interval = TimeSpan.FromMinutes(minutes);
        _autoLockTimer.Start();
    }
}
