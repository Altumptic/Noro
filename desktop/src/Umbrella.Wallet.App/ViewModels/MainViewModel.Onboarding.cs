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

/// <summary>First run: creating and importing a wallet, and checking the written phrase.</summary>
public partial class MainViewModel
{
    // --- Onboarding navigation (full-screen pages) ----------------------------
    [RelayCommand]
    private void GoToCreate()
    {
        ClearPasswordFields();
        SetupStage = "Create";
    }

    [RelayCommand]
    private void GoToImport()
    {
        ClearPasswordFields();
        ImportPhrase = string.Empty;
        SetupStage = "Import";
    }

    [RelayCommand]
    private void GoToWelcome()
    {
        ClearPasswordFields();
        SetupStage = "Welcome";
    }

    [RelayCommand]
    private async Task CreateWalletAsync()
    {
        var pw = ReuseAppPassword ? _sessionPassword! : Password;
        if (!ValidateVaultPassword(pw)) return;
        await RunBusyAsync(async () =>
        {
            var mnemonic = _mnemonics.Generate();
            await _vault.CreateAsync(mnemonic, pw);
            SetSessionPassword(pw);
            HasVault = true;
            FinalizeWalletRegistration();
            SetUnlocked(mnemonic);
            // Gate the workspace behind an explicit "I wrote it down" step so the seed is
            // actually backed up before the user starts using the wallet.
            RecoveryPhrase = mnemonic;
            PendingPhraseBackup = true;
            ClearPasswordFields();
            ActiveSection = "Portfolio";
            StatusMessage = Loc.Instance["status.writeDownWords"];
            await RefreshLiveDataAsync();
        });
    }

    // --- Recovery-phrase backup verification: after showing the words, confirm the user actually wrote
    // them down by asking for three of them back at random positions (fund-safety onboarding). ---
    [ObservableProperty] private bool _phraseVerifyStage;
    [ObservableProperty] private string _verifyWord1 = string.Empty;
    [ObservableProperty] private string _verifyWord2 = string.Empty;
    [ObservableProperty] private string _verifyWord3 = string.Empty;
    [ObservableProperty] private string _verifyLabel1 = string.Empty;
    [ObservableProperty] private string _verifyLabel2 = string.Empty;
    [ObservableProperty] private string _verifyLabel3 = string.Empty;
    [ObservableProperty] private string _verifyError = string.Empty;
    private int[] _verifyPositions = Array.Empty<int>();
    private static readonly Random _verifyRng = new();

    /// <summary>Copies the recovery phrase to the clipboard (auto-cleared like every other copy). The
    /// on-screen note still says an offline paper copy is safest — the clipboard can be read by other apps.</summary>
    [RelayCommand]
    private async Task CopyRecoveryPhrase()
    {
        if (string.IsNullOrWhiteSpace(RecoveryPhrase)) return;
        await CopyTextAsync(RecoveryPhrase);
        ShowToast(Loc.Instance["backup.copied"], isError: false);
    }

    /// <summary>Moves from "here is your phrase" to the three-word confirmation, choosing which words to
    /// ask for at random each time so it can't be passed by rote.</summary>
    [RelayCommand]
    private void BeginPhraseVerify()
    {
        var count = RecoveryPhrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        _verifyPositions = SeedVerification.PickPositions(count, 3, _verifyRng).ToArray();
        var fmt = Loc.Instance["backup.wordN"];
        VerifyLabel1 = _verifyPositions.Length > 0 ? string.Format(fmt, _verifyPositions[0]) : string.Empty;
        VerifyLabel2 = _verifyPositions.Length > 1 ? string.Format(fmt, _verifyPositions[1]) : string.Empty;
        VerifyLabel3 = _verifyPositions.Length > 2 ? string.Format(fmt, _verifyPositions[2]) : string.Empty;
        VerifyWord1 = VerifyWord2 = VerifyWord3 = string.Empty;
        VerifyError = string.Empty;
        PhraseVerifyStage = true;
    }

    /// <summary>Back to reading the phrase (the entered words are dropped).</summary>
    [RelayCommand]
    private void BackToPhrase()
    {
        VerifyError = string.Empty;
        PhraseVerifyStage = false;
    }

    /// <summary>Checks the three typed words; on success finishes the backup and enters the workspace,
    /// otherwise shows a "words don't match" note so the user can look at their backup again.</summary>
    [RelayCommand]
    private void VerifyPhraseBackup()
    {
        var words = new[] { VerifyWord1, VerifyWord2, VerifyWord3 }.Take(_verifyPositions.Length).ToArray();
        if (!SeedVerification.Check(RecoveryPhrase, _verifyPositions, words))
        {
            VerifyError = Loc.Instance["backup.verifyFail"];
            return;
        }
        ConfirmPhraseBackup();
    }

    /// <summary>Leaves the post-create backup page and enters the workspace.</summary>
    [RelayCommand]
    private void ConfirmPhraseBackup()
    {
        RecoveryPhrase = string.Empty;
        PendingPhraseBackup = false;
        PhraseVerifyStage = false;
        VerifyWord1 = VerifyWord2 = VerifyWord3 = string.Empty;
        VerifyError = string.Empty;
        _verifyPositions = Array.Empty<int>();
        StatusMessage = Loc.Instance["status.walletReady"];
    }

    [RelayCommand]
    private async Task ImportWalletAsync()
    {
        // Accept a BIP39 seed (multi-chain), a TON-native mnemonic (Telegram Wallet / Tonkeeper → a
        // TON-only wallet) or Monero's own 25-word seed in any of its languages (→ a Monero-only wallet).
        if (!TryNormalizeImport(out var normalized, out var error))
        {
            Fail(error);
            return;
        }

        ulong? moneroScanFrom = null;
        if (MoneroMnemonic.IsMoneroMnemonic(normalized))
        {
            if (!MoneroRestoreHeight.TryParse(ImportMoneroHeight, DateTimeOffset.UtcNow, out var height))
            {
                Fail(Loc.Instance["import.xmrHeightBad"]);
                return;
            }
            moneroScanFrom = height;
        }

        var pw = ReuseAppPassword ? _sessionPassword! : Password;
        if (!ValidateVaultPassword(pw)) return;

        await RunBusyAsync(async () =>
        {
            await _vault.CreateAsync(normalized, pw);
            SetSessionPassword(pw);
            HasVault = true;
            FinalizeWalletRegistration();
            // Before SetUnlocked: the Monero service reads it when it is first switched on.
            if (moneroScanFrom is not null && _registry.Active is { } imported)
            {
                _registry.SetMoneroScanFrom(imported.Id, moneroScanFrom);
            }
            SetUnlocked(normalized);
            // Imported wallets already have a backup — go straight to the workspace.
            RecoveryPhrase = string.Empty;
            PendingPhraseBackup = false;
            ImportPhrase = string.Empty;
            ImportMoneroHeight = string.Empty;
            ClearPasswordFields();
            ActiveSection = "Portfolio";
            StatusMessage = _isTonWallet
                ? "TON wallet imported · fetching your TON balance"
                : _isMoneroWallet
                    ? Loc.Instance["import.xmrDone"]
                    : "Wallet imported · fetching live balances";
            await RefreshLiveDataAsync();
        });
    }
}
