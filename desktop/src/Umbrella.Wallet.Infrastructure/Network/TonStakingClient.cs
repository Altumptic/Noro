using System.Globalization;
using System.Net.Http.Json;
using System.Numerics;
using System.Text.Json;
using Umbrella.Wallet.Core.Ton;

namespace Umbrella.Wallet.Infrastructure.Network;

/// <summary>This wallet's stake in one pool.</summary>
public sealed record TonPoolStake(TonPoolContract Pool, TonPoolMember Member);

public sealed record TonStakePosition(IReadOnlyList<TonPoolStake> Pools)
{
    public BigInteger Staked => Pools.Aggregate(BigInteger.Zero, (s, p) => s + p.Member.Staked);
}

public sealed record TonPool(TonPoolContract Contract, TonPoolTerms Terms);

/// <summary>A reviewed pool message. <see cref="CycleEnds"/> is when the stake now validating is due back; null when none is.</summary>
public sealed record TonStakePayload(TonSendQuote Message, TonCell Body, TonPoolTerms Terms, DateTimeOffset? CycleEnds);

/// <summary>
/// TON staking in the Ton Whales nominator pools (roadmap P1.2): reads through toncenter's get-methods, or the
/// server the user chose for TON, and one signed message per action (<see cref="TonWhalesPools"/>). A pool that
/// refuses a message sends the TON back, less the network fee.
/// </summary>
public sealed class TonStakingClient
{
    private const string NoAnswer = "TON network is unreachable — check your connection (or Tor).";

    private static HttpClient Http => PublicHttp.For(PublicHttp.NetworkPurpose.ChainData);

    /// <summary>The stake in every listed pool. Null when any of them did not answer: a missing pool is not an empty one.</summary>
    public async Task<TonStakePosition?> PositionAsync(string address, CancellationToken ct = default)
    {
        var found = new List<TonPoolStake>();
        foreach (var pool in TonWhalesPools.Pools)
        {
            if (await MemberAsync(pool.Address, address, ct) is not { } member) return null;
            if (!member.Empty) found.Add(new TonPoolStake(pool, member));
        }
        return new TonStakePosition(found);
    }

    /// <summary>The pools taking deposits now, with their terms.</summary>
    public async Task<IReadOnlyList<TonPool>> PoolsAsync(CancellationToken ct = default)
    {
        var open = new List<TonPool>();
        foreach (var pool in TonWhalesPools.Pools)
            if (await TermsAsync(pool.Address, ct) is { Open: true } terms)
                open.Add(new TonPool(pool, terms));
        return open;
    }

    public async Task<(StakeQuote? Quote, string? Error)> StakeAsync(
        string address, string pool, decimal amount, CancellationToken ct = default)
    {
        if (amount <= 0) return (null, "Amount must be positive.");
        var nano = Nano(amount);
        if (await TermsAsync(pool, ct) is not { } terms || await MemberAsync(pool, address, ct) is not { } member) return (null, NoAnswer);
        if (!terms.Open) return (null, "This pool is not taking deposits now.");
        if (nano < terms.MinStake) return (null, $"The smallest stake this pool takes is {Text(terms.MinStake)} TON.");
        // The contract drops a waiting withdrawal when a deposit arrives.
        if (member.PendingWithdraw > 0)
            return (null, "A withdrawal from this pool is waiting, and a new deposit would cancel it. Collect it first or choose another pool.");
        return await QuoteAsync(address, pool, "stake", amount, nano + terms.DepositExtra, TonWhalesPools.DepositBody(QueryId()), terms, null, ct);
    }

    /// <summary>Asks for <paramref name="amount"/> back, or for everything when it is null.</summary>
    public async Task<(StakeQuote? Quote, string? Error)> UnstakeAsync(
        string address, string pool, decimal? amount, CancellationToken ct = default)
    {
        if (await TermsAsync(pool, ct) is not { } terms || await MemberAsync(pool, address, ct) is not { } member ||
            await CycleAsync(pool, ct) is not { } cycle) return (null, NoAnswer);
        var staked = amount is null ? member.Staked : Nano(amount.Value);
        if (staked <= 0 || staked > member.Staked) return (null, "That is more than is staked in this pool.");
        return await QuoteAsync(address, pool, "unstake", staked == member.Staked ? ToTon(member.Staked) : amount!.Value, terms.WithdrawValue,
            TonWhalesPools.WithdrawBody(QueryId(), member.RequestFor(amount is null ? null : staked)), terms, cycle.Locked ? cycle.Ends : null, ct);
    }

    /// <summary>Collects what has already left the stake.</summary>
    public async Task<(StakeQuote? Quote, string? Error)> CollectAsync(string address, string pool, CancellationToken ct = default)
    {
        if (await TermsAsync(pool, ct) is not { } terms || await MemberAsync(pool, address, ct) is not { } member) return (null, NoAnswer);
        if (!member.CanCollect) return (null, "Nothing in this pool is ready to collect.");
        return await QuoteAsync(address, pool, "withdraw", ToTon(member.Ready), terms.WithdrawValue,
            TonWhalesPools.WithdrawBody(QueryId(), member.Ready), terms, null, ct);
    }

    public async Task<StakeOutcome> SignAndBroadcastAsync(StakeQuote quote, byte[] privateKey, CancellationToken ct = default)
    {
        var payload = (TonStakePayload)quote.Payload;
        var (ok, _, error, unclear) = await TonTransactionSender.SignAndBroadcastBodyAsync(payload.Message, payload.Body, privateKey, ct);
        return new StakeOutcome(ok, null, error, unclear);   // toncenter gives no transaction id back
    }

