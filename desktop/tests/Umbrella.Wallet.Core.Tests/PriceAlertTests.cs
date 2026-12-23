using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>Price alerts: read as typed, kept across a restart, reported once, listed until dismissed.</summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class PriceAlertTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"noro-alerts-{Guid.NewGuid():N}");

    public PriceAlertTests() => TestDataIsolation.RestoreBaselineSettings();

    public void Dispose()
    {
        TestDataIsolation.RestoreBaselineSettings();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData("100000", 100000)]
    [InlineData(" 100 000 ", 100000)]
    [InlineData("0.25", 0.25)]
    [InlineData("0,25", 0.25)]
    [InlineData("0,125", 0.125)]
    public void A_price_is_read_as_a_person_types_it(string text, double expected)
    {
        Assert.True(PriceAlert.TryReadPrice(text, out var price));
        Assert.Equal((decimal)expected, price);
    }

    /// <summary>"100,000" is one hundred in Kyiv and a hundred thousand in New York: asked again, not guessed.</summary>
    [Theory]
    [InlineData("100,000")]
    [InlineData("1,000,000")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("1e9")]
    [InlineData("")]
    public void A_price_that_is_unclear_or_no_price_is_refused(string text) =>
        Assert.False(PriceAlert.TryReadPrice(text, out _));

    [Fact]
    public void The_saved_form_reads_back_and_damage_is_skipped()
    {
        PriceAlert[] alerts = [new("BTC", true, 100000m), new("DOGE", false, 0.0815m, Reached: true)];
        Assert.Equal(alerts, PriceAlert.Read(PriceAlert.Write(alerts)));
        Assert.Equal([new PriceAlert("ETH", false, 3000m)], PriceAlert.Read("BTC>;x;ETH<3000;>5;SOL>0"));
        Assert.Empty(PriceAlert.Read(null));
    }

    [Fact]
    public void An_alert_is_reported_once_and_listed_until_it_is_dismissed()
    {
        var vm = NewViewModel();
        PriceAt(vm, 90_000);

        vm.PriceAlertInput = "100000";
        vm.AddPriceAlertCommand.Execute(null);
        vm.PriceAlertInput = "80000";
        vm.AddPriceAlertCommand.Execute(null);
        Assert.Equal([true, false], vm.PriceAlerts.Select(a => a.Above));

        Prices(vm, 95_000);
        Assert.DoesNotContain(vm.PriceAlerts, a => a.Reached);

        Prices(vm, 100_000);
        Assert.True(vm.ToastVisible);
        Assert.Equal([true, false], vm.PriceAlerts.Select(a => a.Reached));

        vm.ToastVisible = false;
        Prices(vm, 101_000);
        Assert.False(vm.ToastVisible);

        // After a restart the reached one is still there to be seen, and still not reported again.
        var again = NewViewModel();
        Assert.Equal(vm.PriceAlerts, again.PriceAlerts);
        again.RemovePriceAlertCommand.Execute(again.PriceAlerts[0]);
        Assert.Equal(80_000m, Assert.Single(again.PriceAlerts).TargetUsd);
    }

    [Fact]
    public void An_unclear_price_says_so_and_adds_nothing()
    {
        var vm = NewViewModel();
        PriceAt(vm, 90_000);
        vm.PriceAlertInput = "100,000";
        vm.AddPriceAlertCommand.Execute(null);
        Assert.Empty(vm.PriceAlerts);
        Assert.NotEmpty(vm.PriceAlertError);
    }

    private MainViewModel NewViewModel() =>
        new(new EncryptedFileSeedVault(Path.Combine(_directory, "vault.json")));

    private static void PriceAt(MainViewModel vm, double usd)
    {
        var index = vm.Market.ToList().FindIndex(m => m.Symbol == "BTC");
        vm.Market[index] = vm.Market[index] with { Price = usd, HasPrice = true };
        vm.SelectedMarketSymbol = "BTC";
    }

    private static void Prices(MainViewModel vm, decimal btc) =>
        vm.CheckPriceAlerts(new Dictionary<string, decimal> { ["BTC"] = btc });
}
