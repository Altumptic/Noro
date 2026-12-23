using System.Text;
using System.Text.Json;

namespace Umbrella.Wallet.Infrastructure;

/// <summary>One wallet in the registry. <see cref="IsLegacy"/> marks the original single vault, which
/// keeps its historic path (<c>data/vault.json</c>); every other wallet lives under <c>data/wallets/</c>.</summary>
/// <summary><see cref="Coins"/> restricts which coins a wallet shows (null/empty = all coins).</summary>
/// <summary><see cref="MoneroScanFrom"/>: for a wallet imported from a Monero 25-word seed, the block its
/// Monero wallet starts scanning from (the seed itself does not say how old it is). Null = from the start.</summary>
/// <summary><see cref="Avatar"/>: the picture the wallet is shown with — null for its initial, "art:…" for one of
/// the built-in ones, "img:…" for the user's own, a small PNG. Kept here, sealed with the name, and not with the
/// wallet's secret: the lock of one password says nothing about which wallet is behind it.</summary>
public sealed record WalletEntry(
    string Id, string Label, bool IsLegacy, string? Color = null, IReadOnlyList<string>? Coins = null,
    ulong? MoneroScanFrom = null, string? Avatar = null);

/// <summary>A wallet taken out of the list. Its encrypted vault is kept on this device, so it can be put
/// back; only a full data wipe deletes it.</summary>
public sealed record RemovedWallet(
    string Key, string Label, string? Color, DateTimeOffset RemovedAt, string? Avatar = null);

/// <summary>
/// Binance-style multi-wallet registry. Tracks several independent wallets — each its own
/// password-encrypted seed vault — and which one is active. It never touches the seeds themselves
/// (that stays with <see cref="EncryptedFileSeedVault"/>); it only records labels, ids and the
/// active selection, and resolves each wallet's vault path.
///
/// Safety invariants:
///  • The pre-existing single vault is always preserved and, once present, registered as the first
///    "Main wallet" — upgrading never moves or rewrites it.
///  • Adding a wallet is purely additive; it can never overwrite another wallet's vault.
///  • The active wallet can't be removed, and removing a wallet never deletes its vault: the file is
///    moved to <c>wallets/removed/</c> (the main wallet's stays where it is) and can be restored. Only a full
///    data wipe deletes it.
/// </summary>
public sealed class WalletRegistry
{
    private readonly string _indexPath;
    private readonly string _legacyVaultPath;
    private readonly Func<string, string> _managedVaultPath;
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly List<WalletEntry> _wallets = [];
    private string? _activeId;

    // Names this device could not open (the list came from another computer), by wallet id. Written back
    // as they are, so moving the data home brings the names back.
    private readonly Dictionary<string, string> _unopened = new();

    private const string SealPurpose = "wallet-list";
    private const string UnnamedWallet = "Wallet";
    private const string MainWalletName = "Main wallet";

    /// <summary>The key a removed main wallet waits under. Its vault stays at its own path.</summary>
    private const string MainRemovedKey = "main-wallet";

    /// <summary>The longest picture the list will keep: a small PNG, well over what the app makes.</summary>
    public const int MaxAvatarLength = 200_000;

    private sealed record Private(string? Label, string? Color, List<string>? Coins, string? Avatar = null);

    /// <summary>A wallet's name, colour, coin list and picture as they go to disk: sealed with this device's
    /// key where there is one, otherwise as they are.</summary>
    private static (string? Label, string? Color, List<string>? Coins, string? Avatar, string? Sealed) Hide(
        string? label, string? color, List<string>? coins, string? avatar) =>
        LocalSeal.TrySeal(JsonSerializer.Serialize(new Private(label, color, coins, avatar), JsonOptions), SealPurpose) is { } s
            ? (null, null, null, null, s)
            : (label, color, coins, avatar, null);

    private static Private? Reveal(string sealedText)
    {
        try
        {
            return LocalSeal.TryOpen(sealedText, SealPurpose) is { } text
                ? JsonSerializer.Deserialize<Private>(text, JsonOptions)
                : null;
        }
        catch
        {
            return null;
        }
    }

