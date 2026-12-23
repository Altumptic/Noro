using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Umbrella.Wallet.Core.Seed;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Infrastructure;

/// <summary>Everything a backup carries, so a restore rebuilds the wallet as it was.</summary>
public sealed record VaultBackupContents(
    string Vault,
    string? WatchAddresses,
    string? Exchanges);

/// <summary>Why a backup check ended the way it did, so the UI can say it in the user's language
/// instead of showing this layer's English sentence (roadmap §8.2).</summary>
public enum VaultBackupReason
{
    Verified = 0,
    FileMissing,
    NotABackup,
    NoVault,
    WrongPassword,
    DamagedPhrase,
    CorruptVault,
}

/// <summary>
/// The outcome of verifying a backup — proof that it is actually restorable, without ever exposing
/// the seed. Carries only non-secret metadata.
/// </summary>
public sealed record VaultBackupVerification(
    bool Ok,
    string Message,
    DateTime? ExportedUtc = null,
    bool HasWatchAddresses = false,
    bool HasExchanges = false,
    VaultBackupReason Reason = VaultBackupReason.Verified,
    int OtherWallets = 0);

/// <summary>
/// Export and restore of the encrypted vault.
///
/// The backup is a copy of the already-encrypted vault plus the non-secret side files — it is
/// never decrypted on the way out, so the exported file is exactly as safe as the vault itself
/// and is useless without the password. That also means a backup can only be restored with the
/// password that made it; there is no recovery path, by design.
/// </summary>
public static class VaultBackup
{
    private const string Magic = "umbrella-backup-v1";

    /// <summary>
    /// The vault is BINARY since the deniable format arrived, so it travels base64-encoded under its
    /// own key. Older backups carry the JSON envelope as text under "vault" and still restore — a
    /// backup that stops working because the program moved on is not a backup.
    /// </summary>
    private const string VaultBytesKey = "vaultBase64";

    /// <summary>A watch-only wallet's sealed description, base64.</summary>
    private const string WatchSpecKey = "watchSpecBase64";

    /// <summary>
    /// The main wallet's watched addresses, as the sealed files they are on disk (file name → base64):
    /// they stay sealed in the backup and open only for the wallet that sealed them. A backup from before
    /// carries the plain list under "watchAddresses" instead, and still restores.
    /// </summary>
    private const string WatchedKey = "watchedSealed";

    /// <summary>
    /// Every wallet in the list besides the main one, each as the encrypted vault it is on disk. No names,
    /// colours or coin lists: those are private and sealed to this device, and the file travels.
    /// </summary>
    private const string OtherWalletsKey = "otherWallets";

    /// <summary>
    /// Present when the main wallet had been removed from the list: its vault still travels (an older version
    /// expects one there), but a restore never lists it again or puts it in place of a wallet that is there.
    /// </summary>
    private const string MainRemovedKey = "mainRemoved";

    private static bool MainWasRemoved(IReadOnlyDictionary<string, string?> bundle) =>
        bundle.TryGetValue(MainRemovedKey, out var mark) && !string.IsNullOrWhiteSpace(mark);

    /// <summary><paramref name="Watched"/> is the wallet's sealed watched-address files, by the tag in their
    /// name: the wallet gets a new id where it is restored, and the list opens with its secret, not its id.</summary>
    private sealed record OtherWallet(
        string Vault, string? WatchSpec = null, ulong? MoneroScanFrom = null,
        Dictionary<string, string>? Watched = null);