    private static async Task<(StakeQuote? Quote, string? Error)> QuoteAsync(
        string address, string pool, string action, decimal amount, BigInteger value, TonCell body, TonPoolTerms terms,
        DateTimeOffset? cycleEnds, CancellationToken ct)
    {
        if (TonWhalesPools.Pools.All(p => p.Address != pool)) throw new ArgumentException("Not a pool this wallet knows.", nameof(pool));
        if (await TonTransactionSender.GetWalletInfoAsync(address, ct) is not { } wallet) return (null, NoAnswer);
        var needed = value + Nano(TonTransactionSender.FeeBufferTon);
        if (wallet.Balance < needed)
            return (null, $"Insufficient funds: balance {Text(wallet.Balance)} TON, need {Text(needed)} TON including fee.");
        var message = new TonSendQuote(address, pool, ToTon(value), value, wallet.Seqno, wallet.Deploy, TonTransactionSender.FeeBufferTon);
        return (new StakeQuote("TON", action, amount, pool, new TonStakePayload(message, body, terms, cycleEnds)), null);
    }

    // --- reads ---------------------------------------------------------------------------------------

    private static async Task<TonPoolTerms?> TermsAsync(string pool, CancellationToken ct) =>
        await RunAsync(pool, "get_params", null, ct) is { } stack ? ParseTerms(stack) : null;

    private static async Task<TonPoolMember?> MemberAsync(string pool, string address, CancellationToken ct) =>
        await RunAsync(pool, "get_member", TonWhalesPools.AddressArgument(address), ct) is { } stack ? ParseMember(stack) : null;

    private static async Task<(bool Locked, DateTimeOffset Ends)?> CycleAsync(string pool, CancellationToken ct) =>
        await RunAsync(pool, "get_staking_status", null, ct) is { } stack ? ParseCycle(stack) : null;

    /// <summary>(open, code can be changed, smallest stake, deposit fee, withdraw fee, pool's share in 1/100 %, receipt).</summary>
    public static TonPoolTerms? ParseTerms(IReadOnlyList<BigInteger> s) =>
        s.Count == 7 && s.Skip(2).All(v => v >= 0) && s[5] <= 10_000
            ? new TonPoolTerms(!s[0].IsZero, s[2], s[3], s[4], (decimal)s[5] / 100m, s[6]) : null;

    public static TonPoolMember? ParseMember(IReadOnlyList<BigInteger> s) =>
        s.Count == 4 && s.All(v => v >= 0) ? new TonPoolMember(s[0], s[1], s[2], s[3]) : null;

    /// <summary>(stake at, free at, stake sent, query sent, can unlock, locked, lock final).</summary>
    public static (bool Locked, DateTimeOffset Ends)? ParseCycle(IReadOnlyList<BigInteger> s) =>
        s.Count == 7 && s[1] >= 0 && s[1] <= uint.MaxValue ? (!s[5].IsZero, DateTimeOffset.FromUnixTimeSeconds((long)s[1])) : null;

    /// <summary>
    /// Runs a get-method and returns its numbers. toncenter without a key answers about one request a second;
    /// a refusal for the rate is waited out and asked again.
    /// </summary>
    private static async Task<IReadOnlyList<BigInteger>?> RunAsync(string contract, string method, string? slice, CancellationToken ct)
    {
        object[] stack = slice is null ? [] : [new[] { "tvm.Slice", slice }];
        try
        {
            for (var attempt = 0; attempt < 6; attempt++)
            {
                using var res = await Http.PostAsJsonAsync($"{TonTransactionSender.Base}/runGetMethod", new { address = contract, method, stack }, ct);
                if ((int)res.StatusCode == 429)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1.2), ct);
                    continue;
                }
                if (!res.IsSuccessStatusCode) return null;
                using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                return ParseNumbers(doc.RootElement);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException ||
                                   (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
        }
        return null;
    }

    /// <summary>The numbers on the stack of a successful run; null for a failed one or for anything that is not a number.</summary>
    public static IReadOnlyList<BigInteger>? ParseNumbers(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("exit_code", out var exit) || exit.ValueKind != JsonValueKind.Number || exit.GetInt32() is not (0 or 1) ||
            !result.TryGetProperty("stack", out var stack) || stack.ValueKind != JsonValueKind.Array) return null;
        var numbers = new List<BigInteger>();
        foreach (var item in stack.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() != 2 || item[0].GetString() != "num" ||
                item[1].ValueKind != JsonValueKind.String || ParseNumber(item[1].GetString()!) is not { } n) return null;
            numbers.Add(n);
        }
        return numbers;
    }

    private static BigInteger? ParseNumber(string text)
    {
        var negative = text.StartsWith('-');
        var digits = negative ? text[1..] : text;
        var ok = digits.StartsWith("0x", StringComparison.Ordinal)
            ? BigInteger.TryParse("0" + digits[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
            : BigInteger.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        return ok ? negative ? -value : value : null;
    }

    private static ulong QueryId() => (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private static BigInteger Nano(decimal ton) => (BigInteger)(ton * TonTransactionSender.NanoPerTon);

    public static decimal ToTon(BigInteger nano) => (decimal)nano / TonTransactionSender.NanoPerTon;

    private static string Text(BigInteger nano) => ToTon(nano).ToString("0.#########", CultureInfo.InvariantCulture);
}
