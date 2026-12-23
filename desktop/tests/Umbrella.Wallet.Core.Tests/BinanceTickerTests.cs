using System.Text.Json;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>A pair the exchange has closed must not price a coin: TONUSDT closed when Toncoin became GRAM.</summary>
public sealed class BinanceTickerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_766_490_000);

    private static Dictionary<string, (decimal Usd, decimal Change24h)> Read(string price, DateTimeOffset closed) =>
        PublicMarketRatesClient.ParseBinanceTickers(
            JsonDocument.Parse($$"""[{"symbol":"GRAMUSDT","lastPrice":"{{price}}","priceChangePercent":"-1.5","closeTime":{{closed.ToUnixTimeMilliseconds()}}}]""").RootElement,
            new Dictionary<string, string> { ["GRAMUSDT"] = "TON" }, Now);

    [Fact]
    public void A_trading_pair_prices_the_wallets_symbol() =>
        Assert.Equal((0.7152m, -1.5m), Read("0.71520000", Now.AddSeconds(-2))["TON"]);

    [Fact]
    public void A_closed_pair_is_left_to_the_next_source()
    {
        Assert.Empty(Read("0.00000000", Now));
        Assert.Empty(Read("1.62000000", Now.AddDays(-30)));
    }
}