    public WalletRegistry()
        : this(AppPaths.WalletsIndexFile, AppPaths.VaultFile, AppPaths.WalletVaultFile)
    {
    }

    public WalletRegistry(string indexPath, string legacyVaultPath, Func<string, string> managedVaultPath)
    {
        _indexPath = indexPath;
        _legacyVaultPath = legacyVaultPath;
        _managedVaultPath = managedVaultPath;
        Load();
    }

    /// <summary>Re-reads the registry from disk. Used after a full data wipe, when every vault file is
    /// gone and the in-memory list must reflect the now-empty state.</summary>
    public void ReloadFromDisk() => Load();

    public IReadOnlyList<WalletEntry> Wallets => _wallets;

    /// <summary>The folder this device's wallets live in (the main vault's): what a full wipe empties.</summary>
    public string DataDirectory => Path.GetDirectoryName(Path.GetFullPath(_legacyVaultPath)) ?? ".";

    /// <summary>
    /// Every vault file on this device a password could open: each listed wallet's, and each removed
    /// one's — a removed wallet can be put back, and unlocked, at any time.
    /// </summary>
    public IReadOnlyList<string> EveryVaultFile()
    {
        var files = new List<string>();
        foreach (var w in _wallets)
        {
            var path = VaultPathFor(w);
            if (File.Exists(path)) files.Add(path);
        }

        // The main wallet's vault stays in place when it is removed from the list, and can be put back.
        if (File.Exists(_legacyVaultPath) && !files.Contains(_legacyVaultPath)) files.Add(_legacyVaultPath);

        try
        {
            if (Directory.Exists(RemovedDir)) files.AddRange(Directory.EnumerateFiles(RemovedDir, "*.vault.json"));
        }
        catch
        {
            // an unreadable folder holds nothing this can check
        }

        return files;
    }

    /// <summary>The selected wallet, or the first one, or null when no wallet exists yet.</summary>
    public WalletEntry? Active =>
        _wallets.FirstOrDefault(w => w.Id == _activeId) ?? _wallets.FirstOrDefault();

    public bool HasAnyWallet => _wallets.Count > 0;

    /// <summary>Absolute path to a wallet's encrypted vault file.</summary>
    public string VaultPathFor(WalletEntry entry) =>
        entry.IsLegacy ? _legacyVaultPath : _managedVaultPath(entry.Id);

    /// <summary>Path the very first wallet should be created at when the registry is empty — the legacy
    /// location, so a fresh install writes exactly where every prior version did.</summary>
    public string FirstWalletVaultPath => _legacyVaultPath;

    /// <summary>Registers the first wallet (the legacy vault) after it has been created on a fresh
    /// install. No-op if a legacy wallet is already present.</summary>
    public WalletEntry EnsureLegacyRegistered(string label = MainWalletName)
    {
        var existing = _wallets.FirstOrDefault(w => w.IsLegacy);
        if (existing is not null) return existing;

        var entry = new WalletEntry("main", label, IsLegacy: true);
        _wallets.Insert(0, entry);
        _activeId ??= entry.Id;
        Save();
        return entry;
    }

    /// <summary>Creates a new managed wallet entry (its vault must then be written at
    /// <see cref="VaultPathFor"/>). Does not change the active selection.</summary>
    public WalletEntry Add(string label)
    {
        var clean = string.IsNullOrWhiteSpace(label) ? "Wallet" : label.Trim();
        var id = NewId();
        var entry = new WalletEntry(id, clean, IsLegacy: false);
        _wallets.Add(entry);
        Save();
        return entry;
    }

    public void SetActive(string id)
    {
        if (_wallets.Any(w => w.Id == id))
        {
            _activeId = id;
            Save();
        }
    }

    public void Rename(string id, string label)
    {
        var i = _wallets.FindIndex(w => w.Id == id);
        if (i < 0) return;
        var clean = string.IsNullOrWhiteSpace(label) ? _wallets[i].Label : label.Trim();
        _wallets[i] = _wallets[i] with { Label = clean };
        _unopened.Remove(id);
        Save();
    }

