using Umbrella.Wallet.Core.Codecs;
using Umbrella.Wallet.Core.Derivation;

namespace Umbrella.Wallet.Core.Cardano;

/// <summary>
/// Cardano delegation: the certificates and the reward withdrawal a transaction carries. Delegating moves no
/// ADA and locks none — the whole balance behind the stake key counts for the pool, and stays spendable.
///
/// Since the Conway era a reward can be withdrawn only by an account that has delegated its governance vote
/// (the ledger refuses the others with ConwayWdrlNotDelegatedToDRep). An account with no vote delegation is
/// therefore set to the ledger's own "always abstain" together with its first pool; one already set is left
/// as it is.
///
/// Every shape is pinned in <c>AdaStakingTests</c> to Emurgo's cardano-serialization-lib.
/// </summary>
public static class AdaStaking
{
    private const int KeyHashLength = 28;

    /// <summary>One certificate, as CBOR.</summary>
    public sealed record Certificate(byte[] Cbor);

    /// <summary>First delegation: register the stake key (paying the deposit), choose the pool, abstain in votes.</summary>
    public static Certificate RegisterAndDelegate(byte[] stakeKeyHash, byte[] pool, ulong deposit) =>
        Build(13, stakeKeyHash, w => { w.Bytes(KeyHash(pool)); AlwaysAbstain(w); w.UInt(deposit); }, fields: 3);

    /// <summary>Another pool for an account whose vote is not delegated yet.</summary>
    public static Certificate DelegateAndAbstain(byte[] stakeKeyHash, byte[] pool) =>
        Build(10, stakeKeyHash, w => { w.Bytes(KeyHash(pool)); AlwaysAbstain(w); }, fields: 2);

    /// <summary>Another pool; the vote delegation stays as it is.</summary>
    public static Certificate Delegate(byte[] stakeKeyHash, byte[] pool) =>
        Build(2, stakeKeyHash, w => w.Bytes(KeyHash(pool)), fields: 1);

    /// <summary>Ends the delegation and returns the deposit, which must be exactly what was paid.</summary>
    public static Certificate Deregister(byte[] stakeKeyHash, ulong deposit) =>
        Build(8, stakeKeyHash, w => w.UInt(deposit), fields: 1);

    private static Certificate Build(ulong kind, byte[] stakeKeyHash, Action<AdaTransfer.CborWriter> rest, int fields)
    {
        var w = new AdaTransfer.CborWriter();
        w.ArrayHeader(2 + fields);
        w.UInt(kind);
        w.ArrayHeader(2);   // credential: [0, key hash]
        w.UInt(0);
        w.Bytes(KeyHash(stakeKeyHash));
        rest(w);
        return new Certificate(w.ToArray());
    }

    private static void AlwaysAbstain(AdaTransfer.CborWriter w)
    {
        w.ArrayHeader(1);
        w.UInt(2);
    }

    private static byte[] KeyHash(byte[] hash) =>
        hash.Length == KeyHashLength ? hash : throw new ArgumentException("A Cardano key hash is 28 bytes.");

    /// <summary>The stake key's hash inside a base address (header, payment hash, stake hash).</summary>
    public static byte[] StakeKeyHash(string baseAddress)
    {
        var raw = AdaTransfer.DecodeAddress(baseAddress);
        if (raw.Length != 57 || raw[0] >> 4 != 0)
            throw new FormatException("That Cardano address has no stake key of its own.");
        return raw[29..];
    }

    /// <summary>The mainnet reward account of a stake key: header e1 and the hash.</summary>
    public static byte[] RewardAccount(byte[] stakeKeyHash) => [0xE1, .. KeyHash(stakeKeyHash)];

    /// <summary>The same account as people see it: <c>stake1…</c></summary>
    public static string StakeAddress(string baseAddress) =>
        Bech32.Encode("stake", RewardAccount(StakeKeyHash(baseAddress)));

    /// <summary>A <c>pool1…</c> id as the key hash a certificate names; throws on a wrong checksum.</summary>
    public static byte[] DecodePool(string poolId)
    {
        if (!Bech32.TryDecode(poolId, out var hrp, out var hash) || hrp != "pool" || hash.Length != KeyHashLength)
            throw new FormatException("That is not a Cardano pool id.");
        return hash;
    }
}
