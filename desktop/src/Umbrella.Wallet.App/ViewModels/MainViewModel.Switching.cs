using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>
/// Moving between wallets. The next one is opened before this one is closed; what the session already worked
/// out (its vaults' keys, the other wallets' balances) crosses the switch, and nothing crosses a lock.
/// </summary>
public partial class MainViewModel
{
    /// <summary>True while a switch is opening the next vault: a second click (or Ctrl+Shift+W held
    /// down) must not start another key derivation on top of the first.</summary>
    private bool _switchingWallet;

    /// <summary>Counts locks. A switch notes it before the key derivation and gives up if it moved: a
    /// lock (Ctrl+L, auto-lock, lock-on-minimise) during "Opening…" must stay a lock, not be undone by
    /// the unlock finishing a moment later.</summary>
    private int _lockEpoch;

    /// <summary>"Opening “Savings”…" while a switch is at work, empty otherwise.</summary>
    [ObservableProperty] private string _switchingNotice = string.Empty;

    public bool IsSwitchingWallet => SwitchingNotice.Length > 0;

    partial void OnSwitchingNoticeChanged(string value) => OnPropertyChanged(nameof(IsSwitchingWallet));

    /// <summary>Counts switches that opened a wallet: the views fade the new one in.</summary>
    [ObservableProperty] private int _walletSwitches;

    // --- the vault keys this session has already derived --------------------------------------------

    private SessionVaultKeys? _vaultKeys;

    /// <summary>The keys for the session's password, started on first use; null with no password held.</summary>
    private SessionVaultKeys? SessionKeys() =>
        _sessionPassword is { Length: > 0 } password
            ? _vaultKeys ??= new SessionVaultKeys(password, KeyFileFactor.Current())
            : null;

    private void ForgetVaultKeys()
    {
        _vaultKeys?.Dispose();
        _vaultKeys = null;
    }

    // --- switching -------------------------------------------------------------------------------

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

        // Nor in the middle of writing the vaults or of sending: the switch locks this wallet under them.
        if (_rewritingVaults || IsSendingNow)
        {
            ShowToast(Loc.Instance["wallets.busy"], isError: true);
            return;
        }

        bool opened;
        _switchingWallet = true;
        try
        {
            IsWalletSheetOpen = false;   // the phone's sheet: the choice is made
            opened = await SwitchWalletCoreAsync(id);
        }
        finally
        {
            // Released as soon as the vault question is settled — not after the balance refresh below,
            // which can take many seconds and would silently swallow the user's next choice.
            _switchingWallet = false;
            SwitchingNotice = string.Empty;
        }

        if (opened)
        {
            _ = RefreshOtherWalletTotalsAsync();
            await RefreshLiveDataAsync();
        }
    }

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
            SwitchingNotice = string.Format(Loc.Instance["status.openingWallet"], WalletDisplayName(target.Label));
            ShowToast(SwitchingNotice, isError: false);
            try
            {
                // A vault this session has already opened costs no second derivation.
                mnemonic = SessionKeys() is { } keys
                    ? await targetVault.UnlockWithSessionKeysAsync(pw, keys)
                    : await targetVault.UnlockAsync(pw);
            }
            catch
            {
                // This wallet uses a different password — ask for it below.
            }
        }

        // Locked while the vault was being opened: the lock wins. Nothing is switched and nothing is
        // left unlocked; the user unlocks again, from the wallet they were in.
        if (_lockEpoch != epoch) return false;

        var carried = TotalsToCarry();
        var keysKept = _vaultKeys;
        _vaultKeys = null;   // past this switch's own lock, never past the user's
        _registry.SetActive(id);
        var keyFile = KeyFileFactor.Current();
        LockVault();
        KeyFileFactor.Use(keyFile);   // switching wallets is not locking the app
        _vault = targetVault;
        HasVault = _vault.Exists;
        RefreshWalletList();

        // Seamless switch when the common password matches (the normal case).
        if (mnemonic is not null)
        {
            SetSessionPassword(pw!);
            _vaultKeys = keysKept;
            SetUnlocked(mnemonic);
            CarryOver(carried);
            ActiveSection = "Portfolio";
            WalletSwitches++;
            StatusMessage = string.Format(Loc.Instance["status.switchedTo"], ActiveWalletLabel);
            ShowToast(StatusMessage, isError: false);
            return true;
        }

        keysKept?.Dispose();   // at another wallet's password prompt, this one is locked
        SetupStage = HasVault ? SetupStage : "Welcome";
        StatusMessage = string.Format(
            Loc.Instance[HasVault ? "status.switchedNeedsPassword" : "status.switchedNeedsSetup"], ActiveWalletLabel);
        return false;
    }

    // --- the other wallets' figures across a switch ---------------------------------------------

    /// <summary>Wallets whose figure in the switcher leaves something out, so it reads "at least".</summary>
    private readonly HashSet<string> _partialTotals = new(StringComparer.Ordinal);

    /// <summary>Wallets not opened this session: their figure is the first address of each coin.</summary>
    private readonly HashSet<string> _firstAddressOnly = new(StringComparer.Ordinal);

    private void ForgetOtherTotals()
    {
        _otherWalletBalances.Clear();
        _partialTotals.Clear();
        _firstAddressOnly.Clear();
        _otherTotalsAt = DateTimeOffset.MinValue;   // nothing held: the next look reads again
    }

    /// <summary>What the switcher already knows, plus the wallet being left — which would otherwise turn
    /// into a dash the moment you moved away from it. Never a hidden (passphrase) wallet's figure: it must
    /// not stay on screen once that wallet is closed.</summary>
    private CarriedTotals TotalsToCarry()
    {
        var entries = new Dictionary<string, List<BalanceStore.Entry>>(StringComparer.Ordinal);
        var partial = new HashSet<string>(StringComparer.Ordinal);
        var firstOnly = new HashSet<string>(StringComparer.Ordinal);
        if (!ShowAllWalletTotals) return new(entries, partial, firstOnly);

        foreach (var (walletId, known) in _otherWalletBalances) entries[walletId] = known;
        partial.UnionWith(_partialTotals);
        firstOnly.UnionWith(_firstAddressOnly);

        if (IsUnlocked && _unlockedPassphrase.Length == 0 && _registry.Active is { } open && _accountsWalletKey == open.Id)
        {
            // The very rows the total on screen is made of, remembered with what says whether each may be priced.
            var read = Accounts.ToArray().Where(CountsTowardTotal).Select(EntryOf).ToList();
            if (read.Count > 0)
            {
                entries[open.Id] = read;
                firstOnly.Remove(open.Id);
                if (UnreadableAssetCount > 0) partial.Add(open.Id);
                else partial.Remove(open.Id);
            }
        }

        return new(entries, partial, firstOnly);
    }

    private sealed record CarriedTotals(
        Dictionary<string, List<BalanceStore.Entry>> Entries, HashSet<string> Partial, HashSet<string> FirstOnly);

    private void CarryOver(CarriedTotals carried)
    {
        if (carried.Entries.Count == 0) return;
        foreach (var (walletId, entries) in carried.Entries)
        {
            if (walletId != _registry.Active?.Id) _otherWalletBalances[walletId] = entries;
        }

        _partialTotals.UnionWith(carried.Partial);
        _firstAddressOnly.UnionWith(carried.FirstOnly);
        RefreshWalletList();
    }
}
