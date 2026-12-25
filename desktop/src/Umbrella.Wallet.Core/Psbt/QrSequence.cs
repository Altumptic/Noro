using System.Globalization;
using System.Security.Cryptography;

namespace Umbrella.Wallet.Core.Psbt;

/// <summary>Which way a PSBT travels: a payment to sign, or the signed one coming back.</summary>
public enum QrPayload { ToSign, Signed }

/// <summary>What a scanned picture turned out to be.</summary>
public enum QrPart { Added, Repeated, NotOurs, OtherPayment, Damaged, TooLarge }

/// <summary>
/// A PSBT as a row of QR codes, between two copies of Noro (roadmap P2.6; requirement C-9 of
/// docs/COLD_SIGNING_THREAT_MODEL.md). No screen uses it yet.
///
/// One part: <c>NORO1:P:ID:3:12:DATA</c>. P is a payment to sign, S a signed one. ID is the first 16 bytes of the
/// SHA-256 of the whole, 3 of 12 the place in the row. Every part but the last holds exactly
/// <see cref="PartBytes"/> bytes, so a PSBT has one row only. Hex and capital letters keep the QR code in its
/// alphanumeric mode, which needs fewer dots than bytes would.
///
/// The ID finds mixed and misread parts. It proves nothing about who made the payment: the review does that.
/// </summary>
public static class QrSequence
{
    public const int PartBytes = 200;
    public const int MaxParts = 500;
    private const string Tag = "NORO1";
    private const int IdChars = 32;

    /// <summary>The longest text a part can have. Anything longer is refused before it is taken apart.</summary>
    private const int MaxPartChars = 5 + 1 + 1 + 1 + IdChars + 1 + 3 + 1 + 3 + 1 + PartBytes * 2;

    /// <summary>The parts to show one after another, again and again, until the other device has them all.</summary>
    public static IReadOnlyList<string> Split(ReadOnlySpan<byte> psbt, QrPayload payload)
    {
        if (psbt.IsEmpty) throw new ArgumentException("There is nothing to show.", nameof(psbt));
        var total = (psbt.Length + PartBytes - 1) / PartBytes;
        if (total > MaxParts)
            throw new ArgumentException($"This payment is too large for QR codes ({psbt.Length} bytes). Pass it as a file.", nameof(psbt));

        var id = IdOf(psbt);
        var parts = new string[total];
        for (var i = 0; i < total; i++)
        {
            var data = psbt.Slice(i * PartBytes, Math.Min(PartBytes, psbt.Length - i * PartBytes));
            parts[i] = string.Create(CultureInfo.InvariantCulture, $"{Tag}:{Letter(payload)}:{id}:{i + 1}:{total}:{Convert.ToHexString(data)}");
        }

        return parts;
    }

    private static string IdOf(ReadOnlySpan<byte> psbt) => Convert.ToHexString(SHA256.HashData(psbt))[..IdChars];

    private static char Letter(QrPayload payload) => payload switch
    {
        QrPayload.ToSign => 'P',
        QrPayload.Signed => 'S',
        _ => throw new ArgumentOutOfRangeException(nameof(payload)),
    };

    /// <summary>Puts the parts together in whatever order the camera sees them. Accepts one kind of payload, and
    /// one payment: the first part decides which.</summary>
    public sealed class Reader(QrPayload expected)
    {
        private string? _id;
        private byte[]?[] _parts = [];

        public int Total => _parts.Length;
        public int Received { get; private set; }

        /// <summary>The whole PSBT, once every part is in and the hash agrees; null before that.</summary>
        public byte[]? Result { get; private set; }

        public QrPart Add(string? text)
        {
            if (text is null || !text.StartsWith(Tag + ":", StringComparison.Ordinal)) return QrPart.NotOurs;
            if (text.Length > MaxPartChars) return QrPart.TooLarge;

            var f = text.Split(':');
            if (f.Length != 6 || f[1].Length != 1) return QrPart.Damaged;
            if (f[1][0] != Letter(expected)) return QrPart.NotOurs;
            if (f[2].Length != IdChars || !IsHex(f[2]) || !Number(f[3], out var place) || !Number(f[4], out var total) || place > total)
                return QrPart.Damaged;
            if (total > MaxParts) return QrPart.TooLarge;

            var chars = f[5].Length;
            if (chars == 0 || chars % 2 != 0 || !IsHex(f[5]) || (place < total && chars != PartBytes * 2)) return QrPart.Damaged;

            if (_id is null)
            {
                _id = f[2];
                _parts = new byte[]?[total];
            }
            else if (_id != f[2]) return QrPart.OtherPayment;
            else if (_parts.Length != total) return QrPart.Damaged;

            if (_parts[place - 1] is not null) return QrPart.Repeated;
            _parts[place - 1] = Convert.FromHexString(f[5]);
            if (++Received < total) return QrPart.Added;

            byte[] whole = [.. _parts.SelectMany(p => p!)];
            if (IdOf(whole) == _id)
            {
                Result = whole;
                return QrPart.Added;
            }

            // One of the parts was misread or forged, and nothing says which: start over.
            _id = null;
            _parts = [];
            Received = 0;
            return QrPart.Damaged;
        }

        /// <summary>1 to 999 without signs, spaces or leading zeros, so a part has one spelling.</summary>
        private static bool Number(string s, out int value)
        {
            value = 0;
            return s.Length is > 0 and <= 3 && s[0] != '0' && s.All(char.IsAsciiDigit) &&
                   int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        private static bool IsHex(string s) => s.All(char.IsAsciiHexDigitUpper);
    }
}
