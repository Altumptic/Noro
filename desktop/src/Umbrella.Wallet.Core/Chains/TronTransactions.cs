using System.Numerics;
using System.Security.Cryptography;

namespace Umbrella.Wallet.Core.Chains;

/// <summary>
/// Reading back a TRON transaction a server built, before it is signed.
///
/// TronGrid builds the unsigned transaction for every TRON send and stake here, and what the wallet signs
/// is only a 32-byte id. Signing the id it returned without looking would let that server — or whoever
/// answers in its place — move the coins anywhere while the screen shows the right recipient. So the
/// protobuf it returned (<c>raw_data_hex</c>, the exact bytes the id is the SHA-256 of) is decoded here and
/// compared with what the user reviewed: ONE contract, of the expected type, from this wallet, to that
/// recipient, for that amount, with that fee limit.
///
/// Every message is read as a closed list: a field that is not expected, or that appears twice, is a
/// mismatch. A permission id, a note, a token attached to a call — none of them is something the user asked
/// for, and a field this wallet does not know could change what the known ones mean.
/// </summary>
public static class TronTransactions
{
    // Contract types (core/Tron.proto, Transaction.Contract.ContractType).
    public const int Transfer = 1;
    public const int VoteWitness = 4;
    public const int WithdrawBalance = 13;
    public const int TriggerSmart = 31;
    public const int FreezeBalanceV2 = 54;
    public const int UnfreezeBalanceV2 = 55;
    public const int WithdrawExpireUnfreeze = 56;

    /// <summary>
    /// How far from now a transaction may expire. TronGrid gives a minute; a signature that stays good for a
    /// day is one that can still land long after the wallet called the payment unclear. The room is for a
    /// computer whose clock is set to the wrong hour.
    /// </summary>
    public static readonly TimeSpan ExpiryWindow = TimeSpan.FromHours(2);

    /// <summary>What <see cref="CheckEnvelope"/> says of an expiry outside the window, which a computer
    /// whose own clock is wrong also meets.</summary>
    public const string WrongExpiry = "It does not expire when it should.";

    /// <summary>The id a TRON transaction is signed by: SHA-256 of its raw bytes, hex.</summary>
    public static string TxId(byte[] rawData) => Convert.ToHexString(SHA256.HashData(rawData)).ToLowerInvariant();

    /// <summary>Null when <paramref name="rawData"/> pays exactly this much TRX from <paramref name="owner"/> to
    /// <paramref name="to"/> and does nothing else; else why not. Addresses in their 21-byte form.</summary>
    public static string? CheckTransfer(byte[] rawData, byte[] owner, byte[] to, long sun, DateTimeOffset now)
    {
        if (CheckEnvelope(rawData, feeLimitSun: 0, now) is { } outside) return outside;
        if (Expect(rawData, Transfer, out var value) is { } why) return why;
        if (Only(value, (1, 2), (2, 2), (3, 0)) is not { } f) return "The transfer carries a field nobody asked for.";
        if (!Same(f, 1, owner)) return "The transfer is not from this wallet.";
        if (!Same(f, 2, to)) return "The transfer is to a different address.";
        if (!f.TryGetValue(3, out var amount) || amount.Value != (ulong)sun) return "The amount is not the one asked for.";
        return null;
    }

