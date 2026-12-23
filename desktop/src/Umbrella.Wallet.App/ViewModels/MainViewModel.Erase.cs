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

/// <summary>Clearing history, disconnecting, and erasing this device.</summary>
public partial class MainViewModel
{
    /// <summary>
    /// Destroys the local vault. Requires typing DELETE, because without the seed backup this
    /// is unrecoverable — there is no server-side copy by design.
    /// </summary>
    /// <summary>The word the user types to confirm deletion, in their language (also accepts the
    /// English DELETE), so a Ukrainian/Russian user isn't blocked by an English-only keyword.</summary>
    public string DeleteKeyword => Loc.Instance.CurrentCode switch
    {
        "uk" => "ВИДАЛИТИ",
        "ru" => "УДАЛИТЬ",
        _ => "DELETE",
    };

    /// <summary>Danger zone: wipe the local activity / transaction history (keeps the wallet + funds).</summary>
    [RelayCommand]
    private void ClearHistory()
    {
        Activity.Clear();
        RecentActivity.Clear();
        _history = new OnChainHistoryClient();
        _onChainRows.Clear();       // fetched chain history too — it re-pulls on the next Refresh
        _activityStore.Clear();
        _swapStore.Clear();
        _historyStore.Clear();      // and what every wallet had read and kept
        LastHistorySync = "—";
        RebuildActivityAssets();
        RebuildFilteredActivity();
        RebuildTransactions();
        OnPropertyChanged(nameof(HasActivity));
        StatusMessage = Loc.Instance["status.historyCleared"];
    }

    /// <summary>Danger zone: remove every linked watch-only address and connected exchange (keeps the vault).</summary>
    [RelayCommand]
    private async Task DisconnectAllAsync()
    {
        var count = WatchAddresses.Count + Exchanges.Count;
        WatchAddresses.Clear();
        await SaveWatchAddressesAsync();
        Exchanges.Clear();
        if (_unlockedMnemonic is not null) await _exchangeStore.SaveAsync(Exchanges, _unlockedMnemonic);
        StatusMessage = string.Format(Loc.Instance["status.disconnected"], count);
        if (IsUnlocked) await RefreshLiveDataAsync();
    }

    [RelayCommand]
    private void DeleteVault()
    {
        var typed = DeleteConfirmation.Trim();
        if (!typed.Equals(DeleteKeyword, StringComparison.OrdinalIgnoreCase) &&
            !typed.Equals("DELETE", StringComparison.OrdinalIgnoreCase))
        {
            Fail($"Type {DeleteKeyword} to confirm — the seed is not recoverable without your backup.");
            return;
        }

        try
        {
            var result = WipeThisDevice();
            StatusMessage = result.Failed.Count == 0
                ? $"Wallet and all data erased — {result.Removed} item(s) removed. Restore from your 24-word phrase."
                : $"Erased {result.Removed} item(s); {result.Failed.Count} were in use. Close the wallet and delete the data folder to finish.";
        }
        catch (Exception ex)
        {
            Fail($"Could not delete the wallet: {ex.Message}");
        }
    }

    /// <summary>
    /// Erases every wallet on this device and comes back as a fresh install: the shared end of "Delete
    /// everything" and of the panic password. Wipes the folder the wallets actually live in.
    /// </summary>
    private DataWiper.WipeResult WipeThisDevice()
    {
        LockVault();
        ShutdownMonero(); // release the Monero wallet-dir so it can be removed
        var result = DataWiper.WipeAll(_registry.DataDirectory);
        Panic.EnsureExists();        // part of every install, set or not — now noise again
        _uiSettings.ForgetWallet();  // or the next save writes the wallet's name back
        LoadPriceAlerts();

        // Every vault file (Main + additional) was just erased — rebuild the registry from the now
        // empty state and reset the add-wallet flags so onboarding starts clean.
        IsAddingWallet = false;
        _pendingNewWalletId = null;
        _registry.ReloadFromDisk();
        _vault = BuildActiveVault();
        RefreshWalletList();

        HasVault = false;
        SetupStage = "Welcome";              // a fresh start, not an empty portfolio
        ActiveSection = "Portfolio";
        DeleteConfirmation = string.Empty;
        // The profile images were just deleted — drop them from memory so nothing points at them.
        AvatarImage = BannerImage = SidebarBgImage = LockBgImage = null;
        OnPropertyChanged(nameof(WalletName));
        OnPropertyChanged(nameof(WalletTitle));
        OnPropertyChanged(nameof(HasWalletName));
        return result;
    }
}
