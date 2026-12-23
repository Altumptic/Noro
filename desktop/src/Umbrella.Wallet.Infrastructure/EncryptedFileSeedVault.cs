using Umbrella.Wallet.Core.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Konscious.Security.Cryptography;
using Umbrella.Wallet.Core.Seed;

namespace Umbrella.Wallet.Infrastructure;

/// <summary>
/// Password-encrypted, local-only seed storage. The mnemonic is never logged or transmitted.
///
/// Two formats live here. The one written today is <see cref="DeniableVaultFormat"/>: a fixed-size
/// binary file with two slots, the unused one full of random bytes, so the file cannot be used to
/// prove whether a second wallet exists (roadmap P1.1 — the storage half of a duress password). The
/// older JSON envelope is still READ, and rewritten to the new shape the first time its password
/// opens it — a wallet that only gained the new format when the user asked for a duress password
/// would announce, by its own file size, that they had asked.
///
/// The migration is fail-closed: the replacement is written to a temporary file, opened again with
/// the same password, and compared against the seed that was just decrypted. Only an exact match
/// replaces the original. Anything else leaves the original untouched — a vault is the one file in
/// this program where "mostly worked" is indistinguishable from total loss.
/// </summary>
public sealed class EncryptedFileSeedVault
{
    private const int CurrentVersion = 1;
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int KeySize = 32;
    private const int Parallelism = 2;

    // Version 2 files. The older JSON envelope carries its own numbers.
    private const int OldMemorySizeKb = 64 * 1024;
    private const int OldIterations = 4;

    // Version 3, every vault written since 4.10.0. Numbers: scripts/bench-vault-kdf.py.
    private const int MemorySizeKb = 128 * 1024;
    private const int Iterations = 3;

    private readonly string _vaultPath;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public EncryptedFileSeedVault(string? vaultPath = null)
    {
        _vaultPath = vaultPath ?? GetDefaultVaultPath();
    }

    public string VaultPath => _vaultPath;

    public bool Exists => File.Exists(_vaultPath);

    public async Task CreateAsync(string mnemonic, string password, CancellationToken cancellationToken = default)
    {
        ValidatePassword(password);
        if (string.IsNullOrWhiteSpace(mnemonic))
        {
            throw new ArgumentException("Seed phrase is required.", nameof(mnemonic));
        }

        // Every new vault gets the deniable shape, whether or not a duress password is ever set. A
        // file that only became two-slot when the user configured one would be the giveaway.
        var factor = KeyFileFactor.Current();
        var file = await Task.Run(
            () => DeniableVaultFormat.Create(mnemonic, password, Kdf(factor)), cancellationToken);
        await WriteAtomicAsync(file, cancellationToken);
    }

    /// <summary>
    /// Re-encrypts this vault with a key file as a second factor, or without one (<paramref name="newFactor"/>
    /// null). The new bytes are opened and compared before they replace the old ones. A decoy wallet in the
    /// other slot cannot be re-encrypted without its password and does not survive this.
    /// </summary>
    public Task SetKeyFileAsync(string password, byte[]? newFactor, CancellationToken cancellationToken = default) =>
        SetKeyFileAsync(password, KeyFileFactor.Current(), newFactor, cancellationToken);

    /// <summary>The same, with the key file in force passed in: a lock between two wallets forgets the loaded one,
    /// and the wallets not yet rewritten would no longer open.</summary>
    public async Task SetKeyFileAsync(
        string password, byte[]? currentFactor, byte[]? newFactor, CancellationToken cancellationToken = default)
    {
        var mnemonic = await UnlockWithFactorAsync(password, currentFactor, cancellationToken)
            ?? throw new UnauthorizedAccessException("Incorrect password or damaged vault.");
        var file = await Task.Run(
            () => DeniableVaultFormat.Create(mnemonic, password, Kdf(newFactor)), cancellationToken);
        var check = await Task.Run(
            () => DeniableVaultFormat.TryOpen(file, password, Kdf(newFactor), out var value) ? value : null,
            cancellationToken);
        if (check != mnemonic.Normalize(NormalizationForm.FormKD).Trim())
        {
            throw new InvalidOperationException("The rewritten vault did not open — keeping the existing one.");
        }

        await WriteAtomicAsync(file, cancellationToken);
    }

    /// <summary>
    /// Writes this vault again under a new password; false when <paramref name="current"/> does not open it. The key
    /// file is passed in rather than read from the process: a lock in the middle of a password change forgets the
    /// loaded one, and the wallets written after it would have lost their second factor.
    /// </summary>
    public async Task<bool> TryChangePasswordAsync(
        string current, string next, byte[]? keyFile, CancellationToken cancellationToken = default)
    {
        ValidatePassword(next);
        var mnemonic = await UnlockWithFactorAsync(current, keyFile, cancellationToken);
        if (mnemonic is null) return false;
        var file = await Task.Run(
            () => DeniableVaultFormat.Create(mnemonic, next, Kdf(keyFile)), cancellationToken);
        await WriteAtomicAsync(file, cancellationToken);
        return true;
    }

