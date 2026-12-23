using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// Going back to a wallet already opened this session does not repeat the 128 MiB derivation. The keys kept for
/// that open nothing a different password would not, and are gone once the session is.
/// </summary>
public sealed class SessionVaultKeysTests : IDisposable
{
    private const string Password = "correct horse battery staple";
    private const string Phrase =
        "abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon about";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"noro-keys-tests-{Guid.NewGuid():N}");

    private string VaultPath => Path.Combine(_dir, "vault.json");

    public SessionVaultKeysTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private async Task<EncryptedFileSeedVault> VaultAsync()
    {
        var vault = new EncryptedFileSeedVault(VaultPath);
        await vault.CreateAsync(Phrase, Password);
        return vault;
    }

    [Fact]
    public async Task A_second_opening_derives_nothing_new()
    {
        var vault = await VaultAsync();
        using var keys = new SessionVaultKeys(Password, null);

        Assert.Equal(Phrase, await vault.UnlockWithSessionKeysAsync(Password, keys));
        var held = keys.Count;
        Assert.True(held > 0);

        Assert.Equal(Phrase, await vault.UnlockWithSessionKeysAsync(Password, keys));
        Assert.Equal(held, keys.Count);
    }

    [Fact]
    public async Task A_wrong_password_is_still_wrong_with_keys_held()
    {
        var vault = await VaultAsync();
        using var keys = new SessionVaultKeys(Password, null);
        await vault.UnlockWithSessionKeysAsync(Password, keys);
        var held = keys.Count;

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => vault.UnlockWithSessionKeysAsync("something else 123", keys));

        Assert.Equal(held, keys.Count);   // and nothing was kept for it
        Assert.Equal(Phrase, await vault.UnlockWithSessionKeysAsync(Password, keys));
    }

    [Fact]
    public async Task Keys_bound_to_another_password_are_not_used()
    {
        var vault = await VaultAsync();
        using var keys = new SessionVaultKeys("another password entirely", null);

        Assert.Equal(Phrase, await vault.UnlockWithSessionKeysAsync(Password, keys));

        Assert.Equal(0, keys.Count);
    }

    [Fact]
    public async Task Disposed_keys_keep_nothing_and_the_vault_still_opens_in_full()
    {
        var vault = await VaultAsync();
        var keys = new SessionVaultKeys(Password, null);
        await vault.UnlockWithSessionKeysAsync(Password, keys);

        keys.Dispose();

        Assert.Equal(0, keys.Count);
        Assert.False(keys.Serves(Password, null));
        Assert.Equal(Phrase, await vault.UnlockWithSessionKeysAsync(Password, keys));
        Assert.Equal(0, keys.Count);
    }

    [Fact]
    public void Keys_are_bound_to_the_key_file_as_well()
    {
        using var keys = new SessionVaultKeys(Password, [1, 2, 3]);

        Assert.True(keys.Serves(Password, null));
        Assert.True(keys.Serves(Password, [1, 2, 3]));
        Assert.False(keys.Serves(Password, [1, 2, 4]));
        Assert.False(new SessionVaultKeys(Password, null).Serves(Password, [1, 2, 3]));
    }
}
