using System.Globalization;
using System.Security.Cryptography;

namespace Umbrella.Wallet.Core.Psbt;

/// <summary>
/// A payment split into several QR codes, and put together again (docs/COLD_SIGNING_THREAT_MODEL.md, C-9).
///
/// A part reads <c>NOROPSBT:1:HASH:INDEX/TOTAL:DATA</c>. Everything in it belongs to QR's alphanumeric set, the
/// densest a camera reads for text. HASH is the first 8 bytes of the whole payload's SHA-256: a part of another
/// payment is refused, and the whole is checked against it before anything parses it. DATA is Base32, each part
/// on its own whole bytes.
///
/// Nothing here trusts the camera: the number of parts, the size of each and the total are bounded before
/// anything is kept, and only this one format is read — a link, a phrase or a key shown to the camera is nothing.
/// </summary>
public static class QrSequence
{
    public const string Prefix = "NOROPSBT:1:";

    /// <summary>The largest payload, the same as a PSBT read from a file.</summary>
    public const int MaxBytes = PsbtCodec.MaxBytes;

    public const int MaxParts = 2000;

    /// <summary>The longest part read: a QR code holds 4296 alphanumeric characters at most.</summary>
    public const int MaxPartLength = 4296;

    /// <summary>Bytes per part that a phone camera reads off a screen without trouble (about 500 characters).</summary>
    public const int DefaultBytesPerPart = 300;

    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static IReadOnlyList<string> Split(ReadOnlySpan<byte> payload, int bytesPerPart = DefaultBytesPerPart)
    {
        if (payload.Length == 0 || payload.Length > MaxBytes)
            throw new ArgumentException("A sequence carries 1 byte to 1,000,000.", nameof(payload));
        // Room for the header in the longest part, and whole Base32 groups (5 bytes to 8 characters).
        if (bytesPerPart is < 5 or > 2500 || bytesPerPart % 5 != 0)
            throw new ArgumentOutOfRangeException(nameof(bytesPerPart), "Use a multiple of 5, from 5 to 2500.");

        var total = (payload.Length + bytesPerPart - 1) / bytesPerPart;
        if (total > MaxParts)
            throw new ArgumentException("Too many parts: use larger ones.", nameof(bytesPerPart));

        var hash = HashOf(payload);
        var parts = new List<string>(total);
        for (var i = 0; i < total; i++)
        {
            var chunk = payload.Slice(i * bytesPerPart, Math.Min(bytesPerPart, payload.Length - i * bytesPerPart));
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{Prefix}{hash}:{i + 1}/{total}:{ToBase32(chunk)}"));
        }

        return parts;
    }

    public enum Outcome
    {
        /// <summary>Kept; more parts are needed.</summary>
        Accepted,
        /// <summary>Already had it: a camera reads the same code many times.</summary>
        Repeated,
        /// <summary>Every part is here and the whole matches its hash: <see cref="Collector.Payload"/>.</summary>
        Complete,
        /// <summary>Not a part of a payment at all.</summary>
        NotAPart,
        /// <summary>A part of another payment than the one being read.</summary>
        AnotherPayment,
        /// <summary>The parts are all here but do not make the payment they name: nothing is kept.</summary>
        Damaged,
    }

    /// <summary>Takes the codes as the camera reads them, in any order, repeats included.</summary>
    public sealed class Collector
    {
        private readonly Dictionary<int, byte[]> _parts = new();
        private string? _hash;
        private int _total;
        private int _bytes;

        public int Have => _parts.Count;

        /// <summary>How many parts this payment has; 0 before the first one.</summary>
        public int Total => _total;

        /// <summary>The whole payload, once every part has arrived and it matched.</summary>
        public byte[]? Payload { get; private set; }

        public void Reset()
        {
            _parts.Clear();
            _hash = null;
            _total = _bytes = 0;
            Payload = null;
        }

        public Outcome Add(string? text)
        {
            if (!TryRead(text, out var hash, out var index, out var total, out var data)) return Outcome.NotAPart;
            if (_hash is not null && (hash != _hash || total != _total)) return Outcome.AnotherPayment;

            if (_parts.TryGetValue(index, out var had))
                return had.AsSpan().SequenceEqual(data) ? Outcome.Repeated : Outcome.AnotherPayment;
            if (_bytes + data.Length > MaxBytes) return Outcome.NotAPart;

            _hash = hash;
            _total = total;
            _parts[index] = data;
            _bytes += data.Length;
            if (_parts.Count < _total) return Outcome.Accepted;

            var whole = new byte[_bytes];
            var at = 0;
            for (var i = 1; i <= _total; i++)
            {
                _parts[i].CopyTo(whole, at);
                at += _parts[i].Length;
            }

            if (HashOf(whole) != _hash)
            {
                Reset();
                return Outcome.Damaged;
            }

            Payload = whole;
            return Outcome.Complete;
        }
    }

    private static bool TryRead(string? text, out string hash, out int index, out int total, out byte[] data)
    {
        hash = string.Empty;
        index = total = 0;
        data = [];
        if (text is null || text.Length > MaxPartLength || !text.StartsWith(Prefix, StringComparison.Ordinal)) return false;

        var fields = text[Prefix.Length..].Split(':');
        if (fields.Length != 3) return false;

        hash = fields[0];
        if (hash.Length != 16 || hash.Any(c => c is not ((>= '0' and <= '9') or (>= 'A' and <= 'F')))) return false;

        var place = fields[1].Split('/');
        if (place.Length != 2 || !TryNumber(place[0], out index) || !TryNumber(place[1], out total)) return false;
        if (total > MaxParts || index > total) return false;

        return TryFromBase32(fields[2], out data) && data.Length > 0;
    }

    /// <summary>1 and up, plain digits, no sign, no leading zero.</summary>
    private static bool TryNumber(string s, out int value)
    {
        value = 0;
        return s.Length is > 0 and <= 4 && s[0] != '0' &&
               int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;
    }

    private static string HashOf(ReadOnlySpan<byte> payload) => Convert.ToHexString(SHA256.HashData(payload), 0, 8);

    private static string ToBase32(ReadOnlySpan<byte> data)
    {
        var text = new char[(data.Length * 8 + 4) / 5];
        int bits = 0, held = 0, at = 0;
        foreach (var b in data)
        {
            bits = (bits << 8) | b;
            held += 8;
            while (held >= 5)
            {
                held -= 5;
                text[at++] = Alphabet[(bits >> held) & 31];
            }
        }

        if (held > 0) text[at] = Alphabet[(bits << (5 - held)) & 31];
        return new string(text);
    }

    /// <summary>Strict: only the alphabet, only a length whole bytes can have, and no stray bits at the end.</summary>
    private static bool TryFromBase32(string text, out byte[] data)
    {
        data = [];
        if (text.Length == 0 || (text.Length % 8) is 1 or 3 or 6) return false;

        var bytes = new byte[text.Length * 5 / 8];
        int bits = 0, held = 0, at = 0;
        foreach (var c in text)
        {
            var value = c is >= 'A' and <= 'Z' ? c - 'A' : c is >= '2' and <= '7' ? c - '2' + 26 : -1;
            if (value < 0) return false;
            bits = (bits << 5) | value;
            held += 5;
            if (held >= 8)
            {
                held -= 8;
                bytes[at++] = (byte)(bits >> held);
            }

            bits &= (1 << held) - 1;
        }

        if (bits != 0) return false;
        data = bytes;
        return true;
    }
}
