using System.Buffers.Binary;
using System.Numerics;

namespace Umbrella.Wallet.Core.Polkadot;

/// <summary>This account in its nomination pool. Points become DOT through the runtime's own conversion.</summary>
public sealed record DotPoolMember(uint PoolId, BigInteger Points, IReadOnlyList<(uint Era, BigInteger Points)> Unbonding);

/// <summary>A nomination pool as the chain keeps it.</summary>
public sealed record DotPoolState(BigInteger Points, uint Members, bool Open, decimal CommissionPercent);

/// <summary>
/// Staking DOT through a nomination pool on Asset Hub (roadmap P1.2). Five calls can be expressed and no
/// other: join a pool, add to the stake, claim the rewards, unbond, and withdraw what has finished
/// unbonding — the last two for the signer's own account only. As with a transfer, the indices and the
/// argument types come from the running runtime's metadata, and a call whose shape changed is refused.
///
/// Pinned in <c>PolkadotPoolsTests</c> to polkadot.js on Asset Hub's own metadata.
/// </summary>
public static class PolkadotPools
{
    private const string Pallet = "NominationPools";

    /// <summary>join(amount, pool_id)</summary>
    public static (byte[]? Call, string? Problem) Join(RuntimeMetadata md, BigInteger planck, uint poolId) =>
        Build(md, "join", [("amount", IsCompactU128), ("pool_id", IsU32)], () => [.. Positive(planck), .. Scale.U32(poolId)]);

    /// <summary>bond_extra(FreeBalance(amount))</summary>
    public static (byte[]? Call, string? Problem) AddToStake(RuntimeMetadata md, BigInteger planck) =>
        Build(md, "bond_extra", [("extra", IsBondExtra)], () =>
        {
            _ = Positive(planck);
            var amount = new byte[16];
            planck.TryWriteBytes(amount, out _, isUnsigned: true, isBigEndian: false);
            return [0x00, .. amount];
        });

    /// <summary>claim_payout()</summary>
    public static (byte[]? Call, string? Problem) Claim(RuntimeMetadata md) => Build(md, "claim_payout", [], () => []);

    /// <summary>unbond(own account, points)</summary>
    public static (byte[]? Call, string? Problem) Unbond(RuntimeMetadata md, byte[] self, BigInteger points) =>
        Build(md, "unbond", [("member_account", IsMultiAddress), ("unbonding_points", IsCompactU128)],
            () => [0x00, .. Account(self), .. Positive(points)]);

    /// <summary>withdraw_unbonded(own account, 0): Asset Hub's staking keeps no slashing spans to clear.</summary>
    public static (byte[]? Call, string? Problem) Withdraw(RuntimeMetadata md, byte[] self) =>
        Build(md, "withdraw_unbonded", [("member_account", IsMultiAddress), ("num_slashing_spans", IsU32)],
            () => [0x00, .. Account(self), .. Scale.U32(0)]);

    private static (byte[]? Call, string? Problem) Build(
        RuntimeMetadata md, string name, (string Name, Func<RuntimeMetadata, int, bool> Is)[] arguments, Func<byte[]> encode)
    {
        if (md.Call(Pallet, name) is not { } call) return (null, $"{Pallet}.{name} is missing");
        var same = call.Fields.Count == arguments.Length &&
                   call.Fields.Zip(arguments).All(p => p.First.Name == p.Second.Name && p.Second.Is(md, p.First.Type));
        return same ? ([call.Pallet, call.Call, .. encode()], null) : (null, $"{name}'s arguments changed");
    }

    private static byte[] Positive(BigInteger value) =>
        value.Sign > 0 ? Scale.Compact(value) : throw new ArgumentException("A stake is a positive amount.");

    private static byte[] Account(byte[] id) =>
        id.Length == 32 ? id : throw new ArgumentException("An account id is 32 bytes.");

    private static bool IsU32(RuntimeMetadata md, int type) => md.Types[type] is { Kind: RuntimeMetadata.Kind.Primitive, Primitive: 5 };
    private static bool IsU128(RuntimeMetadata md, int type) => md.Types[type] is { Kind: RuntimeMetadata.Kind.Primitive, Primitive: 7 };
    private static bool IsCompactU128(RuntimeMetadata md, int type) =>
        md.Types[type] is { Kind: RuntimeMetadata.Kind.Compact } c && IsU128(md, c.Element);
    private static bool IsMultiAddress(RuntimeMetadata md, int type) => PolkadotTransactions.IsMultiAddress(md, type);
    private static bool IsBondExtra(RuntimeMetadata md, int type) =>
        md.Types[type] is { Kind: RuntimeMetadata.Kind.Variant } v &&
        v.Variants.FirstOrDefault(x => x.Name == "FreeBalance") is { Index: 0, Fields.Count: 1 } free && IsU128(md, free.Fields[0].Type);