    /// <summary>Takes a wallet out of the list. A managed wallet's vault is MOVED to
    /// <c>wallets/removed/</c>, never deleted — one click used to erase a wallet's only copy of its
    /// encrypted seed. The main wallet is de-registered and <c>data/vault.json</c> stays where it is; both
    /// wait under <see cref="Removed"/>. Throws when asked to remove the active wallet.</summary>
    public void Remove(string id)
    {
        var entry = _wallets.FirstOrDefault(w => w.Id == id);
        if (entry is null) return;
        if (entry.Id == Active?.Id)
        {
            throw new InvalidOperationException("Switch to another wallet before removing this one.");
        }

        _wallets.Remove(entry);
        if (_activeId == id) _activeId = _wallets.FirstOrDefault()?.Id;

        if (entry.IsLegacy)
        {
            if (File.Exists(_legacyVaultPath))
            {
                var waiting = LoadRemoved().Where(r => r.Key != MainRemovedKey).ToList();
                waiting.Add(RowFor(MainRemovedKey, entry));
                SaveRemoved(waiting);
            }
        }
        else
        {
            var path = _managedVaultPath(entry.Id);
            if (File.Exists(path))
            {
                // Kept, not deleted. If the move fails the wallet stays in the list: a removal that could
                // lose the vault is not a removal this registry makes.
                var key = $"{entry.Id}-{DateTime.UtcNow:yyyyMMddHHmmss}";
                Directory.CreateDirectory(RemovedDir);
                File.Move(path, Path.Combine(RemovedDir, key + ".vault.json"));
                // A watch-only wallet's description travels with its vault, both ways.
                if (File.Exists(WatchWalletFile.PathFor(path)))
                    File.Move(WatchWalletFile.PathFor(path), WatchWalletFile.PathFor(Path.Combine(RemovedDir, key + ".vault.json")));
                var removed = LoadRemoved();
                removed.Add(RowFor(key, entry));
                SaveRemoved(removed);
            }
        }

        Save();
    }

    /// <summary>Wallets taken out of the list whose vaults are still on this device, newest first.</summary>
    public IReadOnlyList<RemovedWallet> Removed =>
        LoadRemoved()
            .Where(r => File.Exists(RemovedVaultPath(r.Key)) && !(r.Key == MainRemovedKey && _wallets.Any(w => w.IsLegacy)))
            .OrderByDescending(r => r.RemovedAt)
            .Select(r => new RemovedWallet(
                r.Key, r.Label ?? (r.Key == MainRemovedKey ? MainWalletName : UnnamedWallet), r.Color, r.RemovedAt, r.Avatar))
            .ToList();

    private string RemovedVaultPath(string key) =>
        key == MainRemovedKey ? _legacyVaultPath : Path.Combine(RemovedDir, key + ".vault.json");

    private RemovedRow RowFor(string key, WalletEntry entry) => new(
        key, entry.Id, entry.Label, entry.Color, entry.Coins?.ToList(), entry.MoneroScanFrom, DateTimeOffset.UtcNow,
        _unopened.GetValueOrDefault(entry.Id), entry.Avatar);

    private static WalletEntry MainFrom(RemovedRow row) => new(
        row.Id, row.Label ?? MainWalletName, IsLegacy: true, row.Color, row.Coins, row.MoneroScanFrom, row.Avatar);

