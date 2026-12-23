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

/// <summary>Making, checking and restoring a backup file.</summary>
public partial class MainViewModel
{
    // --- Backup / restore ---------------------------------------------------
    [ObservableProperty] private string _backupStatus = string.Empty;
    [ObservableProperty] private string _backupError = string.Empty;

    // Password typed to verify a backup can actually be decrypted. Held only for the check, then cleared.
    [ObservableProperty] private string _backupVerifyPassword = string.Empty;

    /// <summary>Set by the view so the view-model can raise a file dialog without knowing about windows.
    /// Args: suggested file name, save (true) vs open (false), and a kind ("json" backup, "csv" history)
    /// so the dialog offers the right extension/filter. Returns the chosen local path, or null.</summary>
    public Func<string, bool, string, Task<string?>>? PickFileAsync { get; set; }

    /// <summary>Raised by the view to pick an image file (avatar/banner/background) to open.</summary>
    public Func<Task<string?>>? PickImageAsync { get; set; }

    /// <summary>Called after a picked save file has been written. Where the system gave a document
    /// rather than a path (Android), this is what puts the bytes into it.</summary>
    public Func<string, Task>? FinishSaveAsync { get; set; }

    /// <summary>
    /// Proves a chosen backup file is genuinely restorable — it decrypts with the given password and
    /// holds a valid recovery phrase — without ever revealing the seed. A backup you cannot restore is
    /// worthless, so this lets the user confirm it BEFORE they rely on it.
    /// </summary>
    [RelayCommand]
    private async Task VerifyBackupAsync()
    {
        BackupStatus = BackupError = string.Empty;
        if (PickFileAsync is null) return;

        var pw = BackupVerifyPassword ?? string.Empty;
        if (pw.Length == 0) { BackupError = Loc.Instance["backup.errPassword"]; return; }

        var path = await PickFileAsync(string.Empty, false, "json");
        if (string.IsNullOrWhiteSpace(path)) return;

        var result = await VaultBackup.VerifyAsync(path, pw);
        PlatformFiles.DiscardCopy(path);   // a phone hands over a copy; it is not kept
        BackupVerifyPassword = string.Empty; // don't keep the password around after the check

        if (!result.Ok) { BackupError = BackupMessage(result); return; }

        var extras = new List<string>();
        if (result.ExportedUtc is { } dt)
            extras.Add(string.Format(Loc.Instance["backup.made"], dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")));
        if (result.HasWatchAddresses) extras.Add(Loc.Instance["backup.hasWatch"]);
        if (result.HasExchanges) extras.Add(Loc.Instance["backup.hasKeys"]);
        if (result.OtherWallets > 0) extras.Add(string.Format(Loc.Instance["backup.moreWallets"], result.OtherWallets));
        var verdict = BackupMessage(result);
        BackupStatus = extras.Count > 0 ? $"{verdict} · {string.Join(" · ", extras)}" : verdict;
    }

    /// <summary>
    /// The backup verdict in the user’s language. The infrastructure layer reports *why* as an enum;
    /// only the UI knows about languages, so the mapping lives here. An unrecognised reason falls back
    /// to the layer’s own sentence rather than showing nothing (roadmap §8.2).
    /// </summary>
    private static string BackupMessage(VaultBackupVerification result) => result.Reason switch
    {
        VaultBackupReason.Verified => Loc.Instance["backup.verified"],
        VaultBackupReason.FileMissing => Loc.Instance["backup.fileMissing"],
        VaultBackupReason.NotABackup => Loc.Instance["backup.notABackup"],
        VaultBackupReason.NoVault => Loc.Instance["backup.noVault"],
        VaultBackupReason.WrongPassword => Loc.Instance["backup.wrongPassword"],
        VaultBackupReason.DamagedPhrase => Loc.Instance["backup.damagedPhrase"],
        VaultBackupReason.CorruptVault => Loc.Instance["backup.corruptVault"],
        _ => result.Message,
    };

    [RelayCommand]
    private async Task ExportBackupAsync()
    {
        BackupStatus = BackupError = string.Empty;
        if (PickFileAsync is null) return;

        var path = await PickFileAsync(VaultBackup.SuggestedFileName(), true, "json");
        if (string.IsNullOrWhiteSpace(path)) return;

        var (ok, message) = await VaultBackup.ExportAsync(path, registry: _registry);
        if (ok && FinishSaveAsync is not null)
        {
            try { await FinishSaveAsync(path); }
            catch (Exception ex) { (ok, message) = (false, ex.Message); }   // never "saved" when it was not
        }
        if (ok) BackupStatus = message; else BackupError = message;
    }

    [RelayCommand]
    private async Task RestoreBackupAsync()
    {
        BackupStatus = BackupError = string.Empty;
        if (PickFileAsync is null) return;

        var path = await PickFileAsync(string.Empty, false, "json");
        if (string.IsNullOrWhiteSpace(path)) return;

        var (ok, message) = await VaultBackup.RestoreAsync(path, registry: _registry);
        PlatformFiles.DiscardCopy(path);
        if (!ok) { BackupError = message; return; }

        // The vault on disk changed underneath us, so drop the unlocked session rather than
        // leaving the UI showing the previous wallet's accounts.
        LockVault();
        _vault = BuildActiveVault();   // the main wallet, whose password the message asks for
        HasVault = _vault.Exists;
        RefreshWalletList();
        OnPropertyChanged(nameof(ActiveWalletLabel));
        BackupStatus = message;
    }
}
