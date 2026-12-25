using System.Globalization;
using System.Numerics;

namespace Umbrella.Wallet.Core.Amounts;

/// <summary>
/// A balance as chains state it — a whole number of the smallest unit, in hex or decimal digits — turned
/// into the amount a person reads. Every method answers null for anything that is not such a number: an
/// answer the wallet cannot read is "unknown", never zero.
/// </summary>
public static class RawAmount
{
    /// <summary>
    /// An unsigned hex quantity from a JSON-RPC answer ("0xde0b6b3a7640000" is one ETH in wei).
    ///
    /// The zero put in front is what makes it unsigned. .NET reads a hex number whose first digit is 8 or
    /// more as NEGATIVE, so exactly one ETH came out as −0.15 ETH, and a BNB or Base balance of that shape
    /// counted as "holds nothing" and left the list — about one balance in four, depending on its digits.
    /// </summary>
    public static decimal? FromHex(string? hex, int decimals)
    {
        if (hex is null || !hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || hex.Length < 3) return null;
        return BigInteger.TryParse("0" + hex[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var raw)
            ? Scale(raw, decimals)
            : null;
    }

    /// <summary>A whole number written out in decimal digits, as the indexers give it.</summary>
    public static decimal? FromText(string? digits, int decimals) =>
        BigInteger.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var raw)
            ? Scale(raw, decimals)
            : null;

    /// <summary>
    /// <paramref name="raw"/> smallest units as whole coins. The whole and the fractional part are divided
    /// apart: a raw amount of an 18-decimal token passes what a <see cref="decimal"/> holds at 79 billion
    /// tokens, and a holding of a cheap token that large used to be left out of the list. Null for a
    /// negative number, decimals no token has, or an amount too large to state at all.
    /// </summary>
    public static decimal? Scale(BigInteger raw, int decimals)
    {
        if (raw.Sign < 0 || decimals is < 0 or > 255) return null;
        var whole = BigInteger.DivRem(raw, BigInteger.Pow(10, decimals), out var rest);
        if (whole > MaxWhole) return null;

        // A decimal keeps 28 digits after the point; what lies beyond them is dust no wallet shows.
        var places = decimals;
        if (places > 28)
        {
            rest /= BigInteger.Pow(10, places - 28);
            places = 28;
        }

        return (decimal)whole + (decimal)rest / (decimal)BigInteger.Pow(10, places);
    }

    private static readonly BigInteger MaxWhole = new(decimal.MaxValue - 1m);
}
