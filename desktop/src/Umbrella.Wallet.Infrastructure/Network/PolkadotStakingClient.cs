using System.Numerics;
using System.Text.Json;
using Umbrella.Wallet.Core.Polkadot;
using Umbrella.Wallet.Core.Safety;

namespace Umbrella.Wallet.Infrastructure.Network;

/// <summary>This account's place in a nomination pool, in planck. <see cref="PoolId"/> is null when it is in none.</summary>
public sealed record DotStakePosition(
    uint? PoolId, string? PoolName, BigInteger Staked, BigInteger Rewards, BigInteger Unbonding, BigInteger Withdrawable, uint ErasToNext)
{
    public static readonly DotStakePosition None = new(null, null, 0, 0, 0, 0, 0);
}

/// <summary>A nomination pool in the form: its id and name, the DOT in it, and its commission.</summary>
public sealed record DotPool(uint Id, string? Name, BigInteger Stake, decimal CommissionPercent);

/// <summary>A staking call as reviewed: rebuilt from the runtime's metadata when it is signed.</summary>
public sealed record DotStakePayload(
    string Server, string From, byte[] FromKey, uint Nonce, BigInteger Fee, uint UnbondingEras,
    Func<RuntimeMetadata, (byte[]? Call, string? Problem)> Build);

/// <summary>
/// Polkadot staking (roadmap P1.2) through nomination pools on Asset Hub, read and sent over the node the
/// balance comes from. Everything is chain storage or the runtime's own calls; no index is asked.
/// </summary>
public sealed class PolkadotStakingClient
{
    private const int PageSize = 1000;
    private const int Shown = 40;
    private const decimal ErasPerYear = 365.25m;   // an era on Polkadot is 24 hours

    private const string NoAnswer = "No Polkadot Asset Hub node answered. Check your connection (or Tor). Nothing was sent.";

    /// <summary>The account's pool, stake, rewards and unbonding parts. Null when any read did not answer.</summary>
    public async Task<DotStakePosition?> PositionAsync(string address, CancellationToken ct = default)
    {
        if (!Ss58.TryDecode(address, out _, out var account)) return null;
        foreach (var server in ChainEndpoints.Candidates("DOT", PolkadotTransactionSender.DefaultServer))
        {
            if (await PolkadotTransactionSender.ChainStateAsync(server, ct) is not { } chain) continue;
            return await PositionAsync(server, chain.Md, account, chain.Head, ct);
        }

        return null;
    }

    private static async Task<DotStakePosition?> PositionAsync(
        string server, RuntimeMetadata md, byte[] account, byte[] at, CancellationToken ct)
    {
        var stored = await StorageAsync(server, PolkadotPools.MemberKey(account), at, ct);
        if (!stored.Answered) return null;
        if (stored.Hex is null) return DotStakePosition.None;
        if (PolkadotPools.ParseMember(md, stored.Hex) is not { } member) return null;

        var staked = await CallU128Async(server, "NominationPoolsApi_points_to_balance", [.. Scale.U32(member.PoolId), .. U128(member.Points)], at, ct);
        var rewards = await CallU128Async(server, "NominationPoolsApi_pending_rewards", account, at, ct);
        var era = await StorageAsync(server, PolkadotPools.ActiveEraKey, at, ct);
        var name = await StorageAsync(server, PolkadotPools.NameKey(member.PoolId), at, ct);
        if (staked is null || rewards is null || era.Hex is null || PolkadotPools.ParseActiveEra(era.Hex) is not { } active || !name.Answered)
            return null;

        return Position(member, PolkadotPools.ParseName(name.Hex), staked.Value, rewards.Value, active);
    }

    /// <summary>
    /// Splits the unbonding parts by the active era: a part can be withdrawn once its era has come. Its points stand
    /// for as many planck, unless the pool was slashed while they waited.
    /// </summary>
    public static DotStakePosition Position(DotPoolMember member, string? name, BigInteger staked, BigInteger rewards, uint activeEra)
    {
        var waiting = member.Unbonding.Where(u => u.Era > activeEra).ToList();
        return new DotStakePosition(member.PoolId, name, staked, rewards,
            waiting.Aggregate(BigInteger.Zero, (s, u) => s + u.Points),
            member.Unbonding.Where(u => u.Era <= activeEra).Aggregate(BigInteger.Zero, (s, u) => s + u.Points),
            waiting.Count == 0 ? 0 : waiting.Min(u => u.Era) - activeEra);
    }

