using Umbrella.Wallet.Core.Seed;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// The vault files in <c>core/fixtures</c> are read by this code and by the Rust reader (<c>core/phobia-vault</c>).
/// Both sides pinned to the same bytes: a change to the format on either side fails a test.
/// The phrases and passwords are public test values.
/// </summary>
public sealed class VaultFixtureTests
{
    private const string Phrase = "abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon about";
    private const string Decoy = "legal winner thank year wave sausage worth useful legal winner thank yellow";

    private static string Fixture(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VERSION"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "core", "fixtures", name);
    }

    [Theory]
    [InlineData("vault-one.bin", "public-fixture-password-1", Phrase)]
    [InlineData("vault-duress.bin", "public-fixture-password-1", Phrase)]
    [InlineData("vault-duress.bin", "public-fixture-password-2", Decoy)]
    [InlineData("vault-unicode.bin", "пароль-fixture-123-2026", Phrase)]
    [InlineData("vault3-duress.bin", "public-fixture-password-1", Phrase)]
    [InlineData("vault3-duress.bin", "public-fixture-password-2", Decoy)]
    public async Task The_shared_fixture_opens_to_its_phrase(string file, string password, string phrase) =>
        Assert.Equal(phrase, await new EncryptedFileSeedVault(Fixture(file)).UnlockAsync(password));

    /// <summary>
    /// Opening a version 2 file must leave its bytes alone. The password opens one slot and nothing says
    /// whether the other holds a wallet, so an upgrade on unlock could erase the real one under coercion.
    /// </summary>
    [Fact]
    public async Task Opening_an_older_file_never_touches_the_other_wallet()
    {
        await InTemporaryCopy("vault-duress.bin", async (path, vault) =>
        {
            var before = await File.ReadAllBytesAsync(path);
            await vault.UnlockAsync("public-fixture-password-2");
            Assert.Equal(before, await File.ReadAllBytesAsync(path));
        });
    }

    /// <summary>An older file gains a decoy at its own version: one file has one cost, or it would not open.</summary>
    [Fact]
    public async Task An_older_file_is_edited_at_its_own_version()
    {
        await InTemporaryCopy("vault-one.bin", async (path, vault) =>
        {
            await vault.AddDuressWalletAsync("public-fixture-password-1", Decoy, "public-fixture-password-2");
            Assert.Equal(DeniableVaultFormat.Version2, (await File.ReadAllBytesAsync(path))[4]);
            Assert.Equal(Phrase, await vault.UnlockAsync("public-fixture-password-1"));
            Assert.Equal(Decoy, await vault.UnlockAsync("public-fixture-password-2"));
        });
    }

    [Fact]
    public async Task A_new_vault_is_written_at_the_current_cost_and_cannot_be_relabelled()
    {
        await InTemporaryCopy("vault-one.bin", async (path, vault) =>
        {
            await vault.CreateAsync(Phrase, "public-fixture-password-1");
            var file = await File.ReadAllBytesAsync(path);
            Assert.Equal(DeniableVaultFormat.Version3, file[4]);
            Assert.Equal(Phrase, await vault.UnlockAsync("public-fixture-password-1"));

            file[4] = DeniableVaultFormat.Version2;
            await File.WriteAllBytesAsync(path, file);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => vault.UnlockAsync("public-fixture-password-1"));
        });
    }

    private static async Task InTemporaryCopy(string fixture, Func<string, EncryptedFileSeedVault, Task> test)
    {
        var path = Path.Combine(Path.GetTempPath(), $"noro-vault-{Guid.NewGuid():N}.bin");
        File.Copy(Fixture(fixture), path);
        try { await test(path, new EncryptedFileSeedVault(path)); }
        finally { File.Delete(path); }
    }
}
