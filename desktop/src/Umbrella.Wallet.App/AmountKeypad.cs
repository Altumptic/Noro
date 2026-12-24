namespace Umbrella.Wallet.App;

/// <summary>
/// The on-screen number pad for an amount. It only edits the text of the amount box; what that text means is
/// still decided by <c>AmountInput</c>, as for a typed amount, so the pad can never produce a value the box
/// would not accept. A pure function, so it is tested without a window.
/// </summary>
public static class AmountKeypad
{
    /// <summary>Most digits after the separator the pad allows (the box and the coin's own precision cut it further).</summary>
    public const int MaxDecimals = 18;

    /// <summary>The longest amount the pad will build, digits and separator together.</summary>
    public const int MaxLength = 40;

    /// <summary>The text after one key: a digit, the separator ("." or ","), or "⌫" / "back" to delete.</summary>
    public static string Press(string? current, string key)
    {
        var text = current ?? string.Empty;
        switch (key)
        {
            case "⌫":
            case "back":
                return text.Length == 0 ? text : text[..^1];

            case "." or ",":
                if (text.Contains('.') || text.Contains(',')) return text;   // one separator only
                if (text.Length + 1 > MaxLength) return text;
                return text.Length == 0 ? "0." : text + ".";

            default:
                if (key.Length != 1 || key[0] < '0' || key[0] > '9') return text;   // nothing else is ever inserted
                if (text.Length + 1 > MaxLength) return text;
                var sep = text.IndexOfAny(['.', ',']);
                if (sep >= 0) return text.Length - sep - 1 >= MaxDecimals ? text : text + key;
                if (text == "0") return key == "0" ? text : key;                     // no "00" and no "05"
                return text + key;
        }
    }
}
