using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Umbrella.Wallet.App;

/// <summary>
/// "Tell me when BTC goes above 100,000": a coin, a side and a price in US dollars, kept on this device and
/// compared with the prices the wallet reads anyway. Nothing about it is sent anywhere.
/// </summary>
public sealed partial record PriceAlert(string Symbol, bool Above, decimal TargetUsd, bool Reached = false)
{
    /// <summary>More than anybody reads, and a bound on what a settings file can make the wallet draw.</summary>
    public const int MaxAlerts = 20;

    public string Label => $"{Symbol} {(Above ? "≥" : "≤")} {Fx.Price((double)TargetUsd)}";

    public bool IsMetBy(decimal priceUsd) =>
        priceUsd > 0 && (Above ? priceUsd >= TargetUsd : priceUsd <= TargetUsd);

    /// <summary>The settings form, <c>BTC&gt;100000;ETH&lt;3000!</c>: "!" marks one that was reached and not dismissed.</summary>
    public static string Write(IEnumerable<PriceAlert> alerts) =>
        string.Join(';', alerts.Select(a =>
            $"{a.Symbol}{(a.Above ? '>' : '<')}{a.TargetUsd.ToString(CultureInfo.InvariantCulture)}{(a.Reached ? "!" : "")}"));

    public static List<PriceAlert> Read(string? text)
    {
        var list = new List<PriceAlert>();
        foreach (Match m in Written().Matches(text ?? string.Empty).Take(MaxAlerts))
        {
            if (decimal.TryParse(m.Groups[3].ValueSpan, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var target) && target > 0)
                list.Add(new(m.Groups[1].Value, m.Groups[2].Value == ">", target, m.Groups[4].Length > 0));
        }

        return list;
    }

    /// <summary>
    /// A price as a person types it, with "." or "," before the decimals and spaces between thousands.
    /// "100,000" is refused: it is a hundred thousand to some readers and one hundred to others.
    /// </summary>
    public static bool TryReadPrice(string? text, out decimal price)
    {
        price = 0;
        var plain = string.Concat((text ?? string.Empty).Where(c => !char.IsWhiteSpace(c)));
        if (!Typed().IsMatch(plain) || Ambiguous().IsMatch(plain)) return false;
        return decimal.TryParse(plain.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out price) && price > 0;
    }

    [GeneratedRegex(@"(?<=^|;)([A-Z0-9]{1,12})([<>])([0-9]{1,15}(?:\.[0-9]{1,12})?)(!?)(?=;|$)", RegexOptions.CultureInvariant)]
    private static partial Regex Written();

    [GeneratedRegex(@"^[0-9]{1,15}([.,][0-9]{1,12})?$", RegexOptions.CultureInvariant)]
    private static partial Regex Typed();

    [GeneratedRegex(@"^[1-9][0-9]{0,2},[0-9]{3}$", RegexOptions.CultureInvariant)]
    private static partial Regex Ambiguous();
}
