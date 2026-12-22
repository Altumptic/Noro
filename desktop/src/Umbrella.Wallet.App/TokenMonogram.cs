using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Umbrella.Wallet.App;

/// <summary>
/// A token's mark in Noro: its ticker on a coloured circle, never another project's logo. The four the
/// design names have fixed colours; any other ticker gets one of the same family, always the same one.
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

    public static IValueConverter Background { get; } =
        new FuncValueConverter<string?, IBrush>(s => new SolidColorBrush(Color.Parse(For(s).Bg)));

    public static IValueConverter Foreground { get; } =
        new FuncValueConverter<string?, IBrush>(s => new SolidColorBrush(Color.Parse(For(s).Fg)));

    public static IValueConverter Text { get; } =
        new FuncValueConverter<string?, string>(s => Label(s));
}