    /// <summary>
    /// Null when <paramref name="rawData"/> is one call of <paramref name="contract"/>'s
    /// <c>transfer(<paramref name="to"/>, <paramref name="units"/>)</c> from <paramref name="owner"/>, sending no TRX
    /// and no other token with it, under exactly the fee limit asked for; else why not. A higher limit could
    /// burn more TRX than the review says; a lower one burns TRX on a transfer that cannot finish.
    /// </summary>
    public static string? CheckTokenTransfer(
        byte[] rawData, byte[] owner, byte[] contract, byte[] to, BigInteger units, long feeLimitSun, DateTimeOffset now)
    {
        if (CheckEnvelope(rawData, feeLimitSun, now) is { } outside) return outside;
        if (Expect(rawData, TriggerSmart, out var value) is { } why) return why;
        // call_value (3) and the token value and id (5, 6) are left out of the bytes when they are zero, as
        // they must be here; a zero written out in full is the same transfer.
        if (Only(value, (1, 2), (2, 2), (3, 0), (4, 2), (5, 0), (6, 0)) is not { } f)
            return "The call carries a field nobody asked for.";
        if (!Same(f, 1, owner)) return "The call is not from this wallet.";
        if (!Same(f, 2, contract)) return "The call is to a different contract.";
        if (NotZero(f, 3)) return "The call also sends TRX.";
        if (NotZero(f, 5) || NotZero(f, 6)) return "The call also sends another token.";
        if (!f.TryGetValue(4, out var data) || data.Bytes!.Length != 68) return "The call is not a token transfer.";
        var call = data.Bytes.AsSpan();
        if (!Convert.ToHexString(call[..4]).Equals(Erc20Transfer.TransferSelector, StringComparison.OrdinalIgnoreCase))
            return "The call is not a token transfer.";
        // The recipient's word: twelve zero bytes, then the address without TRON's 0x41.
        if (call[4..16].ContainsAnyExcept((byte)0) || !call[16..36].SequenceEqual(to.AsSpan(1)))
            return "The transfer is to a different address.";
        if (new BigInteger(call[36..68], isUnsigned: true, isBigEndian: true) != units)
            return "The amount is not the one asked for.";
        return null;
    }

    /// <summary>
    /// What surrounds the contract: the block it refers to, when it expires, and the most it may burn in fees.
    /// Null when there is nothing else and both are as they should be.
    /// </summary>
    public static string? CheckEnvelope(byte[] rawData, long feeLimitSun, DateTimeOffset now)
    {
        // 1 and 4: the block it refers to. 8: when it expires. 11: the contract. 14: when it was made. 18: the fee
        // limit. Left out: 9 (authorities), 10 (a note, which costs TRX and is public), 12 (scripts).
        if (Only(rawData, (1, 2), (4, 2), (8, 0), (11, 2), (14, 0), (18, 0)) is not { } f)
            return "It carries something nobody asked for, or more than one contract.";
        var limit = f.TryGetValue(18, out var given) ? given.Value : 0;
        if (limit != (ulong)feeLimitSun) return "The fee limit is not the one asked for.";
        var expires = f.TryGetValue(8, out var e) ? e.Value : 0;
        if (expires == 0) return "It does not say when it expires.";
        if (expires < Millis(now - ExpiryWindow) || expires > Millis(now + ExpiryWindow))
            return WrongExpiry;
        return null;
    }

    /// <summary>The single contract's value when the transaction holds exactly one plain contract of
    /// <paramref name="type"/>; otherwise what is wrong.</summary>
    public static string? Expect(byte[] rawData, int type, out byte[] value)
    {
        value = [];
        if (ReadContract(rawData) is not { } c) return "The transaction does not hold exactly one plain contract.";
        if (c.Type != type) return $"Expected contract type {type}, got {c.Type}.";
        value = c.Value;
        return null;
    }