    /// <summary>Pools that take new members, commission at most 10%, largest first, with their names.</summary>
    public async Task<IReadOnlyList<DotPool>> PoolsAsync(CancellationToken ct = default)
    {
        foreach (var server in ChainEndpoints.Candidates("DOT", PolkadotTransactionSender.DefaultServer))
        {
            if (await PolkadotTransactionSender.ChainStateAsync(server, ct) is not { } chain) continue;
            var keys = new List<string>();
            while (true)
            {
                object[] page = keys.Count == 0
                    ? [PolkadotPools.BondedPoolsPrefix, PageSize]
                    : [PolkadotPools.BondedPoolsPrefix, PageSize, keys[^1]];
                var (found, _) = await PolkadotTransactionSender.RpcAsync(server, "state_getKeysPaged", page, ct);
                if (found is not { ValueKind: JsonValueKind.Array } list) return [];
                keys.AddRange(list.EnumerateArray().Select(k => k.GetString()!));
                if (list.GetArrayLength() < PageSize) break;
            }

            var states = await StorageManyAsync(server, keys, chain.Head, ct);
            if (states is null) return [];
            var pools = states
                .Select(s => (Id: PolkadotPools.PoolIdOf(s.Key), State: PolkadotPools.ParsePool(chain.Md, s.Value)))
                .Where(p => p.State is { Open: true, CommissionPercent: <= 10m })
                .OrderByDescending(p => p.State!.Points).Take(Shown).ToList();
            var names = await StorageManyAsync(server, pools.Select(p => PolkadotPools.NameKey(p.Id)).ToList(), chain.Head, ct);
            if (names is null) return [];
            return pools.Select(p => new DotPool(p.Id, PolkadotPools.ParseName(names.GetValueOrDefault(PolkadotPools.NameKey(p.Id))),
                p.State!.Points, p.State.CommissionPercent)).ToList();
        }

        return [];
    }

    /// <summary>The yearly yield before the pool's commission: the last finished era's rewards over everything staked in it.</summary>
    public async Task<decimal?> YieldAsync(CancellationToken ct = default)
    {
        foreach (var server in ChainEndpoints.Candidates("DOT", PolkadotTransactionSender.DefaultServer))
        {
            if (await PolkadotTransactionSender.ChainStateAsync(server, ct) is not { } chain) continue;
            var era = await StorageAsync(server, PolkadotPools.ActiveEraKey, chain.Head, ct);
            if (era.Hex is null || PolkadotPools.ParseActiveEra(era.Hex) is not { } active || active == 0) return null;
            var reward = await StorageAsync(server, PolkadotPools.EraRewardKey(active - 1), chain.Head, ct);
            var stake = await StorageAsync(server, PolkadotPools.EraStakeKey(active - 1), chain.Head, ct);
            return YieldFrom(PolkadotPools.ParseU128(reward.Hex), PolkadotPools.ParseU128(stake.Hex));
        }

        return null;
    }

    public static decimal? YieldFrom(BigInteger? eraReward, BigInteger? eraStake) =>
        eraReward is { Sign: > 0 } r && eraStake is { Sign: > 0 } s
            ? decimal.Round((decimal)(r * 1_000_000_000 / s) / 1_000_000_000m * ErasPerYear * 100, 2)
            : null;