    /// <summary>
    /// Before another vault takes the main wallet's place: a main wallet waiting under Removed moves to the
    /// removed folder with its row, so it can still be put back. Returns the id it will come back under, or null
    /// when nothing was waiting.
    /// </summary>
    public string? SetAsideRemovedMain()
    {
        if (_wallets.Any(w => w.IsLegacy) || !File.Exists(_legacyVaultPath)) return null;
        var removed = LoadRemoved();
        var at = removed.FindIndex(r => r.Key == MainRemovedKey);
        if (at < 0) return null;

        // A new id: "main" is the one the wallet taking its place will have.
        var id = NewId();
        var key = $"{id}-{DateTime.UtcNow:yyyyMMddHHmmss}";
        var target = Path.Combine(RemovedDir, key + ".vault.json");
        Directory.CreateDirectory(RemovedDir);
        File.Copy(_legacyVaultPath, target);
        if (File.Exists(WatchWalletFile.PathFor(_legacyVaultPath)))
            File.Copy(WatchWalletFile.PathFor(_legacyVaultPath), WatchWalletFile.PathFor(target));

        removed[at] = removed[at] with { Key = key, Id = id };
        SaveRemoved(removed);
        CopyRecords(to: id);
        return id;
    }

    /// <summary>
    /// The main wallet's sealed records, copied under the id it will come back with: how far it has handed out
    /// addresses above all, without which money on a far address is not looked for. Copied, not moved — a file
    /// is sealed by the wallet's secret, not its id, and the wallet taking its place may hold the same one.
    /// Watched addresses travel with the backup code that owns them.
    /// </summary>
    private void CopyRecords(string to)
    {
        foreach (var store in new[] { "addresses", "history", "activity", "swaps", "balances", "found" })
        {
            var folder = Path.Combine(DataDirectory, store);
            foreach (var file in WalletDataKey.FilesOf(folder, "main"))
            {
                try
                {
                    File.Copy(file, Path.Combine(folder, to + Path.GetFileName(file)["main".Length..]), overwrite: false);
                }
                catch (IOException)
                {
                    // already there, or unreadable: the wallet itself is safe either way
                }
            }
        }
    }

    /// <summary>
    /// After the main wallet's vault was written from a backup: it is listed again if it had been removed,
    /// and when it is not the very vault that was there before, it starts without the name, colour, coin
    /// list, picture and Monero scan height of the wallet it replaced. A scan height kept from another
    /// wallet would skip that wallet's money.
    /// </summary>
    public void MainRestored(bool sameVault)
    {
        var removed = LoadRemoved();
        var row = removed.FirstOrDefault(r => r.Key == MainRemovedKey);
        var at = _wallets.FindIndex(w => w.IsLegacy);
        if (at < 0)
        {
            var entry = sameVault && row is not null ? MainFrom(row) : new WalletEntry("main", MainWalletName, IsLegacy: true);
            _wallets.Insert(0, entry);
            if (sameVault && row?.Sealed is { } kept) _unopened[entry.Id] = kept;
        }
        else if (!sameVault)
        {
            _wallets[at] = new WalletEntry(_wallets[at].Id, MainWalletName, IsLegacy: true);
            _unopened.Remove(_wallets[at].Id);
        }

        if (row is not null)
        {
            removed.Remove(row);
            SaveRemoved(removed);
        }

        Save();
    }

    /// <summary>Puts a removed wallet back in the list, its vault back where wallets live. Its old id is
    /// kept unless something has taken it since. Returns null when there is nothing to restore.</summary>
    public WalletEntry? Restore(string key)
    {
        var removed = LoadRemoved();
        var row = removed.FirstOrDefault(r => r.Key == key);
        var source = RemovedVaultPath(key);
        if (row is null || !File.Exists(source)) return null;

        if (key == MainRemovedKey)
        {
            if (_wallets.Any(w => w.IsLegacy)) return null;
            var main = MainFrom(row);
            _wallets.Insert(0, main);
            if (row.Sealed is not null) _unopened[main.Id] = row.Sealed;
            Save();
            removed.Remove(row);
            SaveRemoved(removed);
            return main;
        }

        var id = _wallets.Any(w => w.Id == row.Id) || File.Exists(_managedVaultPath(row.Id)) ? NewId() : row.Id;
        var target = _managedVaultPath(id);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(source, target);
        if (File.Exists(WatchWalletFile.PathFor(source)))
            File.Move(WatchWalletFile.PathFor(source), WatchWalletFile.PathFor(target));

        var entry = new WalletEntry(
            id, row.Label ?? UnnamedWallet, IsLegacy: false, row.Color, row.Coins, row.MoneroScanFrom, row.Avatar);
        _wallets.Add(entry);
        if (row.Sealed is not null) _unopened[id] = row.Sealed;
        Save();
        removed.Remove(row);
        SaveRemoved(removed);
        return entry;
    }