    /// <summary>
    /// The single contract inside a transaction's raw bytes: its type and its parameter's value. Null when there
    /// is none or more than one, when it carries anything besides those two (a permission id above all, which
    /// signs as a different authority of the account), or when its type and its parameter disagree.
    /// </summary>
    public static (int Type, byte[] Value)? ReadContract(byte[] rawData)
    {
        byte[]? contract = null;
        foreach (var field in Fields(rawData))
        {
            if (field.Number != 11) continue;
            if (field.Wire != 2 || contract is not null) return null;
            contract = field.Bytes;
        }

        if (contract is null || Only(contract, (1, 0), (2, 2)) is not { } c ||
            !c.TryGetValue(1, out var type) || !c.TryGetValue(2, out var parameter) || type.Value > int.MaxValue)
            return null;
        if (Only(parameter.Bytes!, (1, 2), (2, 2)) is not { } any ||
            !any.TryGetValue(1, out var url) || !any.TryGetValue(2, out var value)) return null;
        if (NameOf((int)type.Value) is not { } name ||
            !url.Bytes!.AsSpan().SequenceEqual(System.Text.Encoding.ASCII.GetBytes($"type.googleapis.com/protocol.{name}")))
            return null;
        return ((int)type.Value, value.Bytes!);
    }

    private static string? NameOf(int type) => type switch
    {
        Transfer => "TransferContract",
        VoteWitness => "VoteWitnessContract",
        WithdrawBalance => "WithdrawBalanceContract",
        TriggerSmart => "TriggerSmartContract",
        FreezeBalanceV2 => "FreezeBalanceV2Contract",
        UnfreezeBalanceV2 => "UnfreezeBalanceV2Contract",
        WithdrawExpireUnfreeze => "WithdrawExpireUnfreezeContract",
        _ => null,
    };

    /// <summary>One field of a protobuf message: its number, wire type, and varint value or bytes.</summary>
    public readonly record struct Field(int Number, int Wire, ulong Value, byte[]? Bytes);

    /// <summary>A message's fields by number, or null when one is not in <paramref name="known"/> (as a number and
    /// wire type) or appears twice — protobuf lets the last one win, which is not something to guess about.</summary>
    public static Dictionary<int, Field>? Only(byte[] message, params (int Number, int Wire)[] known)
    {
        var fields = new Dictionary<int, Field>();
        foreach (var field in Fields(message))
            if (!known.Contains((field.Number, field.Wire)) || !fields.TryAdd(field.Number, field)) return null;
        return fields;
    }

    /// <summary>Whether the length-delimited field <paramref name="number"/> holds exactly these bytes.</summary>
    public static bool Same(Dictionary<int, Field> fields, int number, byte[] expected) =>
        fields.TryGetValue(number, out var field) && field.Bytes!.AsSpan().SequenceEqual(expected);

    private static bool NotZero(Dictionary<int, Field> fields, int number) =>
        fields.TryGetValue(number, out var field) && field.Value != 0;

    private static ulong Millis(DateTimeOffset at) => (ulong)Math.Max(0, at.ToUnixTimeMilliseconds());

    /// <summary>The fields of one protobuf message, in order. Nothing is skipped: a field of a kind this wallet
    /// has no use for is still returned, so a check can refuse it.</summary>
    /// <exception cref="FormatException">The bytes are not a protobuf message.</exception>
    public static IReadOnlyList<Field> Fields(byte[] message)
    {
        var at = 0;
        var list = new List<Field>();
        while (at < message.Length)
        {
            var key = Varint(message, ref at);
            if (key >> 3 is 0 or > int.MaxValue) throw new FormatException("Bad protobuf field number.");
            var number = (int)(key >> 3);
            var wire = (int)(key & 7);
            if (wire == 0)
            {
                list.Add(new Field(number, 0, Varint(message, ref at), null));
                continue;
            }

            var length = wire switch
            {
                1 => 8UL,
                2 => Varint(message, ref at),
                5 => 4UL,
                _ => throw new FormatException($"Unsupported protobuf wire type {wire}."),
            };
            if (length > (ulong)(message.Length - at)) throw new FormatException("Truncated protobuf.");
            list.Add(new Field(number, wire, 0, message.AsSpan(at, (int)length).ToArray()));
            at += (int)length;
        }
        return list;
    }

    private static ulong Varint(byte[] data, ref int at)
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (at >= data.Length) throw new FormatException("Truncated varint.");
            var b = data[at++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
        }
        throw new FormatException("Varint too long.");
    }
}