    /// <summary>Joins <paramref name="poolId"/>, or adds to the stake when the account is already in it.</summary>
    public Task<(StakeQuote? Quote, string? Error)> StakeAsync(string address, uint poolId, decimal dot, CancellationToken ct = default)
    {
        if (!PolkadotSendRules.TryToPlanck(dot, out var planck))
            return Task.FromResult<(StakeQuote?, string?)>((null, "Enter a positive amount with at most 10 decimal places."));
        return PrepareAsync(address, "stake", async s =>
        {
            if (s.Position.PoolId is { } current && current != poolId)
                return Refuse($"This account is already in pool {current}. An account can be in one pool at a time: unstake and withdraw first.");
            var pool = await StorageAsync(s.Server, PolkadotPools.PoolKey(poolId), s.Head, ct);
            if (pool.Hex is null || PolkadotPools.ParsePool(s.Md, pool.Hex) is not { } state) return Refuse("Could not read that pool. Nothing was sent.");
            if (!state.Open) return Refuse("That pool does not take new stake. Choose another one.");
            if (s.Position.PoolId is not null)
                return new Plan(planck, planck, poolId.ToString(System.Globalization.CultureInfo.InvariantCulture), md => PolkadotPools.AddToStake(md, planck));

            if (await MinJoinAsync(s.Server, s.Head, ct) is not { } least) return Refuse("Could not read the smallest stake a pool takes. Nothing was sent.");
            return planck < least
                ? Refuse($"The smallest stake a pool takes is {PolkadotTransactionSender.Dot(least)} DOT.")
                : new Plan(planck, planck, poolId.ToString(System.Globalization.CultureInfo.InvariantCulture), md => PolkadotPools.Join(md, planck, poolId));
        }, ct);
    }

    /// <summary>Moves the rewards earned so far to the balance.</summary>
    public Task<(StakeQuote? Quote, string? Error)> ClaimAsync(string address, CancellationToken ct = default) =>
        PrepareAsync(address, "claim", s => Task.FromResult(s.Position.Rewards.Sign <= 0
            ? Refuse("There are no rewards to claim yet.")
            : new Plan(s.Position.Rewards, 0, PoolText(s.Position), PolkadotPools.Claim)), ct);

    /// <summary>
    /// Starts unbonding: <paramref name="dot"/>, or everything when it is null. The network refuses to leave less than the
    /// smallest stake behind, so that is checked here first.
    /// </summary>
    public Task<(StakeQuote? Quote, string? Error)> UnstakeAsync(string address, decimal? dot, CancellationToken ct = default) =>
        PrepareAsync(address, "unstake", async s =>
        {
            if (s.Member is not { Points.Sign: > 0 } member) return Refuse("Nothing is staked in a pool.");
            if (dot is null) return new Plan(s.Position.Staked, 0, PoolText(s.Position), md => PolkadotPools.Unbond(md, s.Account, member.Points));

            if (!PolkadotSendRules.TryToPlanck(dot.Value, out var planck)) return Refuse("Enter a positive amount with at most 10 decimal places.");
            if (planck >= s.Position.Staked) return Refuse("That is more than is staked.");
            if (await MinJoinAsync(s.Server, s.Head, ct) is not { } least) return Refuse("Could not read the smallest stake a pool takes. Nothing was sent.");
            var points = await CallU128Async(s.Server, "NominationPoolsApi_balance_to_points", [.. Scale.U32(member.PoolId), .. U128(planck)], s.Head, ct);
            if (points is not { Sign: > 0 } part || part >= member.Points) return Refuse("Could not work out this part of the stake. Nothing was sent.");
            // The network compares what stays with the smallest stake; keep one planck of slack for its rounding.
            return s.Position.Staked - planck <= least
                ? Refuse($"At least {PolkadotTransactionSender.Dot(least)} DOT must stay in the pool. Unstake less, or everything.")
                : new Plan(planck, 0, PoolText(s.Position), md => PolkadotPools.Unbond(md, s.Account, part));
        }, ct);

    /// <summary>Moves everything that has finished unbonding back to the spendable balance.</summary>
    public Task<(StakeQuote? Quote, string? Error)> WithdrawAsync(string address, CancellationToken ct = default) =>
        PrepareAsync(address, "withdraw", s => Task.FromResult(s.Position.Withdrawable.Sign <= 0
            ? Refuse("Nothing has finished unstaking yet.")
            : new Plan(s.Position.Withdrawable, 0, PoolText(s.Position), md => PolkadotPools.Withdraw(md, s.Account))), ct);