    /// <summary>The other wallets a bundle carries. An entry that is not a vault is left out.</summary>
    private static List<(byte[] Vault, byte[]? Spec, ulong? ScanFrom, List<(string Tag, byte[] File)> Watched)> OtherWalletsFrom(
        IReadOnlyDictionary<string, string?> bundle)
    {
        var found = new List<(byte[], byte[]?, ulong?, List<(string, byte[])>)>();
        if (!bundle.TryGetValue(OtherWalletsKey, out var json) || string.IsNullOrWhiteSpace(json)) return found;

        try
        {
            foreach (var row in JsonSerializer.Deserialize<List<OtherWallet?>>(json) ?? [])
            {
                if (string.IsNullOrWhiteSpace(row?.Vault)) continue;
                var vault = Convert.FromBase64String(row.Vault);
                if (!LooksLikeAVault(vault)) continue;
                var spec = string.IsNullOrWhiteSpace(row.WatchSpec) ? null : Convert.FromBase64String(row.WatchSpec);
                // A tag is 16 hex characters and nothing else: a name from a file never becomes a path.
                var watched = (row.Watched ?? [])
                    .Where(p => Regex.IsMatch(p.Key, "^[0-9a-f]{16}\\z"))
                    .Select(p => (p.Key, Convert.FromBase64String(p.Value)))
                    .ToList();
                found.Add((vault, spec, row.MoneroScanFrom, watched));
            }
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            // a damaged list: what was read before the damage still comes back
        }

        return found;
    }

    /// <summary>A sealed watched-address file of the main wallet — the only names a restore writes.</summary>
    public static bool IsMainWatchedFile(string name) => Regex.IsMatch(name, "^main-[0-9a-f]{16}\\.bin\\z");

    /// <summary>The vault bytes a bundle carries, whichever way it stored them.</summary>
    private static byte[]? VaultBytesFrom(IReadOnlyDictionary<string, string?> bundle)
    {
        if (bundle.TryGetValue(VaultBytesKey, out var b64) && !string.IsNullOrWhiteSpace(b64))
        {
            try { return Convert.FromBase64String(b64); }
            catch (FormatException) { return null; }
        }

        return bundle.TryGetValue("vault", out var text) && !string.IsNullOrWhiteSpace(text)
            ? Encoding.UTF8.GetBytes(text)
            : null;
    }

