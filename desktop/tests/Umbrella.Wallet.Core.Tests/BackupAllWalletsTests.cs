using Umbrella.Wallet.Infrastructure;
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
