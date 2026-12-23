using System.Diagnostics;
using System.Net.Http.Headers;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// A balance does not wait out a server that says nothing, and a server that asked to be left alone is
/// asked last until then. The readers of one address had no limit of their own, so a hanging server held
/// each figure back for the client's whole twenty seconds.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class ReadDeadlineTests
{
    private const string First = "ethereum-rpc.publicnode.com";
    private const string Mine = "https://my-own-node.example";
    private const string Sol = "4Nd1mBQtrMJVYVfKf2PJy9NZUZdTAsp7D4xWLs4gDB4T";
    private const string Ton = "UQCD39VS5jcptHL8vMjEXrzGaRcCVYto7HUn4bpAOg8xqB2N";
    private const string Trx = "TUEZSdKsoDHQMeZwihtdoBiN46zxhGWYdH";
    private const string Ada = "addr1vx2fxv2umyhttkxyxp8x0dlpdt3k6cwng5pxj3jhsydzerspjrlsz";

    private const string OneCoin = """{"result":"0xde0b6b3a7640000"}""";

    [Fact]
    public async Task A_server_that_says_nothing_is_left_after_its_deadline()
    {
        string[] silent =
        [
            First, "arb1.arbitrum.io", "api.mainnet-beta.solana.com", "toncenter.com", "apilist.tronscanapi.com",
            "api.koios.rest",
        ];
        using var net = new FakeNetwork((_, body) => body.Contains("eth_", StringComparison.Ordinal)
            ? FakeNetwork.Json(OneCoin)
            : null)
        {
            Before = (url, _, ct) => silent.Any(s => url.Contains("//" + s, StringComparison.Ordinal))
                ? Task.Delay(Timeout.Infinite, ct)
                : Task.CompletedTask,
        };
        var client = new PublicChainBalanceClient();
        var clock = Stopwatch.StartNew();

        var eth = client.GetBalanceAsync(ChainId.Eth, RememberedWallet.Eth);
        var side = client.GetEvmSideReadsAsync(RememberedWallet.Eth);
        var stable = client.GetEvmStablecoinsAsync(RememberedWallet.Eth);
        var others = new[]
        {
            client.GetBalanceAsync(ChainId.Sol, Sol), client.GetBalanceAsync(ChainId.Ton, Ton),
            client.GetBalanceAsync(ChainId.Tron, Trx), client.GetBalanceAsync(ChainId.Ada, Ada),
        };
        await Task.WhenAll(eth, side, stable, Task.WhenAll(others));

        // The client itself gives up at twenty seconds; the read gives up at eight.
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"took {clock.Elapsed.TotalSeconds:0.0} s");
        Assert.Equal(1m, (await eth)!.NativeAmount);                                   // the next server
        Assert.Equal(1m, (await side).Single(r => r.Network == "Arbitrum").Amount);
        Assert.All(await stable, s => Assert.NotNull(s.Amount));
    }

    [Fact]
    public async Task A_server_that_asks_to_be_left_alone_is_asked_last_until_then()
    {
        using var net = new FakeNetwork((url, _) =>
        {
            if (!url.Contains("//" + First, StringComparison.Ordinal)) return FakeNetwork.Json(OneCoin);
            var busy = FakeNetwork.Status(429);
            busy.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(30));
            return busy;
        });
        var client = new PublicChainBalanceClient();

        Assert.NotNull(await client.GetBalanceAsync(ChainId.Eth, RememberedWallet.Eth));
        Assert.NotNull(await client.GetBalanceAsync(ChainId.Eth, RememberedWallet.Eth));
        Assert.Equal(1, net.CountOf("//" + First));                                    // once, and not again

        // A server the user chose is theirs: asked first, whatever it said last time.
        ChainEndpoints.SetOverride("ETH", Mine);
        ExplorerHttp.Bench(Mine);
        net.Asked.Clear();
        Assert.NotNull(await client.GetBalanceAsync(ChainId.Eth, RememberedWallet.Eth));
        Assert.StartsWith("POST " + Mine, net.Asked.First());
    }

    [Fact]
    public void A_new_route_forgets_who_was_refusing_the_old_one()
    {
        var was = PublicHttp.RequireProxy;
        ExplorerHttp.Bench("https://benched.example/api");
        Assert.True(ExplorerHttp.IsBenched("https://benched.example/api"));
        try
        {
            PublicHttp.SetRequireProxy(!was);

            Assert.False(ExplorerHttp.IsBenched("https://benched.example/api"));
        }
        finally
        {
            PublicHttp.SetRequireProxy(was);
        }
    }

    [Fact]
    public async Task Polkadots_two_chains_are_read_at_the_same_time()
    {
        var relayAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var together = false;
        using var net = new FakeNetwork
        {
            Before = async (url, _, ct) =>
            {
                if (!url.Contains("asset-hub", StringComparison.Ordinal))
                {
                    relayAsked.TrySetResult();
                    return;
                }

                // The first chain's server answers only once the second has been asked too.
                if (await Task.WhenAny(relayAsked.Task, Task.Delay(TimeSpan.FromSeconds(3), ct)) == relayAsked.Task)
                    together = true;
            },
        };

        await new PublicChainBalanceClient().GetBalanceAsync(
            ChainId.Dot, "15oF4uVJwmo4TdGW7VfQxNLavjCXviqxT9S1MgbjMNHr6Sp5");

        Assert.True(together);
    }
}
