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

/// <summary>Several wallets: switching, adding, renaming, removing and restoring.</summary>
public partial class MainViewModel
{
    // --- Multi-wallet: switcher, add, rename, remove -------------------------

    /// <summary>The vault of the currently-active wallet (or the first-run legacy location).</summary>
    private EncryptedFileSeedVault BuildActiveVault()
    {
        var active = _registry.Active;
        var path = active is not null ? _registry.VaultPathFor(active) : _registry.FirstWalletVaultPath;
        return new EncryptedFileSeedVault(path);
    }

    /// <summary>Startup self-heal: if the active wallet's vault is missing (e.g. an add-wallet was
    /// interrupted before its seed was written — the state that stranded the onboarding), switch to a
    /// wallet that actually has a vault, and drop any leftover managed wallets with no vault so the
    /// switcher stays clean. Only ever changes which wallet is selected; never touches a seed.</summary>
    private void SelfHealWallets()
    {
        try
        {
            if (!_vault.Exists)
            {
                var existing = _registry.Wallets
                    .FirstOrDefault(w => System.IO.File.Exists(_registry.VaultPathFor(w)));
                if (existing is not null)
                {
                    _registry.SetActive(existing.Id);
                    _vault = BuildActiveVault();
                }
            }

            foreach (var w in _registry.Wallets
                         .Where(w => !w.IsLegacy
                                     && w.Id != _registry.Active?.Id
                                     && !System.IO.File.Exists(_registry.VaultPathFor(w)))
                         .ToList())
            {
                try { _registry.Remove(w.Id); } catch { /* leftover entry is harmless */ }
            }
        }
        catch { /* self-heal is best-effort and must never block startup */ }
    }

    private void RefreshWalletList()
    {
        Wallets.Clear();
        var activeId = _registry.Active?.Id;
        double sum = 0;
        foreach (var w in _registry.Wallets)
        {
            string? total = null;
            if (ShowAllWalletTotals)
            {
                // A wallet not read yet says so ("—") instead of claiming $0.
                var usd = WalletTotalUsd(w.Id, w.Id == activeId);
                sum += usd ?? 0;
                total = usd is { } known ? Fx.Money(known) : "—";
            }
            var armed = _removeArmedId == w.Id && DateTimeOffset.UtcNow - _removeArmedAt < RemoveConfirmWindow;
            Wallets.Add(new WalletListItemViewModel(w.Id, WalletDisplayName(w.Label), w.Id == activeId, w.IsLegacy, w.Color, total, armed));
        }
        RefreshRemovedWallets();
        AllWalletsTotalLabel = ShowAllWalletTotals ? string.Format(Loc.Instance["wallets.allTotal"], Fx.Money(sum)) : string.Empty;
        OnPropertyChanged(nameof(ActiveWalletLabel));
        OnPropertyChanged(nameof(SendBalancesFromLabel));
        OnPropertyChanged(nameof(HasMultipleWallets));
        RebuildWalletCoinToggles();
    }

    /// <summary>Coins the active wallet is set to accept — a checkbox row in Settings → Wallets.
    /// Empty selection means "all coins".</summary>
    public ObservableCollection<CoinToggle> WalletCoinToggles { get; } = [];

    /// <summary>Whether a coin is shown for the active wallet (all coins when no restriction is set).</summary>
    private bool IsWalletCoinEnabled(string symbol)
    {
        var coins = _registry.Active?.Coins;
        return coins is null || coins.Count == 0
            || coins.Contains(symbol, StringComparer.OrdinalIgnoreCase);
    }

    private void RebuildWalletCoinToggles()
    {
        WalletCoinToggles.Clear();
        var coins = _registry.Active?.Coins;
        var restricted = coins is { Count: > 0 };
        foreach (var chain in ChainCatalog.All)
        {
            var on = !restricted || coins!.Contains(chain.Symbol, StringComparer.OrdinalIgnoreCase);
            WalletCoinToggles.Add(new CoinToggle(chain.Symbol, chain.Name, on));
        }
        OnPropertyChanged(nameof(WalletCoinsAllLabel));
    }

