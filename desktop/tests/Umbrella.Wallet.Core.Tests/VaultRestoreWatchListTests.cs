using System.Text.Json;
using Umbrella.Wallet.Infrastructure;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// Restoring a backup leaves exactly the watch list that backup carried (review on #169, Medium).
///
/// Restore wrote the backup's list beside whatever was already there. A list sealed earlier under the
/// same name won, so the backup's list was ignored, and a plain list left from an older version stayed
/// on disk. A plain list inside an old backup is no longer written back at all: nothing can tell which
/// of the wallets behind the vault (the real one, the duress decoy, a passphrase wallet) it belonged to.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class VaultRestoreWatchListTests : IDisposable
{
    private const string Mnemonic = "abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon about";
    private const string Password = "correct horse battery staple";

    private readonly string _backup = Path.Combine(Path.GetTempPath(), $"umbrella-restore-{Guid.NewGuid():N}");
    private readonly string _vault = Path.Combine(Path.GetTempPath(), $"umbrella-restore-{Guid.NewGuid():N}.vault");

    public void Dispose()
    {
        foreach (var path in new[] { _backup, _vault, AppPaths.VaultFile, AppPaths.WatchAddressesFile })
            try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
        foreach (var aside in Directory.EnumerateFiles(AppPaths.DataRoot, "*.replaced-*"))
            try { File.Delete(aside); } catch { /* best effort */ }
        try { if (Directory.Exists(WatchAddressStore.WatchedFolder)) Directory.Delete(WatchAddressStore.WatchedFolder, true); }
        catch { /* best effort */ }
    }

    [Fact]
    public async Task The_restored_wallet_reads_only_what_its_backup_carried()
    {
        // Before: this device has a sealed list for "main" and a plain list left from Beta 6.
        var key = WalletDataKey.For("main", Mnemonic);
        var store = new WatchAddressStore();
        await store.SaveAsync(key, [new WatchAddress("BTC", "bc1qbeforerestore", "old")]);
        File.WriteAllText(AppPaths.WatchAddressesFile, """[{"Chain":"BTC","Address":"bc1qleftover","Label":""}]""");

        // The backup is from an older version: a plain list, no sealed one.
        await new EncryptedFileSeedVault(_vault).CreateAsync(Mnemonic, Password);
        File.WriteAllText(_backup, JsonSerializer.Serialize(new Dictionary<string, string?>
        {
            ["magic"] = "umbrella-backup-v1",
            ["exportedUtc"] = DateTime.UtcNow.ToString("O"),
            ["vaultBase64"] = Convert.ToBase64String(await File.ReadAllBytesAsync(_vault)),
            ["watchAddresses"] = """[{"Chain":"BTC","Address":"bc1qfromoldbackup","Label":""}]""",
        }));

        var (ok, message) = await VaultBackup.RestoreAsync(_backup);

        Assert.True(ok, message);
        Assert.Contains("not restored", message, StringComparison.Ordinal);   // the user is told
        Assert.False(File.Exists(AppPaths.WatchAddressesFile));                // no plain list on disk
        Assert.Empty(await store.LoadAsync(key));                              // the earlier list is not read as this backup's
        Assert.Single(Directory.EnumerateFiles(WatchAddressStore.WatchedFolder, "*.replaced-*"));   // but kept aside
    }
}