    private sealed record State(string Server, RuntimeMetadata Md, byte[] Head, byte[] Account, DotStakePosition Position, DotPoolMember? Member);

    /// <summary>What an action does: the DOT it is about, the DOT that must be free for it besides the fee, and its call.</summary>
    private sealed record Plan(BigInteger Amount, BigInteger Needed, string Counterparty,
        Func<RuntimeMetadata, (byte[]? Call, string? Problem)>? Build, string? Error = null);

    private static Plan Refuse(string error) => new(0, 0, string.Empty, null, error);

    private static string PoolText(DotStakePosition p) => p.PoolId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;

    private static async Task<(StakeQuote? Quote, string? Error)> PrepareAsync(
        string address, string action, Func<State, Task<Plan>> plan, CancellationToken ct)
    {
        if (!Ss58.TryDecode(address, out _, out var account)) return (null, "This wallet's Polkadot address could not be read. Nothing was sent.");
        foreach (var server in ChainEndpoints.Candidates("DOT", PolkadotTransactionSender.DefaultServer))
        {
            if (await PolkadotTransactionSender.ChainStateAsync(server, ct) is not { } chain) continue;
            var (md, spec, txVersion, genesis, head, headNumber) = chain;
            var host = new Uri(server).Host;
            if (PolkadotTransactions.CheckExtensions(md) is { } changed)
                return (null, $"Polkadot changed how transactions are built ({changed}). This wallet will not guess — nothing was sent.");

            var (exists, balance) = await PolkadotTransactionSender.AccountAsync(server, account, head, ct);
            if (balance is null) return (null, $"Could not read this account from {host}. Nothing was sent.");
            if (!exists) return (null, "This address holds no DOT on Asset Hub, where Polkadot balances now live.");
            var stored = await StorageAsync(server, PolkadotPools.MemberKey(account), head, ct);
            var position = stored.Answered ? await PositionAsync(server, md, account, head, ct) : null;
            if (position is null) return (null, $"Could not read this account's stake from {host}. Nothing was sent.");
            var member = stored.Hex is null ? null : PolkadotPools.ParseMember(md, stored.Hex);

            // Stakes made before the pools' 2024 change must be moved by a call of their own; every other call fails until then.
            if (member is not null)
            {
                var (old, _) = await PolkadotTransactionSender.RpcAsync(server, "state_call",
                    ["NominationPoolsApi_member_needs_delegate_migration", PolkadotTransactionSender.Hex(account), PolkadotTransactionSender.Hex(head)], ct);
                if (old?.GetString() is not ("0x00" or "0x01")) return (null, $"Could not read this account's stake from {host}. Nothing was sent.");
                if (old.Value.GetString() == "0x01")
                    return (null, "This stake was made before Polkadot changed its pools and has to be migrated first, on the Polkadot staking dashboard. Nothing was sent.");
            }

            var wanted = await plan(new State(server, md, head, account, position, member));
            if (wanted.Build is null) return (null, wanted.Error);
            var (call, problem) = wanted.Build(md);
            if (call is null) return (null, $"Polkadot changed how staking works ({problem}). Nothing was sent.");

            if (!md.PalletNamed("Balances")!.Constants.TryGetValue("ExistentialDeposit", out var ed) || ed.Length != 16 ||
                await PolkadotTransactionSender.NextNonceAsync(server, address, ct) is not { } nonce)
                return (null, $"Could not read this account from {host}. Nothing was sent.");
            var unsigned = PolkadotTransactions.UnsignedForFee(new DotContext(account, nonce, spec, txVersion, genesis, headNumber, head), call);
            if (await PolkadotTransactionSender.FeeAsync(server, unsigned, ct) is not { } fee)
                return (null, $"Could not get the fee from {host}. Nothing was sent.");

            var spendable = balance.Spendable(new BigInteger(ed, isUnsigned: true, isBigEndian: false));
            var needed = wanted.Needed + fee + (fee / 10);   // a tenth more fee: it can move between review and block
            if (needed > spendable)
                return (null, $"Not enough DOT. Spendable: {PolkadotTransactionSender.Dot(spendable)} DOT, needed: {PolkadotTransactionSender.Dot(needed)} DOT including the fee.");

            var slashable = await StorageAsync(server, PolkadotPools.AreNominatorsSlashableKey, head, ct);
            if (!slashable.Answered || PolkadotPools.UnbondingEras(md, slashable.Hex) is not { } eras)
                return (null, $"Could not read how long unstaking takes from {host}. Nothing was sent.");

            return (new StakeQuote("DOT", action, PolkadotSendRules.ToDot(wanted.Amount), wanted.Counterparty,
                new DotStakePayload(server, address, account, nonce, fee, eras, wanted.Build)), null);
        }

        return (null, NoAnswer);
    }

