using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// The account history readers against the real default servers, for accounts known to have activity.
/// <c>Category=Live</c>: run by hand, never in CI — the suite must not fail because a public node is busy.
/// </summary>
[Trait("Category", "Live")]
[Collection(LiveNetworkCollection.Name)]
public sealed class AccountHistoryLiveTests
{
    private static void Online()
    {
        ChainEndpoints.ClearAll();
        PublicHttp.SetProxy(null);
        PublicHttp.SetRequireProxy(false);
    }

    [Fact]
    public async Task Xrp_history_reads_real_payments()
    {
        Online();
        var rows = await new AccountHistoryClient().GetXrpAsync("rEb8TK3gBgk5auZkwc6sHnwrGVJH8DuaLh", limit: 10);
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Equal("XRP", r.Asset));
        Assert.All(rows, r => Assert.True(r.UnixMs > new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds()));
    }

    [Fact]
    public async Task Stellar_history_reads_real_payments()
    {
        Online();
        var rows = await new AccountHistoryClient().GetStellarAsync("GAHK7EEG2WWHVKDNT4CEQFZGKF2LGDSW2IVM4S5DP42RBW3K6BTODB4A", limit: 10);
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Equal("XLM", r.Asset));
    }

    [Fact]
    public async Task Near_history_reads_real_transfers()
    {
        Online();
        // An exchange account with frequent plain transfers — including amounts past what a decimal holds
        // in yocto, which is the case the parser has to scale rather than drop.
        var rows = await new AccountHistoryClient().GetNearAsync("binance1.near", limit: 10);
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Equal("NEAR", r.Asset));
        Assert.All(rows, r => Assert.StartsWith("https://nearblocks.io/txns/", r.Explorer));
    }

    [Fact]
    public async Task Cosmos_history_falls_back_to_a_server_that_still_searches()
    {
        Online();
        // The archive node refuses to search (403, December 2026) and the other servers keep only recent
        // blocks, so no fixed account stays readable: take the sender of a transfer in a recent block.
        const string node = "https://cosmos-rest.publicnode.com/cosmos";
        async Task<System.Text.Json.JsonElement> Read(string path) =>
            System.Text.Json.JsonDocument.Parse(await PublicHttp.Shared.GetStringAsync(node + path)).RootElement;

        var tip = long.Parse((await Read("/base/tendermint/v1beta1/blocks/latest"))
            .GetProperty("block").GetProperty("header").GetProperty("height").GetString()!);
        string? sender = null;
        for (var height = tip - 2; sender is null && height > tip - 22; height--)
        {
            sender = (await Read($"/tx/v1beta1/txs/block/{height}")).GetProperty("txs").EnumerateArray()
                .SelectMany(t => t.GetProperty("body").GetProperty("messages").EnumerateArray())
                .Where(m => m.GetProperty("@type").GetString() == "/cosmos.bank.v1beta1.MsgSend")
                .Select(m => m.GetProperty("from_address").GetString())
                .FirstOrDefault();
        }

        Assert.NotNull(sender);
        var rows = await new AccountHistoryClient().GetCosmosAsync(sender);

        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Equal("ATOM", r.Asset));
        Assert.All(rows, r => Assert.StartsWith("https://www.mintscan.io/cosmos/tx/", r.Explorer));
    }

    public static TheoryData<int> EvmSideSources() => new() { 0, 1 };

    [Theory]
    [MemberData(nameof(EvmSideSources))]
    public async Task Each_evm_network_with_a_keyless_indexer_reads_real_transfers(int which)
    {
        Online();
        var (network, api, asset, explorer) = OnChainHistoryClient.EvmSideHistory[which];
        // A widely used public address with activity on every one of these networks.
        var rows = await new OnChainHistoryClient().GetEvmAsync("0xd8dA6BF26964aF9D7eEd9e03E53415D37aA96045", api, asset, explorer);
        Assert.True(rows.Count > 0, $"{network}: no rows from {api}");
        Assert.All(rows, r => Assert.Equal(asset, r.Asset));
        Assert.All(rows, r => Assert.StartsWith(explorer, r.Explorer));
    }

    public static TheoryData<int> EvmEventSources() => new() { 0, 1, 2, 3, 4, 5 };

    [Theory]
    [MemberData(nameof(EvmEventSources))]
    public async Task Each_evm_network_read_from_3xpl_answers_with_events(int which)
    {
        Online();
        var (network, chain, asset, explorer) = OnChainHistoryClient.EvmSideEvents[which];
        // Public addresses that move the native coin there every day: a cross-chain relayer on the
        // rollups and BNB Chain, an exchange on Polygon (where the relayer's recent events move nothing).
        var busy = network == "Polygon"
            ? "0xF977814e90dA44bFA03b6295A0616a897441aceC"
            : "0xf70da97812CB96acDF810712Aa562db8dfA3dbEF";
        var rows = await new OnChainHistoryClient().GetEvmEventsAsync(busy, chain, asset, explorer);
        Assert.True(rows.Count > 0, $"{network}: no rows from 3xpl's {chain}");
        Assert.All(rows, r => Assert.Equal(asset, r.Asset));
        Assert.All(rows, r => Assert.StartsWith(explorer, r.Explorer));
        Assert.All(rows, r => Assert.True(r.UnixMs > 0));
    }

    [Fact]
    public async Task Polkadot_history_reads_asset_hub_and_the_relay_chain()
    {
        Online();
        var rows = await new AccountHistoryClient().GetPolkadotAsync("15oF4uVJwmo4TdGW7VfQxNLavjCXviqxT9S1MgbjMNHr6Sp5", limit: 10);
        Assert.Contains(rows, r => r.Explorer.StartsWith("https://assethub-polkadot.subscan.io/extrinsic/", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.Explorer.StartsWith("https://polkadot.subscan.io/extrinsic/", StringComparison.Ordinal));
        // Its own sends on Asset Hub link by the hash they were submitted under, as the Send screen does.
        Assert.Contains(rows, r => r.Kind == "Sent" && r.Explorer.Contains("/extrinsic/0x", StringComparison.Ordinal));
        Assert.All(rows, r => Assert.Equal("DOT", r.Asset));
    }

    [Fact]
    public async Task The_address_free_questions_of_the_warm_up_are_answered_by_the_real_servers()
    {
        Online();
        // Asked the way the wallet asks them: all at once, the slow ones benched. With a working
        // connection most must answer — the check is only useful if its questions exist on the servers.
        var asked = ExplorerWarmUp.Questions();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PhobiaWallet-tests");

        var slow = await ExplorerWarmUp.RunAsync(
            async (url, ct) =>
            {
                using var res = await http.GetAsync(url, ct);
                return res.IsSuccessStatusCode;
            },
            asked, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(4), _ => { }, CancellationToken.None);

        Assert.True(asked.Count >= 4, "Bitcoin's and Litecoin's servers and Bitcore");
        Assert.True(slow.Count <= asked.Count / 2, $"not answering: {string.Join(", ", slow)}");
    }
}
