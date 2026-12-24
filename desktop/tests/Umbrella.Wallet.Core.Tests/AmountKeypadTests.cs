using Umbrella.Wallet.App;

namespace Umbrella.Wallet.Core.Tests;

public sealed class AmountKeypadTests
{
    private static string Type(params string[] keys) => keys.Aggregate(string.Empty, AmountKeypad.Press);

    [Theory]
    [InlineData("12.5", "1", "2", ".", "5")]
    [InlineData("0.5", ".", "5")]                 // a leading separator becomes "0."
    [InlineData("5", "0", "5")]                   // no leading zero
    [InlineData("0", "0", "0", "0")]              // no "000"
    [InlineData("1.2", "1", ".", ".", "2")]       // one separator only
    [InlineData("1.2", "1", ".", ",", "2")]       // "," counts as the separator too
    [InlineData("12", "1", "2", "3", "back")]
    [InlineData("", "back")]                       // deleting from nothing is nothing
    [InlineData("1", "1", "x")]                    // anything that is not a digit/separator/back is ignored
    [InlineData("1", "1", "12")]
    [InlineData("1", "1", "-")]
    public void Keys_build_the_text_a_person_would_type(string expected, params string[] keys) =>
        Assert.Equal(expected, Type(keys));

    [Fact]
    public void The_pad_stops_at_its_limits()
    {
        var text = "0.";
        for (var i = 0; i < 40; i++) text = AmountKeypad.Press(text, "1");
        Assert.Equal(AmountKeypad.MaxDecimals, text.Length - 2);

        var whole = string.Empty;
        for (var i = 0; i < 60; i++) whole = AmountKeypad.Press(whole, "9");
        Assert.Equal(AmountKeypad.MaxLength, whole.Length);
    }

    [Theory]
    [InlineData("0.5", 0.5)]
    [InlineData("12.05", 12.05)]
    [InlineData("1000", 1000)]
    [InlineData("0.000000000000000001", 0.000000000000000001)]
    public void What_the_pad_builds_is_read_by_AmountInput_as_the_same_number(string text, double value)
    {
        var built = Type(text.Select(c => c.ToString()).ToArray());
        Assert.Equal(text, built);
        Assert.True(Umbrella.Wallet.Core.Amounts.AmountInput.TryParse(built, out var amount));
        Assert.Equal((decimal)value, amount);
    }
}
