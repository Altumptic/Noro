using System.Numerics;

namespace Umbrella.Wallet.Core.Ton;

/// <summary>One Ton Whales pool contract: its friendly address and the name its operator publishes.</summary>
public sealed record TonPoolContract(string Address, string Name);

/// <summary>What a pool charges and accepts now, in nanoTON (<c>get_params</c>).</summary>
public sealed record TonPoolTerms(
    bool Open, BigInteger MinStake, BigInteger DepositFee, BigInteger WithdrawFee, decimal FeePercent, BigInteger ReceiptPrice)
{
    /// <summary>Attached to a deposit on top of the stake; the receipt part comes back with the pool's answer.</summary>
    public BigInteger DepositExtra => DepositFee + ReceiptPrice;

    /// <summary>Exactly what a withdrawal message must carry: the contract refuses any other value.</summary>
    public BigInteger WithdrawValue => WithdrawFee + ReceiptPrice;
}

/// <summary>An account's place in one pool, in nanoTON (<c>get_member</c>).</summary>
/// <param name="Balance">Staked, rewards included.</param>
/// <param name="PendingDeposit">Sent to the pool, not staked yet.</param>
/// <param name="PendingWithdraw">The part of <paramref name="Balance"/> asked back, waiting for the cycle to end.</param>
/// <param name="Ready">Out of the stake, waiting in the pool to be collected.</param>
public sealed record TonPoolMember(BigInteger Balance, BigInteger PendingDeposit, BigInteger PendingWithdraw, BigInteger Ready)
{
    public bool Empty => Balance + PendingDeposit + PendingWithdraw + Ready <= 0;

    /// <summary>What the user still has staked: not counting what was already asked back.</summary>
    public BigInteger Staked => Balance - PendingWithdraw + PendingDeposit;

    /// <summary>
    /// The contract pays a withdrawal from the unstaked deposit first, so a collection asked for while one
    /// waits would take that deposit back instead.
    /// </summary>
    public bool CanCollect => Ready > 0 && PendingDeposit <= 0;

    /// <summary>
    /// What to ask the contract for so that <paramref name="amount"/> more leaves the stake: each request replaces the
    /// one before it and is paid from what is ready first. Null (all of it) is the contract's own 0.
    /// </summary>
    public BigInteger RequestFor(BigInteger? amount)
    {
        if (amount is not { } more) return BigInteger.Zero;
        if (more <= 0 || more > Staked) throw new ArgumentOutOfRangeException(nameof(amount));
        return more + PendingWithdraw + Ready;
    }
}

/// <summary>
/// Messages for the nominator pools of Ton Whales (roadmap P1.2), from the contract's published source
/// (ton-nominators, <c>op-nominators.fc</c>): deposit and withdraw, nothing else. The pool credits and pays
/// only the wallet that sent the message, so neither names an address.
/// </summary>
public static class TonWhalesPools
{
    /// <summary>The pools listed at tonwhales.com/staking. Each has two contracts that validate in turn.</summary>
    public static readonly IReadOnlyList<TonPoolContract> Pools =
    [
        new("EQCOj4wEjXUR59Kq0KeXUJouY5iAcujkmwJGsYX7qPnITEAM", "Whales Team #1"),
        new("EQBI-wGVp_x0VFEjd7m9cEUD3tJ_bnxMSp0Tb9qz757ATEAM", "Whales Team #2"),
        new("EQDFvnxuyA2ogNPOoEj1lu968U4PP8_FzJfrOWUsi_o1CLUB", "Whales Club #1"),
        new("EQA_cc5tIQ4haNbMVFUD1d0bNRt17S7wgWEqfP_xEaTACLUB", "Whales Club #2"),
        new("EQCkR1cGmnsE45N4K0otPl5EnxnRakmGqeJUNua5fkWhales", "Whales Nominators #1"),
        new("EQCY4M6TZYnOMnGBQlqi_nyeaIB1LeBFfGgP4uXQ1VWhales", "Whales Nominators #2"),
    ];

    private const uint DepositOp = 0x7bcd1fef;
    private const uint WithdrawOp = 0xda803efd;
    private const ulong GasLimit = 100_000_000;   // the contract caps it at what the message paid for

    public static TonCell DepositBody(ulong queryId) => Header(DepositOp, queryId).EndCell();

    /// <summary>Asks for <paramref name="nano"/> back; zero asks for everything.</summary>
    public static TonCell WithdrawBody(ulong queryId, BigInteger nano) =>
        Header(WithdrawOp, queryId).StoreCoins(nano).EndCell();

    private static TonCellBuilder Header(uint op, ulong queryId)
    {
        ArgumentOutOfRangeException.ThrowIfZero(queryId);   // the contract refuses 0
        return new TonCellBuilder().StoreUInt(op, 32).StoreUInt(queryId, 64).StoreCoins(GasLimit);
    }

    /// <summary>An address as a get-method takes it: a slice, sent as a base64 bag of cells.</summary>
    public static string AddressArgument(string friendlyAddress)
    {
        var (workchain, hash, _) = TonTransfer.ParseFriendlyAddress(friendlyAddress);
        return Convert.ToBase64String(new TonCellBuilder().StoreAddressStd(workchain, hash).EndCell().ToBoc());
    }
}
