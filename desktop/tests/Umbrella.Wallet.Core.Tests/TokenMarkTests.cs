using System.Reflection;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.Controls;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Infrastructure;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// A token's ticker is text its maker chose. A price, a logo and a place in the coin's own row are given on
/// a listed contract only (<see cref="TokenIdentity"/>): a token calling itself "LTC" was priced as
/// Litecoin and added to it, and one calling itself "USDT" wore Tether's logo.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class TokenMarkTests : IDisposable
{
    private const string Holder = "0x1111111111111111111111111111111111111111";
    private const string FakeContract = "0x2222222222222222222222222222222222222222";
    private const string RealUsdt = "0xdAC17F958D2ee523a2206206994597C13D831ec7";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"umbrella-marks-{Guid.NewGuid():N}");

    public TokenMarkTests() => MainViewModel.FetchCurrencyOnStart = false;

    private MainViewModel NewViewModel()
    {
        var vm = new MainViewModel(new EncryptedFileSeedVault(Path.Combine(_directory, "vault.json")));
        vm.Accounts.Clear();
        return vm;
    }

    /// <summary>The wallet's own Litecoin: two coins at $80.</summary>
    private static void HoldLitecoin(MainViewModel vm) =>
        vm.Accounts.Add(new WalletAccountViewModel(
            "LTC", "Litecoin", "Ready", "ltc1qexampleexampleexample", "BIP84", 80, 2, "Litecoin", 0,
            Balance: BalanceRead.Live));

    /// <summary>What an explorer's token list turns into: the wallet's own code prices and flags each row.</summary>
    private static void Found(MainViewModel vm, params TokenBalance[] tokens)
    {
        var add = typeof(MainViewModel).GetMethod("AddTokenRows", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var prices = new Dictionary<string, (decimal Usd, decimal Change24h)>(StringComparer.OrdinalIgnoreCase)
        {
            ["LTC"] = (80m, 0m), ["USDT"] = (1m, 0m), ["ETH"] = (3000m, 0m), ["PEPE"] = (1m, 0m),
        };
        add.Invoke(vm, [tokens, Holder, "Ready", prices, "ERC20 on Ethereum", "Ethereum", "ERC20", CancellationToken.None]);
        vm.SetHoldingsSortCommand.Execute("Name");   // rebuilds the list on Home
    }

    private static TokenBalance Tok(string symbol, decimal amount, string contract) => new(symbol, symbol + " token", amount, contract, 18);

    [Theory]
    [InlineData("LTC")]
    [InlineData("ETH")]
    [InlineData("USDT")]
    public void A_token_borrowing_a_ticker_has_no_price_and_never_joins_that_coin(string ticker)
    {
        var vm = NewViewModel();
        HoldLitecoin(vm);
        Found(vm, Tok(ticker, 1_000_000m, FakeContract));

        var fake = Assert.Single(vm.Accounts, a => a.Contract == FakeContract);
        Assert.Equal(0, fake.Price);
        Assert.False(fake.IsVerified);
        Assert.True(fake.IsSuspectedSpam);

        // Folded away, and the coin it imitates holds exactly what it held.
        Assert.Equal(1, vm.SpamTokenCount);
        var litecoin = Assert.Single(vm.Holdings, h => h.Symbol == "LTC");
        Assert.Equal(2, litecoin.Amount);
        Assert.Equal(160, litecoin.Value);

        // Brought back into view it is a row of its own, in letters, worth a dash.
        vm.ToggleSpamTokensCommand.Execute(null);
        var shown = Assert.Single(vm.Holdings, h => h.Contract == FakeContract);
        Assert.False(shown.IsVerified);
        Assert.Equal("—", shown.ValueLabel);
    }

    [Fact]
    public void The_real_contract_is_priced_and_shows_its_logo()
    {
        var vm = NewViewModel();
        Found(vm, Tok("USDT", 25m, RealUsdt));

        var usdt = Assert.Single(vm.Accounts, a => a.Symbol == "USDT");
        Assert.True(usdt.IsVerified);
        Assert.False(usdt.IsSuspectedSpam);
        Assert.Equal(1, usdt.Price);
        Assert.True(Assert.Single(vm.Holdings, h => h.Symbol == "USDT").IsVerified);
    }

    /// <summary>A ticker no list knows is shown as held, without a price or a logo, whatever a feed says.</summary>
    [Fact]
    public void A_token_the_wallet_does_not_know_has_no_price_and_no_logo()
    {
        var vm = NewViewModel();
        Found(vm, Tok("PEPE", 500m, FakeContract));

        var row = Assert.Single(vm.Holdings, h => h.Symbol == "PEPE");
        Assert.False(row.IsVerified);
        Assert.Equal(0, row.Value);
        Assert.Equal("—", row.ValueLabel);
    }

    [Fact]
    public void Send_never_shows_a_borrowed_logo()
    {
        var vm = NewViewModel();
        HoldLitecoin(vm);
        Found(vm, Tok("LTC", 1_000_000m, FakeContract), Tok("PEPE", 500m, "0x3333333333333333333333333333333333333333"));

        // The imitation is not offered at all; the unknown one is offered, marked as not verified.
        Assert.DoesNotContain(vm.SendableAssetOptions, o => o.Symbol.Contains(FakeContract, StringComparison.OrdinalIgnoreCase));
        var unknown = Assert.Single(vm.SendableAssetOptions, o => o.DisplayTicker == "PEPE");
        Assert.False(unknown.IsVerified);
        Assert.All(vm.SendableAssetOptions.Where(o => o.DisplayTicker == "LTC"), o => Assert.True(o.IsVerified));
    }

    [Fact]
    public void A_token_page_is_about_its_contract_not_about_the_coin_it_names()
    {
        var vm = NewViewModel();
        HoldLitecoin(vm);
        Found(vm, Tok("LTC", 1_000_000m, FakeContract));
        vm.ToggleSpamTokensCommand.Execute(null);

        vm.OpenAssetDetailsCommand.Execute(vm.Holdings.Single(h => h.Contract == FakeContract));

        Assert.False(vm.AssetIsVerified);
        Assert.Contains(FakeContract, vm.AssetUnverifiedNote);
        Assert.Equal("—", vm.AssetValueLabel);
        Assert.False(vm.AssetCanSwap);

        // And the real coin's page is still its own.
        vm.OpenAssetDetailsCommand.Execute("LTC");
        Assert.True(vm.AssetIsVerified);
        Assert.Empty(vm.AssetUnverifiedNote);
    }

    [Fact]
    public void Every_stablecoin_the_wallet_reads_itself_is_on_the_list()
    {
        Assert.All(PublicChainBalanceClient.EvmStablecoins, t =>
            Assert.True(TokenIdentity.IsGenuine(t.Network, t.Symbol, t.Contract), $"{t.Symbol} on {t.Network}"));
    }

    [Fact]
    public void Every_solana_mint_the_wallet_names_is_genuine()
    {
        Assert.All(SolanaTokens.KnownMints, m =>
            Assert.True(TokenIdentity.IsGenuine("Solana", m.Value.Symbol, m.Key), m.Value.Symbol));
    }

    [Theory]
    [InlineData("BTC", true, true)]
    [InlineData("POL", true, true)]    // Polygon's coin under its new ticker keeps its logo
    [InlineData("GRAM", true, true)]   // and TON's
    [InlineData("BTC", false, false)]  // the same ticker on an unverified token: letters
    [InlineData("PEPE", true, false)]  // no logo shipped: letters
    public void A_mark_draws_a_logo_only_when_the_row_is_verified(string symbol, bool verified, bool logo)
    {
        Assert.Equal(logo, new CoinMark { Symbol = symbol, IsVerified = verified }.ShowsLogo);
    }

    [Fact]
    public void A_mark_that_was_told_nothing_draws_letters()
    {
        Assert.False(new CoinMark { Symbol = "BTC" }.ShowsLogo);
    }

    public void Dispose()
    {
        MainViewModel.FetchCurrencyOnStart = true;
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
