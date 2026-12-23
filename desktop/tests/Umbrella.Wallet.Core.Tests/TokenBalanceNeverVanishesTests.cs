using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// A token holding, and an exchange's funds, stay in the list when their source does not answer. Both
/// used to be removed first and asked for afterwards: a refused request read as "sold everything", the
/// total dropped, and the figures saved for the next unlock lost them too.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class TokenBalanceNeverVanishesTests
{
    private const string Usdt = "0xdAC17F958D2ee523a2206206994597C13D831ec7";
    private const string Airdrop = "0x4104AA7015F609a1ca3f281D763c6Da0455b4694";

    private const string TronUsdt = "TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t";
    private const string TronOther = "TCMjU3taxp19xNWMFQdQw45CYwQcqrsYqA";

    private static bool Blockscout(string url) => url.Contains("eth.blockscout.com", StringComparison.Ordinal) &&
                                                  url.Contains("token-balances", StringComparison.Ordinal);

    private static string BlockscoutToken(string contract, string symbol, int decimals, string value) =>
        $$$"""{"token":{"type":"ERC-20","symbol":"{{{symbol}}}","name":"{{{symbol}}} token","address_hash":"{{{contract}}}","decimals":"{{{decimals}}}"},"value":"{{{value}}}"}""";

    private static WalletAccountViewModel? Token(RememberedWallet wallet, string contract) =>
        wallet.Vm.Accounts.SingleOrDefault(a => a.Contract.Equals(contract, StringComparison.OrdinalIgnoreCase));

    private static (double, BalanceRead)? Held(RememberedWallet wallet, string contract) =>
        Token(wallet, contract) is { } row ? (row.Amount, row.Balance) : null;

    // ---- ERC-20 -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(429, "")]
    [InlineData(500, "")]
    [InlineData(403, "<!DOCTYPE html><title>Just a moment...</title>")]
    [InlineData(200, """{"message":"Internal server error"}""")]
    public async Task An_erc20_row_stays_when_the_indexer_gives_no_answer(int status, string body)
    {
        using var wallet = await RememberedWallet.CreateAsync("ETH");
        using var net = new FakeNetwork((url, _) => Blockscout(url)
            ? FakeNetwork.Json($"[{BlockscoutToken(Usdt, "USDT", 6, "25000000")}]")
            : null);
        await wallet.OpenAsync();
        Assert.Equal((25, BalanceRead.Live), Held(wallet, Usdt));

        net.Answer = (url, _) => Blockscout(url) ? FakeNetwork.Status(status, body) : null;
        await wallet.RefreshAsync();

        Assert.Equal((25, BalanceRead.Cached), Held(wallet, Usdt));
        Assert.Contains(wallet.Vm.Holdings, h => h.Symbol == "USDT" && h.Amount == 25);
        Assert.Contains(wallet.Saved(), e => e.Symbol == "USDT" && e.Amount == 25);
    }

    [Fact]
    public async Task An_erc20_row_goes_when_the_indexer_says_it_is_gone()
    {
        using var wallet = await RememberedWallet.CreateAsync("ETH");
        using var net = new FakeNetwork((url, _) => Blockscout(url)
            ? FakeNetwork.Json($"[{BlockscoutToken(Usdt, "USDT", 6, "25000000")}]")
            : null);
        await wallet.OpenAsync();

        net.Answer = (url, _) => Blockscout(url) ? FakeNetwork.Json("[]") : null;
        await wallet.RefreshAsync();

        Assert.Null(Held(wallet, Usdt));
    }

    // ---- TRC-20 -----------------------------------------------------------------------------------------

    private static string Tronscan(params (string Contract, string Symbol, string Raw)[] tokens) =>
        """{"balance":0,"trc20token_balances":[""" + string.Join(",", tokens.Select(t =>
            $$"""{"tokenId":"{{t.Contract}}","tokenAbbr":"{{t.Symbol}}","tokenName":"{{t.Symbol}}","tokenDecimal":6,"balance":"{{t.Raw}}"}""")) + "]}";

    [Fact]
    public async Task With_only_the_fallback_answering_other_trc20_rows_stay()
    {
        using var wallet = await RememberedWallet.CreateAsync("TRX");
        using var net = new FakeNetwork((url, _) => url.Contains("tronscanapi", StringComparison.Ordinal)
            ? FakeNetwork.Json(Tronscan((TronUsdt, "USDT", "10000000"), (TronOther, "JST", "7000000")))
            : null);
        await wallet.OpenAsync();
        Assert.Equal((10, BalanceRead.Live), Held(wallet, TronUsdt));
        Assert.Equal((7, BalanceRead.Live), Held(wallet, TronOther));

        // Tronscan refuses; TronGrid reads the stablecoins only.
        net.Answer = (url, _) => url.Contains("api.trongrid.io/v1/accounts", StringComparison.Ordinal)
            ? FakeNetwork.Json($$"""{"data":[{"trc20":[{"{{TronUsdt}}":"12000000"}]}],"success":true}""")
            : null;
        await wallet.RefreshAsync();

        Assert.Equal((12, BalanceRead.Live), Held(wallet, TronUsdt));
        Assert.Equal((7, BalanceRead.Cached), Held(wallet, TronOther));

        // Neither answers: nothing moves, and nothing claims to be current.
        net.Answer = (_, _) => null;
        await wallet.RefreshAsync();
        Assert.Equal((12, BalanceRead.Cached), Held(wallet, TronUsdt));
        Assert.Equal((7, BalanceRead.Cached), Held(wallet, TronOther));
    }

    [Fact]
    public async Task A_tron_account_the_fallback_has_no_record_of_settles_nothing()
    {
        using var wallet = await RememberedWallet.CreateAsync("TRX");
        using var net = new FakeNetwork((url, _) => url.Contains("tronscanapi", StringComparison.Ordinal)
            ? FakeNetwork.Json(Tronscan((TronUsdt, "USDT", "10000000")))
            : null);
        await wallet.OpenAsync();

        net.Answer = (url, _) => url.Contains("api.trongrid.io/v1/accounts", StringComparison.Ordinal)
            ? FakeNetwork.Json("""{"data":[],"success":true}""")
            : null;
        await wallet.RefreshAsync();

        Assert.Equal((10, BalanceRead.Cached), Held(wallet, TronUsdt));
    }

    [Fact]
    public async Task A_list_full_of_airdrops_does_not_push_usdt_off()
    {
        using var wallet = await RememberedWallet.CreateAsync("TRX");
        var spam = Enumerable.Range(0, 60).Select(i => ($"TSpam{i:D29}", $"S{i}", "1000000"));
        using var net = new FakeNetwork((url, _) => url.Contains("tronscanapi", StringComparison.Ordinal)
            ? FakeNetwork.Json(Tronscan([.. spam, (TronUsdt, "USDT", "10000000")]))
            : null);

        await wallet.OpenAsync();

        Assert.Equal((10, BalanceRead.Live), Held(wallet, TronUsdt));
    }

    // ---- jettons ----------------------------------------------------------------------------------------

    private const string Master = "0:B113A994B5024A16719F69139328EB759596C38A25F59028B146FECDC3621DFE";
    private const string FriendlyMaster = "EQCxE6mUtQJKFnGfaROTKOt1lZbDiiX1kCixRv7Nw2Id_sDs";

    private static string Jettons(string raw, bool named = true) =>
        $$$"""
        {"jetton_wallets":[{"address":"0:AA","jetton":"{{{Master}}}","balance":"{{{raw}}}"}],
         "address_book":{"{{{Master}}}":{"user_friendly":"{{{FriendlyMaster}}}"}},
         "metadata":{{{(named ? "{\"" + Master + "\":{\"token_info\":[{\"type\":\"jetton_masters\",\"symbol\":\"USD₮\",\"name\":\"Tether USD\",\"extra\":{\"decimals\":\"6\"}}]}}" : "{}")}}}}
        """;

    [Fact]
    public async Task A_jetton_row_stays_until_toncenter_says_it_is_gone()
    {
        using var wallet = await RememberedWallet.CreateAsync("TON");
        static bool Is(string url) => url.Contains("/api/v3/jetton/wallets", StringComparison.Ordinal);
        using var net = new FakeNetwork((url, _) => Is(url) ? FakeNetwork.Json(Jettons("5000000")) : null);
        await wallet.OpenAsync();
        Assert.Equal((5, BalanceRead.Live), Held(wallet, FriendlyMaster));

        net.Answer = (_, _) => null;                                                   // refused
        await wallet.RefreshAsync();
        Assert.Equal((5, BalanceRead.Cached), Held(wallet, FriendlyMaster));

        net.Answer = (url, _) => Is(url) ? FakeNetwork.Json("""{"error":"too busy"}""") : null;   // not a list
        await wallet.RefreshAsync();
        Assert.Equal((5, BalanceRead.Cached), Held(wallet, FriendlyMaster));

        net.Answer = (url, _) => Is(url) ? FakeNetwork.Json(Jettons("5000000", named: false)) : null;   // no name
        await wallet.RefreshAsync();
        Assert.Equal((5, BalanceRead.Cached), Held(wallet, FriendlyMaster));

        net.Answer = (url, _) => Is(url) ? FakeNetwork.Json(Jettons("0")) : null;      // sent away
        await wallet.RefreshAsync();
        Assert.Null(Held(wallet, FriendlyMaster));
    }

    // ---- SPL --------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_solana_token_row_kept_through_a_failed_read_says_last_known()
    {
        const string mint = "EPjFWdd5AufqSSqeM2qN1xzybapC8G4wEGGkZwyTDt1v";
        using var wallet = await RememberedWallet.CreateAsync("SOL");
        using var net = new FakeNetwork((_, body) => !body.Contains("getTokenAccountsByOwner", StringComparison.Ordinal)
            ? null
            : FakeNetwork.Json(body.Contains("TokenzQd", StringComparison.Ordinal)
                ? """{"jsonrpc":"2.0","id":1,"result":{"value":[]}}"""
                : """{"jsonrpc":"2.0","id":1,"result":{"value":[{"account":{"data":{"parsed":{"info":{"mint":"MINT","tokenAmount":{"amount":"3000000","decimals":6}}}}}}]}}"""
                    .Replace("MINT", mint)));
        await wallet.OpenAsync();
        Assert.Equal((3, BalanceRead.Live), Held(wallet, mint));

        net.Answer = (_, _) => null;
        await wallet.RefreshAsync();

        Assert.Equal((3, BalanceRead.Cached), Held(wallet, mint));
    }

    // ---- exchanges --------------------------------------------------------------------------------------

    [Fact]
    public async Task An_exchange_that_does_not_answer_keeps_its_rows()
    {
        using var wallet = await RememberedWallet.CreateAsync("BTC");
        static bool Account(string url) => url.Contains("api.binance.com/api/v3/account", StringComparison.Ordinal);
        using var net = new FakeNetwork((url, _) => Account(url)
            ? FakeNetwork.Json("""{"balances":[{"asset":"ATOM","free":"4","locked":"1"}]}""")
            : null);
        await wallet.OpenAsync();
        var credential = new ExchangeCredential("Binance", "Main", "test-key", "test-secret", null);
        wallet.Vm.Exchanges.Add(credential);
        await wallet.RefreshAsync();
        Assert.Equal((5, BalanceRead.Live), (wallet.Row("ATOM").Amount, wallet.Row("ATOM").Balance));

        net.Answer = (url, _) => Account(url) ? FakeNetwork.Status(500, """{"msg":"busy"}""") : null;
        await wallet.RefreshAsync();
        Assert.Equal((5, BalanceRead.Cached), (wallet.Row("ATOM").Amount, wallet.Row("ATOM").Balance));
        Assert.Contains(wallet.Saved(), e => e.Symbol == "ATOM" && e.Amount == 5);

        // Disconnected: its rows go, even though no exchange is left to ask.
        wallet.Vm.Exchanges.Remove(credential);
        await wallet.RefreshAsync();
        Assert.DoesNotContain(wallet.Vm.Accounts, a => a.Symbol == "ATOM");
    }

    // ---- a ticker is not an identity --------------------------------------------------------------------

    private const string Fake = "0x1111111111111111111111111111111111111111";

    /// <summary>One ETH on Ethereum, two on Arbitrum, and whatever tokens the indexer lists.</summary>
    private static HttpResponseMessage? Chains(string url, string body, string tokens)
    {
        if (Blockscout(url)) return FakeNetwork.Json($"[{tokens}]");
        if (!body.Contains("eth_getBalance", StringComparison.Ordinal)) return null;
        return url.Contains("ethereum-rpc.publicnode.com", StringComparison.Ordinal)
            ? FakeNetwork.Json("""{"result":"0xde0b6b3a7640000"}""")
            : url.Contains("arb1.arbitrum.io", StringComparison.Ordinal)
                ? FakeNetwork.Json("""{"result":"0x1bc16d674ec80000"}""")
                : null;
    }

    [Fact]
    public async Task A_rollups_eth_row_never_takes_the_ethereum_balance()
    {
        using var wallet = await RememberedWallet.CreateAsync("ETH");
        using var net = new FakeNetwork((url, body) => Chains(url, body, ""));
        await wallet.OpenAsync();
        Assert.Equal(2, wallet.Row("ETH", "Arbitrum").Amount);

        net.Answer = (url, body) => url.Contains("arb1.arbitrum.io", StringComparison.Ordinal) ? null : Chains(url, body, "");
        await wallet.RefreshAsync();

        Assert.Equal((2, BalanceRead.Cached), (wallet.Row("ETH", "Arbitrum").Amount, wallet.Row("ETH", "Arbitrum").Balance));
    }

    [Fact]
    public async Task A_token_calling_itself_eth_never_stands_in_for_the_coin()
    {
        using var wallet = await RememberedWallet.CreateAsync("ETH");
        var fake = BlockscoutToken(Fake, "ETH", 18, "1000000000000000000000");
        using var net = new FakeNetwork((url, body) => Chains(url, body, fake));
        await wallet.OpenAsync();
        await wallet.RefreshAsync();   // the second refresh is the one that had the token row to aim at

        var coin = wallet.Vm.Accounts.Single(a => a.Symbol == "ETH" && a.Contract.Length == 0 && a.Chain == "Ethereum");
        Assert.Equal((1, 1000), (coin.Amount, Token(wallet, Fake)!.Amount));

        wallet.Vm.LockVault();
        net.Answer = (_, _) => null;
        await wallet.OpenAsync();

        coin = wallet.Vm.Accounts.Single(a => a.Symbol == "ETH" && a.Contract.Length == 0 && a.Chain == "Ethereum");
        Assert.Equal((1, BalanceRead.Cached), (coin.Amount, coin.Balance));
    }

    [Fact]
    public async Task A_token_calling_itself_btc_is_not_handed_the_bitcoin_scan()
    {
        using var wallet = await RememberedWallet.CreateAsync("ETH");   // no Bitcoin account in this wallet
        var fake = BlockscoutToken(Fake, "BTC", 8, "500000000");
        using var net = new FakeNetwork((url, body) => Chains(url, body, fake));
        await wallet.OpenAsync();
        await wallet.RefreshAsync();

        Assert.Equal((5, BalanceRead.Live), Held(wallet, Fake));
        // No balance was asked for a Bitcoin address: the wallet has no Bitcoin row of its own. (History
        // is read from the same servers, at /txs.)
        Assert.DoesNotContain(net.Asked, a => a.Contains("/api/address/") && !a.EndsWith("/txs", StringComparison.Ordinal));
    }

    // ---- other wallets' paths ---------------------------------------------------------------------------

    [Fact]
    public async Task An_account_whose_tokens_could_not_be_read_is_not_recorded_as_empty()
    {
        using var wallet = await RememberedWallet.CreateAsync("BTC");
        // Every native balance reads as zero; no token source answers.
        using var net = new FakeNetwork();
        await wallet.OpenAsync();
        net.Answer = (url, body) =>
            body.Contains("eth_getBalance", StringComparison.Ordinal) ? FakeNetwork.Json("""{"result":"0x0"}""")
            : body.Contains("\"getBalance\"", StringComparison.Ordinal) ? FakeNetwork.Json("""{"result":{"value":0}}""")
            : url.Contains("tronscanapi", StringComparison.Ordinal) ? FakeNetwork.Json("""{"balance":0}""")
            : url.Contains("/api/address/", StringComparison.Ordinal)
                ? FakeNetwork.Json("""{"chain_stats":{"funded_txo_sum":0,"spent_txo_sum":0},"mempool_stats":{}}""")
            : url.Contains("api.bitcore.io", StringComparison.Ordinal) ? FakeNetwork.Json("""{"balance":0}""")
            : null;

        await wallet.Vm.DiscoverOtherPathsCommand.ExecuteAsync(null);

        Assert.Equal(Loc.Instance["found.incomplete"], wallet.Vm.DiscoveryStatus);
    }
}
