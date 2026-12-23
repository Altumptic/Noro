using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>Two factors: the password and a key file (see <see cref="KeyFileFactor"/>).</summary>
public partial class MainViewModel
{
    [ObservableProperty] private string _keyFilePassword = string.Empty;
    [ObservableProperty] private string _keyFileMessage = string.Empty;
    [ObservableProperty] private string _keyFileMessageColor = Theming.MutedHex;

    public bool KeyFileEnabled => _uiSettings.KeyFileRequired;
    public string KeyFileStateLabel => Loc.Instance[KeyFileEnabled ? "kf.on" : "kf.off"];
    public bool ShowKeyFileOnUnlock => KeyFileEnabled || ShowUnlockAdvanced;
    public string KeyFileUnlockLabel => Loc.Instance[KeyFileFactor.IsLoaded ? "kf.ready" : "kf.choose"];

    partial void OnShowUnlockAdvancedChanged(bool value) => OnPropertyChanged(nameof(ShowKeyFileOnUnlock));

    private void OnKeyFileChanged()
    {
        OnPropertyChanged(nameof(KeyFileEnabled));
        OnPropertyChanged(nameof(KeyFileStateLabel));
        OnPropertyChanged(nameof(ShowKeyFileOnUnlock));
        OnPropertyChanged(nameof(KeyFileUnlockLabel));
    }

    /// <summary>A key file found where it was last time — the USB stick is in — needs no choosing.</summary>
    private void LoadRememberedKeyFile()
    {
        if (KeyFileFactor.IsLoaded || KeyFileFactor.ReadFrom(_uiSettings.KeyFilePath) is not { } secret) return;
        KeyFileFactor.Use(secret);
        OnKeyFileChanged();
    }

    [RelayCommand]
    private async Task ChooseKeyFileAsync()
    {
        if (PickFileAsync is null) return;
        var path = await PickFileAsync(string.Empty, false, "keyfile");
        if (path is null) return;
        var secret = KeyFileFactor.ReadFrom(path);
        PlatformFiles.DiscardCopy(path);
        if (secret is null)
        {
            Fail(Loc.Instance["kf.notKeyFile"]);
            return;
        }

        KeyFileFactor.Use(secret);
        FormError = string.Empty;
        RememberKeyFile(path);
        OnKeyFileChanged();
    }

    /// <summary>After a restore from the phrase: if the new vault was written without a key file and it is
    /// the only wallet, nothing needs one any more, and the screens must not say otherwise.</summary>
    private void ForgetKeyFileIfUnused()
    {
        if (KeyFileFactor.IsLoaded || !KeyFileEnabled || _registry.Wallets.Count > 1) return;
        _uiSettings.KeyFileRequired = false;
        _uiSettings.KeyFilePath = string.Empty;
        _uiSettings.Save();
        OnKeyFileChanged();
    }

    private void RememberKeyFile(string path)
    {
        // A phone hands over a document, not a place that can be read again: it is chosen each time.
        _uiSettings.KeyFilePath = OperatingSystem.IsAndroid() ? string.Empty : path;
        _uiSettings.Save();
    }

    private void SayKeyFile(string text, bool good) =>
        (KeyFileMessage, KeyFileMessageColor) = (text, good ? Theming.OkHex : Theming.DangerHex);

    /// <summary>The password typed on the card must open this wallet before anything is rewritten.</summary>
    private async Task<bool> KeyFilePasswordOpensAsync()
    {
        if (KeyFilePassword.Length >= MinPasswordLength)
        {
            try
            {
                await _vault.UnlockAsync(KeyFilePassword);
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                // said below
            }
        }

        SayKeyFile(Loc.Instance["kf.wrongPassword"], good: false);
        return false;
    }

    [RelayCommand]
    private async Task EnableKeyFileAsync()
    {
        if (KeyFileEnabled || PickFileAsync is null || !HasVault) return;
        await RunBusyAsync(async () =>
        {
            if (!await KeyFilePasswordOpensAsync()) return;
            var path = await PickFileAsync("phobia.phobiakey", true, "keyfile");
            if (path is null) return;
            var full = Path.GetFullPath(path);
            var staged = full.StartsWith(Path.Combine(AppPaths.DataRoot, "picked"), StringComparison.OrdinalIgnoreCase);
            if (!staged && full.StartsWith(Path.GetFullPath(AppPaths.DataRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                SayKeyFile(Loc.Instance["kf.insideData"], good: false);
                return;
            }

            // The file is written and read back before any vault depends on it.
            await File.WriteAllBytesAsync(path, KeyFileFactor.NewFile());
            var secret = KeyFileFactor.ReadFrom(path)
                         ?? throw new IOException("The key file could not be read back.");
            if (FinishSaveAsync is not null) await FinishSaveAsync(path);

            // Asked for first, so that a wallet closed half way through still asks for the file.
            _uiSettings.KeyFileRequired = true;
            RememberKeyFile(path);

            // Loaded before the first vault is rewritten: if a later one fails, the ones already done
            // still open in this session. Those not yet done open either way.
            KeyFileFactor.Use(secret);
            var changed = await RewriteVaultsAsync(KeyFilePassword, secret);
            KeyFilePassword = string.Empty;
            OnKeyFileChanged();
            SayKeyFile(string.Format(Loc.Instance["kf.enabled"], changed), good: true);
            PushActivity("Security", "Key file", "on", "second factor", "now");
        });
    }

    [RelayCommand]
    private async Task DisableKeyFileAsync()
    {
        if (!KeyFileEnabled || !HasVault) return;
        await RunBusyAsync(async () =>
        {
            LoadRememberedKeyFile();
            if (!KeyFileFactor.IsLoaded)
            {
                await ChooseKeyFileAsync();
                if (!KeyFileFactor.IsLoaded)
                {
                    SayKeyFile(Loc.Instance["kf.needFile"], good: false);
                    return;
                }
            }

            if (!await KeyFilePasswordOpensAsync()) return;
            var changed = await RewriteVaultsAsync(KeyFilePassword, null);
            _uiSettings.KeyFileRequired = false;
            _uiSettings.KeyFilePath = string.Empty;
            _uiSettings.Save();
            KeyFileFactor.Use(null);
            KeyFilePassword = string.Empty;
            OnKeyFileChanged();
            SayKeyFile(string.Format(Loc.Instance["kf.disabled"], changed), good: true);
            PushActivity("Security", "Key file", "off", "second factor", "now");
        });
    }

    /// <summary>Re-encrypts every wallet the password opens. One on another password stays as it is.</summary>
    private async Task<int> RewriteVaultsAsync(string password, byte[]? factor)
    {
        var changed = 0;
        // Taken before the first wallet: a lock between two forgets the loaded key file.
        var current = KeyFileFactor.Current();
        var paths = _registry.Wallets.Select(w => _registry.VaultPathFor(w))
            .Append(_vault.VaultPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(File.Exists)
            .ToList();
        _rewritingVaults = true;
        try
        {
            foreach (var path in paths)
            {
                try
                {
                    await new EncryptedFileSeedVault(path).SetKeyFileAsync(password, current, factor);
                    changed++;
                }
                catch (UnauthorizedAccessException)
                {
                    // a different password
                }
            }
        }
        finally
        {
            _rewritingVaults = false;
        }

        return changed;
    }
}
