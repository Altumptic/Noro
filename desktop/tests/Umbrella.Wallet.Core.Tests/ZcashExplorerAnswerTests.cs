using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// Zcash sending against a scripted explorer: the coins are asked for with the limit that lists them
/// (<c>limit=0</c> means none of either kind, and a funded address read as empty), a list shorter than the
/// address's own count is never taken for the whole wallet, and a broadcast without a clear answer is
/// looked up more than once. Blockchair is never asked by these tests.
/// </summary>
public sealed class ZcashExplorerAnswerTests
{
    private const string Mnemonic =
        "abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon about";

    private static readonly string From = Address(0);
    private static readonly string To = Address(1);
    private static readonly string CoinId = new('b', 64);

    private static string Address(int index)
    {
        using var key = new HdAddressDeriver().DeriveZcashKey(Mnemonic, addressIndex: (uint)index);
        return ZcashAddress.EncodePublicKeyHash(key.PubKey.Hash.ToBytes());
    }

    /// <summary>An address dashboard with <paramref name="listed"/> coins of 0.01 ZEC out of <paramref name="count"/>.</summary>
    private static string Dashboard(int listed, int count)
    {
        var coins = string.Join(",", Enumerable.Range(0, listed).Select(i =>
            $$"""{"block_id":3399000,"transaction_hash":"{{CoinId}}","index":{{i}},"value":1000000}"""));
        return "{\"data\":{\"" + From + "\":{\"address\":{\"unspent_output_count\":" + count +
               "},\"utxo\":[" + coins + "]}}}";
    }

    private sealed class Explorer
    {
        public string Coins = Dashboard(1, 1);
        public Func<HttpResponseMessage>? Push;
        public Func<int, HttpResponseMessage> Lookup = _ => ScriptedNetwork.Json("""{"data":[]}""");
        public ScriptedNetwork Network { get; }
        public InstantTime Clock { get; } = new(DateTimeOffset.UnixEpoch);
        private int _lookups;

        public Explorer() => Network = new ScriptedNetwork((request, _) =>
        {
            var url = request.RequestUri!.ToString();
            if (url.Contains("/dashboards/address/")) return ScriptedNetwork.Json(Coins);
            if (url.Contains("/stats")) return ScriptedNetwork.Json("""{"data":{"best_block_height":3400000}}""");
            if (url.Contains("/push/")) return Push!();
            return Lookup(++_lookups);
        });

        public ZcashTransactionSender Sender() => new(Network.Client(), Clock);

        public int Lookups => _lookups;
    }

    [Fact]
    public async Task Coins_are_asked_for_with_a_limit_that_lists_them()
    {
        var explorer = new Explorer();

        var (quote, error) = await explorer.Sender().PrepareAsync(From, To, 0.001m);

        Assert.True(quote is not null, error);
        Assert.Contains(explorer.Network.Asked, a => a.Url.EndsWith($"/dashboards/address/{From}?limit=0,100"));
    }

    [Theory]
    // The answer limit=0 really gave: three coins at the address, none listed.
    [InlineData(0, 3)]
    // Too few listed to pay this amount, with more at the address.
    [InlineData(1, 120)]
    public async Task An_unlisted_coin_is_never_reported_as_no_money(int listed, int count)
    {
        var explorer = new Explorer { Coins = Dashboard(listed, count) };

        var (quote, error) = await explorer.Sender().PrepareAsync(From, To, 0.05m);

        Assert.Null(quote);
        Assert.Contains($"lists only {listed} of this address's {count} coins", error);
    }

    [Fact]
    public async Task Listed_coins_that_cover_the_payment_can_still_pay_it()
    {
        var explorer = new Explorer { Coins = Dashboard(2, 500) };

        var (quote, error) = await explorer.Sender().PrepareAsync(From, To, 0.001m);

        Assert.True(quote is not null, error);
    }

    [Theory]
    [InlineData("""{"data":null,"context":{"code":503}}""")]
    [InlineData("""{"data":[]}""")]
    [InlineData("""{"data":{"t1x":{"utxo":[]}}}""")]   // no count: nothing to check the list against
    public async Task An_answer_without_the_coins_and_their_count_is_not_an_empty_wallet(string body)
    {
        var explorer = new Explorer { Coins = body };

        var (quote, error) = await explorer.Sender().PrepareAsync(From, To, 0.001m);

        Assert.Null(quote);
        Assert.Contains("could not be read", error);
    }

    private static async Task<(ZecSendResult Result, Explorer Explorer)> Send(
        Func<HttpResponseMessage> push, Func<string, int, HttpResponseMessage>? lookup = null)
    {
        var explorer = new Explorer { Push = push };
        var sender = explorer.Sender();
        var (quote, error) = await sender.PrepareAsync(From, To, 0.001m);
        Assert.True(quote is not null, error);
        using var key = new HdAddressDeriver().DeriveZcashKey(Mnemonic, addressIndex: 0);
        var (_, txId) = ZcashTransactionSender.Build(quote, key);
        if (lookup is not null) explorer.Lookup = n => lookup(txId, n);
        return (await sender.SignAndBroadcastAsync(quote, key), explorer);
    }

    [Theory]
    [InlineData(430, """{"data":null,"context":{"code":430,"error":"blacklisted","api":{"version":"2.0"}}}""")]
    [InlineData(200, "<html>Just a moment...</html>")]
    [InlineData(200, """{"data":{"transaction_hash":"ab"}}""")]
    public async Task A_push_without_a_clear_answer_is_looked_up_several_times_and_left_unclear(int status, string body)
    {
        var (result, explorer) = await Send(() => ScriptedNetwork.Json(body, status));

        Assert.False(result.Ok);
        Assert.True(result.Unclear);
        Assert.Equal(5, explorer.Lookups);
        Assert.Equal(5, explorer.Clock.Waits.Count);
        Assert.Single(explorer.Network.Asked, a => a.Url.Contains("/push/"));   // never pushed twice
    }

    [Fact]
    public async Task A_transaction_the_explorer_shows_a_moment_later_was_sent()
    {
        var (result, explorer) = await Send(
            () => ScriptedNetwork.Html("<html>bad gateway</html>", 502),
            (txId, attempt) => ScriptedNetwork.Json(attempt < 3
                ? """{"data":[]}"""
                : "{\"data\":{\"" + txId + "\":{\"transaction\":{\"block_id\":-1}}}}"));

        Assert.True(result.Ok, result.Error);
        Assert.Equal(3, explorer.Lookups);
    }

    [Fact]
    public async Task A_nodes_own_refusal_is_still_a_refusal()
    {
        var (result, explorer) = await Send(() => ScriptedNetwork.Json(
            """{"data":null,"context":{"code":400,"error":"Invalid transaction. Error: 16: bad-txns-inputs-spent"}}""", 400));

        Assert.False(result.Ok);
        Assert.False(result.Unclear);
        Assert.Equal(0, explorer.Lookups);
    }
}
