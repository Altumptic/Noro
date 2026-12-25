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

/// <summary>Changing the password, and replacing a forgotten one from the phrase.</summary>
public partial class MainViewModel
{
    // --- Change password ----------------------------------------------------
    [ObservableProperty] private string _changePwCurrent = string.Empty;
    [ObservableProperty] private string _changePwNew = string.Empty;
    [ObservableProperty] private string _changePwConfirm = string.Empty;

    /// <summary>Changes the app password by re-encrypting, in place, every wallet that opens with the
    /// current password — so the one common password stays unified. Requires the current password;
    /// wallets on a different password are left untouched.</summary>
    [RelayCommand]
    private async Task ChangePasswordAsync()
    {
        if (ChangePwNew.Length < MinPasswordLength)
        {
            Fail($"New password needs at least {MinPasswordLength} characters."); return;
        }
        if (!string.Equals(ChangePwNew, ChangePwConfirm, StringComparison.Ordinal))
        {
            Fail("The two new passwords do not match."); return;
        }
        if (Panic.Matches(ChangePwNew))
        {
            Fail(Loc.Instance["password.errTaken"]); return;
        }

        await RunBusyAsync(async () =>
        {
            // Taken before the first wallet: a lock in the middle forgets the key file, and the wallets not
            // yet written would be left on the old password or lose their second factor.
            var epoch = _lockEpoch;
            var current = ChangePwCurrent;
            var next = ChangePwNew;
            var keyFile = KeyFileFactor.Current();
            var changed = 0;
            foreach (var w in _registry.Wallets.ToList())
            {
                var path = _registry.VaultPathFor(w);
                if (!System.IO.File.Exists(path)) continue;
                var v = new EncryptedFileSeedVault(path);
                try
                {
                    await v.ChangePasswordAsync(current, next, keyFile);
                    changed++;
                }
                catch { /* this wallet uses a different password — leave it as is */ }
            }

            if (changed == 0)
            {
                Fail("Current password is incorrect."); return;
            }

            // Locked while the vaults were being written: the new password is not kept past that.
            if (epoch != _lockEpoch) return;
            SetSessionPassword(next);
            _vault = BuildActiveVault();
            ChangePwCurrent = ChangePwNew = ChangePwConfirm = string.Empty;
            StatusMessage = changed > 1 ? $"Password changed for {changed} wallets." : "Password changed.";
        });
    }

    // --- Forgot password: restore this wallet from its recovery phrase -------
    [ObservableProperty] private bool _isResettingPassword;

    /// <summary>From the unlock screen: "forgot password" — reveal the phrase + new-password form.</summary>
    [RelayCommand]
    private void BeginPasswordReset()
    {
        ImportPhrase = string.Empty;
        ClearPasswordFields();
        FormError = string.Empty;
        IsResettingPassword = true;
    }

    [RelayCommand]
    private void CancelPasswordReset()
    {
        IsResettingPassword = false;
        ImportPhrase = string.Empty;
        ClearPasswordFields();
    }

    /// <summary>Recovers access without the old password: re-creates the active wallet's vault from the
    /// entered recovery phrase and a new password. The seed is the wallet, so the same phrase restores
    /// the same addresses and funds; a correct phrase is the user's responsibility.</summary>
    [RelayCommand]
    private async Task ResetWithSeedAsync()
    {
        if (!TryNormalizeImport(out var normalized, out var error)) { Fail(error); return; }

        if (!ValidatePasswords()) return;

        await RunBusyAsync(async () =>
        {
            LoadRememberedKeyFile();   // with the stick in, the restored wallet keeps its second factor
            await _vault.CreateAsync(normalized, Password); // overwrite the active vault
            ForgetKeyFileIfUnused();
            SetSessionPassword(Password);
            IsResettingPassword = false;
            SetUnlocked(normalized);
            ImportPhrase = string.Empty;
            ClearPasswordFields();
            ActiveSection = "Portfolio";
            StatusMessage = Loc.Instance["status.walletRestored"];
            await RefreshLiveDataAsync();
        });
    }
}
