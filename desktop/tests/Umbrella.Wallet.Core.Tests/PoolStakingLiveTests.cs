using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Infrastructure.Network;
using Xunit.Abstractions;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>Cardano, Polkadot and TON staking reads against the real networks (roadmap P1.2). <c>Category=Live</c>: CI skips it.</summary>
[Trait("Category", "Live")]
[Collection(LiveNetworkCollection.Name)]
public sealed class PoolStakingLiveTests(ITestOutputHelper output)
{
    private const string Mnemonic = Bip39MnemonicServiceTests.FixedTwentyFourWordMnemonic;

    private static void Online()
    {
        PublicHttp.SetProxy(null);
        PublicHttp.SetRequireProxy(false);
        ChainEndpoints.ClearAll();
    }

    [Fact]
    public async Task Cardano_pools_yield_and_an_account_read()
    {
        Online();
        var client = new CardanoStakingClient();
        var pools = await client.PoolsAsync();
        Assert.True(pools.Count >= 10, $"{pools.Count} pools");
        Assert.All(pools, p => Assert.InRange(p.Saturation!.Value, 0m, 95m));
        output.WriteLine(string.Join(", ", pools.Take(5).Select(p => $"{p.Ticker} {p.MarginPercent}% {p.Saturation}% full")));

        Assert.InRange((await client.YieldAsync())!.Value, 0.5m, 10m);
        Assert.NotNull(await client.PositionAsync(AdaKeys.BaseAddress(Mnemonic)));
    }

    [Fact]
    public async Task Polkadot_pools_yield_and_an_account_read()
    {
        Online();
        var client = new PolkadotStakingClient();
        var pools = await client.PoolsAsync();
        Assert.True(pools.Count >= 10, $"{pools.Count} pools");
        output.WriteLine(string.Join(", ", pools.Take(5).Select(p => $"#{p.Id} {p.Name} {p.CommissionPercent}%")));

        Assert.InRange((await client.YieldAsync())!.Value, 0.5m, 30m);
        Assert.NotNull(await client.PositionAsync(new HdAddressDeriver().DeriveReceiveAddress(Mnemonic, Umbrella.Wallet.Core.Chains.ChainId.Dot).Address));
    }

    [Fact]
    public async Task Ton_pools_and_an_account_read()
    {
        Online();
        var client = new TonStakingClient();
        var pools = await client.PoolsAsync();
        Assert.NotEmpty(pools);
        output.WriteLine(string.Join(", ", pools.Select(p => $"{p.Contract.Name} {p.Terms.FeePercent}% from {TonStakingClient.ToTon(p.Terms.MinStake)}")));
        Assert.NotNull(await client.PositionAsync(new HdAddressDeriver().DeriveReceiveAddress(Mnemonic, Umbrella.Wallet.Core.Chains.ChainId.Ton).Address));
    }
}
