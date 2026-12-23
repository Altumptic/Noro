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

/// <summary>Monero: keys, switching it on, and reading its wallet.</summary>
public partial class MainViewModel
{
    /// <summary>
    /// Reveals the Monero account's secret keys after a password check. These three values are
    /// what Feather / monero-wallet-cli need for "Restore from keys", so the wallet can be opened
    /// in another program.
    /// </summary>
    [RelayCommand]
    private async Task RevealMoneroKeysAsync()
    {
        if (RefuseWatchOnly()) return;
        if (!HasVault)
        {
            Fail("No vault on this PC yet.");
            return;
        }

        if (SettingsPassword.Length < MinPasswordLength)
        {
            Fail($"Enter your vault password ({MinPasswordLength}+ characters) to export Monero keys.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            var mnemonic = await _vault.UnlockAsync(SettingsPassword);
            SettingsPassword = string.Empty;
            var monero = _deriver.DeriveMoneroWallet(mnemonic);
            MoneroAddress = monero.Address;
            MoneroSpendKey = monero.SecretSpendKeyHex;
            MoneroViewKey = monero.SecretViewKeyHex;
            IsMoneroKeysVisible = true;
            StatusMessage = Loc.Instance["status.moneroKeysRevealed"];
        });
    }

    /// <summary>
    /// Starts the bundled monero-wallet-rpc and restores the Monero account from the keys we
    /// derive, which is what turns XMR from receive-only into a full coin (balance + send).
    /// Requires the vault password because the secret spend key has to be handed to the daemon.
    /// </summary>
    [RelayCommand]
    private async Task EnableMoneroAsync()
    {
        if (!MoneroEnabled)
        {
            _monero.Stop();
            MoneroStatus = "Monero wallet service is off";
            MoneroStatusColor = Theming.MutedHex;
            return;
        }

        if (!MoneroRpcService.IsBundlePresent)
        {
            MoneroStatus = "Bundled monero-wallet-rpc is missing from this build.";
            MoneroStatusColor = Theming.DangerHex;
            MoneroEnabled = false;
            return;
        }

        if (_unlockedMnemonic is null)
        {
            MoneroStatus = "Unlock the vault first.";
            MoneroStatusColor = Theming.DangerHex;
            MoneroEnabled = false;
            return;
        }

        MoneroStatusColor = Theming.MutedHex;
        var progress = new Progress<string>(m => MoneroStatus = m);
        var wallet = _deriver.DeriveMoneroWallet(_unlockedMnemonic);

        // The daemon needs a password for its own wallet file; derive one from the seed so the
        // user never has to remember a second secret and it never touches disk in plaintext.
        var filePassword = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes("umbrella-monero-file:" + wallet.SecretViewKeyHex)))[..32];

        // Re-read rather than trusting a field set long ago: the user may have changed the node since.
        _monero.NodeAddress = ActiveMoneroNode;

        // The account derived from a BIP39 seed cannot predate its derivation, so the service picks the
        // floor; an imported Monero seed may be years old and scans from the height given at import, or
        // from the first block.
        ulong? scanFrom = _isMoneroWallet ? _registry.Active?.MoneroScanFrom ?? 0 : null;
        var (ok, message) = await _monero.StartAsync(
            wallet.Address, wallet.SecretSpendKeyHex, wallet.SecretViewKeyHex, filePassword, progress,
            scanFrom: scanFrom);

        if (!ok)
        {
            MoneroStatus = message;
            MoneroStatusColor = Theming.DangerHex;
            MoneroEnabled = false;
            return;
        }

        MoneroStatus = message;
        MoneroStatusColor = Theming.OkHex;
        await RefreshMoneroAsync();
    }

    /// <summary>
    /// With the Monero service off nothing was asked, so nothing failed: the XMR row says the service is
    /// off rather than blaming a server, which sent people looking for a network problem that was not
    /// there. Returns true when the row changed.
    /// </summary>
    private bool MarkMoneroUnreadReason()
    {
        if (_monero.IsRunning) return false;
        var row = Accounts.FirstOrDefault(a => a.Symbol == "XMR");
        var note = Loc.Instance["balance.xmrOff"];
        if (row is null || row.Balance != BalanceRead.Unknown || row.UnreadNote == note) return false;

        Accounts[Accounts.IndexOf(row)] = row with { UnreadNote = note };
        return true;
    }

    /// <summary>Pulls the Monero balance and reports scan progress rather than a misleading 0.</summary>
    private async Task RefreshMoneroAsync()
    {
        if (!_monero.IsRunning)
        {
            if (MarkMoneroUnreadReason()) RefreshHoldings();
            return;
        }

        var balance = await _monero.GetBalanceAsync();
        if (balance is null) return;

        MoneroStatus = balance.Synced
            ? $"Synced · {balance.Unlocked:0.############} XMR spendable"
            : $"Scanning… {balance.PercentSynced}% ({balance.ScannedHeight:N0}/{balance.ChainHeight:N0})";
        MoneroStatusColor = balance.Synced ? Theming.OkHex : Theming.WarnHex;

        // The shared price list, not a request for Monero alone: that one request said "this machine runs a
        // Monero wallet" to the price source, every few seconds while it synced.
        var prices = await PricesAsync();

        var existing = Accounts.FirstOrDefault(a => a.Symbol == "XMR");
        if (existing is not null)
        {
            Accounts[Accounts.IndexOf(existing)] = WithPrice(existing, prices) with
            {
                // Only a synced wallet may claim a balance.
                SupportStatus = balance.Synced ? "Ready" : "Receive only",
                Amount = (double)balance.Total,
                // A synced daemon is a real reading; a still-scanning one is a partial view of the
                // chain, so it is presented as the last known figure rather than the current one.
                Balance = balance.Synced ? BalanceRead.Live : BalanceRead.Cached,
                UnreadNote = "",
            };
            RefreshHoldings();
            RecalcBalance();
        }
    }

    /// <summary>
    /// The daemon was stopped because the route changed. If Monero is on it starts
    /// again through <see cref="EnableMoneroAsync"/>, which launches it on the current route, or refuses
    /// with the reason (vault locked, Tor-only with Tor down) and switches Monero off.
    /// </summary>
    private void RestartMoneroAfterRouteChange()
    {
        if (!MoneroEnabled) return;
        MoneroStatus = Loc.Instance["xmr.routeRestart"];
        MoneroStatusColor = Theming.WarnHex;
        _ = EnableMoneroAsync();
    }

    /// <summary>Stops the Monero daemon — called when the window closes.</summary>
    public void ShutdownMonero() => _monero.Stop();

    [RelayCommand]
    private void HideMoneroKeys()
    {
        MoneroAddress = string.Empty;
        MoneroSpendKey = string.Empty;
        MoneroViewKey = string.Empty;
        IsMoneroKeysVisible = false;
        StatusMessage = Loc.Instance["status.moneroKeysHidden"];
    }
}
