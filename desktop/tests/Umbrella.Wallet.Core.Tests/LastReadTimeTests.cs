using System.Reflection;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// A figure shown as last known says since when. The wallet keeps the time of each row's last good
/// reading, through failed reads and through lock and unlock, so a view can write "last known, 14:05"
/// instead of leaving an old number to look like today's.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class LastReadTimeTests
{
    private const string Kick = "0x4104AA7015F609a1ca3f281D763c6Da0455b4694";

    private static readonly DateTimeOffset Older = new(2026, 3, 4, 9, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Newer = new(2026, 3, 5, 18, 45, 0, TimeSpan.Zero);

    private static BalanceStore.Entry Eth(string network, double amount, DateTimeOffset? at) =>
        new("ETH", RememberedWallet.Eth, amount, 2_000, 0, network,
            network == "Ethereum" ? "external" : "EVM side-chain", Name: $"ETH · {network}", Status: "Ready", ReadAt: at);

    /// <summary>One ETH on Ethereum and on every side network, and one token.</summary>
    private static HttpResponseMessage? OneEverywhere(string url, string body)
    {
        if (url.Contains("eth.blockscout.com", StringComparison.Ordinal))
            return FakeNetwork.Json($$$"""[{"token":{"type":"ERC-20","symbol":"KICK","name":"Kick token","address_hash":"{{{Kick}}}","decimals":"8"},"value":"500000000"}]""");
        return body.Contains("eth_getBalance", StringComparison.Ordinal)
            ? FakeNetwork.Json("""{"result":"0xde0b6b3a7640000"}""")
            : null;
    }

    private static HoldingRowViewModel Holding(RememberedWallet wallet, string symbol) =>
        wallet.Vm.Holdings.Single(h => h.Symbol == symbol);

    [Fact]
    public async Task A_read_stamps_the_row_and_failed_reads_keep_that_time_through_a_relock()
    {
        using var wallet = await RememberedWallet.CreateAsync("ETH");
        using var net = new FakeNetwork(OneEverywhere);
        var before = DateTimeOffset.UtcNow;
        await wallet.OpenAsync();

        // Every row that was read carries a time: coins, side networks and tokens alike.
        var read = wallet.Vm.Accounts.Where(a => a.Balance == BalanceRead.Live).ToList();
        Assert.Contains(read, a => a.Contract.Length > 0);
        Assert.Contains(read, a => a.Chain == "Arbitrum");
        Assert.All(read, a => Assert.InRange(a.LastReadAt!.Value, before, DateTimeOffset.UtcNow));
        // A current figure has nothing to say about its age.
        Assert.Null(Holding(wallet, "ETH").LastReadAt);
        var coin = wallet.Row("ETH", "Ethereum").LastReadAt;
        var token = wallet.Vm.Accounts.Single(a => a.Contract == Kick);

        net.Answer = (_, _) => null;
        await wallet.RefreshAsync();

        Assert.Equal((BalanceRead.Cached, coin), (wallet.Row("ETH", "Ethereum").Balance, wallet.Row("ETH", "Ethereum").LastReadAt));
        Assert.Equal((BalanceRead.Cached, token.LastReadAt), TokenNow());

        wallet.Vm.LockVault();
        await wallet.OpenAsync();

        Assert.Equal((BalanceRead.Cached, coin), (wallet.Row("ETH", "Ethereum").Balance, wallet.Row("ETH", "Ethereum").LastReadAt));
        Assert.Equal((BalanceRead.Cached, token.LastReadAt), TokenNow());

        (BalanceRead, DateTimeOffset?) TokenNow()
        {
            var row = wallet.Vm.Accounts.Single(a => a.Contract == Kick);
            return (row.Balance, row.LastReadAt);
        }
    }

    [Fact]
    public async Task A_coin_merged_from_several_networks_shows_its_oldest_reading()
    {
        using var wallet = await RememberedWallet.CreateAsync("ETH");
        wallet.Remember(Eth("Ethereum", 1, Newer), Eth("Arbitrum", 2, Older));
        using var net = new FakeNetwork();

        await wallet.OpenAsync();

        var row = Holding(wallet, "ETH");
        Assert.Equal((3, true), (row.Amount, row.IsBalanceStale));
        Assert.Equal(Older, row.LastReadAt);
        Assert.Contains(Older.ToLocalTime().ToString("HH:mm", Fx.Culture), row.BalanceNote);
        // A failed read writes the old time back, not the time it failed.
        Assert.Contains(wallet.Saved(), e => e.Network == "Arbitrum" && e.ReadAt == Older);
    }

    [Fact]
    public async Task A_figure_saved_without_a_time_claims_none()
    {
        using var wallet = await RememberedWallet.CreateAsync("ETH");
        wallet.Remember(Eth("Ethereum", 1, Newer), Eth("Arbitrum", 2, at: null));
        using var net = new FakeNetwork();

        await wallet.OpenAsync();

        var row = Holding(wallet, "ETH");
        Assert.Null(row.LastReadAt);
        Assert.Equal(Loc.Instance["balance.stale"], row.BalanceNote);
    }

    [Fact]
    public async Task The_same_figure_read_again_moves_its_time()
    {
        using var wallet = await RememberedWallet.CreateAsync("ETH");
        using var net = new FakeNetwork(OneEverywhere);
        await wallet.OpenAsync();
        var row = wallet.Row("ETH", "Ethereum");
        var at = wallet.Vm.Accounts.IndexOf(row);
        wallet.Vm.Accounts[at] = row with { LastReadAt = Older };

        var readOne = typeof(MainViewModel).GetMethod("RefreshOneBalanceAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.True(await (Task<bool>)readOne.Invoke(wallet.Vm, [wallet.Vm.Accounts[at], CancellationToken.None])!);

        Assert.Equal(1, wallet.Vm.Accounts[at].Amount);
        Assert.True(wallet.Vm.Accounts[at].LastReadAt > Newer);
    }

    [Fact]
    public void The_note_gives_the_time_today_and_the_day_as_well_before_that()
    {
        static HoldingRowViewModel Stale(DateTimeOffset at) => new(
            "BTC", "Bitcoin", "Bitcoin", 60_000, 1, 60_000, 0, "bc1q…", "Ready", BalanceRead.Cached) { LastReadAt = at };

        var today = new DateTimeOffset(DateTime.Today.AddHours(0.5));
        var before = new DateTimeOffset(DateTime.Today.AddDays(-2).AddHours(14));

        Assert.Equal(today.ToString("HH:mm", Fx.Culture), Stale(today).LastReadLabel);
        Assert.Equal(before.ToString("d MMM, HH:mm", Fx.Culture), Stale(before).LastReadLabel);
        Assert.Equal(string.Format(Loc.Instance["balance.staleAt"], Stale(today).LastReadLabel), Stale(today).BalanceNote);
    }
}