    /// <summary>Writes a backup bundle. Returns the byte count so the UI can confirm it wrote.</summary>
    public static async Task<(bool Ok, string Message)> ExportAsync(
        string destinationPath, CancellationToken ct = default, WalletRegistry? registry = null)
    {
        try
        {
            if (!File.Exists(AppPaths.VaultFile))
            {
                return (false, "There is no vault on this PC to back up yet.");
            }

            registry ??= new WalletRegistry();
            var others = new List<OtherWallet>();
            foreach (var wallet in registry.Wallets.Where(w => !w.IsLegacy))
            {
                var path = registry.VaultPathFor(wallet);
                if (!File.Exists(path)) continue;
                var watched = new Dictionary<string, string>();
                foreach (var file in WalletDataKey.FilesOf(WatchAddressStore.WatchedFolder, wallet.Id))
                    watched[Path.GetFileNameWithoutExtension(file)[^16..]] =
                        Convert.ToBase64String(await File.ReadAllBytesAsync(file, ct));
                others.Add(new OtherWallet(
                    Convert.ToBase64String(await File.ReadAllBytesAsync(path, ct)),
                    await ReadBytesAsBase64Async(WatchWalletFile.PathFor(path), ct),
                    wallet.MoneroScanFrom,
                    watched.Count > 0 ? watched : null));
            }

            var bundle = new Dictionary<string, string?>
            {
                ["magic"] = Magic,
                ["exportedUtc"] = DateTime.UtcNow.ToString("O"),
                [VaultBytesKey] = Convert.ToBase64String(
                    await File.ReadAllBytesAsync(AppPaths.VaultFile, ct)),
                [OtherWalletsKey] = others.Count > 0 ? JsonSerializer.Serialize(others) : null,
                [MainRemovedKey] = registry.Wallets.Any(w => w.IsLegacy) ? null : "yes",
                ["watchAddresses"] = await ReadIfPresentAsync(AppPaths.WatchAddressesFile, ct),
                [WatchedKey] = await MainWatchedFilesAsync(ct),
                // A watch-only wallet's description (H.5), sealed by the key its vault holds: without it
                // the restored vault would open a wallet that watches nothing.
                [WatchSpecKey] = await ReadBytesAsBase64Async(WatchWalletFile.PathFor(AppPaths.VaultFile), ct),
                // Encrypted with a key derived from the seed, so it stays sealed in the backup too.
                ["exchanges"] = await ReadBytesAsBase64Async(
                    Path.Combine(AppPaths.DataRoot, "exchanges.bin"), ct),
            };

            var json = JsonSerializer.Serialize(bundle, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(destinationPath, json, ct);

            var size = new FileInfo(destinationPath).Length;
            var listed = registry.Wallets.Count;
            var count = listed > 1 ? $" · {listed} wallets" : "";
            return (true, $"Backup written · {size:N0} bytes{count} · still encrypted with your password");
        }
        catch (Exception ex)
        {
            return (false, $"Backup failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Verifies that a backup is genuinely restorable: it parses, its embedded vault decrypts with
    /// the given password, and the result is a valid BIP39 recovery phrase. Proves the backup is
    /// usable BEFORE the user relies on it — a backup that cannot be decrypted is worthless. Touches
    /// nothing in the live data directory and never returns or logs the seed.
    /// </summary>
    public static async Task<VaultBackupVerification> VerifyAsync(
        string sourcePath, string password, CancellationToken ct = default)
    {
        if (!File.Exists(sourcePath))
            return new VaultBackupVerification(false, "That backup file does not exist.",
                Reason: VaultBackupReason.FileMissing);

        Dictionary<string, string?>? bundle;
        try
        {
            bundle = JsonSerializer.Deserialize<Dictionary<string, string?>>(
                await File.ReadAllTextAsync(sourcePath, ct));
        }
        catch
        {
            return new VaultBackupVerification(false, "That file is not a Phobia backup.",
                Reason: VaultBackupReason.NotABackup);
        }

        if (bundle is null || !bundle.TryGetValue("magic", out var magic) || magic != Magic)
            return new VaultBackupVerification(false, "That file is not a Phobia backup.",
                Reason: VaultBackupReason.NotABackup);

        var vaultBytes = VaultBytesFrom(bundle);
        if (vaultBytes is null || vaultBytes.Length == 0)
            return new VaultBackupVerification(false, "The backup does not contain a vault.",
                Reason: VaultBackupReason.NoVault);

        DateTime? exportedUtc = null;
        if (bundle.TryGetValue("exportedUtc", out var exported) &&
            DateTime.TryParse(exported, null, System.Globalization.DateTimeStyles.RoundtripKind, out var parsed))
            exportedUtc = parsed;

        var hasWatch = (bundle.TryGetValue("watchAddresses", out var w) && !string.IsNullOrWhiteSpace(w)) ||
                       (bundle.TryGetValue(WatchedKey, out var sealedWatch) && !string.IsNullOrWhiteSpace(sealedWatch));
        var hasExchanges = bundle.TryGetValue("exchanges", out var e) && !string.IsNullOrWhiteSpace(e);

        // Which vaults hold what the backup gives back: the main one — or, when that wallet had been removed, the
        // others, and it last.
        var others = OtherWalletsFrom(bundle);
        var mainSpec = bundle.TryGetValue(WatchSpecKey, out var spec) && !string.IsNullOrWhiteSpace(spec)
            ? TryBase64(spec)
            : null;
        var candidates = new List<(byte[] Vault, byte[]? Spec)> { (vaultBytes, mainSpec) };
        // A removed main wallet is not listed by a restore, so its password verifies nothing the restore would show.
        if (MainWasRemoved(bundle) && others.Count > 0)
            candidates = others.Select(o => (o.Vault, o.Spec)).ToList();
        var otherWallets = MainWasRemoved(bundle) && others.Count > 0 ? others.Count - 1 : others.Count;

        var reason = VaultBackupReason.WrongPassword;
        var watchOnly = false;
        for (var i = 0; i < candidates.Count; i++)
        {
            var (found, holdsAKey) = await CheckVaultAsync(candidates[i].Vault, candidates[i].Spec, password, ct);
            if (i == 0 || found != VaultBackupReason.WrongPassword) (reason, watchOnly) = (found, holdsAKey);
            if (found != VaultBackupReason.WrongPassword) break;
        }

        var message = reason switch
        {
            VaultBackupReason.Verified when watchOnly => "Backup verified — it decrypts with this password and holds a watch-only wallet.",
            VaultBackupReason.Verified => "Backup verified — it decrypts with this password and holds a valid recovery phrase.",
            VaultBackupReason.WrongPassword => "Could not decrypt the backup — wrong password, or the backup is damaged.",
            VaultBackupReason.DamagedPhrase when watchOnly => "The backup holds a watch-only wallet, but not what it watches — the backup is damaged.",
            VaultBackupReason.DamagedPhrase => "The backup decrypted, but its recovery phrase is not valid — the backup is damaged.",
            _ => "The backup's vault is corrupt or from an unsupported version.",
        };
        return new VaultBackupVerification(reason == VaultBackupReason.Verified, message, exportedUtc, hasWatch,
            hasExchanges, reason, reason == VaultBackupReason.Verified ? otherWallets : 0);
    }

    private static byte[]? TryBase64(string text)
    {
        try { return Convert.FromBase64String(text); }
        catch (FormatException) { return null; }
    }

    /// <summary>Opens one vault of a backup by the real unlock path, on a throwaway copy, so nothing live is
    /// touched. What it holds is checked and dropped, never surfaced.</summary>
    private static async Task<(VaultBackupReason Reason, bool WatchOnly)> CheckVaultAsync(
        byte[] vaultBytes, byte[]? spec, string password, CancellationToken ct)
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"umbrella-verify-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllBytesAsync(tempPath, vaultBytes, ct);
            var mnemonic = await new EncryptedFileSeedVault(tempPath).UnlockAsync(password, ct);

            // A watch-only wallet holds a key, not a phrase: verified when it opens its description.
            if (WatchWalletFile.IsWatchSecret(mnemonic))
            {
                if (spec is null) return (VaultBackupReason.DamagedPhrase, true);
                await File.WriteAllBytesAsync(WatchWalletFile.PathFor(tempPath), spec, ct);
                try
                {
                    WatchWalletFile.Load(tempPath, mnemonic);
                }
                catch
                {
                    return (VaultBackupReason.DamagedPhrase, true);
                }

                return (VaultBackupReason.Verified, true);
            }

            return new Bip39MnemonicService().Validate(mnemonic).IsValid
                ? (VaultBackupReason.Verified, false)
                : (VaultBackupReason.DamagedPhrase, false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or ArgumentException)
        {
            // The vault password must be ≥12 chars; a shorter one can never be correct.
            return (VaultBackupReason.WrongPassword, false);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or FormatException)
        {
            return (VaultBackupReason.CorruptVault, false);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }
            try { if (File.Exists(WatchWalletFile.PathFor(tempPath))) File.Delete(WatchWalletFile.PathFor(tempPath)); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// Restores a backup over the current data directory. The existing vault is moved aside
    /// rather than deleted, so a mistaken restore is recoverable.
    /// </summary>
    public static async Task<(bool Ok, string Message)> RestoreAsync(
        string sourcePath, CancellationToken ct = default, WalletRegistry? registry = null)
    {
        try
        {
            if (!File.Exists(sourcePath)) return (false, "That backup file does not exist.");

            var json = await File.ReadAllTextAsync(sourcePath, ct);
            Dictionary<string, string?>? bundle;
            try
            {
                bundle = JsonSerializer.Deserialize<Dictionary<string, string?>>(json);
            }
            catch
            {
                return (false, "That file is not a Phobia backup.");
            }

            if (bundle is null ||
                !bundle.TryGetValue("magic", out var magic) || magic != Magic)
            {
                return (false, "That file is not a Phobia backup.");
            }

            var vaultBytes = VaultBytesFrom(bundle);
            if (vaultBytes is null || vaultBytes.Length == 0)
            {
                return (false, "The backup does not contain a vault.");
            }

            // Check it IS a vault before touching anything on disk — either the deniable binary
            // format or the older JSON envelope.
            if (!LooksLikeAVault(vaultBytes))
            {
                return (false, "The backup's vault looks corrupt.");
            }

            Directory.CreateDirectory(AppPaths.DataRoot);
            registry ??= new WalletRegistry();
            registry.ReloadFromDisk();

            // A main wallet that had been removed when the backup was made comes back only where there is no
            // vault in its place, and then as removed. Where there is one, it stays as it is: only the others come.
            var mainRemoved = MainWasRemoved(bundle) && OtherWalletsFrom(bundle).Count > 0;
            if (MainWasRemoved(bundle) && File.Exists(AppPaths.VaultFile))
            {
                if (!mainRemoved)
                    return (false, "The backup's other wallets cannot be read, and its main wallet had been removed. Nothing was changed.");
                var brought = await AddOtherWalletsAsync(registry, OtherWalletsFrom(bundle), ct);
                return (true, Restored(brought, plainListLeftOut: false));
            }

            // The current vault is COPIED aside, then replaced in one move: moving it away first and
            // writing the new one after left no vault at all whenever that write failed.
            if (File.Exists(AppPaths.VaultFile))
            {
                var aside = $"{AppPaths.VaultFile}.replaced-{DateTime.UtcNow:yyyyMMddHHmmss}";
                File.Copy(AppPaths.VaultFile, aside);
            }

            var sameVault = File.Exists(AppPaths.VaultFile) &&
                            File.ReadAllBytes(AppPaths.VaultFile).AsSpan().SequenceEqual(vaultBytes);
            // The new vault is on the disk before anything is set aside: a write that fails changes nothing.
            var incoming = AppPaths.VaultFile + ".incoming";
            await AtomicFile.WriteAllBytesAsync(incoming, vaultBytes, ct);
            string? keptId;
            try
            {
                // A removed main wallet waiting on this device keeps its place under Removed, with its watch list.
                keptId = sameVault ? null : registry.SetAsideRemovedMain();
                File.Move(incoming, AppPaths.VaultFile, overwrite: true);
            }
            finally
            {
                if (File.Exists(incoming)) File.Delete(incoming);
            }

            // The description of a watch-only wallet goes back beside its vault; one left from the
            // wallet just replaced is moved aside with it, never mixed with another wallet's key.
            var specPath = WatchWalletFile.PathFor(AppPaths.VaultFile);
            if (File.Exists(specPath)) File.Move(specPath, $"{specPath}.replaced-{DateTime.UtcNow:yyyyMMddHHmmss}");
            if (bundle.TryGetValue(WatchSpecKey, out var spec) && !string.IsNullOrWhiteSpace(spec))
                await AtomicFile.WriteAllBytesAsync(specPath, Convert.FromBase64String(spec), ct);

            // The watch lists of the wallet just replaced go aside with its vault (the moved names no longer
            // match a list's name), so the restored wallet reads only what its own backup carried.
            var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            foreach (var old in WalletDataKey.FilesOf(WatchAddressStore.WatchedFolder, "main"))
                File.Move(old, keptId is null
                    ? $"{old}.replaced-{stamp}"
                    : Path.Combine(WatchAddressStore.WatchedFolder,
                        $"{WalletDataKey.SafeId(keptId)}-{Path.GetFileNameWithoutExtension(old)[^16..]}.bin"));

            // A plain list from a backup made before Beta 7 is not written back: nothing can tell which of
            // the wallets behind this vault (the real one, the duress decoy, a passphrase wallet) it belonged
            // to, and handing it to whichever opened first showed the real list in the decoy.
            LegacyRecords.DiscardFile(AppPaths.WatchAddressesFile);
            var plainListLeftOut = bundle.TryGetValue("watchAddresses", out var watch) && !string.IsNullOrWhiteSpace(watch);

            if (bundle.TryGetValue(WatchedKey, out var watched) && !string.IsNullOrWhiteSpace(watched))
            {
                var files = JsonSerializer.Deserialize<Dictionary<string, string>>(watched) ?? new();
                Directory.CreateDirectory(WatchAddressStore.WatchedFolder);
                foreach (var (name, base64) in files)
                {
                    if (!IsMainWatchedFile(name)) continue;   // a name is never allowed to become a path
                    await AtomicFile.WriteAllBytesAsync(
                        Path.Combine(WatchAddressStore.WatchedFolder, name), Convert.FromBase64String(base64), ct);
                }
            }

            if (bundle.TryGetValue("exchanges", out var exchanges) && !string.IsNullOrWhiteSpace(exchanges))
            {
                await AtomicFile.WriteAllBytesAsync(
                    Path.Combine(AppPaths.DataRoot, "exchanges.bin"), Convert.FromBase64String(exchanges), ct);
            }

            // The other wallets are added, never written over one that is here; the main one, whose password
            // the message names, is the one selected.
            registry.ReloadFromDisk();
            registry.MainRestored(sameVault);
            var added = await AddOtherWalletsAsync(registry, OtherWalletsFrom(bundle), ct);
            if (registry.Wallets.FirstOrDefault(w => w.IsLegacy) is { } main)
            {
                registry.SetActive(main.Id);
                if (mainRemoved && registry.Wallets.FirstOrDefault(w => !w.IsLegacy) is { } other)
                {
                    registry.SetActive(other.Id);
                    registry.Remove(main.Id);
                }
            }

            return (true, Restored(added, plainListLeftOut));
        }
        catch (Exception ex)
        {
            return (false, $"Restore failed: {ex.Message}");
        }
    }

    private static string Restored(int added, bool plainListLeftOut)
    {
        var done = "Backup restored · unlock with the password that made it";
        if (added > 0) done += $". {added} more wallets were added to the list; each opens with its own password";
        if (plainListLeftOut)
            done += ". Its watched addresses come from an older version and were not restored: add them again.";
        return done;
    }

    private static async Task<int> AddOtherWalletsAsync(
        WalletRegistry registry,
        List<(byte[] Vault, byte[]? Spec, ulong? ScanFrom, List<(string Tag, byte[] File)> Watched)> others,
        CancellationToken ct)
    {
        // A wallet already in the list, byte for byte, is not added a second time.
        var here = new HashSet<string>();
        foreach (var wallet in registry.Wallets)
        {
            var path = registry.VaultPathFor(wallet);
            if (File.Exists(path)) here.Add(Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path, ct))));
        }

        var added = 0;
        foreach (var (vault, spec, scanFrom, watched) in others)
        {
            if (!here.Add(Convert.ToHexString(SHA256.HashData(vault)))) continue;

            var entry = registry.Add($"Wallet {registry.Wallets.Count + 1}");
            var path = registry.VaultPathFor(entry);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await AtomicFile.WriteAllBytesAsync(path, vault, ct);
            if (spec is not null) await AtomicFile.WriteAllBytesAsync(WatchWalletFile.PathFor(path), spec, ct);
            if (scanFrom is not null) registry.SetMoneroScanFrom(entry.Id, scanFrom);
            foreach (var (tag, file) in watched)
            {
                Directory.CreateDirectory(WatchAddressStore.WatchedFolder);
                await AtomicFile.WriteAllBytesAsync(
                    Path.Combine(WatchAddressStore.WatchedFolder, $"{WalletDataKey.SafeId(entry.Id)}-{tag}.bin"), file, ct);
            }

            added++;
        }

        return added;
    }

    /// <summary>True for either vault format: the deniable binary file, or the legacy JSON envelope.</summary>
    private static bool LooksLikeAVault(byte[] bytes)
    {
        if (DeniableVaultFormat.IsWellFormed(bytes)) return true;

        try
        {
            using var probe = JsonDocument.Parse(Encoding.UTF8.GetString(bytes));
            return probe.RootElement.TryGetProperty("Version", out _)
                   || probe.RootElement.TryGetProperty("version", out _);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>A default filename that sorts by date and says what it is.</summary>
    public static string SuggestedFileName() =>
        $"umbrella-backup-{DateTime.Now:yyyy-MM-dd-HHmm}.json";

    private static async Task<string?> MainWatchedFilesAsync(CancellationToken ct)
    {
        var files = WalletDataKey.FilesOf(WatchAddressStore.WatchedFolder, "main").ToList();
        if (files.Count == 0) return null;
        var map = new Dictionary<string, string>();
        foreach (var file in files)
            map[Path.GetFileName(file)] = Convert.ToBase64String(await File.ReadAllBytesAsync(file, ct));
        return JsonSerializer.Serialize(map);
    }

    private static async Task<string?> ReadIfPresentAsync(string path, CancellationToken ct) =>
        File.Exists(path) ? await File.ReadAllTextAsync(path, ct) : null;

    private static async Task<string?> ReadBytesAsBase64Async(string path, CancellationToken ct) =>
        File.Exists(path) ? Convert.ToBase64String(await File.ReadAllBytesAsync(path, ct)) : null;
}
