using System.Numerics;
using System.Text.Json;
using Umbrella.Wallet.Core.Ton;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>TON nominator-pool messages and reads (roadmap P1.2). The cell hashes are @ton/core's for the same bodies.</summary>
public sealed class TonWhalesPoolsTests
{
    private const ulong QueryId = 1766490000;

    [Fact]
    public void The_messages_match_ton_core()
    {
        Assert.Equal("ff33d0cfc62d94ad6b0893a96b5df94cb3e768bb73d2ac2191fa3b43e440b69a", TonWhalesPools.DepositBody(QueryId).HashHex());
        Assert.Equal("837e2f7f003e7ea07cf82a4a841d47320ce21858d7a2e76cd2f07d30f5b61c10", TonWhalesPools.WithdrawBody(QueryId, 0).HashHex());
        Assert.Equal("01ab770bd0f407cb70c567839e5da10530845a1acdb41b4d2bcef31daff9047a", TonWhalesPools.WithdrawBody(QueryId, 12_345_678_901).HashHex());
        Assert.Throws<ArgumentOutOfRangeException>(() => TonWhalesPools.DepositBody(0));   // the contract refuses 0
    }

    [Fact]
    public void An_address_argument_is_the_slice_ton_core_writes()
    {
        var cell = TonCell.FromBoc(Convert.FromBase64String(
            TonWhalesPools.AddressArgument("UQAqbua3_0G_7K_jgzhjJceolfT-TONGsY65wUoBUtZinP1w")));
        Assert.Equal(TonCell.FromBoc(Convert.FromBase64String(
            "te6cckEBAQEAJAAAQ4AFTdzW/+g3/ZX8cGcMZLj1Er6fyZxo1jHXOClAKlrMU5Ac4uA1")).HashHex(), cell.HashHex());
    }

    [Fact]
    public void Every_listed_pool_is_a_bounceable_address_on_the_basechain()
    {
        Assert.Equal(6, TonWhalesPools.Pools.Select(p => p.Address).Distinct().Count());
        foreach (var pool in TonWhalesPools.Pools)
        {
            var (workchain, _, bounceable) = TonTransfer.ParseFriendlyAddress(pool.Address);   // checks the checksum
            Assert.Equal(0, workchain);
            Assert.True(bounceable);
        }
    }

    /// <summary>
    /// The contract keeps one request at a time and pays it from the unstaked deposit, then what is ready, then the
    /// stake (<c>member_stake_withdraw</c>); this replays that on each state and checks how much leaves the stake.
    /// </summary>
    [Theory]
    [InlineData(100, 0, 0, 0, 30)]
    [InlineData(100, 0, 40, 0, 30)]   // 40 already asked back: the new request must ask for 70
    [InlineData(100, 0, 0, 25, 30)]   // 25 ready: it is paid first
    [InlineData(100, 20, 0, 25, 30)]
    [InlineData(100, 0, 40, 0, 60)]
    public void A_partial_request_takes_exactly_that_much_more_out(int balance, int deposit, int waiting, int ready, int amount)
    {
        var member = new TonPoolMember(balance, deposit, waiting, ready);
        var left = member.RequestFor(amount);
        Assert.True(left <= member.Balance + member.PendingDeposit + member.Ready);   // more than that is thrown out

        BigInteger Take(BigInteger from) { var d = BigInteger.Min(from, left); left -= d; return from - d; }
        var depositAfter = Take(deposit);
        var readyAfter = Take(ready);
        var stakedAfter = new TonPoolMember(balance, depositAfter, left, readyAfter).Staked;

        Assert.Equal(member.Staked - amount, stakedAfter);
        Assert.Equal(0, readyAfter);
    }

    [Fact]
    public void Everything_is_asked_for_with_zero_and_too_much_is_refused()
    {
        var member = new TonPoolMember(100, 0, 40, 0);
        Assert.Equal(BigInteger.Zero, member.RequestFor(null));
        Assert.Throws<ArgumentOutOfRangeException>(() => member.RequestFor(61));
        Assert.Throws<ArgumentOutOfRangeException>(() => member.RequestFor(0));
    }

    [Fact]
    public void Collecting_waits_while_a_deposit_would_be_taken_instead()
    {
        Assert.True(new TonPoolMember(0, 0, 0, 5).CanCollect);
        Assert.False(new TonPoolMember(0, 7, 0, 5).CanCollect);
        Assert.False(new TonPoolMember(5, 0, 0, 0).CanCollect);
    }

    private static IReadOnlyList<BigInteger>? Numbers(string json) => TonStakingClient.ParseNumbers(JsonDocument.Parse(json).RootElement);

    [Fact]
    public void Pool_terms_are_read_from_the_stack()
    {
        var terms = TonStakingClient.ParseTerms(Numbers("""
            {"ok":true,"result":{"@type":"smc.runResult","gas_used":2000,"stack":[["num","-0x1"],["num","-0x1"],["num","0xb8bdb9780"],["num","0xbebc200"],["num","0xbebc200"],["num","0x1f4"],["num","0x5f5e100"]],"exit_code":0}}
            """)!)!;
        Assert.True(terms.Open);
        Assert.Equal(49_591_064_448, terms.MinStake);
        Assert.Equal(5m, terms.FeePercent);
        Assert.Equal(300_000_000, terms.DepositExtra);
        Assert.Equal(300_000_000, terms.WithdrawValue);
    }

    [Fact]
    public void A_pool_that_did_not_answer_properly_is_unknown_not_empty()
    {
        Assert.Null(Numbers("""{"ok":false,"error":"Ratelimit exceed","code":429}"""));
        Assert.Null(Numbers("""{"ok":true,"result":{"stack":[],"exit_code":-13}}"""));
        Assert.Null(Numbers("""{"ok":true,"result":{"stack":[["cell",{"bytes":"te6cckEBAQEAAgAAAEysuc0="}]],"exit_code":0}}"""));
        Assert.Null(TonStakingClient.ParseMember([1, 2, 3]));
        Assert.Null(TonStakingClient.ParseMember([-1, 0, 0, 0]));
        Assert.True(TonStakingClient.ParseMember(Numbers("""{"ok":true,"result":{"stack":[["num","0x0"],["num","0x0"],["num","0x0"],["num","0x0"]],"exit_code":0}}""")!)!.Empty);
    }

    [Fact]
    public void The_cycle_says_whether_the_stake_is_locked_and_until_when()
    {
        var cycle = TonStakingClient.ParseCycle([1, 1_798_098_696, 5, 0, 0, -1, 0])!.Value;
        Assert.True(cycle.Locked);
        Assert.Equal(1_798_098_696, cycle.Ends.ToUnixTimeSeconds());
        Assert.False(TonStakingClient.ParseCycle([0, 0, 0, 0, 0, 0, 0])!.Value.Locked);
    }
}
