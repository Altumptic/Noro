using Umbrella.Wallet.Infrastructure;
using Umbrella.Wallet.Infrastructure.Network;
using Xunit;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>A backup is for the day the device is gone, so it has to bring back every wallet, not the first.</summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class BackupAllWalletsTests : IDisposable
{
    private const string Password = "correct horse battery staple";
    private const string Phrase =
        "abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon about";
    private const string Second =
        "legal winner thank year wave sausage worth useful legal winner thank yellow";
    private const string Third =
        "letter advice cage absurd amount doctor acoustic avoid letter advice cage above";

    private readonly string _backup = Path.Combine(Path.GetTempPath(), $"all-{Guid.NewGuid():N}.json");

    public BackupAllWalletsTests() => Reset();

    public void Dispose()
    {
        Reset();
        try { File.Delete(_backup); } catch { /* best effort */ }
    }

    private static void Reset()
    {
        try { File.Delete(AppPaths.VaultFile); } catch { /* not there */ }
        try { File.Delete(AppPaths.WalletsIndexFile); } catch { /* not there */ }
        try { Directory.Delete(AppPaths.WalletsDir, recursive: true); } catch { /* not there */ }
        try { Directory.Delete(WatchAddressStore.WatchedFolder, recursive: true); } catch { /* not there */ }
        try { Directory.Delete(Path.Combine(AppPaths.DataRoot, "addresses"), recursive: true); } catch { /* not there */ }
    }

    [Fact]
    public async Task Another_wallets_watched_addresses_come_back_under_its_new_id()
    {
        var registry = await TwoWalletsAsync();
        var other = registry.Wallets.Single(w => !w.IsLegacy);
        var store = new WatchAddressStore();
        await store.SaveAsync(WalletDataKey.For(other.Id, Second), [new WatchAddress("BTC", "bc1qwatched", "Cold")]);
        Assert.True((await VaultBackup.ExportAsync(_backup, registry: registry)).Ok);

        Reset();
        var fresh = new WalletRegistry();
        Assert.True((await VaultBackup.RestoreAsync(_backup, registry: fresh)).Ok);

        var restored = fresh.Wallets.Single(w => !w.IsLegacy);
        var rows = await store.LoadAsync(WalletDataKey.For(restored.Id, Second));
        Assert.Equal("bc1qwatched", Assert.Single(rows).Address);
    }

    [Fact]
    public async Task A_removed_main_wallet_stays_removed_through_a_backup()
    {
        var registry = await TwoWalletsAsync();
        var other = registry.Wallets.Single(w => !w.IsLegacy);
        registry.SetActive(other.Id);
        registry.Remove("main");
        await new EncryptedFileSeedVault(registry.VaultPathFor(other)).CreateAsync(Second, "a password set after it left");
        Assert.True((await VaultBackup.ExportAsync(_backup, registry: registry)).Ok);

        // Its password is checked against a wallet that is in the list, not only the removed one's.
        var check = await VaultBackup.VerifyAsync(_backup, "a password set after it left");
        Assert.True(check.Ok, check.Message);
        Assert.Equal(0, check.OtherWallets);

        Reset();
        var fresh = new WalletRegistry();
        var (ok, message) = await VaultBackup.RestoreAsync(_backup, registry: fresh);

        Assert.True(ok, message);
        var listed = Assert.Single(fresh.Wallets);
        Assert.False(listed.IsLegacy);
        Assert.Equal(listed.Id, fresh.Active!.Id);
        Assert.Equal("main-wallet", Assert.Single(fresh.Removed).Key);
        // And it stays that way at the next start.
        Assert.False(Assert.Single(new WalletRegistry().Wallets).IsLegacy);
    }

    [Fact]
    public async Task A_removed_main_wallet_in_a_backup_never_replaces_the_one_that_is_there()
    {
        var registry = await TwoWalletsAsync();
        registry.SetActive(registry.Wallets.Single(w => !w.IsLegacy).Id);
        registry.Remove("main");
        Assert.True((await VaultBackup.ExportAsync(_backup, registry: registry)).Ok);

        Reset();
        await new EncryptedFileSeedVault(AppPaths.VaultFile).CreateAsync(Third, Password);
        var here = await File.ReadAllBytesAsync(AppPaths.VaultFile);
        var fresh = new WalletRegistry();
        Assert.True((await VaultBackup.RestoreAsync(_backup, registry: fresh)).Ok);

        Assert.Equal(here, await File.ReadAllBytesAsync(AppPaths.VaultFile));
        Assert.Equal(2, fresh.Wallets.Count);
        Assert.True(fresh.Active!.IsLegacy);
    }

    [Fact]
    public async Task A_removed_main_wallets_password_does_not_verify_a_backup_that_lists_others()
    {
        var registry = await TwoWalletsAsync();
        var other = registry.Wallets.Single(w => !w.IsLegacy);
        registry.SetActive(other.Id);
        registry.Remove("main");
        await new EncryptedFileSeedVault(registry.VaultPathFor(other)).CreateAsync(Second, "a password set after it left");
        Assert.True((await VaultBackup.ExportAsync(_backup, registry: registry)).Ok);

        Assert.False((await VaultBackup.VerifyAsync(_backup, Password)).Ok);
    }

    [Fact]
    public async Task A_damaged_backup_never_puts_a_removed_main_wallet_in_place_of_the_one_there()
    {
        var registry = await TwoWalletsAsync();
        registry.SetActive(registry.Wallets.Single(w => !w.IsLegacy).Id);
        registry.Remove("main");
        Assert.True((await VaultBackup.ExportAsync(_backup, registry: registry)).Ok);
        var bundle = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string?>>(
            await File.ReadAllTextAsync(_backup))!;
        bundle["otherWallets"] = "[damaged";
        await File.WriteAllTextAsync(_backup, System.Text.Json.JsonSerializer.Serialize(bundle));

        Reset();
        await new EncryptedFileSeedVault(AppPaths.VaultFile).CreateAsync(Third, Password);
        var here = await File.ReadAllBytesAsync(AppPaths.VaultFile);

        var (ok, _) = await VaultBackup.RestoreAsync(_backup, registry: new WalletRegistry());

        Assert.False(ok);
        Assert.Equal(here, await File.ReadAllBytesAsync(AppPaths.VaultFile));
    }

    [Fact]
    public async Task Restoring_another_backup_keeps_the_removed_main_wallet_restorable()
    {
        await new EncryptedFileSeedVault(AppPaths.VaultFile).CreateAsync(Third, Password);
        Assert.True((await VaultBackup.ExportAsync(_backup, registry: new WalletRegistry())).Ok);
        Reset();

        var registry = await TwoWalletsAsync();
        var store = new WatchAddressStore();
        await store.SaveAsync(WalletDataKey.For("main", Phrase), [new WatchAddress("BTC", "bc1qmains", "Cold")]);
        new AddressIndexStore().RecordSeenUsed(WalletDataKey.For("main", Phrase), "BTC", change: 0, index: 24);
        registry.Rename("main", "The first one");
        registry.SetActive(registry.Wallets.Single(w => !w.IsLegacy).Id);
        registry.Remove("main");

        Assert.True((await VaultBackup.RestoreAsync(_backup, registry: registry)).Ok);

        var waiting = Assert.Single(registry.Removed);
        Assert.Equal("The first one", waiting.Label);
        var back = registry.Restore(waiting.Key);
        Assert.NotNull(back);
        Assert.False(back.IsLegacy);
        Assert.Equal(registry.Wallets.Count, registry.Wallets.Select(w => w.Id).Distinct().Count());
        Assert.Equal(Phrase, await new EncryptedFileSeedVault(registry.VaultPathFor(back)).UnlockAsync(Password));
        Assert.Equal("bc1qmains", Assert.Single(await store.LoadAsync(WalletDataKey.For(back.Id, Phrase))).Address);
        // How far it had handed out addresses comes with it: money on a far one is still looked for.
        Assert.Equal(24u, new AddressIndexStore().GetState(WalletDataKey.For(back.Id, Phrase), "BTC").LastIssuedExternalIndex);
        // The wallet the backup brought is the main one, with its own name.
        Assert.Equal(Third, await new EncryptedFileSeedVault(AppPaths.VaultFile).UnlockAsync(Password));
        Assert.Equal("Main wallet", registry.Wallets.Single(w => w.IsLegacy).Label);
    }

    private static async Task<WalletRegistry> TwoWalletsAsync()
    {
        await new EncryptedFileSeedVault(AppPaths.VaultFile).CreateAsync(Phrase, Password);
        var registry = new WalletRegistry();
        var other = registry.Add("Savings for the house");
        Directory.CreateDirectory(AppPaths.WalletsDir);
        await new EncryptedFileSeedVault(registry.VaultPathFor(other)).CreateAsync(Second, Password);
        return registry;
    }

    [Fact]
    public async Task A_restore_on_an_empty_device_brings_back_every_wallet_and_selects_the_first()
    {
        var registry = await TwoWalletsAsync();
        Assert.True((await VaultBackup.ExportAsync(_backup, registry: registry)).Ok);
        Assert.DoesNotContain("Savings", await File.ReadAllTextAsync(_backup));   // names do not travel

        Reset();
        var fresh = new WalletRegistry();
        var (ok, message) = await VaultBackup.RestoreAsync(_backup, registry: fresh);

        Assert.True(ok, message);
        Assert.Equal(2, fresh.Wallets.Count);
        Assert.True(fresh.Active!.IsLegacy);
        var other = fresh.Wallets.Single(w => !w.IsLegacy);
        Assert.Equal(Second, await new EncryptedFileSeedVault(fresh.VaultPathFor(other)).UnlockAsync(Password));
    }

    [Fact]
    public async Task A_second_restore_adds_nothing_and_the_check_counts_the_others()
    {
        var registry = await TwoWalletsAsync();
        Assert.True((await VaultBackup.ExportAsync(_backup, registry: registry)).Ok);

        Assert.True((await VaultBackup.RestoreAsync(_backup, registry: registry)).Ok);
        Assert.Equal(2, registry.Wallets.Count);

        var check = await VaultBackup.VerifyAsync(_backup, Password);
        Assert.True(check.Ok, check.Message);
        Assert.Equal(1, check.OtherWallets);
    }
}
