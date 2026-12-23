using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using NBitcoin;
using NBitcoin.Secp256k1;
using Umbrella.Wallet.Core.Codecs;

namespace Umbrella.Wallet.Core.Payments;

/// <summary>
/// A BIP-352 Silent Payment address (<c>sp1q…</c>): the receiver's scan key and spend key. It is never
/// written to the chain. Whoever pays it works out a fresh Taproot address from it and from the coins the
/// payment spends, so two payments to one published address cannot be linked by looking at the chain.
/// </summary>
public sealed record SilentPaymentAddress(ECPubKey ScanKey, ECPubKey SpendKey)
{
    private const string Hrp = "sp";

    /// <summary>BIP-352's limit for one address: far above any valid length, below an absurd one.</summary>
    private const int MaxLength = 1023;

    /// <summary>True for text that is meant to be one, checked or not: "sp1…" is no other coin's address.</summary>
    public static bool LooksLikeOne(string? text) =>
        text is not null && text.TrimStart().StartsWith("sp1", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Decodes and verifies an address: the bech32m checksum, the version and both keys. A later version
    /// (1 to 30) may append data, which BIP-352 says to ignore; version 31 is reserved for a change that
    /// older wallets must refuse.
    /// </summary>
    public static bool TryParse(string? text, out SilentPaymentAddress? address)
    {
        address = null;
        if (!Bech32.TryDecodeWords(text?.Trim(), out var hrp, out var words, MaxLength, Bech32.ConstantM)) return false;
        if (hrp != Hrp || words.Length == 0 || words[0] == 31) return false;

        var data = Bech32.ToBytes(words[1..]);
        if (data is null || data.Length < 66 || (words[0] == 0 && data.Length != 66)) return false;
        if (!ECPubKey.TryCreate(data.AsSpan(0, 33), Context.Instance, out _, out var scan) ||
            !ECPubKey.TryCreate(data.AsSpan(33, 33), Context.Instance, out _, out var spend)) return false;

        address = new SilentPaymentAddress(scan, spend);
        return true;
    }
}

/// <summary>A coin a Silent Payment spends: where it is, and the private key that signs for it. For a
/// Taproot coin that is the OUTPUT key (<see cref="SilentPayment.TaprootOutputKey"/>), not the internal one.</summary>
public sealed record SilentPaymentInput(OutPoint OutPoint, ECPrivKey Key, bool IsTaproot);

/// <summary>
/// The sender's half of BIP-352. Pure and offline; pinned to the BIP's own test vectors.
///
/// The result depends on every coin the transaction spends. Adding, dropping or replacing one afterwards
/// sends the money to an address the receiver will never look at, so the caller must sign exactly the
/// inputs passed here (<c>HdUtxoSpender</c> checks the finished transaction for that).
/// </summary>
public static class SilentPayment
{
    /// <summary>BIP-352: the most outputs one receiver can be paid in one transaction.</summary>
    private const int MaxPerReceiver = 2323;

    /// <summary>The Taproot output script for each of <paramref name="recipients"/>, in their order.</summary>
    /// <exception cref="InvalidOperationException">These inputs cannot fund a Silent Payment.</exception>
    public static IReadOnlyList<Script> OutputsFor(
        IReadOnlyList<SilentPaymentInput> inputs, IReadOnlyList<SilentPaymentAddress> recipients)
    {
        if (inputs.Count == 0) throw new InvalidOperationException("A Silent Payment needs at least one input.");
        if (recipients.GroupBy(r => Hex(r.ScanKey)).Any(g => g.Count() > MaxPerReceiver))
            throw new InvalidOperationException("Too many outputs to one receiver.");

        // a = the sum of the input keys. A Taproot key counts as the one with an even public key, because
        // that is the only form of it the receiver can read from the chain.
        var sum = Scalar.Zero;
        foreach (var input in inputs)
        {
            var key = input.Key.sec;
            if (input.IsTaproot && HasOddY(input.Key.CreatePubKey())) key = key.Negate();
            sum = sum.Add(key);
        }

        if (sum.IsZero) throw new InvalidOperationException("These coins cannot fund a Silent Payment: their keys cancel out.");
        using var a = ECPrivKey.Create(sum.ToBytes());

        var smallest = inputs.Select(i => i.OutPoint.ToBytes()).Order(ByteOrder.Instance).First();
        var inputHash = TaggedHash("BIP0352/Inputs", smallest, a.CreatePubKey().ToBytes());
        using var tweaked = a.TweakMul(inputHash);
        var ecdhKey = new byte[32];
        tweaked.WriteToSpan(ecdhKey);

        try
        {
            var next = new Dictionary<string, uint>();
            var outputs = new List<Script>(recipients.Count);
            foreach (var to in recipients)
            {
                var receiver = Hex(to.ScanKey);
                var k = next.GetValueOrDefault(receiver);
                next[receiver] = k + 1;

                var index = new byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(index, k);
                var secret = to.ScanKey.TweakMul(ecdhKey).ToBytes();
                var tweak = TaggedHash("BIP0352/SharedSecret", secret, index);
                var output = to.SpendKey.AddTweak(tweak).ToXOnlyPubKey().ToBytes();
                outputs.Add(new Script(OpcodeType.OP_1, Op.GetPushOp(output)));
                CryptographicOperations.ZeroMemory(secret);
            }

            return outputs;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ecdhKey);
        }
    }

    /// <summary>The key that signs for a BIP-86 coin: the internal key with an even public key, plus
    /// the TapTweak of that public key (BIP-341, no script tree).</summary>
    public static ECPrivKey TaprootOutputKey(Key internalKey)
    {
        using var key = ECPrivKey.Create(internalKey.ToBytes());
        var pub = key.CreatePubKey();
        var even = HasOddY(pub) ? key.sec.Negate() : key.sec;
        var tweak = new Scalar(TaggedHash("TapTweak", pub.ToXOnlyPubKey().ToBytes()), out var overflow);
        if (overflow != 0) throw new InvalidOperationException("Invalid Taproot tweak.");
        return ECPrivKey.Create(even.Add(tweak).ToBytes());
    }

    private static bool HasOddY(ECPubKey key) => key.ToBytes()[0] == 3;

    private static string Hex(ECPubKey key) => Convert.ToHexString(key.ToBytes());

    private static byte[] TaggedHash(string tag, params byte[][] parts)
    {
        var name = System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(tag));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(name);
        hash.AppendData(name);
        foreach (var part in parts) hash.AppendData(part);
        return hash.GetHashAndReset();
    }

    /// <summary>Outpoints are compared as the 36 bytes the transaction carries, not by index number.</summary>
    private sealed class ByteOrder : IComparer<byte[]>
    {
        public static readonly ByteOrder Instance = new();
        public int Compare(byte[]? x, byte[]? y) => x.AsSpan().SequenceCompareTo(y);
    }
}