    /// <summary>Where removed wallets' vaults wait, beside the live ones.</summary>
    private string RemovedDir => Path.Combine(Path.GetDirectoryName(_managedVaultPath("probe"))!, "removed");

    private string RemovedIndexPath => Path.Combine(RemovedDir, "removed.json");

    // Read once and kept: the list is asked for on every redraw of the wallets, and each row is unsealed.
    private List<RemovedRow>? _removedCache;

    private List<RemovedRow> LoadRemoved()
    {
        if (_removedCache is { } known) return [.. known];
        try
        {
            var rows = File.Exists(RemovedIndexPath)
                ? JsonSerializer.Deserialize<List<RemovedRow>>(File.ReadAllText(RemovedIndexPath), JsonOptions) ?? []
                : [];
            _removedCache = rows.Select(r => r.Sealed is { } s && Reveal(s) is { } p
                    ? r with { Label = p.Label, Color = p.Color, Coins = p.Coins, Avatar = p.Avatar, Sealed = null }
                    : r)
                .ToList();
            return [.. _removedCache];
        }
        catch
        {
            return [];
        }
    }

    private void SaveRemoved(List<RemovedRow> rows)
    {
        Directory.CreateDirectory(RemovedDir);
        var hidden = rows.Select(r =>
        {
            if (r.Sealed is not null) return r with { Label = null, Color = null, Coins = null, Avatar = null };
            var (label, color, coins, avatar, s) = Hide(r.Label, r.Color, r.Coins, r.Avatar);
            return r with { Label = label, Color = color, Coins = coins, Avatar = avatar, Sealed = s };
        }).ToList();
        _removedCache = null;
        AtomicFile.WriteAllText(RemovedIndexPath, JsonSerializer.Serialize(hidden, JsonOptions));
    }

    private sealed record RemovedRow(
        string Key, string Id, string? Label, string? Color, List<string>? Coins, ulong? MoneroScanFrom,
        DateTimeOffset RemovedAt, string? Sealed = null, string? Avatar = null);

    // --- Persistence ---------------------------------------------------------

    private void Load()
    {
        _wallets.Clear();
        _unopened.Clear();
        _removedCache = null;
        _activeId = null;
        var inTheClear = false;

        try
        {
            if (File.Exists(_indexPath))
            {
                var index = JsonSerializer.Deserialize<IndexFile>(
                    File.ReadAllText(_indexPath), JsonOptions);
                if (index?.Wallets is not null)
                {
                    foreach (var row in index.Wallets)
                    {
                        if (string.IsNullOrWhiteSpace(row.Id)) continue;
                        var (label, color, coins, avatar) = (row.Label, row.Color, row.Coins, row.Avatar);
                        if (row.Sealed is { } s)
                        {
                            if (Reveal(s) is { } p) (label, color, coins, avatar) = (p.Label, p.Color, p.Coins, p.Avatar);
                            else _unopened[row.Id] = s;
                        }
                        else if (label is not null)
                        {
                            inTheClear = true;
                        }

                        _wallets.Add(new WalletEntry(
                            row.Id, label ?? (row.Legacy ? MainWalletName : UnnamedWallet), row.Legacy, color, coins,
                            row.MoneroScanFrom, avatar));
                    }
                    _activeId = index.Active;
                }
            }
        }
        catch
        {
            // A corrupt index must never lock the user out: fall back to legacy-vault detection below.
            _wallets.Clear();
            _activeId = null;
        }

        // Defensive: if the legacy vault exists on disk but isn't represented (fresh upgrade, or a
        // damaged index), register it as the first wallet so the user's funds are always reachable. One the
        // user removed stays under Removed wallets while there is another wallet to open.
        if (File.Exists(_legacyVaultPath) && !_wallets.Any(w => w.IsLegacy))
        {
            var removed = LoadRemoved();
            var row = removed.FirstOrDefault(r => r.Key == MainRemovedKey);
            if (row is null || _wallets.Count == 0)
            {
                var main = row is null ? new WalletEntry("main", MainWalletName, IsLegacy: true) : MainFrom(row);
                _wallets.Insert(0, main);
                _activeId ??= main.Id;
                if (row?.Sealed is { } kept) _unopened[main.Id] = kept;
                Save();
                if (row is not null)
                {
                    removed.Remove(row);
                    try { SaveRemoved(removed); } catch { /* it is listed now; the row is ignored while it is */ }
                }
            }
        }

        if (_activeId is null || _wallets.All(w => w.Id != _activeId))
        {
            _activeId = _wallets.FirstOrDefault()?.Id;
        }

        // A list written by an older version still shows its names: seal it now rather than at the next
        // change, which may never come.
        if (inTheClear && LocalSeal.Device is not null)
        {
            Save();
            if (File.Exists(RemovedIndexPath)) try { SaveRemoved(LoadRemoved()); } catch { /* next change */ }
        }
    }