    /// <summary>Summary line: "All coins" or "N coins".</summary>
    public string WalletCoinsAllLabel
    {
        get
        {
            var coins = _registry.Active?.Coins;
            return coins is { Count: > 0 }
                ? $"{coins.Count}"
                : Loc.Instance["settings.walletCoinsAll"];
        }
    }

    /// <summary>Toggle a coin for the active wallet, persist, and re-derive so the change is immediate.</summary>
    [RelayCommand]
    private void ToggleWalletCoin(string? symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol)) return;
        var active = _registry.Active;
        if (active is null || string.IsNullOrEmpty(_unlockedMnemonic)) return;

        // Start from the current effective set (all coins if unrestricted), then flip this one.
        var set = new HashSet<string>(
            (active.Coins is { Count: > 0 } c ? c : ChainCatalog.All.Select(x => x.Symbol)),
            StringComparer.OrdinalIgnoreCase);
        if (!set.Remove(symbol)) set.Add(symbol);

        // Never allow an empty wallet: an empty selection means "all coins".
        var full = ChainCatalog.All.Select(x => x.Symbol).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<string>? value = set.Count == 0 || set.SetEquals(full) ? null : set.ToList();

        _registry.SetCoins(active.Id, value);
        DeriveAccounts(_unlockedMnemonic!);   // re-derive so hidden coins disappear immediately
        RebuildWalletCoinToggles();
        if (IsUnlocked) PushActivity("Settings", "Wallet coins", active.Label, symbol, "now");
    }

    /// <summary>Colour-tag the active wallet (pass "clear" to remove the tag). Persisted.</summary>
    [RelayCommand]
    private void SetWalletColor(string? color)
    {
        var active = _registry.Active;
        if (active is null) return;
        var value = string.Equals(color, "clear", StringComparison.OrdinalIgnoreCase) ? null : color;
        _registry.SetColor(active.Id, value);
        RefreshWalletList();
        if (IsUnlocked) PushActivity("Settings", "Wallet colour", active.Label, value ?? "cleared", "now");
    }

    /// <summary>Switch to another wallet. With one common password, the target is unlocked seamlessly;
    /// if it happens to use a different password, we fall back to the unlock screen.</summary>
    /// <remarks>Concurrent executions allowed: the toolkit otherwise disables the command — every
    /// Switch button in the app — until the method returns, and the method ends with the new wallet's
    /// balance refresh, which over Tor can take a minute. The user could switch once and then not again.
    /// <see cref="_switchingWallet"/> still refuses a second switch while a vault is being opened.</remarks>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SwitchWalletAsync(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id == _registry.Active?.Id || _switchingWallet) return;

        // Never away from the recovery-phrase backup: switching locks this wallet, which would clear the
        // phrase and the "I've written it down" gate with it, before it was ever confirmed.
        if (PendingPhraseBackup) return;

        bool opened;
        _switchingWallet = true;
        try
        {
            opened = await SwitchWalletCoreAsync(id);
        }
        finally
        {
            // Released as soon as the vault question is settled — not after the balance refresh below,
            // which can take many seconds and would silently swallow the user's next choice.
            _switchingWallet = false;
        }

        if (opened)
        {
            _ = RefreshOtherWalletTotalsAsync();
            await RefreshLiveDataAsync();
        }
    }

    /// <summary>True while a switch is opening the next vault: a second click (or Ctrl+Shift+W held
    /// down) must not start another key derivation on top of the first.</summary>
    private bool _switchingWallet;

    /// <summary>Counts locks. A switch notes it before the key derivation and gives up if it moved: a
    /// lock (Ctrl+L, auto-lock, lock-on-minimise) during "Opening…" must stay a lock, not be undone by
    /// the unlock finishing a moment later.</summary>
    private int _lockEpoch;

    /// <summary>
    /// Ctrl+Shift+W: the next wallet in the list, wrapping round. The quickest way between two wallets
    /// someone uses side by side.
    /// </summary>
    [RelayCommand]
    private async Task SwitchToNextWalletAsync()
    {
        if (!IsWorkspace) return;
        var wallets = _registry.Wallets.ToList();
        if (wallets.Count < 2) return;
        var at = wallets.FindIndex(w => w.Id == _registry.Active?.Id);
        await SwitchWalletAsync(wallets[(at + 1) % wallets.Count].Id);
    }

    /// <returns>True when the target wallet ended up open, so its balances should be read.</returns>
    private async Task<bool> SwitchWalletCoreAsync(string id)
    {
        var pw = _sessionPassword;               // capture before LockVault wipes it
        var target = _registry.Wallets.FirstOrDefault(w => w.Id == id);
        if (target is null) return false;
        var targetVault = new EncryptedFileSeedVault(_registry.VaultPathFor(target));

        // Open the next wallet BEFORE closing this one. The key derivation takes a moment by design;
        // meanwhile the current screen stays up with a notice, instead of dropping to the lock screen
        // and leaving the user to wonder whether the click did anything.
        string? mnemonic = null;
        var epoch = _lockEpoch;
        if (targetVault.Exists && !string.IsNullOrEmpty(pw))
        {
            ShowToast(string.Format(Loc.Instance["status.openingWallet"], WalletDisplayName(target.Label)), isError: false);
            try
            {
                mnemonic = await targetVault.UnlockAsync(pw);
            }
            catch
            {
                // This wallet uses a different password — ask for it below.
            }
        }

        // Locked while the vault was being opened: the lock wins. Nothing is switched and nothing is
        // left unlocked; the user unlocks again, from the wallet they were in.
        if (_lockEpoch != epoch) return false;

        _registry.SetActive(id);
        var keyFile = Umbrella.Wallet.Infrastructure.KeyFileFactor.Current();
        LockVault();
        Umbrella.Wallet.Infrastructure.KeyFileFactor.Use(keyFile);   // switching wallets is not locking the app
        _vault = targetVault;
        HasVault = _vault.Exists;
        RefreshWalletList();

        // Seamless switch when the common password matches (the normal case).
        if (mnemonic is not null)
        {
            SetSessionPassword(pw!);
            SetUnlocked(mnemonic);
            ActiveSection = "Portfolio";
            StatusMessage = string.Format(Loc.Instance["status.switchedTo"], ActiveWalletLabel);
            ShowToast(StatusMessage, isError: false);
            return true;
        }

        SetupStage = HasVault ? SetupStage : "Welcome";
        StatusMessage = HasVault
            ? $"Switched to “{ActiveWalletLabel}” · enter its password"
            : $"“{ActiveWalletLabel}” · create or import to set it up";
        return false;
    }

    /// <summary>Begin adding a new, independent wallet: registers it, makes it active, locks the current
    /// wallet and drops into the create/import onboarding for the empty vault.</summary>
    [RelayCommand]
    private void BeginAddWallet()
    {
        var label = string.IsNullOrWhiteSpace(NewWalletLabel) ? $"Wallet {_registry.Wallets.Count + 1}" : NewWalletLabel.Trim();
        var pw = _sessionPassword;             // capture the app password before LockVault wipes it
        _previousActiveWalletId = _registry.Active?.Id;
        var entry = _registry.Add(label);
        _pendingNewWalletId = entry.Id;
        _registry.SetActive(entry.Id);
        var keyFile = Umbrella.Wallet.Infrastructure.KeyFileFactor.Current();
        LockVault();                       // clears the seed + session password of the current wallet…
        SetSessionPassword(pw);            // …but keep the app password so the new wallet reuses it
        Umbrella.Wallet.Infrastructure.KeyFileFactor.Use(keyFile);   // …and the key file with it
        IsAddingWallet = true;
        _vault = BuildActiveVault();       // points at the new (not-yet-created) vault → HasVault=false
        HasVault = false;
        NewWalletLabel = string.Empty;
        SetupStage = "Welcome";
        RefreshWalletList();
        StatusMessage = string.Format(Loc.Instance["status.newWallet"], label);
    }

    /// <summary>Abort an in-progress add-wallet: de-registers the pending wallet and returns to the
    /// previous one's unlock screen.</summary>
    [RelayCommand]
    private async Task CancelAddWalletAsync()
    {
        if (!IsAddingWallet) return;
        var pw = _sessionPassword;
        if (_previousActiveWalletId is not null) _registry.SetActive(_previousActiveWalletId);
        if (_pendingNewWalletId is not null)
        {
            try { _registry.Remove(_pendingNewWalletId); } catch { /* it may never have been created */ }
        }
        IsAddingWallet = false;
        _pendingNewWalletId = null;
        _vault = BuildActiveVault();
        HasVault = _vault.Exists;
        RefreshWalletList();

        // Slip straight back into the previous wallet if the app password still opens it.
        if (HasVault && !string.IsNullOrEmpty(pw))
        {
            try
            {
                var mnemonic = await _vault.UnlockAsync(pw);
                SetSessionPassword(pw);
                SetUnlocked(mnemonic);
                ActiveSection = "Portfolio";
                StatusMessage = string.Format(Loc.Instance["status.backTo"], ActiveWalletLabel);
                await RefreshLiveDataAsync();
                return;
            }
            catch { /* fall back to the unlock screen */ }
        }

        StatusMessage = string.Format(Loc.Instance["status.backTo"], ActiveWalletLabel);
    }

    [RelayCommand]
    private void RenameActiveWallet()
    {
        var active = _registry.Active;
        if (active is null || string.IsNullOrWhiteSpace(RenameWalletLabel)) return;
        _registry.Rename(active.Id, RenameWalletLabel.Trim());
        RenameWalletLabel = string.Empty;
        RefreshWalletList();
        StatusMessage = string.Format(Loc.Instance["status.renamedTo"], ActiveWalletLabel);
    }

    /// <summary>
    /// Takes another (non-active) wallet out of the list — in two presses: the first turns the button
    /// into "Confirm removal" for a few seconds, the second removes. Nothing is deleted: the registry moves
    /// the wallet's encrypted vault to "Removed wallets", from where it can be restored. One click used to
    /// erase a wallet's vault for good.
    /// </summary>
    [RelayCommand]
    private void RemoveWallet(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var label = _registry.Wallets.FirstOrDefault(w => w.Id == id)?.Label ?? id;

        if (_removeArmedId != id || DateTimeOffset.UtcNow - _removeArmedAt >= RemoveConfirmWindow)
        {
            _removeArmedId = id;
            _removeArmedAt = DateTimeOffset.UtcNow;
            RefreshWalletList();
            ShowToast(string.Format(Loc.Instance["status.walletRemoveArm"], WalletDisplayName(label)), isError: false);
            // The button goes back to "Remove" by itself when the window closes.
            _ = Task.Delay(RemoveConfirmWindow).ContinueWith(_ =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (_removeArmedId == id) { _removeArmedId = null; RefreshWalletList(); }
                }), TaskScheduler.Default);
            return;
        }

        _removeArmedId = null;
        try
        {
            _registry.Remove(id);
            RefreshWalletList();
            StatusMessage = string.Format(Loc.Instance["status.walletRemoved"], WalletDisplayName(label));
            ShowToast(StatusMessage, isError: false);
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    private static readonly TimeSpan RemoveConfirmWindow = TimeSpan.FromSeconds(6);
    private string? _removeArmedId;
    private DateTimeOffset _removeArmedAt;

    /// <summary>Wallets taken out of the list whose vaults are still on this device — restorable.</summary>
    public ObservableCollection<RemovedWalletRow> RemovedWallets { get; } = [];

    public bool HasRemovedWallets => RemovedWallets.Count > 0;

    private void RefreshRemovedWallets()
    {
        RemovedWallets.Clear();
        foreach (var r in _registry.Removed)
            RemovedWallets.Add(new RemovedWalletRow(r.Key, WalletDisplayName(r.Label),
                r.RemovedAt.ToLocalTime().ToString("d MMM yyyy · HH:mm", Fx.Culture)));
        OnPropertyChanged(nameof(HasRemovedWallets));
    }

    /// <summary>Puts a removed wallet back in the list. It opens with its own password, as before.</summary>
    [RelayCommand]
    private void RestoreRemovedWallet(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        try
        {
            var entry = _registry.Restore(key);
            RefreshWalletList();
            if (entry is not null)
            {
                StatusMessage = string.Format(Loc.Instance["status.walletRestored"], WalletDisplayName(entry.Label));
                ShowToast(StatusMessage, isError: false);
            }
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }
}
