namespace Umbrella.Wallet.Core.Chains;

/// <summary>What frozen TRX pays for under Stake 2.0. Both give TRON Power, which is what votes.</summary>
public enum TronResource
{
    Bandwidth = 0,
    Energy = 1,
}

/// <summary>A Super Representative a stake's votes can go to.</summary>
public sealed record TronWitness(string Address, string Url, long Votes, int Rank);

/// <summary>Where this wallet's TRON staking stands.</summary>
public sealed record TronStakePosition(
    long FrozenSun,
    long VotesCast,
    string? VotedFor,
    long RewardSun,
    long UnfreezingSun,
    long WithdrawableSun,
    DateTimeOffset? NextUnfreeze);

/// <summary>
/// TRON Stake 2.0 transactions, checked before they are signed.
///
/// TronGrid builds the unsigned transaction, as it does for every TRON send here; <see cref="TronTransactions"/>
/// reads the protobuf it returned, and this class confirms the one contract in it is of the expected type, from
/// this wallet, for exactly the amount, resource and Super Representative asked for. A server that built
/// anything else gets a refusal instead of a signature.
/// </summary>
public static class TronStaking
{
    /// <summary>TRON's smallest unit: one TRX is a million sun.</summary>
    public const long SunPerTrx = 1_000_000;

    /// <summary>How long unfrozen TRX waits before it can be withdrawn (Stake 2.0).</summary>
    public static readonly TimeSpan UnfreezeWait = TimeSpan.FromDays(14);

    /// <summary>Null when <paramref name="rawData"/> freezes exactly this, from this owner; else why not.</summary>
    public static string? CheckFreeze(byte[] rawData, byte[] owner, long sun, TronResource resource) =>
        CheckAmount(rawData, TronTransactions.FreezeBalanceV2, owner, sun, resource);

    /// <summary>Null when <paramref name="rawData"/> unfreezes exactly this, from this owner; else why not.</summary>
    public static string? CheckUnfreeze(byte[] rawData, byte[] owner, long sun, TronResource resource) =>
        CheckAmount(rawData, TronTransactions.UnfreezeBalanceV2, owner, sun, resource);

    /// <summary>Null when <paramref name="rawData"/> casts exactly these votes, all of them for one Super
    /// Representative, from this owner; else why not.</summary>
    public static string? CheckVote(byte[] rawData, byte[] owner, byte[] witness, long votes)
    {
        if (TronTransactions.Expect(rawData, TronTransactions.VoteWitness, out var value) is { } why) return why;
        // One ballot, so the ballots may be read like any other field that appears once.
        if (TronTransactions.Only(value, (1, 2), (2, 2)) is not { } vote || !vote.TryGetValue(2, out var given))
            return "The vote is not for exactly one Super Representative.";
        if (!TronTransactions.Same(vote, 1, owner)) return "The vote is not from this wallet.";
        if (TronTransactions.Only(given.Bytes!, (1, 2), (2, 0)) is not { } ballot || !ballot.ContainsKey(1))
            return "A vote names no Super Representative.";
        if (!TronTransactions.Same(ballot, 1, witness)) return "The vote is for a different Super Representative.";
        if (!ballot.TryGetValue(2, out var count) || count.Value != (ulong)votes) return "The vote count is not the one asked for.";
        return null;
    }

    /// <summary>Null when <paramref name="rawData"/> is a contract of <paramref name="type"/> that carries
    /// only this owner (claiming rewards, withdrawing unfrozen TRX); else why not.</summary>
    public static string? CheckOwnerOnly(byte[] rawData, int type, byte[] owner)
    {
        if (TronTransactions.Expect(rawData, type, out var value) is { } why) return why;
        if (TronTransactions.Only(value, (1, 2)) is not { } f) return "The transaction carries more than the owner.";
        return TronTransactions.Same(f, 1, owner) ? null : "The transaction is not from this wallet.";
    }

    private static string? CheckAmount(byte[] rawData, int type, byte[] owner, long sun, TronResource resource)
    {
        if (TronTransactions.Expect(rawData, type, out var value) is { } why) return why;
        if (TronTransactions.Only(value, (1, 2), (2, 0), (3, 0)) is not { } f) return "The transaction carries a field nobody asked for.";
        if (!TronTransactions.Same(f, 1, owner)) return "The transaction is not from this wallet.";
        if (!f.TryGetValue(2, out var amount) || amount.Value != (ulong)sun) return "The amount is not the one asked for.";
        // BANDWIDTH is protobuf's default and is left out of the bytes.
        if ((f.TryGetValue(3, out var r) ? r.Value : 0) != (ulong)resource) return "The resource is not the one asked for.";
        return null;
    }
}