    /// <summary>The phrase, opened with the password and this key file (or none); null when they do not open it.</summary>
    private async Task<string?> UnlockWithFactorAsync(
        string password, byte[]? factor, CancellationToken cancellationToken)
    {
        ValidatePassword(password);
        if (!Exists) throw new FileNotFoundException("Local wallet vault does not exist.", _vaultPath);

        var raw = await File.ReadAllBytesAsync(_vaultPath, cancellationToken);
        if (DeniableVaultFormat.IsWellFormed(raw))
            return (await OpenAsync(raw, password, factor, cancellationToken))?.Secret;
        try
        {
            return await UnlockLegacyAsync(password, cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Opens a two-slot file with the password: with the key file first, then without, so a wallet
    /// that does not use the key file still opens while one is loaded. Says which derivation worked.
    /// </summary>
    private static async Task<(string Secret, VaultKeyDerivation Kdf)?> OpenAsync(
        byte[] file, string password, byte[]? factor, CancellationToken cancellationToken, SessionVaultKeys? keys = null)
    {
        return await Task.Run<(string, VaultKeyDerivation)?>(
            () =>
            {
                if (factor is not null &&
                    DeniableVaultFormat.TryOpen(file, password, Kdf(factor, keys), out var withFile))
                    return (withFile!, Kdf(factor));
                return DeniableVaultFormat.TryOpen(file, password, Kdf(null, keys), out var alone)
                    ? (alone!, Kdf(null))
                    : null;
            },
            cancellationToken);
    }

    /// <summary>
    /// Opens the vault for a switch between wallets: the key this session already derived for it is used
    /// where there is one, so going back to a wallet does not cost the derivation again. Only for the
    /// password the session holds; a password a person types goes through <see cref="UnlockAsync"/>, which
    /// always derives in full.
    /// </summary>
    public async Task<string> UnlockWithSessionKeysAsync(
        string password, SessionVaultKeys keys, CancellationToken cancellationToken = default)
    {
        ValidatePassword(password);
        if (!Exists) throw new FileNotFoundException("Local wallet vault does not exist.", _vaultPath);

        var raw = await File.ReadAllBytesAsync(_vaultPath, cancellationToken);
        // A file in the older shape is opened, and rewritten, the ordinary way.
        if (!DeniableVaultFormat.IsWellFormed(raw)) return await UnlockAsync(password, cancellationToken);

        var opened = await OpenAsync(raw, password, KeyFileFactor.Current(), cancellationToken, keys);
        return opened?.Secret ?? throw new UnauthorizedAccessException("Incorrect password or damaged vault.");
    }

    /// <summary>
    /// Adds a DECOY wallet under a second password: whoever is made to unlock this vault with that
    /// password gets a real, working wallet that is not this one (roadmap P1.1).
    ///
    /// What it does not do is hide that other wallets exist elsewhere on this computer, or help
    /// against somebody watching the password being typed. Those limits are stated in the UI beside
    /// the feature, because a protection believed to cover more than it does is worse than none.
    /// </summary>
    public async Task AddDuressWalletAsync(
        string password, string duressMnemonic, string duressPassword,
        CancellationToken cancellationToken = default)
    {
        ValidatePassword(password);
        ValidatePassword(duressPassword);
        if (string.IsNullOrWhiteSpace(duressMnemonic))
        {
            throw new ArgumentException("Seed phrase is required.", nameof(duressMnemonic));
        }

        var (file, kdf) = await ReadDeniableOrMigrateAsync(password, cancellationToken);
        var updated = await Task.Run(
            () => DeniableVaultFormat.AddSecret(file, password, duressMnemonic, duressPassword, kdf),
            cancellationToken);

        // Prove the real wallet still opens from the new bytes BEFORE they replace the old ones.
        await VerifyOpensAsync(updated, password, cancellationToken);
        await WriteAtomicAsync(updated, cancellationToken);
    }

    /// <summary>
    /// Puts the second slot back to noise. Called with the password of the wallet being kept, and it
    /// cannot report whether there was anything there — "there never was one" and "there was one and
    /// it is gone" are the same answer, which is what makes the feature worth having.
    /// </summary>
    public async Task RemoveDuressWalletAsync(string password, CancellationToken cancellationToken = default)
    {
        ValidatePassword(password);
        var (file, kdf) = await ReadDeniableOrMigrateAsync(password, cancellationToken);
        var updated = await Task.Run(
            () => DeniableVaultFormat.RemoveOtherSecret(file, password, kdf), cancellationToken);

        await VerifyOpensAsync(updated, password, cancellationToken);
        await WriteAtomicAsync(updated, cancellationToken);
    }

    public async Task<string> UnlockAsync(string password, CancellationToken cancellationToken = default)
    {
        ValidatePassword(password);
        if (!Exists)
        {
            throw new FileNotFoundException("Local wallet vault does not exist.", _vaultPath);
        }

        var raw = await File.ReadAllBytesAsync(_vaultPath, cancellationToken);
        if (DeniableVaultFormat.IsWellFormed(raw))
        {
            var opened = await OpenAsync(raw, password, KeyFileFactor.Current(), cancellationToken);
            return opened?.Secret
                ?? throw new UnauthorizedAccessException("Incorrect password or damaged vault.");
        }

        // Legacy JSON envelope: open it, then rewrite in the deniable shape so this wallet is not
        // distinguishable later by the format of its file.
        var mnemonic = await UnlockLegacyAsync(password, cancellationToken);
        await TryMigrateToDeniableAsync(mnemonic, password, cancellationToken);
        return mnemonic;
    }

    private async Task<string> UnlockLegacyAsync(string password, CancellationToken cancellationToken)
    {
        var json = await File.ReadAllTextAsync(_vaultPath, cancellationToken);
        var envelope = JsonSerializer.Deserialize<VaultEnvelope>(json, JsonOptions)
            ?? throw new InvalidDataException("Vault envelope is invalid.");
        if (envelope.Version != CurrentVersion)
        {
            throw new NotSupportedException($"Unsupported vault version: {envelope.Version}.");
        }

        // Defence-in-depth: the KDF parameters are read from the file, so a tampered or foreign
        // vault could ask for gigabytes of memory or millions of passes and hang/OOM the app the
        // moment someone tries to unlock it. Legitimate vaults only ever use 64 MiB / t=4 / p=2, so
        // reject anything outside a sane envelope instead of feeding it to Argon2.
        if (envelope.MemorySizeKb is < 8 * 1024 or > 1024 * 1024 ||
            envelope.Iterations is < 1 or > 64 ||
            envelope.Parallelism is < 1 or > 16)
        {
            throw new InvalidDataException("Vault KDF parameters are out of the supported range.");
        }

        var salt = Convert.FromBase64String(envelope.Salt);
        var nonce = Convert.FromBase64String(envelope.Nonce);
        var ciphertext = Convert.FromBase64String(envelope.Ciphertext);
        var tag = Convert.FromBase64String(envelope.Tag);
        var plaintext = new byte[ciphertext.Length];
        byte[]? key = null;

        try
        {
            key = await DeriveKeyAsync(
                password,
                salt,
                envelope.MemorySizeKb,
                envelope.Iterations,
                envelope.Parallelism);

            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, BuildAssociatedData(envelope.Version));
            return Encoding.UTF8.GetString(plaintext);
        }
        catch (CryptographicException error)
        {
            throw new UnauthorizedAccessException("Incorrect password or damaged vault.", error);
        }
        finally
        {
            SensitiveBytes.Clear(plaintext);
            if (key is not null)
            {
                SensitiveBytes.Clear(key);
            }
        }
    }

    /// <summary>
    /// Rewrites a legacy vault in the deniable format, or leaves it exactly as it was.
    ///
    /// Never fatal: a wallet that unlocked correctly must not fail to open because a background
    /// upgrade could not be written. The migration proves the new bytes give back the SAME seed
    /// before it replaces anything, so the failure modes are "migrated" or "unchanged" — never
    /// "replaced with something that does not open".
    /// </summary>
    private async Task TryMigrateToDeniableAsync(
        string mnemonic, string password, CancellationToken cancellationToken)
    {
        try
        {
            // An old vault never had a key file, and upgrading its shape does not add one.
            var file = await Task.Run(
                () => DeniableVaultFormat.Create(mnemonic, password, Kdf(null)), cancellationToken);

            var check = await VerifyOpensAsync(file, password, cancellationToken);
            if (!string.Equals(check, mnemonic.Normalize(NormalizationForm.FormKD).Trim(), StringComparison.Ordinal))
            {
                return;   // would not round-trip: leave the original alone
            }

            await WriteAtomicAsync(file, cancellationToken);
        }
        catch
        {
            // A read-only directory, a full disk, a locked file: the wallet still works on the old
            // format, and losing the upgrade costs nothing. Losing the vault would cost everything.
        }
    }

    /// <summary>Opens the given bytes with the given password, or throws. Used before any write
    /// replaces a working vault.</summary>
    private async Task<string> VerifyOpensAsync(
        byte[] file, string password, CancellationToken cancellationToken)
    {
        var opened = await OpenAsync(file, password, KeyFileFactor.Current(), cancellationToken);
        return opened?.Secret ?? throw new InvalidOperationException(
            "The rewritten vault did not open with the password it was written for — refusing to replace the existing one.");
    }

    /// <summary>The deniable bytes for this vault, migrating a legacy file first if that is what is
    /// on disk. The password must open it, or nothing is returned.</summary>
    private async Task<(byte[] File, VaultKeyDerivation Kdf)> ReadDeniableOrMigrateAsync(
        string password, CancellationToken cancellationToken)
    {
        if (!Exists) throw new FileNotFoundException("Local wallet vault does not exist.", _vaultPath);

        var raw = await File.ReadAllBytesAsync(_vaultPath, cancellationToken);
        if (DeniableVaultFormat.IsWellFormed(raw))
        {
            // A wrong password here is the user's mistake, not a broken invariant — it has to arrive
            // as "incorrect password", the same answer every other wrong password gets.
            var opened = await OpenAsync(raw, password, KeyFileFactor.Current(), cancellationToken)
                ?? throw new UnauthorizedAccessException("Incorrect password or damaged vault.");
            return (raw, opened.Kdf);
        }

        // Legacy: unlocking migrates it, and then the file on disk is the format we need.
        await UnlockAsync(password, cancellationToken);
        raw = await File.ReadAllBytesAsync(_vaultPath, cancellationToken);
        if (!DeniableVaultFormat.IsWellFormed(raw))
        {
            throw new InvalidOperationException(
                "This vault could not be upgraded to the format a duress password needs. Check that its folder is writable.");
        }

        return (raw, Kdf(null));
    }

    private async Task WriteAtomicAsync(byte[] file, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_vaultPath)
            ?? throw new InvalidOperationException("Vault directory cannot be resolved.");
        Directory.CreateDirectory(directory);

        // Flushed to disk before it replaces the old vault, and owner-only (0600) from the moment it exists.
        await AtomicFile.WriteAllBytesAsync(_vaultPath, file, cancellationToken);
    }

    /// <summary>The wallet's real KDF, in the synchronous shape the vault format asks for; with a key
    /// file's secret mixed in when there is one.</summary>
    private static VaultKeyDerivation Kdf(byte[]? keyFileSecret, SessionVaultKeys? keys = null) => (password, salt, version) =>
    {
        var (memoryKb, passes) = version switch
        {
            DeniableVaultFormat.Version2 => (OldMemorySizeKb, OldIterations),
            DeniableVaultFormat.Version3 => (MemorySizeKb, Iterations),
            _ => throw new NotSupportedException($"Unsupported vault version: {version}."),
        };
        byte[] Derive() =>
            DeriveKeyAsync(password, salt, memoryKb, passes, Parallelism, keyFileSecret).GetAwaiter().GetResult();
        return keys is not null && keys.Serves(password, keyFileSecret)
            ? keys.Get(salt, version, keyFileSecret is not null, Derive)
            : Derive();
    };

    public void Delete()
    {
        if (Exists)
        {
            File.Delete(_vaultPath);
        }
    }

    private static async Task<byte[]> DeriveKeyAsync(
        string password,
        byte[] salt,
        int memorySizeKb,
        int iterations,
        int parallelism,
        byte[]? keyFileSecret = null)
    {
        var passwordBytes = Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormKC));
        try
        {
            using var argon2 = new Argon2id(passwordBytes)
            {
                Salt = salt,
                DegreeOfParallelism = parallelism,
                Iterations = iterations,
                MemorySize = memorySizeKb,
                KnownSecret = keyFileSecret,
            };
            return await argon2.GetBytesAsync(KeySize);
        }
        finally
        {
            SensitiveBytes.Clear(passwordBytes);
        }
    }

    private static byte[] BuildAssociatedData(int version) =>
        Encoding.UTF8.GetBytes($"UmbrellaWalletVault:v{version}");

    private static void ValidatePassword(string password)
    {
        if (password.Length < 12)
        {
            throw new ArgumentException("Vault password must contain at least 12 characters.", nameof(password));
        }
    }

    // Lives beside the app (see AppPaths) so the vault follows the drive it was installed to
    // instead of always landing on the system drive.
    private static string GetDefaultVaultPath() => AppPaths.VaultFile;

    private sealed record VaultEnvelope(
        int Version,
        string Salt,
        string Nonce,
        string Ciphertext,
        string Tag,
        int MemorySizeKb,
        int Iterations,
        int Parallelism);
}