    public async Task<StakeOutcome> SignAndBroadcastAsync(StakeQuote quote, Sr25519.Keypair key, CancellationToken ct = default)
    {
        if (quote.Payload is not DotStakePayload p) return new StakeOutcome(false, null, "Not a Polkadot staking call.");
        var outcome = await PolkadotTransactionSender.SignAndBroadcastAsync(p.Server, p.From, p.FromKey, p.Nonce, p.Build, key, ct);
        return outcome.Outcome switch
        {
            DotSubmitOutcome.Included => new StakeOutcome(true, outcome.Hash, null),
            DotSubmitOutcome.Unknown => new StakeOutcome(false, outcome.Hash, outcome.Message, Unclear: true),
            _ => new StakeOutcome(false, outcome.Hash, outcome.Message),
        };
    }

    // ---- node reads ------------------------------------------------------------------------------------

    private static async Task<BigInteger?> MinJoinAsync(string server, byte[] at, CancellationToken ct)
    {
        var stored = await StorageAsync(server, PolkadotPools.MinJoinBondKey, at, ct);
        return !stored.Answered ? null : stored.Hex is null ? BigInteger.Zero : PolkadotPools.ParseU128(stored.Hex);
    }

    /// <summary>One storage value. An absent entry is an answer (null hex); no answer is not.</summary>
    private static async Task<(bool Answered, string? Hex)> StorageAsync(string server, string key, byte[] at, CancellationToken ct)
    {
        var (result, _) = await PolkadotTransactionSender.RpcAsync(server, "state_getStorage", [key, PolkadotTransactionSender.Hex(at)], ct);
        return result is null ? (false, null) : (true, result.Value.ValueKind == JsonValueKind.String ? result.Value.GetString() : null);
    }

    /// <summary>Many storage values at one block; absent ones are left out. Null when the node did not answer.</summary>
    private static async Task<IReadOnlyDictionary<string, string>?> StorageManyAsync(
        string server, IReadOnlyList<string> keys, byte[] at, CancellationToken ct)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var batch in keys.Chunk(250))
        {
            var (result, _) = await PolkadotTransactionSender.RpcAsync(server, "state_queryStorageAt", [batch, PolkadotTransactionSender.Hex(at)], ct);
            if (result is not { ValueKind: JsonValueKind.Array } sets || sets.GetArrayLength() != 1 ||
                !sets[0].TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array) return null;
            foreach (var change in changes.EnumerateArray())
                if (change[0].GetString() is { } key && change[1].ValueKind == JsonValueKind.String) values[key] = change[1].GetString()!;
        }

        return values;
    }

    private static async Task<BigInteger?> CallU128Async(string server, string method, byte[] arguments, byte[] at, CancellationToken ct)
    {
        var (result, _) = await PolkadotTransactionSender.RpcAsync(server, "state_call",
            [method, PolkadotTransactionSender.Hex(arguments), PolkadotTransactionSender.Hex(at)], ct);
        return result is { ValueKind: JsonValueKind.String } hex ? PolkadotPools.ParseU128(hex.GetString()) : null;
    }

    private static byte[] U128(BigInteger value)
    {
        var bytes = new byte[16];
        if (value.Sign < 0 || !value.TryWriteBytes(bytes, out _, isUnsigned: true)) throw new ArgumentOutOfRangeException(nameof(value));
        return bytes;
    }
}
