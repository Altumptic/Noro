using System.Numerics;
using Umbrella.Wallet.Core.Amounts;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>What a chain's own number becomes on screen: never negative, never cut off, never a guess.</summary>
public sealed class RawAmountTests
{
    [Theory]
    [InlineData("0x0", "0")]
    [InlineData("0xde0b6b3a7640000", "1")]                 // one ETH: read as −0.15 before
    [InlineData("0xDE0B6B3A7640000", "1")]
    [InlineData("0x8ac7230489e80000", "10")]               // ten: a first digit of 8, also negative before
    [InlineData("0x1bc16d674ec80000", "2")]
    [InlineData("0x0000000000000000000000000000000000000000000000000de0b6b3a7640000", "1")]
    public void A_hex_quantity_is_never_negative(string hex, string expected)
    {
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), RawAmount.FromHex(hex, 18));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0x")]          // a call to an address with no contract: not an answer, and not a zero
    [InlineData("nonsense")]
    [InlineData("0xzz")]
    [InlineData("-0x1")]
    public void What_is_not_a_quantity_is_unknown_not_zero(string? hex)
    {
        Assert.Null(RawAmount.FromHex(hex, 18));
    }

    [Fact]
    public void A_very_large_holding_of_a_cheap_token_is_still_stated()
    {
        // 420 trillion tokens of 18 decimals: the raw number does not fit a decimal, the holding does.
        Assert.Equal(420_000_000_000_000m, RawAmount.FromText("420000000000000000000000000000000", 18));
        Assert.Equal(100_000_000_000.5m, RawAmount.Scale(BigInteger.Parse("100000000000500000000000000000"), 18));
    }

    [Fact]
    public void Indexer_text_is_read_as_whole_units_only()
    {
        Assert.Equal(342.290488m, RawAmount.FromText("342290488", 6));
        Assert.Equal(0m, RawAmount.FromText("0", 6));
        Assert.Null(RawAmount.FromText("1.5", 6));
        Assert.Null(RawAmount.FromText("-5", 6));
        Assert.Null(RawAmount.FromText(null, 6));
        Assert.Null(RawAmount.Scale(1, -1));
        Assert.Equal(1m, RawAmount.Scale(BigInteger.Pow(10, 30), 30));
    }
}
