using System.Text.Json;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// Solana, native TRON, Bitcoin Cash, TON and Cardano balances each had one free server, and were
/// unreadable whenever it had a bad day. Each now has a second, asked only when the first gave nothing and
/// only when the user chose no server of their own.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class SecondServerTests
{
    private const string Sol = "4Nd1mBQtrMJVYVfKf2PJy9NZUZdTAsp7D4xWLs4gDB4T";
    private const string Ton = "EQBvW8Z5huBkMJYdnfAEM5JqTNkuWX3diqYENkWsIL0XggGG";
    private const string Trx = "TUEZSdKsoDHQMeZwihtdoBiN46zxhGWYdH";
    private const string Ada = "addr1vx2fxv2umyhttkxyxp8x0dlpdt3k6cwng5pxj3jhsydzerspjrlsz";
    private const string Bch = "bitcoincash:qp3wjpa3tjlj042z2wv7hahsldgwhwy0rq9sywjpyy";
    private const string Mine = "https://my-own-node.example";

    /// <summary>The chain, its first server, the second, and the second's answer for two and a half coins.</summary>
    public static TheoryData<ChainId, string, string, string, string> Chains => new()
    {
        { ChainId.Sol, Sol, "api.mainnet-beta.solana.com", "solana-rpc.publicnode.com",
            """{"jsonrpc":"2.0","id":1,"result":{"context":{"slot":1},"value":2500000000}}""" },
        { ChainId.Tron, Trx, "apilist.tronscanapi.com", "api.trongrid.io/v1/accounts",
            """{"data":[{"address":"41aa","balance":2500000}],"success":true}""" },
        { ChainId.Ton, Ton, "toncenter.com", "tonapi.io/v2/accounts",
            """{"address":"0:aa","balance":2500000000,"status":"active"}""" },
        { ChainId.Ada, Ada, "api.koios.rest", "3xpl.com/cardano/address",
            """{"data":{"balances":{"cardano-main":{"cardano":{"balance":"2500000","events":3}}}}}""" },
        { ChainId.Bch, Bch, "api.haskoin.com", "api.bitcore.io/api/BCH",
            """{"confirmed":250000000,"unconfirmed":0,"balance":250000000}""" },
    };

    private static Task<ChainBalance?> Read(ChainId chain, string address) =>
        new PublicChainBalanceClient().GetBalanceAsync(chain, address);

    [Theory]
    [MemberData(nameof(Chains))]
    public async Task The_second_server_answers_when_the_first_is_busy(
        ChainId chain, string address, string first, string second, string answer)
    {
        using var net = new FakeNetwork((url, _) =>
            url.Contains(first, StringComparison.Ordinal) ? FakeNetwork.Status(429)
            : url.Contains(second, StringComparison.Ordinal) ? FakeNetwork.Json(answer)
            : null);

        var balance = await Read(chain, address);

        Assert.Equal(2.5m, balance?.NativeAmount);
        Assert.DoesNotContain("bitcoincash", string.Join(" ", net.Asked.Where(a => a.Contains("bitcore"))));
    }

    [Theory]
    [MemberData(nameof(Chains))]
    public async Task A_chosen_server_is_never_backed_up_by_a_public_one(
        ChainId chain, string address, string first, string second, string answer)
    {
        using var net = new FakeNetwork((url, _) =>
            url.Contains(second, StringComparison.Ordinal) ? FakeNetwork.Json(answer) : null);
        var symbol = chain switch { ChainId.Tron => "TRX", _ => chain.ToString().ToUpperInvariant() };
        ChainEndpoints.SetOverride(symbol, Mine);

        var balance = await Read(chain, address);

        Assert.Null(balance);
        Assert.Equal(0, net.CountOf(second));
        // Native TRX is read from TronScan whatever TRON server was chosen (the choice is for the TronGrid
        // API); every other chain asks the chosen server and nobody else.
        if (chain != ChainId.Tron) Assert.Equal(0, net.CountOf(first));
    }

    [Fact]
    public void Only_a_clear_answer_from_the_spares_is_a_balance()
    {
        static decimal? Grid(string json) => PublicChainBalanceClient.ParseTronGridAccount(JsonDocument.Parse(json).RootElement);
        static decimal? Xpl(string json) => PublicChainBalanceClient.Parse3xplAda(JsonDocument.Parse(json).RootElement);

        // Never activated, and activated with nothing on it: both are a real zero.
        Assert.Equal(0m, Grid("""{"data":[],"success":true}"""));
        Assert.Equal(0m, Grid("""{"data":[{"address":"41aa"}],"success":true}"""));
        Assert.Null(Grid("""{"data":[],"success":false}"""));
        Assert.Null(Grid("""{"Error":"request rate exceeded"}"""));
        Assert.Null(Grid("""{"data":[{}],"success":true}"""));

        Assert.Equal(0m, Xpl("""{"data":{"balances":{"cardano-main":[]}}}"""));
        Assert.Null(Xpl("""{"data":null,"context":{"code":429}}"""));
        Assert.Null(Xpl("""{"data":{"balances":[]}}"""));
        Assert.Null(Xpl("""{"data":{"balances":{"cardano-main":{"cardano":{}}}}}"""));
    }

    [Fact]
    public async Task Bitcoin_Cash_coins_are_listed_by_the_second_explorer_when_Haskoin_is_down()
    {
        using var net = new FakeNetwork((url, _) => url.Contains("api.bitcore.io/api/BCH", StringComparison.Ordinal)
            ? FakeNetwork.Json($$"""[{"mintTxid":"{{new string('a', 64)}}","mintIndex":0,"value":5000,"mintHeight":100,"spentHeight":-2,"spentTxid":""}]""")
            : null);

        var coins = await FailoverUtxoExplorer.ForBitcoinCash().GetUtxosAsync(Bch, CancellationToken.None);

        Assert.Equal(5000, Assert.Single(coins).ValueSat);
        Assert.DoesNotContain(net.Asked, a => a.Contains("bitcore", StringComparison.Ordinal) && a.Contains("bitcoincash"));

        ChainEndpoints.SetOverride("BCH", Mine);
        Assert.IsType<HaskoinUtxoExplorer>(FailoverUtxoExplorer.ForBitcoinCash());
    }

    [Theory]
    [InlineData("Polygon", "polygon.gateway.tenderly.co")]
    [InlineData("Base", "base.drpc.org")]
    public async Task Polygon_and_Base_have_a_spare_server(string network, string spare)
    {
        using var net = new FakeNetwork((url, body) => !url.Contains(spare, StringComparison.Ordinal)
            ? null
            : body.Contains("eth_getBalance", StringComparison.Ordinal)
                ? FakeNetwork.Json("""{"result":"0xde0b6b3a7640000"}""")
                : FakeNetwork.Json("""{"result":"0x0f4240"}"""));
        var client = new PublicChainBalanceClient();

        var native = (await client.GetEvmSideReadsAsync(RememberedWallet.Eth)).Single(r => r.Network == network);
        var coins = (await client.GetEvmStablecoinsAsync(RememberedWallet.Eth)).Where(s => s.Token.Network == network).ToList();

        Assert.Equal(1m, native.Amount);
        Assert.NotEmpty(coins);
        Assert.All(coins, c => Assert.NotNull(c.Amount));
    }
}
