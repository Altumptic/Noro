using System.Text.Json;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Utxo;

namespace Umbrella.Wallet.Infrastructure;

/// <summary>
/// The receive/change address state for one wallet on one UTXO chain. Indices are not secret
/// (addresses are public); this just lets the same addresses be re-derived and scanned after a
/// restart. <c>change = 0</c> is the external (receive) chain, <c>change = 1</c> the internal
/// (change) chain.
/// </summary>
public sealed class UtxoAddressState
{
    /// <summary>Highest external index handed out. Index 0 is always implicitly issued (it is the
    /// wallet's default receive address), so a fresh wallet reserves #1 next.</summary>
    public uint? LastIssuedExternalIndex { get; set; }

    /// <summary>Highest internal (change) index reserved. Null until the first change output, which
    /// takes internal index 0 — change addresses have no implicit #0 the way receive does.</summary>
    public uint? LastIssuedInternalIndex { get; set; }

    /// <summary>Highest external index observed to have on-chain history. Raises the gap-limit scan
    /// floor so a restored wallet keeps discovering past a run of unused-but-issued addresses.</summary>
    public uint? LastSeenUsedExternalIndex { get; set; }

    /// <summary>Highest internal index observed to have on-chain history.</summary>
    public uint? LastSeenUsedInternalIndex { get; set; }
}

/// <summary>
/// Each wallet's address counters, per UTXO chain: one sealed file per wallet and secret
/// (<see cref="WalletDataKey"/>), so a copied data folder does not show how many addresses a wallet has
/// used, and a wallet behind a duress password or a passphrase keeps counters of its own.
///
/// Reserving an index writes to disk BEFORE returning, and throws if that write fails — a receive address
/// or a change output must never be handed out on an index the wallet might forget after a crash
/// (roadmap §3.1.6, "fail-closed, not best-effort").
///
/// Versions up to 4.10.0 kept every wallet's counters in one plain file, <c>addr-indexes.json</c>. It is
/// still read, as a floor under the sealed counters, and never written again. Unlike the other old plain
/// files (<see cref="LegacyRecords"/>) it is not deleted: money beyond a run of unused addresses is found
/// only by these numbers, and nothing can tell whether another wallet of the same entry still needs them.
/// </summary>
public sealed class AddressIndexStore
{
    private const string Domain = "noro-address-counters-v1";

    private readonly string _folder;
    private readonly object _gate = new();
    private readonly Dictionary<string, UtxoAddressState> _legacy;
    private readonly Dictionary<string, Dictionary<string, UtxoAddressState>> _open = new(StringComparer.Ordinal);

    public AddressIndexStore(string? folder = null, string? legacyPath = null)
    {
        _folder = folder ?? Path.Combine(AppPaths.DataRoot, "addresses");
        _legacy = ReadLegacy(legacyPath ?? Path.Combine(AppPaths.DataRoot, "addr-indexes.json"));
    }

    /// <summary>
    /// The chain key a branch's state is filed under. BIP86 Taproot is a SEPARATE account on a
    /// separate purpose, so its indices must not share a counter with the default branch — reserving
    /// change index 4 on one says nothing about index 4 on the other (roadmap P2.1). Suffixing the
    /// chain keeps that apart without a schema change, and an older build simply never looks at the
    /// suffixed entries.
    /// </summary>
    public static string BranchKey(string chain, UtxoScriptKind kind) =>
        kind == UtxoScriptKind.Taproot ? chain.ToUpperInvariant() + "-TR" : chain;

    /// <summary>
    /// The scan floors for every branch of one chain, in one call — so a caller cannot remember the
    /// default branch and forget the Taproot one, which would quietly re-narrow the scan and hide
    /// restored Taproot funds again.
    /// </summary>
    public UtxoScanFloors FloorsFor(WalletDataKey key, string chain)
    {
        var s = GetState(key, chain);
        var t = GetState(key, BranchKey(chain, UtxoScriptKind.Taproot));
        return new UtxoScanFloors(
            s.LastIssuedExternalIndex, s.LastSeenUsedExternalIndex,
            s.LastIssuedInternalIndex, s.LastSeenUsedInternalIndex,
            t.LastSeenUsedExternalIndex, t.LastIssuedInternalIndex, t.LastSeenUsedInternalIndex);
    }

    /// <summary>Records what a completed scan found, on every branch it walked, so the next scan
    /// starts from at least as far out as this one reached.</summary>
    public void RecordScan(WalletDataKey key, string chain, UtxoScanResult scan)
    {
        if (scan.HighestUsedExternalIndex is { } he) RecordSeenUsed(key, chain, 0, he);
        if (scan.HighestUsedInternalIndex is { } hi) RecordSeenUsed(key, chain, 1, hi);

        var taproot = BranchKey(chain, UtxoScriptKind.Taproot);
        if (scan.HighestUsedTaprootExternalIndex is { } te) RecordSeenUsed(key, taproot, 0, te);
        if (scan.HighestUsedTaprootInternalIndex is { } ti) RecordSeenUsed(key, taproot, 1, ti);
    }