    // ---- storage ---------------------------------------------------------------------------------------

    /// <summary>twox128 of the pallet and item names: public constants, the same on every chain with these pallets.</summary>
    public const string BondedPoolsPrefix = "0x7a6d38deaa01cb6e76ee69889f1696271f7c4e57dc49e4d6d003b730a7894f32";
    public const string MinJoinBondKey = "0x7a6d38deaa01cb6e76ee69889f1696272be9a4e88368a2188d2b9100a9f3cd43";
    public const string ActiveEraKey = "0x5f3e4907f716ac89b6347d15ececedca487df464e44a534ba6b0cbb32407b587";
    public const string AreNominatorsSlashableKey = "0x5f3e4907f716ac89b6347d15ececedca55bc096b69527e2f7b27502046320a37";
    private const string PoolMembersPrefix = "0x7a6d38deaa01cb6e76ee69889f1696273c5f69e270d5b7a07f9996fe9e4e0488";
    private const string MetadataPrefix = "0x7a6d38deaa01cb6e76ee69889f169627b5f3822e35ca2f31ce3526eab1363fd2";
    private const string ErasValidatorRewardPrefix = "0x5f3e4907f716ac89b6347d15ececedca7e6ed2ee507c7b4441d59e4ded44b8a2";
    private const string ErasTotalStakePrefix = "0x5f3e4907f716ac89b6347d15ececedcaa141c4fe67c2d11f4a10c6aca7a79a04";

    public static string MemberKey(byte[] account) => Twox64Concat(PoolMembersPrefix, Account(account));
    public static string PoolKey(uint id) => Twox64Concat(BondedPoolsPrefix, Scale.U32(id));
    public static string NameKey(uint id) => Twox64Concat(MetadataPrefix, Scale.U32(id));
    public static string EraRewardKey(uint era) => Twox64Concat(ErasValidatorRewardPrefix, Scale.U32(era));
    public static string EraStakeKey(uint era) => Twox64Concat(ErasTotalStakePrefix, Scale.U32(era));

    /// <summary>The pool id a <c>BondedPools</c> key ends with.</summary>
    public static uint PoolIdOf(string key) => BinaryPrimitives.ReadUInt32LittleEndian(Convert.FromHexString(key[^8..]));

    private static string Twox64Concat(string prefix, byte[] key)
    {
        var hash = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(hash, XxHash64(key));
        return prefix + Convert.ToHexString(hash).ToLowerInvariant() + Convert.ToHexString(key).ToLowerInvariant();
    }

    /// <summary>XXH64 with seed 0 — the lookup hash of these maps, not a cryptographic one.</summary>
    private static ulong XxHash64(ReadOnlySpan<byte> data)
    {
        const ulong p1 = 11400714785074694791, p2 = 14029467366897019727, p3 = 1609587929392839161, p4 = 9650029242287828579, p5 = 2870177450012600261;
        unchecked
        {
            static ulong Round(ulong acc, ulong lane) => BitOperations.RotateLeft(acc + lane * p2, 31) * p1;
            var length = (ulong)data.Length;
            ulong h;
            if (data.Length >= 32)
            {
                ulong a = p1 + p2, b = p2, c = 0, d = 0 - p1;
                for (; data.Length >= 32; data = data[32..])
                {
                    a = Round(a, BinaryPrimitives.ReadUInt64LittleEndian(data));
                    b = Round(b, BinaryPrimitives.ReadUInt64LittleEndian(data[8..]));
                    c = Round(c, BinaryPrimitives.ReadUInt64LittleEndian(data[16..]));
                    d = Round(d, BinaryPrimitives.ReadUInt64LittleEndian(data[24..]));
                }

                h = BitOperations.RotateLeft(a, 1) + BitOperations.RotateLeft(b, 7) + BitOperations.RotateLeft(c, 12) + BitOperations.RotateLeft(d, 18);
                foreach (var lane in (ReadOnlySpan<ulong>)[a, b, c, d]) h = (h ^ Round(0, lane)) * p1 + p4;
            }
            else
            {
                h = p5;
            }

            h += length;
            for (; data.Length >= 8; data = data[8..])
                h = BitOperations.RotateLeft(h ^ Round(0, BinaryPrimitives.ReadUInt64LittleEndian(data)), 27) * p1 + p4;
            if (data.Length >= 4)
            {
                h = BitOperations.RotateLeft(h ^ (BinaryPrimitives.ReadUInt32LittleEndian(data) * p1), 23) * p2 + p3;
                data = data[4..];
            }

            foreach (var x in data) h = BitOperations.RotateLeft(h ^ (x * p5), 11) * p1;
            h = (h ^ (h >> 33)) * p2;
            h = (h ^ (h >> 29)) * p3;
            return h ^ (h >> 32);
        }
    }

