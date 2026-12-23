using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// The wallet's own token and side-network rows are there at unlock, as last known. They were saved but
/// not brought back: the total started short at every unlock, and stayed short for as long as the source
/// of those rows did not answer.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class CachedRowsAtUnlockTests
{
    private const string Kick = "0x4104AA7015F609a1ca3f281D763c6Da0455b4694";
    private const string ArbUsdt = "0xFd086bC7CD5C481DCC9C85ebE478A1C0b69FCbb9";
    private const string Elsewhere = "0x1111111111111111111111111111111111111111";

    private static HttpResponseMessage? Answers(string url, string body)
    {
        if (url.Contains("eth.blockscout.com", StringComparison.Ordinal))
            return FakeNetwork.Json($$$"""[{"token":{"type":"ERC-20","symbol":"KICK","name":"Kick token","address_hash":"{{{Kick}}}","decimals":"8"},"value":"500000000"}]""");
        if (!url.Contains("arb1.arbitrum.io", StringComparison.Ordinal)) return null;
        if (body.Contains("eth_getBalance", StringComparison.Ordinal))
            return FakeNetwork.Json("""{"result":"0x1bc16d674ec80000"}""");          // 2 ETH
        return body.Contains(ArbUsdt, StringComparison.OrdinalIgnoreCase)
            ? FakeNetwork.Json("""{"result":"0x2faf080"}""")                          // 50 USDT
            : null;
    }

    private static (double, BalanceRead, string)? Row(RememberedWallet wallet, Func<WalletAccountViewModel, bool> which) =>
        wallet.Vm.Accounts.SingleOrDefault(which) is { } row ? (row.Amount, row.Balance, row.SupportStatus) : null;

    [Fact]
    public async Task Token_rollup_and_stablecoin_rows_are_back_at_unlock_as_last_known()
    {
        using var wallet = await RememberedWallet.CreateAsync("ETH");
        using var net = new FakeNetwork(Answers);
        await wallet.OpenAsync();
        var kick = wallet.Vm.Accounts.Single(a => a.Contract == Kick);
        var usdt = wallet.Vm.Accounts.Single(a => a.Contract == ArbUsdt);

        wallet.Vm.LockVault();
        net.Answer = (_, _) => null;
        await wallet.OpenAsync();

        Assert.Equal((5, BalanceRead.Cached, "Ready"), Row(wallet, a => a.Contract == Kick));
        Assert.Equal((50, BalanceRead.Cached, "Ready"), Row(wallet, a => a.Contract == ArbUsdt));
        Assert.Equal(2, Row(wallet, a => a.Symbol == "ETH" && a.Chain == "Arbitrum")!.Value.Item1);
        // Everything a send of the token routes on came back with it.
        var again = wallet.Vm.Accounts.Single(a => a.Contract == ArbUsdt);
        Assert.Equal((usdt.Name, usdt.Chain, usdt.Derivation, usdt.TokenDecimals, usdt.Price),
            (again.Name, again.Chain, again.Derivation, again.TokenDecimals, again.Price));
        Assert.Equal((kick.TokenDecimals, kick.IsSuspectedSpam), (8, wallet.Vm.Accounts.Single(a => a.Contract == Kick).IsSuspectedSpam));
        Assert.Contains(wallet.Saved(), e => e.Contract == Kick && e.Amount == 5);
    }

    [Fact]
    public async Task Rows_that_are_not_the_wallets_own_do_not_come_back()
    {
        using var wallet = await RememberedWallet.CreateAsync("ETH");
        wallet.Remember(
            // A token at an address that was watched and has been removed since.
            new BalanceStore.Entry("KICK", Elsewhere, 9, 0, 0, "Ethereum", "ERC20 on Ethereum", Kick, "Kick", "Watch", 8),
            // A watched address's coin, and an exchange's funds.
            new BalanceStore.Entry("ETH", Elsewhere, 9, 0, 0, "ETH", "external", "", "Watch · ETH", "Watch"),
            new BalanceStore.Entry("ATOM", "Main", 9, 0, 0, "Binance", "Binance", "", "Main · ATOM", "Exchange"),
            // A token row without the contract that would say which token it is.
            new BalanceStore.Entry("USDT", RememberedWallet.Eth, 9, 1, 0, "Ethereum", "ERC20 on Ethereum"));
        using var net = new FakeNetwork();

        await wallet.OpenAsync();

        Assert.DoesNotContain(wallet.Vm.Accounts, a => a.Amount == 9);
    }

    [Fact]
    public async Task The_refresh_timer_leaves_a_running_refresh_alone()
    {
        using var wallet = await RememberedWallet.CreateAsync("ETH");
        using var net = new FakeNetwork();
        await wallet.OpenAsync();
        var tick = typeof(MainViewModel).GetMethod("OnAutoRefreshTickAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        Task Tick() => (Task)tick.Invoke(wallet.Vm, null)!;
        var before = net.CountOf("eth_getBalance");

        wallet.Vm.IsRefreshing = true;   // one is under way
        for (var i = 0; i < 4; i++) await Tick();
        Assert.Equal(before, net.CountOf("eth_getBalance"));

        wallet.Vm.IsRefreshing = false;
        for (var i = 0; i < 2; i++) await Tick();
        Assert.True(net.CountOf("eth_getBalance") > before);
    }

    [Fact]
    public async Task Figures_saved_by_an_earlier_version_still_load()
    {
        using var wallet = await RememberedWallet.CreateAsync("ETH");
        wallet.RememberRaw(new[]
        {
            new { Symbol = "ETH", Address = RememberedWallet.Eth, Amount = 3.0, Price = 10.0, Change = 0.0, Network = "Ethereum" },
        });
        using var net = new FakeNetwork();

        await wallet.OpenAsync();

        Assert.Equal((3, BalanceRead.Cached), (wallet.Row("ETH", "Ethereum").Amount, wallet.Row("ETH", "Ethereum").Balance));
        var loaded = Assert.Single(wallet.Saved(), e => e.Symbol == "ETH");
        Assert.Equal(("", -1, false), (loaded.TokenWallet, loaded.Decimals, loaded.Spam));
    }
}
