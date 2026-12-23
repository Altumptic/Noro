using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Umbrella.Wallet.Core.Utxo;

public sealed record RawInput(string TxId, uint Vout)
{
    /// <summary>A miner's reward: it spends nothing that came before.</summary>
    public bool IsCoinbase => Vout == uint.MaxValue;
}

public sealed record RawOutput(long Value, byte[] Script);

/// <summary>
/// What a Bitcoin or Litecoin transaction spends and pays, read from its bytes, with the id those bytes
/// give. Only for showing history: nothing here is signed or sent.
///
/// NBitcoin reads the same bytes except where Litecoin's MWEB data follows the witnesses, which it
/// refuses. That data does not change the id or the transparent outputs, so it is passed over here.
/// </summary>
public sealed record RawTransaction(string TxId, IReadOnlyList<RawInput> Inputs, IReadOnlyList<RawOutput> Outputs)
{
    /// <exception cref="FormatException">The bytes are not a transaction.</exception>
    public static RawTransaction Parse(ReadOnlySpan<byte> bytes)
    {
        try
        {
            if (bytes.Length < 10) throw new FormatException("Too short for a transaction.");
            var extended = bytes[4] == 0 && bytes[5] != 0;   // marker, then the flags: witnesses, MWEB
            var start = extended ? 6 : 4;
            var at = start;

            var inputs = new RawInput[Count(bytes, ref at, 41)];
            for (var i = 0; i < inputs.Length; i++)
            {
                var hash = bytes.Slice(at, 32).ToArray();
                Array.Reverse(hash);
                inputs[i] = new RawInput(Convert.ToHexString(hash).ToLowerInvariant(), BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 32)..]));
                at += 36;
                var script = Count(bytes, ref at, 1);
                at += script + 4;   // and the sequence
            }

            var outputs = new RawOutput[Count(bytes, ref at, 9)];
            for (var i = 0; i < outputs.Length; i++)
            {
                var value = BinaryPrimitives.ReadInt64LittleEndian(bytes[at..]);
                at += 8;
                var length = Count(bytes, ref at, 1);
                outputs[i] = new RawOutput(value, bytes.Slice(at, length).ToArray());
                at += length;
            }

            if (extended ? at > bytes.Length - 4 : at != bytes.Length - 4) throw new FormatException("Unexpected length.");

            // The id covers the version, the inputs, the outputs and the lock time, never the witnesses.
            byte[] body = [.. bytes[..4], .. bytes[start..at], .. bytes[^4..]];
            var id = SHA256.HashData(SHA256.HashData(body));
            Array.Reverse(id);
            return new RawTransaction(Convert.ToHexString(id).ToLowerInvariant(), inputs, outputs);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            throw new FormatException("The transaction ends too early.", ex);
        }
    }

    /// <summary>A compact size, refused when that many items of at least <paramref name="itemSize"/> bytes cannot follow.</summary>
    private static int Count(ReadOnlySpan<byte> bytes, ref int at, int itemSize)
    {
        ulong n = bytes[at++];
        switch (n)
        {
            case 0xfd: n = BinaryPrimitives.ReadUInt16LittleEndian(bytes[at..]); at += 2; break;
            case 0xfe: n = BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]); at += 4; break;
            case 0xff: n = BinaryPrimitives.ReadUInt64LittleEndian(bytes[at..]); at += 8; break;
        }
        if (n > (ulong)((bytes.Length - at) / itemSize)) throw new FormatException("A count is larger than the transaction.");
        return (int)n;
    }
}
