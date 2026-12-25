using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// The key file is a second factor inside the encryption. Two ways to get it wrong, both covered here:
/// a vault that still opens with the password alone, and a user who cannot open their own wallet.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class KeyFileTests : IDisposable
{
    private const string Password = "umbrella-key-file-2026";
    private const string Phrase = "abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon about";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"umbrella-keyfile-{Guid.NewGuid():N}");

    public KeyFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        KeyFileFactor.Use(null);
        TestDataIsolation.RestoreBaselineSettings();
        try { Directory.Delete(_dir, recursive: true); }
        catch { /* best effort */ }
    }

    private EncryptedFileSeedVault Vault(string name = "vault.json") => new(Path.Combine(_dir, name));

    private static byte[] NewSecret() => KeyFileFactor.Parse(KeyFileFactor.NewFile())!;

    [Fact]
    public async Task With_a_key_file_the_password_alone_opens_nothing()
    {
        var vault = Vault();
        await vault.CreateAsync(Phrase, Password);
        var secret = NewSecret();

        await vault.SetKeyFileAsync(Password, secret);

        KeyFileFactor.Use(null);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => vault.UnlockAsync(Password));
        KeyFileFactor.Use(NewSecret());   // somebody else's file
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => vault.UnlockAsync(Password));
        KeyFileFactor.Use(secret);
        Assert.Equal(Phrase, await vault.UnlockAsync(Password));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => vault.UnlockAsync("not-the-password-at-all"));
    }

    [Fact]
    public async Task Turning_it_off_goes_back_to_the_password_alone()
    {
        var vault = Vault();
        await vault.CreateAsync(Phrase, Password);
        var secret = NewSecret();
        await vault.SetKeyFileAsync(Password, secret);

        KeyFileFactor.Use(secret);
        await vault.SetKeyFileAsync(Password, null);

        KeyFileFactor.Use(null);
        Assert.Equal(Phrase, await vault.UnlockAsync(Password));
    }

    [Fact]
    public async Task Without_the_file_it_cannot_be_turned_off_and_nothing_changes()
    {
        var vault = Vault();
        await vault.CreateAsync(Phrase, Password);
        await vault.SetKeyFileAsync(Password, NewSecret());
        var before = await File.ReadAllBytesAsync(vault.VaultPath);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => vault.SetKeyFileAsync(Password, null));

        Assert.Equal(before, await File.ReadAllBytesAsync(vault.VaultPath));
    }

    [Fact]
    public async Task A_wallet_without_one_still_opens_while_a_file_is_loaded()
    {
        var vault = Vault();
        await vault.CreateAsync(Phrase, Password);

        KeyFileFactor.Use(NewSecret());

        Assert.Equal(Phrase, await vault.UnlockAsync(Password));
    }

    [Fact]
    public async Task A_decoy_wallet_added_afterwards_needs_the_file_too()
    {
        var vault = Vault();
        await vault.CreateAsync(Phrase, Password);
        var secret = NewSecret();
        await vault.SetKeyFileAsync(Password, secret);
        KeyFileFactor.Use(secret);
        const string decoy = "legal winner thank year wave sausage worth useful legal winner thank yellow";

        await vault.AddDuressWalletAsync(Password, decoy, "the-other-password-2026");

        Assert.Equal(Phrase, await vault.UnlockAsync(Password));
        Assert.Equal(decoy, await vault.UnlockAsync("the-other-password-2026"));
        KeyFileFactor.Use(null);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => vault.UnlockAsync("the-other-password-2026"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("PHOBIA-KEY-FILE-1\nshort\n")]
    [InlineData("PHOBIA-KEY-FILE-1\nAAAA\n")]
    public void Anything_else_is_not_a_key_file(string contents) =>
        Assert.Null(KeyFileFactor.Parse(System.Text.Encoding.ASCII.GetBytes(contents)));

    private async Task<(MainViewModel Vm, string KeyPath, string Phrase)> WalletWithKeyFileAsync()
    {
        TestDataIsolation.RestoreBaselineSettings();
        var vm = new MainViewModel(Vault());
        vm.Password = Password;
        vm.ConfirmPassword = Password;
        await vm.CreateWalletCommand.ExecuteAsync(null);
        var phrase = vm.RecoveryPhrase;
        vm.ConfirmPhraseBackupCommand.Execute(null);
        await BackgroundRefresh.SettleAsync(vm);
        var keyPath = Path.Combine(_dir, "phobia.phobiakey");
        vm.PickFileAsync = (_, _, _) => Task.FromResult<string?>(keyPath);
        vm.KeyFilePassword = Password;
        await vm.EnableKeyFileCommand.ExecuteAsync(null);
        Assert.True(vm.KeyFileEnabled);
        vm.LockVault();
        return (vm, keyPath, phrase);
    }

    private static async Task RestoreFromPhraseAsync(MainViewModel vm, string phrase)
    {
        vm.BeginPasswordResetCommand.Execute(null);
        vm.ImportPhrase = phrase;
        vm.Password = "a-brand-new-password-2026";
        vm.ConfirmPassword = "a-brand-new-password-2026";
        await vm.ResetWithSeedCommand.ExecuteAsync(null);
        Assert.True(vm.IsUnlocked, vm.FormError);
        await BackgroundRefresh.SettleAsync(vm);
    }

    [Fact]
    public async Task A_lost_file_is_no_lost_wallet_the_phrase_brings_it_back()
    {
        var (vm, keyPath, phrase) = await WalletWithKeyFileAsync();
        File.Delete(keyPath);

        await RestoreFromPhraseAsync(vm, phrase);

        Assert.False(vm.KeyFileEnabled);   // the screens say what the vault now is
        vm.LockVault();
        vm.Password = "a-brand-new-password-2026";
        await vm.UnlockCommand.ExecuteAsync(null);
        Assert.True(vm.IsUnlocked, vm.FormError);
    }

    [Fact]
    public async Task Restoring_with_the_file_still_there_keeps_the_second_factor()
    {
        var (vm, _, phrase) = await WalletWithKeyFileAsync();

        await RestoreFromPhraseAsync(vm, phrase);

        Assert.True(vm.KeyFileEnabled);
        KeyFileFactor.Use(null);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Vault().UnlockAsync("a-brand-new-password-2026"));
    }

    /// <summary>A lock (idle, minimised, Ctrl+L) while the wallets are being rewritten forgets the key file
    /// and must not leave them on two passwords, or some of them without the second factor.</summary>
    [Fact]
    public async Task A_lock_during_a_password_change_still_changes_every_wallet_the_same_way()
    {
        const string next = "a-second-password-2026";
        TestDataIsolation.RestoreBaselineSettings();
        var vm = new MainViewModel(Vault());
        vm.Password = Password;
        vm.ConfirmPassword = Password;
        await vm.CreateWalletCommand.ExecuteAsync(null);
        vm.ConfirmPhraseBackupCommand.Execute(null);
        vm.NewWalletLabel = "Second";
        vm.BeginAddWalletCommand.Execute(null);
        await vm.CreateWalletCommand.ExecuteAsync(null);
        vm.ConfirmPhraseBackupCommand.Execute(null);
        await BackgroundRefresh.SettleAsync(vm);

        var keyPath = Path.Combine(_dir, "phobia.phobiakey");
        vm.PickFileAsync = (_, _, _) => Task.FromResult<string?>(keyPath);
        vm.KeyFilePassword = Password;
        await vm.EnableKeyFileCommand.ExecuteAsync(null);
        var secret = KeyFileFactor.Current()!;

        var registry = (WalletRegistry)typeof(MainViewModel)
            .GetField("_registry", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(vm)!;
        var paths = registry.Wallets.Select(registry.VaultPathFor).Distinct().ToList();
        Assert.Equal(2, paths.Count);

        vm.ChangePwCurrent = Password;
        vm.ChangePwNew = vm.ChangePwConfirm = next;
        var change = vm.ChangePasswordCommand.ExecuteAsync(null);
        vm.LockVault();   // the first vault is still being opened
        await change;

        Assert.False(vm.IsUnlocked);
        Assert.False(vm.HasSessionPassword);
        Assert.Empty(vm.ChangePwNew);
        foreach (var path in paths)
        {
            KeyFileFactor.Use(null);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new EncryptedFileSeedVault(path).UnlockAsync(next));
            KeyFileFactor.Use(secret);
            await new EncryptedFileSeedVault(path).UnlockAsync(next);
        }
    }

    [Fact]
    public async Task In_the_wallet_turn_it_on_lock_and_open_with_and_without_the_file()
    {
        TestDataIsolation.RestoreBaselineSettings();
        var vm = new MainViewModel(Vault());
        vm.Password = Password;
        vm.ConfirmPassword = Password;
        await vm.CreateWalletCommand.ExecuteAsync(null);
        vm.ConfirmPhraseBackupCommand.Execute(null);
        await BackgroundRefresh.SettleAsync(vm);

        var keyPath = Path.Combine(_dir, "stick", "phobia.phobiakey");
        Directory.CreateDirectory(Path.GetDirectoryName(keyPath)!);
        vm.PickFileAsync = (_, _, _) => Task.FromResult<string?>(keyPath);

        vm.KeyFilePassword = "the-wrong-password-here";
        await vm.EnableKeyFileCommand.ExecuteAsync(null);
        Assert.False(vm.KeyFileEnabled);
        Assert.False(File.Exists(keyPath));

        vm.KeyFilePassword = Password;
        await vm.EnableKeyFileCommand.ExecuteAsync(null);
        Assert.True(vm.KeyFileEnabled);
        Assert.True(File.Exists(keyPath));

        // The stick is in: the password is enough to type.
        vm.LockVault();
        Assert.False(KeyFileFactor.IsLoaded);
        vm.Password = Password;
        await vm.UnlockCommand.ExecuteAsync(null);
        Assert.True(vm.IsUnlocked);
        await BackgroundRefresh.SettleAsync(vm);

        // The stick is out: the password is not enough, and the message says what is missing.
        vm.LockVault();
        var away = keyPath + ".away";
        File.Move(keyPath, away);
        vm.Password = Password;
        await vm.UnlockCommand.ExecuteAsync(null);
        Assert.False(vm.IsUnlocked);
        Assert.Equal(Loc.Instance["kf.missing"], vm.FormError);

        // Chosen from somewhere else, it opens again.
        vm.PickFileAsync = (_, _, _) => Task.FromResult<string?>(away);
        await vm.ChooseKeyFileCommand.ExecuteAsync(null);
        vm.Password = Password;
        await vm.UnlockCommand.ExecuteAsync(null);
        Assert.True(vm.IsUnlocked);
        await BackgroundRefresh.SettleAsync(vm);

        vm.KeyFilePassword = Password;
        await vm.DisableKeyFileCommand.ExecuteAsync(null);
        Assert.False(vm.KeyFileEnabled);
        vm.LockVault();
        File.Delete(away);
        vm.Password = Password;
        await vm.UnlockCommand.ExecuteAsync(null);
        Assert.True(vm.IsUnlocked);
    }
}