    private void Save()
    {
        try
        {
            var index = new IndexFile(
                _activeId,
                _wallets.Select(w =>
                {
                    if (_unopened.TryGetValue(w.Id, out var kept))
                        return new Row(w.Id, null, w.IsLegacy, MoneroScanFrom: w.MoneroScanFrom, Sealed: kept);
                    var (label, color, coins, avatar, s) = Hide(w.Label, w.Color, w.Coins?.ToList(), w.Avatar);
                    return new Row(w.Id, label, w.IsLegacy, color, coins, w.MoneroScanFrom, s, avatar);
                }).ToList());

            var dir = Path.GetDirectoryName(_indexPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            AtomicFile.WriteAllText(_indexPath, JsonSerializer.Serialize(index, JsonOptions));
        }
        catch
        {
            // Persisting the index is best-effort; the wallets themselves are never at risk.
        }
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..12];

    /// <summary>Sets (or clears, with null) a wallet's colour tag. Persisted.</summary>
    public void SetColor(string id, string? color)
    {
        var i = _wallets.FindIndex(w => w.Id == id);
        if (i < 0) return;
        _wallets[i] = _wallets[i] with { Color = string.IsNullOrWhiteSpace(color) ? null : color };
        _unopened.Remove(id);
        Save();
    }

    /// <summary>Sets (or clears, with null) the picture a wallet is shown with. Persisted.</summary>
    public void SetAvatar(string id, string? avatar)
    {
        if (avatar is { Length: > MaxAvatarLength })
            throw new ArgumentException("That picture is too large to keep.", nameof(avatar));
        var i = _wallets.FindIndex(w => w.Id == id);
        if (i < 0) return;
        _wallets[i] = _wallets[i] with { Avatar = string.IsNullOrWhiteSpace(avatar) ? null : avatar };
        _unopened.Remove(id);
        Save();
    }

    /// <summary>Restricts a wallet to specific coins (null/empty = all). Persisted.</summary>
    public void SetCoins(string id, IReadOnlyList<string>? coins)
    {
        var i = _wallets.FindIndex(w => w.Id == id);
        if (i < 0) return;
        var value = coins is { Count: > 0 } ? coins : null;
        _wallets[i] = _wallets[i] with { Coins = value };
        _unopened.Remove(id);
        Save();
    }

    /// <summary>Records where an imported Monero seed's wallet starts scanning (null = the first block).</summary>
    public void SetMoneroScanFrom(string id, ulong? height)
    {
        var i = _wallets.FindIndex(w => w.Id == id);
        if (i < 0) return;
        _wallets[i] = _wallets[i] with { MoneroScanFrom = height };
        Save();
    }

    private sealed record IndexFile(string? Active, List<Row> Wallets);
    private sealed record Row(
        string Id, string? Label, bool Legacy, string? Color = null, List<string>? Coins = null,
        ulong? MoneroScanFrom = null, string? Sealed = null, string? Avatar = null);
}
