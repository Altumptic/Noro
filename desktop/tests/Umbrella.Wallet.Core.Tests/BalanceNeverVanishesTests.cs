using System.Reflection;
using System.Text.RegularExpressions;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Infrastructure;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// A balance never vanishes, and never becomes zero, because a free server failed.
///
/// Each of these happened in the shipped wallet. They go through the view model as a user does: a wallet
/// used before is unlocked, the servers behave in one particular bad way, and the row, the total and the
/// figures saved for the next unlock are looked at — and then the servers answer again, so that a row
/// cannot pass by simply never changing.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class BalanceNeverVanishesTests
{
    private static BalanceStore.Entry Btc(double amount) =>
        new("BTC", RememberedWallet.Btc, amount, 60_000, 0, "Bitcoin");

    /// <summary>An Esplora server: the given addresses hold these many satoshi, the rest were never used.</summary>
    private static HttpResponseMessage? Esplora(string url, IReadOnlyDictionary<string, long> held)
    {
        var m = Regex.Match(url, @"^https://(?:mempool\.space|mempool\.ninja|blockstream\.info)/api/address/([^/]+)(/utxo)?$");
        if (!m.Success) return null;
        var sats = held.GetValueOrDefault(m.Groups[1].Value);
        if (m.Groups[2].Success)
            return FakeNetwork.Json(sats == 0 ? "[]"
                : $$$"""[{"txid":"{{{new string('a', 64)}}}","vout":0,"value":{{{sats}}},"status":{"confirmed":true}}]""");
        var used = sats > 0 ? 1 : 0;
        return FakeNetwork.Json(
            $$$"""{"chain_stats":{"tx_count":{{{used}}},"funded_txo_sum":{{{sats}}},"spent_txo_sum":0},"mempool_stats":{"tx_count":0}}""");
    }

    private static readonly Dictionary<string, long> Nothing = [];

    // ---- reading a chain's own number -------------------------------------------------------------------

    [Theory]
    [InlineData("0xde0b6b3a7640000", 1)]    // one ETH: it was read as −0.15
    [InlineData("0x8ac7230489e80000", 10)]
    public async Task An_ether_balance_is_never_read_as_negative(string wei, int coins)
    {
        using var net = new FakeNetwork((_, body) => body.Contains("eth_getBalance", StringComparison.Ordinal)
            ? FakeNetwork.Json($$"""{"jsonrpc":"2.0","id":1,"result":"{{wei}}"}""")
            : null);

        var read = await new PublicChainBalanceClient().GetBalanceAsync(ChainId.Eth, RememberedWallet.Eth);

        Assert.Equal(coins, read?.NativeAmount);
    }

    // ---- the Bitcoin family: the address scan -----------------------------------------------------------

    [Fact]
    public async Task With_every_server_refusing_a_bitcoin_balance_stays_as_it_was_last_known()
    {
        using var wallet = await RememberedWallet.CreateAsync("BTC");
        wallet.Remember(Btc(0.5));
        using var net = new FakeNetwork();

        await wallet.OpenAsync();

        var row = wallet.Row("BTC");
        Assert.Equal((0.5, BalanceRead.Cached), (row.Amount, row.Balance));
        Assert.True(net.CountOf("mempool.space") > 0);                         // it did ask
        Assert.Contains(wallet.Vm.Holdings, h => h.Symbol == "BTC" && h.Amount == 0.5);   // not folded away as empty
        Assert.Equal(0.5, Assert.Single(wallet.Saved(), e => e.Symbol == "BTC").Amount);  // nor saved as 0

        // The servers are back: the figure is the chain's again, and an emptied wallet reads as empty.
        ExplorerHttp.ForgetBenches();
        net.Answer = (url, _) => Esplora(url, new Dictionary<string, long> { [RememberedWallet.Btc] = 20_000_000 });
        await wallet.RefreshAsync();
        Assert.Equal((0.2, BalanceRead.Live), (wallet.Row("BTC").Amount, wallet.Row("BTC").Balance));
    }

    [Fact]
    public async Task A_bitcoin_balance_nobody_ever_read_is_unknown_not_zero()
    {
        using var wallet = await RememberedWallet.CreateAsync("BTC");
        using var net = new FakeNetwork();

        await wallet.OpenAsync();

        Assert.Equal(BalanceRead.Unknown, wallet.Row("BTC").Balance);
        Assert.True(wallet.Vm.IsTotalIncomplete);
    }

    [Fact]
    public async Task A_scan_that_reached_only_some_addresses_never_lowers_a_balance()
    {
        using var wallet = await RememberedWallet.CreateAsync("BTC");
        wallet.Remember(Btc(0.5));
        // The first address answers (0.1 BTC on it); every other one is refused.
        using var net = new FakeNetwork((url, _) => url.Contains(RememberedWallet.Btc, StringComparison.Ordinal)
            ? Esplora(url, new Dictionary<string, long> { [RememberedWallet.Btc] = 10_000_000 })
            : null);

        await wallet.OpenAsync();

        Assert.Equal((0.5, BalanceRead.Cached), (wallet.Row("BTC").Amount, wallet.Row("BTC").Balance));
        // Half a scan is not kept: the Send screen looks again by itself instead of answering "not synced".
        Assert.Empty(RememberedWallet.Field<System.Collections.IDictionary>(wallet.Vm, "_utxoScans"));
    }

    [Fact]
    public async Task A_failed_scan_after_a_good_one_says_last_known()
    {
        using var wallet = await RememberedWallet.CreateAsync("BTC");
        using var net = new FakeNetwork((url, _) => Esplora(url, new Dictionary<string, long> { [RememberedWallet.Btc] = 30_000_000 }));
        await wallet.OpenAsync();
        Assert.Equal((0.3, BalanceRead.Live), (wallet.Row("BTC").Amount, wallet.Row("BTC").Balance));
        var read = wallet.Row("BTC").LastReadAt;
        Assert.NotNull(read);

        net.Answer = (_, _) => null;
        RememberedWallet.Field<System.Collections.IDictionary>(wallet.Vm, "_lastUtxoScan").Clear();   // due again
        await wallet.RefreshAsync();

        Assert.Equal((0.3, BalanceRead.Cached), (wallet.Row("BTC").Amount, wallet.Row("BTC").Balance));
        Assert.Equal(read, wallet.Row("BTC").LastReadAt);
    }

    [Fact]
    public async Task After_a_send_a_failed_scan_keeps_the_balance_less_what_was_sent()
    {
        using var wallet = await RememberedWallet.CreateAsync("BTC");
        var held = new Dictionary<string, long> { [RememberedWallet.Btc] = 100_000_000 };
        using var net = new FakeNetwork((url, _) => Esplora(url, held));
        await wallet.OpenAsync();

        // What a send does: the row is debited, and the stored scan is dropped so the next one is fresh.
        Invoke(wallet.Vm, "ShowDebitNow", "BTC", 0.4m);
        foreach (var field in new[] { "_utxoScans", "_lastUtxoScan" })
            RememberedWallet.Field<System.Collections.IDictionary>(wallet.Vm, field).Clear();

        // Only the paying address answers, and its server has not seen the send yet.
        net.Answer = (url, _) => url.Contains(RememberedWallet.Btc, StringComparison.Ordinal) ? Esplora(url, held) : null;
        await wallet.RefreshAsync();
        Assert.Equal(0.6, wallet.Row("BTC").Amount, 8);

        // A whole scan of servers still behind says 1 BTC: the send is still taken off it.
        ExplorerHttp.ForgetBenches();
        net.Answer = (url, _) => Esplora(url, held);
        await wallet.RefreshAsync();
        Assert.Equal(0.6, wallet.Row("BTC").Amount, 8);

        // And once they have seen it, their figure stands.
        held[RememberedWallet.Btc] = 59_990_000;
        RememberedWallet.Field<System.Collections.IDictionary>(wallet.Vm, "_lastUtxoScan").Clear();
        await wallet.RefreshAsync();
        Assert.Equal((0.5999, BalanceRead.Live), (wallet.Row("BTC").Amount, wallet.Row("BTC").Balance));
    }

    [Fact]
    public async Task A_balance_nobody_ever_read_does_not_come_back_as_zero_at_the_next_unlock()
    {
        using var wallet = await RememberedWallet.CreateAsync("BTC");
        // Prices answer, balances do not: the row has a price and no amount.
        using var net = new FakeNetwork((url, _) => url.Contains("coingecko", StringComparison.Ordinal)
            ? FakeNetwork.Json("""[{"id":"bitcoin","symbol":"btc","current_price":60000,"price_change_percentage_24h":1}]""")
            : null);
        await wallet.OpenAsync();
        wallet.Vm.LockVault();

        await wallet.OpenAsync();

        Assert.Equal(BalanceRead.Unknown, wallet.Row("BTC").Balance);
        Assert.DoesNotContain(wallet.Saved(), e => e.Symbol == "BTC");
    }

    // ---- the same, for a watch-only wallet --------------------------------------------------------------

    // The account whose first receive address is the phrase's own.
    private const string Zpub =
        "zpub6rFR7y4Q2AijBEqTUquhVz398htDFrtymD9xYYfG1m4wAcvPhXNfE3EfH1r1ADqtfSdVCToUG868RvUUkgDKf31mGDtKsAYz2oz2AGutZYs";

    [Fact]
    public async Task A_watched_account_keeps_its_balance_when_no_server_answers()
    {
        using var wallet = await RememberedWallet.CreateWatchAsync(Zpub);
        var held = new Dictionary<string, long> { [RememberedWallet.Btc] = 50_000_000 };
        using var net = new FakeNetwork((url, _) => Esplora(url, held));
        await wallet.OpenAsync();
        Assert.Equal((0.5, BalanceRead.Live), (wallet.Row("BTC").Amount, wallet.Row("BTC").Balance));
        Assert.NotEqual(RememberedWallet.Btc, wallet.Row("BTC").Address);   // moved on to an unused one
        var read = wallet.Row("BTC").LastReadAt;
        Assert.NotNull(read);

        wallet.Vm.LockVault();
        ExplorerHttp.ForgetBenches();
        net.Answer = (_, _) => null;
        await wallet.OpenAsync();

        Assert.Equal((0.5, BalanceRead.Cached), (wallet.Row("BTC").Amount, wallet.Row("BTC").Balance));
        Assert.Equal(0.5, Assert.Single(wallet.Saved(), e => e.Symbol == "BTC").Amount);
        Assert.Equal(read, wallet.Row("BTC").LastReadAt);
    }

    [Fact]
    public async Task A_watched_account_read_only_in_part_is_not_lowered()
    {
        using var wallet = await RememberedWallet.CreateWatchAsync(Zpub);
        var held = new Dictionary<string, long> { [RememberedWallet.Btc] = 50_000_000 };
        using var net = new FakeNetwork((url, _) => Esplora(url, held));
        await wallet.OpenAsync();

        // Only the first address answers now, with less on it than the account was last seen to hold.
        ExplorerHttp.ForgetBenches();
        held[RememberedWallet.Btc] = 10_000_000;
        net.Answer = (url, _) => url.Contains(RememberedWallet.Btc, StringComparison.Ordinal) ? Esplora(url, held) : null;
        await wallet.RefreshAsync();

        Assert.Equal((0.5, BalanceRead.Cached), (wallet.Row("BTC").Amount, wallet.Row("BTC").Balance));
    }

    [Fact]
    public async Task A_walk_that_was_cut_short_is_walked_again_from_the_start()
    {
        using var wallet = await RememberedWallet.CreateWatchAsync(Zpub);
        using var net = new FakeNetwork((url, _) => url.Contains(RememberedWallet.Btc, StringComparison.Ordinal)
            ? Esplora(url, new Dictionary<string, long> { [RememberedWallet.Btc] = 10_000_000 })
            : null);
        await wallet.OpenAsync();
        Assert.Equal(0.1, wallet.Row("BTC").Amount, 8);   // a floor, marked as such
        Assert.Equal(BalanceRead.Cached, wallet.Row("BTC").Balance);

        ExplorerHttp.ForgetBenches();
        var asked = net.Asked.Count;
        net.Answer = (url, _) => Esplora(url, Nothing);
        await wallet.RefreshAsync();

        // A full gap walk (20 receive and 20 change addresses at the least), not the short refresh.
        Assert.True(net.Asked.Skip(asked).Count(a => a.Contains("/api/address/", StringComparison.Ordinal)) >= 40);
    }

    private static void Invoke(MainViewModel vm, string method, params object[] args) =>
        typeof(MainViewModel).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, args);
}
