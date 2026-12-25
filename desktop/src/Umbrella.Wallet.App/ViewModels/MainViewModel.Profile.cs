using Avalonia.Controls;
using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QRCoder;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Amounts;
using Umbrella.Wallet.Core.Seed;
using Umbrella.Wallet.Core.Utxo;
using Umbrella.Wallet.Infrastructure;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>The user's own pictures.</summary>
public partial class MainViewModel
{
    // --- Profile customisation: the user's own avatar, banner and sidebar background. Each is a
    // file they pick; we copy it into the data folder so it survives and never has to be bundled. ---
    [ObservableProperty] private Bitmap? _avatarImage;
    [ObservableProperty] private Bitmap? _bannerImage;
    [ObservableProperty] private Bitmap? _sidebarBgImage;
    [ObservableProperty] private Bitmap? _lockBgImage;

    public bool HasAvatar => AvatarImage is not null;
    public bool HasBanner => BannerImage is not null;
    public bool HasSidebarBg => SidebarBgImage is not null;

    /// <summary>The user picked a custom lock-screen background.</summary>
    public bool HasLockBg => LockBgImage is not null;
    /// <summary>Lock screen shows no background at all (flat) — user chose to remove it.</summary>
    public bool LockScreenPlain
    {
        get => _uiSettings.LockScreenPlain;
        set
        {
            if (_uiSettings.LockScreenPlain == value) return;
            _uiSettings.LockScreenPlain = value;
            _uiSettings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowDefaultLockBg));
            OnPropertyChanged(nameof(ShowCustomLockBg));
        }
    }
    /// <summary>Show the bundled default lock backdrop: locked, not plain, and no custom image set.</summary>
    public bool ShowDefaultLockBg => IsUnlockStage && !LockScreenPlain && !HasLockBg;
    /// <summary>Show the user's custom lock backdrop: locked, not plain, custom image present.</summary>
    public bool ShowCustomLockBg => IsUnlockStage && !LockScreenPlain && HasLockBg;

    partial void OnAvatarImageChanged(Bitmap? value) => OnPropertyChanged(nameof(HasAvatar));
    partial void OnBannerImageChanged(Bitmap? value) => OnPropertyChanged(nameof(HasBanner));
    partial void OnSidebarBgImageChanged(Bitmap? value) => OnPropertyChanged(nameof(HasSidebarBg));
    partial void OnLockBgImageChanged(Bitmap? value)
    {
        OnPropertyChanged(nameof(HasLockBg));
        OnPropertyChanged(nameof(ShowDefaultLockBg));
        OnPropertyChanged(nameof(ShowCustomLockBg));
    }

    private static string ProfileDir => System.IO.Path.Combine(AppPaths.DataRoot, "profile");

    private static Bitmap? LoadBitmap(string path)
    {
        try { return string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path) ? null : new Bitmap(path); }
        catch { return null; }
    }

    public void LoadProfileImages()
    {
        AvatarImage = LoadBitmap(_uiSettings.AvatarPath);
        BannerImage = LoadBitmap(_uiSettings.BannerPath);
        SidebarBgImage = LoadBitmap(_uiSettings.SidebarBackgroundPath);
        LockBgImage = LoadBitmap(_uiSettings.LockBackgroundPath);
    }

    private async Task PickProfileImageAsync(string name, Action<string> setPath)
    {
        if (PickImageAsync is null) return;
        var src = await PickImageAsync();
        if (string.IsNullOrWhiteSpace(src) || !System.IO.File.Exists(src)) return;
        try
        {
            System.IO.Directory.CreateDirectory(ProfileDir);
            var dest = System.IO.Path.Combine(ProfileDir, name + System.IO.Path.GetExtension(src));
            System.IO.File.Copy(src, dest, overwrite: true);
            setPath(dest);
            _uiSettings.Save();
            LoadProfileImages();
            StatusMessage = Loc.Instance["status.profileImageUpdated"];
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Loc.Instance["status.imageFailed"], ex.Message);
        }
    }

    [RelayCommand] private Task PickAvatar() => PickProfileImageAsync("avatar", p => _uiSettings.AvatarPath = p);
    [RelayCommand] private Task PickBanner() => PickProfileImageAsync("banner", p => _uiSettings.BannerPath = p);
    [RelayCommand] private Task PickSidebarBg() => PickProfileImageAsync("sidebar", p => _uiSettings.SidebarBackgroundPath = p);
    [RelayCommand] private Task PickLockBg() => PickProfileImageAsync("lockbg", p => _uiSettings.LockBackgroundPath = p);

    /// <summary>Revert the lock screen to the bundled default background.</summary>
    [RelayCommand]
    private void ClearLockBg()
    {
        _uiSettings.LockBackgroundPath = "";
        _uiSettings.Save();
        LockBgImage = null;
        LoadProfileImages();
    }

    [RelayCommand]
    private void ClearProfileImages()
    {
        _uiSettings.AvatarPath = _uiSettings.BannerPath = _uiSettings.SidebarBackgroundPath = "";
        _uiSettings.Save();
        LoadProfileImages();
    }
}
