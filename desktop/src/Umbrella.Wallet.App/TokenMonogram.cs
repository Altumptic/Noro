namespace Umbrella.Wallet.App;

/// <summary>
/// The letters of a coin that has no logo, and of a token the wallet cannot vouch for: its ticker on a
/// coloured circle. The four the design names have fixed colours; any other ticker gets one of the same
/// family, always the same one. Drawn by <see cref="Controls.CoinMark"/>, which decides between the two.
/// </summary>
public static class TokenMonogram
{
    private static readonly (string Bg, string Fg)[] Family =
    [
        ("#2B3557", "#AFC0FF"), ("#1D3A63", "#7DB6FF"), ("#35265A", "#C7A8FF"), ("#1E3A4A", "#8FD0F2"),
        ("#3A2E1A", "#F0C98A"), ("#1F3D33", "#8FE0B8"), ("#3F2430", "#F0A3BE"), ("#2F3A1E", "#C3E08A"),
    ];

    public static (string Bg, string Fg) For(string? symbol)
    {
        var s = (symbol ?? string.Empty).Trim().ToUpperInvariant();
        switch (s)
        {
            case "ETH": return Family[0];
            case "USDC": return Family[1];
            case "SOL": return Family[2];
            case "ARB": return Family[3];
        }

        var hash = 17;
        foreach (var c in s) hash = unchecked((hash * 31) + c);
        return Family[(hash & 0x7fffffff) % Family.Length];
    }

    /// <summary>The ticker as it fits a circle: four letters at most.</summary>
    public static string Label(string? symbol)
    {
        var s = (symbol ?? string.Empty).Trim().ToUpperInvariant();
        return s.Length <= 4 ? s : s[..4];
    }
}