    // ---- reading ---------------------------------------------------------------------------------------
    // Fields are found by name in the running runtime's metadata; a record that does not read is unknown.

    public static DotPoolMember? ParseMember(RuntimeMetadata md, string hex)
    {
        try
        {
            var f = Record(md, "PoolMembers", hex);
            var r = new ScaleReader(f["unbonding_eras"]);
            var unbonding = new List<(uint, BigInteger)>();
            for (var n = r.CompactInt(); n > 0; n--) unbonding.Add((r.U32(), r.U128()));
            return r.AtEnd ? new DotPoolMember(U32(f["pool_id"]), U128(f["points"]), unbonding) : null;
        }
        catch (Exception ex) when (ex is FormatException or KeyNotFoundException) { return null; }
    }

    public static DotPoolState? ParsePool(RuntimeMetadata md, string hex)
    {
        try
        {
            var f = Record(md, "BondedPools", hex);
            var pool = md.Types[md.PalletNamed(Pallet)!.Storage["BondedPools"].Value];
            var commission = md.Slice(f["commission"], pool.Fields.First(x => x.Name == "commission").Type)["current"];
            var state = md.Types[pool.Fields.First(x => x.Name == "state").Type].Variants.First(v => v.Index == f["state"][0]).Name;
            // current: Option<(Perbill, AccountId)>
            var percent = commission is [0] ? 0m
                : commission is [1, ..] && commission.Length == 37 ? BinaryPrimitives.ReadUInt32LittleEndian(commission.AsSpan(1)) / 10_000_000m
                : throw new FormatException("Unknown commission.");
            return new DotPoolState(U128(f["points"]), U32(f["member_counter"]), state == "Open", percent);
        }
        catch (Exception ex) when (ex is FormatException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    /// <summary>The index of <c>Staking.ActiveEra</c>.</summary>
    public static uint? ParseActiveEra(string hex)
    {
        try { return new ScaleReader(Bytes(hex)).U32(); }
        catch (FormatException) { return null; }
    }

    /// <summary>A u128 on its own: a storage value or a runtime call's answer.</summary>
    public static BigInteger? ParseU128(string? hex)
    {
        try { return hex is null ? null : U128(Bytes(hex)); }
        catch (FormatException) { return null; }
    }

    /// <summary>A pool's name as its owner wrote it, cut to one short printable line.</summary>
    public static string? ParseName(string? hex)
    {
        try
        {
            if (hex is null) return null;
            var clean = new string(new ScaleReader(Bytes(hex)).String().Where(c => !char.IsControl(c) && c != '\uFFFD'
                && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray()).Trim();
            return clean.Length == 0 ? null : clean.Length > 40 ? clean[..40] + "…" : clean;
        }
        catch (FormatException) { return null; }
    }

    /// <summary>
    /// How many eras an unbonded stake waits. The network decides: the full period while nominators can be
    /// slashed, the short one while they cannot.
    /// </summary>
    public static uint? UnbondingEras(RuntimeMetadata md, string? slashableHex)
    {
        if (md.PalletNamed("Staking") is not { } staking) return null;
        var flag = slashableHex is not null ? Bytes(slashableHex) : staking.Storage.TryGetValue("AreNominatorsSlashable", out var item) ? item.Default : [];
        if (flag is not ([0] or [1])) return null;
        return staking.Constants.TryGetValue(flag[0] == 1 ? "BondingDuration" : "NominatorFastUnbondDuration", out var eras) && eras.Length == 4
            ? BinaryPrimitives.ReadUInt32LittleEndian(eras) : null;
    }

    private static IReadOnlyDictionary<string, byte[]> Record(RuntimeMetadata md, string item, string hex) =>
        md.PalletNamed(Pallet) is { } pools && pools.Storage.TryGetValue(item, out var storage)
            ? md.Slice(Bytes(hex), storage.Value)
            : throw new FormatException($"{Pallet}.{item} is missing.");

    private static byte[] Bytes(string hex) =>
        hex.StartsWith("0x", StringComparison.Ordinal) ? Convert.FromHexString(hex.AsSpan(2)) : throw new FormatException("Not hex.");

    private static uint U32(byte[] b) => b.Length == 4 ? BinaryPrimitives.ReadUInt32LittleEndian(b) : throw new FormatException("Not a u32.");
    private static BigInteger U128(byte[] b) => b.Length == 16 ? new BigInteger(b, isUnsigned: true, isBigEndian: false) : throw new FormatException("Not a u128.");
}
