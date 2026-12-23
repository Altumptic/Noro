using System.Text.Json;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// Ethereum's tokens: the verified ones are read from the chain, everything else from an indexer, with a
/// second one behind the first. The only indexer began answering some connections with a browser check,
/// and then no token on Ethereum could be read at all.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class EthTokenReadTests
{
    private const string Usdt = "0xdAC17F958D2ee523a2206206994597C13D831ec7";
    private const string Airdrop = "0x4104AA7015F609a1ca3f281D763c6Da0455b4694";
    private const string Mine = "https://my-own-node.example";

    private static readonly string[] Servers =
        ["ethereum-rpc.publicnode.com", "eth.drpc.org", "1rpc.io/eth", "cloudflare-eth.com", "my-own-node.example"];

    private static bool Blockscout(string url) => url.Contains("eth.blockscout.com", StringComparison.Ordinal);
    private static bool Routescan(string url) => url.Contains("api.routescan.io", StringComparison.Ordinal);

    private static HttpResponseMessage BrowserCheck() => FakeNetwork.Status(403, "<!DOCTYPE html><title>Just a moment...</title>");

    /// <summary>An Ethereum server answering a batch of balanceOf calls: these raw balances, else zero.</summary>
    private static HttpResponseMessage? Rpc(string url, string body, params (string Contract, string Hex)[] held)
    {
        if (!Servers.Any(s => url.Contains(s, StringComparison.Ordinal)) || !body.StartsWith('[')) return null;
        using var doc = JsonDocument.Parse(body);
        var answers = doc.RootElement.EnumerateArray().Select(call =>
        {
            var to = call.GetProperty("params")[0].GetProperty("to").GetString()!;
            var hex = held.FirstOrDefault(h => h.Contract == to).Hex ?? "0x" + new string('0', 64);
            return $$"""{"jsonrpc":"2.0","id":{{call.GetProperty("id").GetInt32()}},"result":"{{hex}}"}""";
        }).ToList();
        return FakeNetwork.Json("[" + string.Join(",", answers) + "]");
    }

    private static string Holdings(string? next, params (string Contract, string Symbol, int Decimals, string Raw)[] items) =>
        """{"items":[""" + string.Join(",", items.Select(i =>
            $$"""{"tokenAddress":"{{i.Contract}}","tokenName":"{{i.Symbol}}","tokenSymbol":"{{i.Symbol}}","tokenDecimals":{{i.Decimals}},"tokenQuantity":"{{i.Raw}}"}"""))
        + """],"link":""" + (next is null ? "{}" : $$"""{"next":"{{next}}"}""") + "}";

    private static Task<TokenRead?> Read() =>
        new PublicChainBalanceClient().GetEthTokensAsync(RememberedWallet.Eth);

    private const string TwentyFiveUsdt = "0x17d7840";   // 25,000,000 of a six-decimal token

    [Fact]
    public async Task The_verified_tokens_are_read_from_the_chain_when_no_indexer_answers()
    {
        using var net = new FakeNetwork((url, body) =>
            Blockscout(url) ? BrowserCheck() : Rpc(url, body, (Usdt, TwentyFiveUsdt)));

        var read = await Read();

        var usdt = Assert.Single(read!.Tokens);
        Assert.Equal(("USDT", 25m, Usdt, 6), (usdt.Symbol, usdt.Amount, usdt.Contract, usdt.Decimals));
        Assert.True(read.Settles("0x6B175474E89094C44Da98b954EedeAC495271d0F"));   // DAI was asked: it is zero
        Assert.False(read.Settles(Airdrop));                                       // nobody could say
    }

    [Fact]
    public async Task A_second_indexer_lists_the_rest_when_the_first_refuses()
    {
        using var net = new FakeNetwork((url, body) =>
            Blockscout(url) ? BrowserCheck()
            : Routescan(url) ? FakeNetwork.Json(Holdings(null, (Airdrop, "Kick", 8, "500000000"), (Usdt, "USDT", 6, "99000000")))
            : Rpc(url, body, (Usdt, TwentyFiveUsdt)));

        var read = await Read();

        // The chain's own figure for a verified token stands over the indexer's copy.
        Assert.Equal([("USDT", 25m), ("KICK", 5m)], read!.Tokens.Select(t => (t.Symbol, t.Amount)));
        Assert.True(read.Complete);
    }

    [Fact]
    public async Task A_list_in_pages_is_followed_and_a_cut_one_vouches_only_for_what_it_names()
    {
        const string root = "/v2/network/mainnet/evm/1/address/x/erc20-holdings?next=";
        var page = 0;
        using var net = new FakeNetwork((url, _) =>
        {
            if (!Routescan(url)) return null;
            page++;
            return FakeNetwork.Json(Holdings(root + page, ($"0x{page:D40}", $"T{page}", 18, "1000000000000000000")));
        });

        var read = await Read();

        Assert.Equal(3, page);                                // three pages, and no further
        Assert.Equal(["T1", "T2", "T3"], read!.Tokens.Select(t => t.Symbol));
        Assert.False(read.Complete);
        Assert.False(read.Settles(Airdrop));
    }

    [Fact]
    public async Task A_list_full_of_airdrops_does_not_push_the_verified_tokens_off()
    {
        var spam = Enumerable.Range(1, 60).Select(i => ($"0x{i:D40}", $"S{i}", 0, "1")).ToArray();
        using var net = new FakeNetwork((url, _) => Routescan(url)
            ? FakeNetwork.Json(Holdings(null, [.. spam, (Usdt, "USDT", 6, "7000000")]))
            : null);

        var read = await Read();

        Assert.Equal(41, read!.Tokens.Count);
        Assert.Equal(7m, read.Tokens.Single(t => t.Contract == Usdt).Amount);
        Assert.False(read.Complete);
    }

    [Fact]
    public async Task No_server_is_asked_more_than_three_calls_in_one_request()
    {
        using var net = new FakeNetwork((url, body) => Rpc(url, body));

        await Read();

        var batches = net.Asked.Where(a => a.StartsWith("POST https://ethereum-rpc", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, batches.Count);                                       // seven tokens
        Assert.All(batches, b => Assert.True(b.Split("eth_call").Length - 1 <= 3));
    }

    [Fact]
    public async Task With_a_chosen_server_only_it_is_asked_and_no_second_indexer()
    {
        using var net = new FakeNetwork((url, body) =>
            Blockscout(url) ? BrowserCheck() : Rpc(url, body, (Usdt, TwentyFiveUsdt)));
        ChainEndpoints.SetOverride("ETH", Mine);

        var read = await Read();

        Assert.Equal(25m, Assert.Single(read!.Tokens).Amount);
        Assert.Equal(0, net.CountOf("routescan"));
        Assert.All(net.Asked.Where(a => a.Contains("eth_call", StringComparison.Ordinal)),
            a => Assert.StartsWith("POST " + Mine, a));
    }

    [Fact]
    public async Task Nobody_answering_is_no_answer_not_an_empty_list()
    {
        using var net = new FakeNetwork();
        Assert.Null(await Read());
    }

    [Fact]
    public void The_pinned_contracts_are_checksummed_addresses_the_wallet_vouches_for()
    {
        foreach (var (symbol, _, contract, _) in PublicChainBalanceClient.VerifiedEthTokens)
        {
            Assert.Equal(EvmChecksumState.Valid, EvmAddress.Check(contract));
            Assert.NotEqual(TokenIdentityVerdict.Impersonation, TokenIdentity.Judge("Ethereum", symbol, contract));
        }
    }
}
