using System.Numerics;
using Umbrella.Wallet.Core.Polkadot;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// Polkadot nomination pools (roadmap P1.2). The metadata is Asset Hub's own (runtime 2003001, from
/// @polkadot/types-support 17.0.2, version 16), written as version 14 — the version a node returns to this wallet —
/// and cut to the four pallets read here, with their type ids and indices unchanged. Every expected value was made by
/// polkadot.js from the uncut original.
/// </summary>
public sealed class PolkadotPoolsTests
{
    private static readonly RuntimeMetadata Md = RuntimeMetadata.Parse(Convert.FromHexString(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "polkadot-asset-hub-2003001-metadata.hex")).Trim()));

    private static readonly byte[] Who = Enumerable.Repeat((byte)0xD4, 32).ToArray();
    private const string WhoHex = "d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4";

    private static string Hex((byte[]? Call, string? Problem) built)
    {
        Assert.Null(built.Problem);
        return Convert.ToHexString(built.Call!).ToLowerInvariant();
    }

    [Fact]
    public void The_calls_match_polkadot_js()
    {
        Assert.Equal("50000700a2941a1d2a000000", Hex(PolkadotPools.Join(Md, 125_000_000_000, 42)));
        Assert.Equal("50010000e40b54020000000000000000000000", Hex(PolkadotPools.AddToStake(Md, 10_000_000_000)));
        Assert.Equal("5002", Hex(PolkadotPools.Claim(Md)));
        Assert.Equal("500300" + WhoHex + "07003c534c10", Hex(PolkadotPools.Unbond(Md, Who, 70_000_000_000)));
        Assert.Equal("500500" + WhoHex + "00000000", Hex(PolkadotPools.Withdraw(Md, Who)));
    }

    [Fact]
    public void The_runtime_is_one_this_wallet_signs_for()
    {
        Assert.Null(PolkadotTransactions.CheckExtensions(Md));
        Assert.NotNull(PolkadotTransactions.TransferCall(Md, Who, 1).Call);
        Assert.Throws<ArgumentException>(() => PolkadotPools.Join(Md, 0, 42));
        Assert.Throws<ArgumentException>(() => PolkadotPools.Unbond(Md, Who[1..], 1));
    }

    [Fact]
    public void Storage_keys_match_polkadot_js()
    {
        Assert.Equal("0x7a6d38deaa01cb6e76ee69889f1696273c5f69e270d5b7a07f9996fe9e4e0488a437e34434ff549b" + WhoHex, PolkadotPools.MemberKey(Who));
        Assert.Equal("0x7a6d38deaa01cb6e76ee69889f1696271f7c4e57dc49e4d6d003b730a7894f32f10bc52fb6d756d72a000000", PolkadotPools.PoolKey(42));
        Assert.Equal("0x7a6d38deaa01cb6e76ee69889f169627b5f3822e35ca2f31ce3526eab1363fd2f10bc52fb6d756d72a000000", PolkadotPools.NameKey(42));
        Assert.Equal("0x5f3e4907f716ac89b6347d15ececedca7e6ed2ee507c7b4441d59e4ded44b8a2a8daef114cd053926c070000", PolkadotPools.EraRewardKey(1900));
        Assert.Equal("0x5f3e4907f716ac89b6347d15ececedcaa141c4fe67c2d11f4a10c6aca7a79a04a8daef114cd053926c070000", PolkadotPools.EraStakeKey(1900));
        Assert.Equal(42u, PolkadotPools.PoolIdOf(PolkadotPools.PoolKey(42)));
    }

    private const string Member =
        "0x2a00000000a2941a1d00000000000000000000001581e97df41022110000000000000000087107000000ac23fc06000000000000000000" +
        "00008b07000000f2052a010000000000000000000000";

    [Fact]
    public void A_member_reads_and_its_unbonding_parts_split_at_the_active_era()
    {
        var member = PolkadotPools.ParseMember(Md, Member);
        Assert.NotNull(member);
        Assert.Equal(42u, member.PoolId);
        Assert.Equal(new BigInteger(125_000_000_000), member.Points);
        Assert.Equal([(1905u, new BigInteger(30_000_000_000)), (1931u, new BigInteger(5_000_000_000))], member.Unbonding);

        var era = PolkadotPools.ParseActiveEra("0x710700000100c02cc899010000");
        Assert.Equal(1905u, era);
        var position = PolkadotStakingClient.Position(member, "Pool", 125_000_000_000, 7, era!.Value);
        Assert.Equal(new BigInteger(30_000_000_000), position.Withdrawable);   // its era has come
        Assert.Equal(new BigInteger(5_000_000_000), position.Unbonding);
        Assert.Equal(26u, position.ErasToNext);
        Assert.Equal(BigInteger.Zero, PolkadotStakingClient.Position(member, null, 1, 0, 1904).Withdrawable);

        Assert.Null(PolkadotPools.ParseMember(Md, Member[..^2]));      // cut short: unknown, not a smaller stake
        Assert.Null(PolkadotPools.ParseMember(Md, Member + "00"));
    }

    [Fact]
    public void A_pool_reads_with_its_commission_and_state()
    {
        var open = PolkadotPools.ParsePool(Md, "0x01002d3101" + WhoHex + "0100e1f5050001404b4c00002c03000080d8883cd56204000000000000000000" +
                                               WhoHex + "01" + WhoHex + "000000");
        Assert.Equal(new DotPoolState(1_234_567_890_000_000, 812, true, 2m), open);

        var closing = PolkadotPools.ParsePool(Md, "0x00000000000100000001000000000000000000000000000000" + WhoHex + "00000002");
        Assert.Equal(new DotPoolState(1, 1, false, 0m), closing);
        Assert.Null(PolkadotPools.ParsePool(Md, "0x00"));
    }

    [Fact]
    public void The_wait_follows_what_the_network_says_about_slashing()
    {
        Assert.Equal(28u, PolkadotPools.UnbondingEras(Md, "0x01"));
        Assert.Equal(2u, PolkadotPools.UnbondingEras(Md, "0x00"));
        Assert.Equal(28u, PolkadotPools.UnbondingEras(Md, null));   // never set: the runtime's own default, slashable
        Assert.Null(PolkadotPools.UnbondingEras(Md, "0x02"));
    }

    [Theory]
    [InlineData("0x1c4d7920506f6f6c", "My Pool")]
    [InlineData("0x00", null)]
    [InlineData(null, null)]
    [InlineData("0x20e280ae6c6f6f500a", "looP")]   // a right-to-left override and a line break are dropped
    public void A_pool_name_is_one_plain_line(string? hex, string? expected) => Assert.Equal(expected, PolkadotPools.ParseName(hex));

    [Fact]
    public void The_yield_is_the_last_eras_rewards_over_its_stake()
    {
        // 130,000 DOT a day on 780 million staked.
        Assert.Equal(6.09m, PolkadotStakingClient.YieldFrom(BigInteger.Parse("1300000000000000"), BigInteger.Parse("7800000000000000000")));
        Assert.Null(PolkadotStakingClient.YieldFrom(null, 1));
        Assert.Null(PolkadotStakingClient.YieldFrom(1, 0));
    }
}
