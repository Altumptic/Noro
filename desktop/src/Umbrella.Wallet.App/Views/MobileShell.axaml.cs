using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Umbrella.Wallet.App.ViewModels;

namespace Umbrella.Wallet.App.Views;

/// <summary>
/// The Android app's single view. The phone's back gesture closes a sheet or returns home, and every
/// section opens at its top.
/// </summary>
public partial class MobileShell : UserControl
{
    /// <summary>
    /// Raised with true while a seed phrase or a Monero key is on screen, and false when it goes. The
    /// Android activity turns it into FLAG_SECURE - no screenshot, no screen recording, a blank thumbnail
    /// in the recent apps - as the desktop blocks capture of the same screens.
    /// </summary>
    public static event Action<bool>? SecretOnScreenChanged;

    /// <summary>Whether a secret is on screen now, for a listener that subscribes late.</summary>
    public static bool IsSecretOnScreen { get; private set; }

    private MainViewModel? _observed;
    private TopLevel? _topLevel;

    /// <summary>Locks after the idle time chosen in Settings, as the desktop window does. Time spent in
    /// the background is handled by <see cref="MainViewModel.OnAppForegrounded"/>.</summary>
    private readonly DispatcherTimer _autoLock = new();

    public MobileShell()
    {
        InitializeComponent();
        // As the desktop window does: without it the pages laid out for the 1240-pixel default.
        SizeChanged += (_, e) =>
        {
            if (DataContext is MainViewModel vm) vm.WindowWidth = e.NewSize.Width;
        };
        _autoLock.Tick += (_, _) =>
        {
            _autoLock.Stop();
            if (_observed is { IsUnlocked: true } vm) vm.LockVault();
        };
        // Tunnelling, so a touch counts even when the control under it keeps the event to itself.
        AddHandler(PointerPressedEvent, (_, _) => RestartAutoLock(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, _) => RestartAutoLock(), RoutingStrategies.Tunnel, handledEventsToo: true);
        DataContextChanged += (_, _) =>
        {
            if (_observed is not null) _observed.PropertyChanged -= OnViewModelPropertyChanged;
            _observed = DataContext as MainViewModel;
            if (_observed is not null)
            {
                _observed.PropertyChanged += OnViewModelPropertyChanged;
                PlatformFiles.Wire(_observed, () => TopLevel.GetTopLevel(this));
            }
            ReportSecret();
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null) _topLevel.BackRequested += OnBackRequested;
        RestartAutoLock();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null) _topLevel.BackRequested -= OnBackRequested;
        _topLevel = null;
        _autoLock.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnBackRequested(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        // Handled means "stay in the app"; at home the gesture leaves it, as a phone expects.
        if (_observed?.GoBack() == true) e.Handled = true;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.ActiveSection)) MobileScroll.Offset = default;
        if (e.PropertyName is nameof(MainViewModel.WalletSwitches) && _observed?.AnimationsEnabled == true)
        {
            SwitchFade.Run(MobileScroll.Content);
        }
        if (e.PropertyName is nameof(MainViewModel.IsUnlocked) or nameof(MainViewModel.AutoLockMinutes)) RestartAutoLock();
        if (e.PropertyName is nameof(MainViewModel.IsBackupStage)
            or nameof(MainViewModel.IsSettingsPhraseVisible)
            or nameof(MainViewModel.IsMoneroKeysVisible)
            or nameof(MainViewModel.IsUnlocked)
            or nameof(MainViewModel.ProtectPhoneScreen))
        {
            ReportSecret();
        }
    }

    private void RestartAutoLock()
    {
        _autoLock.Stop();
        // 0 = the user switched auto-lock off.
        if (_observed is not { IsUnlocked: true, AutoLockMinutes: > 0 and var minutes }) return;
        _autoLock.Interval = TimeSpan.FromMinutes(minutes);
        _autoLock.Start();
    }

    private void ReportSecret()
    {
        // A secret always; the open wallet too, unless the user switched that off.
        var shown = _observed is { } vm && (vm.IsBackupStage || vm.IsSettingsPhraseVisible || vm.IsMoneroKeysVisible
                                            || (vm.IsUnlocked && vm.ProtectPhoneScreen));
        if (shown == IsSecretOnScreen) return;
        IsSecretOnScreen = shown;
        SecretOnScreenChanged?.Invoke(shown);
    }
}