    /// <summary>A read-only snapshot of the state for a wallet + chain (never null; empty by default).</summary>
    public UtxoAddressState GetState(WalletDataKey key, string chain)
    {
        lock (_gate)
        {
            var s = Entry(key, chain);
            // Hand back a copy so callers can't mutate stored state without going through Reserve/Record.
            return new UtxoAddressState
            {
                LastIssuedExternalIndex = s.LastIssuedExternalIndex,
                LastIssuedInternalIndex = s.LastIssuedInternalIndex,
                LastSeenUsedExternalIndex = s.LastSeenUsedExternalIndex,
                LastSeenUsedInternalIndex = s.LastSeenUsedInternalIndex,
            };
        }
    }

    /// <summary>
    /// Reserves and persists the next external (receive) index, then returns it. Index 0 is the
    /// implicit default receive address, so the first reservation yields 1. Persisted before return;
    /// throws on write failure so the caller can abort rather than show an index it may lose.
    /// </summary>
    public uint ReserveNextExternalIndex(WalletDataKey key, string chain)
    {
        lock (_gate)
        {
            var s = Entry(key, chain);
            var next = (s.LastIssuedExternalIndex ?? 0u) + 1u;
            s.LastIssuedExternalIndex = next;
            Save(key);
            return next;
        }
    }

    /// <summary>
    /// Reserves and persists the next internal (change) index, then returns it. The first change
    /// output takes index 0. Persisted before return; throws on write failure.
    /// </summary>
    public uint ReserveNextChangeIndex(WalletDataKey key, string chain)
    {
        lock (_gate)
        {
            var s = Entry(key, chain);
            var next = s.LastIssuedInternalIndex.HasValue ? s.LastIssuedInternalIndex.Value + 1u : 0u;
            s.LastIssuedInternalIndex = next;
            Save(key);
            return next;
        }
    }

    /// <summary>
    /// Records that discovery found on-chain history at a given leaf, raising the last-seen-used
    /// floor (and the issued floor, since a used address is by definition issued). Best-effort on
    /// disk: losing this only means the next scan re-derives it, never a lost or reused address.
    /// </summary>
    public void RecordSeenUsed(WalletDataKey key, string chain, uint change, uint index)
    {
        lock (_gate)
        {
            var s = Entry(key, chain);
            if (change == 0)
            {
                s.LastSeenUsedExternalIndex = Max(s.LastSeenUsedExternalIndex, index);
                s.LastIssuedExternalIndex = Max(s.LastIssuedExternalIndex, index);
            }
            else
            {
                s.LastSeenUsedInternalIndex = Max(s.LastSeenUsedInternalIndex, index);
                s.LastIssuedInternalIndex = Max(s.LastIssuedInternalIndex, index);
            }

            try { Save(key); }
            catch { /* a re-scan re-derives this; unlike Reserve, nothing is handed out here */ }
        }
    }

    private static uint Max(uint? current, uint candidate) =>
        current.HasValue ? Math.Max(current.Value, candidate) : candidate;

    private UtxoAddressState Entry(WalletDataKey key, string chain)
    {
        if (!_open.TryGetValue(key.FileName, out var chains))
        {
            chains = key.Read<Dictionary<string, UtxoAddressState>>(Path.Combine(_folder, key.FileName), Domain) ?? [];
            foreach (var (name, old) in _legacy)
            {
                // "<wallet>:<CHAIN>"
                var colon = name.LastIndexOf(':');
                if (colon < 0 || !name[..colon].Equals(key.WalletId, StringComparison.OrdinalIgnoreCase)) continue;
                Raise(chains, name[(colon + 1)..].ToUpperInvariant(), old);
            }

            _open[key.FileName] = chains;
        }

        var chainKey = chain.ToUpperInvariant();
        if (!chains.TryGetValue(chainKey, out var s)) chains[chainKey] = s = new UtxoAddressState();
        return s;
    }

    private static void Raise(Dictionary<string, UtxoAddressState> chains, string chain, UtxoAddressState floor)
    {
        if (!chains.TryGetValue(chain, out var s)) chains[chain] = s = new UtxoAddressState();
        if (floor.LastIssuedExternalIndex is { } ie) s.LastIssuedExternalIndex = Max(s.LastIssuedExternalIndex, ie);
        if (floor.LastIssuedInternalIndex is { } ii) s.LastIssuedInternalIndex = Max(s.LastIssuedInternalIndex, ii);
        if (floor.LastSeenUsedExternalIndex is { } ue) s.LastSeenUsedExternalIndex = Max(s.LastSeenUsedExternalIndex, ue);
        if (floor.LastSeenUsedInternalIndex is { } ui) s.LastSeenUsedInternalIndex = Max(s.LastSeenUsedInternalIndex, ui);
    }

    /// <summary>The old plain file: <c>{ "version", "entries": { "wallet:CHAIN": {…} } }</c>, or the first
    /// version's flat <c>{ "wallet:CHAIN": lastIssuedExternal }</c>. Empty when it is missing or damaged.</summary>
    private static Dictionary<string, UtxoAddressState> ReadLegacy(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("entries", out var entries))
                return entries.Deserialize<Dictionary<string, UtxoAddressState>>() ?? [];

            return (doc.RootElement.Deserialize<Dictionary<string, int>>() ?? []).ToDictionary(
                x => x.Key,
                x => new UtxoAddressState { LastIssuedExternalIndex = x.Value > 0 ? (uint)x.Value : null });
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Written whole or not at all, owner-only. Throws on failure.</summary>
    private void Save(WalletDataKey key)
    {
        Directory.CreateDirectory(_folder);
        key.Write(Path.Combine(_folder, key.FileName), _open[key.FileName], Domain);
    }
}
