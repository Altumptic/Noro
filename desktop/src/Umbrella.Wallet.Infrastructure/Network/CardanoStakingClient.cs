using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Umbrella.Wallet.Core.Cardano;
using Umbrella.Wallet.Core.Derivation;

namespace Umbrella.Wallet.Infrastructure.Network;

/// <summary>
/// The stake account of this wallet: whether it is registered (and the deposit paid for that), the pool it
/// delegates to, whether its governance vote is delegated, the ADA behind it and the rewards not taken yet.
/// </summary>
public sealed record AdaStakePosition(
    bool Registered, string? Pool, bool VoteDelegated, ulong Balance, ulong Rewards, ulong Deposit)
{
    public static readonly AdaStakePosition None = new(false, null, false, 0, 0, 0);
}

/// <summary>A stake pool in the form: its id, ticker, the ADA behind it, its margin and fixed cost, and how full it is.</summary>
public sealed record AdaPool(string Id, string? Ticker, ulong Stake, decimal MarginPercent, ulong FixedCost, decimal? Saturation);

/// <summary>A staking transaction ready to sign: exactly this body, for exactly this stake key.</summary>
public sealed record AdaStakePayload(byte[] Body, byte[] StakeKeyHash, ulong Fee, ulong Deposit, ulong Refund);

/// <summary>
/// Cardano staking (roadmap P1.2) over Koios, the same index the balance and sends use. Delegation spends
/// only the fee (and the refundable key deposit, the first time): every output of these transactions goes
/// back to the sender's own address. Built locally (<see cref="AdaStaking"/>) and signed with two keys.
/// </summary>
public sealed class CardanoStakingClient
{
    private static HttpClient Read => PublicHttp.For(PublicHttp.NetworkPurpose.ChainData);

    private readonly HttpClient? _pools;

    /// <param name="pools">The client the pool list is read with; a test passes its own.</param>
    public CardanoStakingClient(HttpClient? pools = null) => _pools = pools;

    private const int PageSize = 1000;   // Koios answers at most this many rows
    private const int Shown = 40;
    // Koios works out a pool's saturation when asked. About 80 pools in one question took over a minute
    // (no list at all); this many, asked for those two fields only, takes seconds.
    private const int PerQuestion = 30;

    /// <summary>The stake account behind this address. Null when Koios did not answer — never a guessed zero.</summary>
    public async Task<AdaStakePosition?> PositionAsync(string address, CancellationToken ct = default)
    {
        using var doc = await PostAsync("account_info", new { _stake_addresses = new[] { AdaStaking.StakeAddress(address) } }, ct);
        return doc is null ? null : ParseAccount(doc.RootElement);
    }

    /// <summary>
    /// The pools a stake can go to: registered and not retiring, margin at most 10%, not full (rewards above the
    /// saturation point are cut), largest first.
    /// </summary>
    public async Task<IReadOnlyList<AdaPool>> PoolsAsync(CancellationToken ct = default)
    {
        var all = new List<AdaPool>();
        for (var offset = 0; ; offset += PageSize)
        {
            using var page = await GetAsync(
                "pool_list?select=pool_id_bech32,ticker,margin,fixed_cost,active_stake,pool_status,retiring_epoch" +
                $"&pool_status=eq.registered&order=pool_id_bech32.asc&limit={PageSize}&offset={offset}", ct, _pools);
            if (page is null || page.RootElement.ValueKind != JsonValueKind.Array) return [];
            all.AddRange(ParsePools(page.RootElement));
            if (page.RootElement.GetArrayLength() < PageSize) break;
        }

        var largest = all.Where(p => p.MarginPercent <= 10m).OrderByDescending(p => p.Stake).Take(2 * Shown).ToList();
        if (largest.Count == 0) return [];
        var answers = await Task.WhenAll(largest.Chunk(PerQuestion).Select(async group =>
        {
            using var info = await PostAsync("pool_info?select=pool_id_bech32,live_saturation",
                new { _pool_bech32_ids = group.Select(p => p.Id) }, ct, _pools);
            return info is null ? null : ParseSaturation(info.RootElement);
        }));
        // A group that got no answer drops its pools from the list; a pool of unknown saturation is not offered.
        var saturation = answers.Where(a => a is not null).SelectMany(a => a!).ToDictionary(kv => kv.Key, kv => kv.Value);
        return largest
            .Select(p => p with { Saturation = saturation.TryGetValue(p.Id, out var s) ? s : null })
            .Where(p => p.Saturation is < 95m)
            .Take(Shown).ToList();
    }

    /// <summary>The yearly yield before the pool's own cut: a finished epoch's rewards over the stake that earned them.</summary>
    public async Task<decimal?> YieldAsync(CancellationToken ct = default)
    {
        using var doc = await GetAsync("epoch_info?select=epoch_no,active_stake,total_rewards&order=epoch_no.desc&limit=6", ct);
        return doc is null ? null : YieldFrom(doc.RootElement);
    }

    /// <summary>Delegates the whole balance to <paramref name="pool"/>, registering the stake key the first time.</summary>
    public async Task<(StakeQuote? Quote, string? Error)> DelegateAsync(string address, string pool, CancellationToken ct = default)
    {
        byte[] poolHash;
        try { poolHash = AdaStaking.DecodePool(pool); }
        catch (FormatException ex) { return (null, ex.Message); }

        var position = await PositionAsync(address, ct);
        if (position is null) return (null, Unreachable);
        if (position.Pool == pool) return (null, "This wallet already delegates to that pool.");

        var key = AdaStaking.StakeKeyHash(address);
        if (position.Registered)
        {
            var move = position.VoteDelegated ? AdaStaking.Delegate(key, poolHash) : AdaStaking.DelegateAndAbstain(key, poolHash);
            return await BuildAsync(address, "stake", null, pool, move, deposit: 0, refund: 0, rewards: 0, ct);
        }

        if (await KeyDepositAsync(ct) is not { } deposit) return (null, Unreachable);
        return await BuildAsync(address, "stake", null, pool, AdaStaking.RegisterAndDelegate(key, poolHash, deposit), deposit, 0, 0, ct);
    }

    /// <summary>Moves every reward earned so far to the spendable balance.</summary>
    public async Task<(StakeQuote? Quote, string? Error)> ClaimAsync(string address, CancellationToken ct = default)
    {
        var position = await PositionAsync(address, ct);
        if (position is null) return (null, Unreachable);
        if (position.Rewards == 0) return (null, "There are no rewards to claim yet.");
        if (!position.VoteDelegated) return (null, NoVote);
        return await BuildAsync(address, "claim", position.Rewards, position.Pool ?? address, null, 0, 0, position.Rewards, ct);
    }

    /// <summary>Ends the delegation: takes the rewards and the key deposit back in the same transaction.</summary>
    public async Task<(StakeQuote? Quote, string? Error)> StopAsync(string address, CancellationToken ct = default)
    {
        var position = await PositionAsync(address, ct);
        if (position is null) return (null, Unreachable);
        if (!position.Registered) return (null, "This wallet does not delegate.");
        if (position.Deposit == 0) return (null, "Koios did not say what deposit this account paid. Nothing was sent.");
        if (position.Rewards > 0 && !position.VoteDelegated) return (null, NoVote);
        return await BuildAsync(address, "unstake", position.Deposit + position.Rewards, position.Pool ?? address,
            AdaStaking.Deregister(AdaStaking.StakeKeyHash(address), position.Deposit), 0, position.Deposit, position.Rewards, ct);
    }

    private const string Unreachable = "Cardano API (Koios) is unreachable — check your connection (or Tor).";

    private const string NoVote =
        "Cardano pays rewards only to accounts whose governance vote is set. Choose a pool again with Stake first: that sets the vote to abstain.";

    private static async Task<(StakeQuote? Quote, string? Error)> BuildAsync(
        string address, string action, ulong? amount, string counterparty, AdaStaking.Certificate? certificate,
        ulong deposit, ulong refund, ulong rewards, CancellationToken ct)
    {
        var utxos = await CardanoTransactionSender.FetchUtxosAsync(address, ct);
        if (utxos is null) return (null, Unreachable);
        if (utxos.Count == 0) return (null, "No spendable ADA at this address.");
        if (await CardanoTransactionSender.FetchTtlAsync(ct) is not { } ttl)
            return (null, "Could not fetch the Cardano chain tip for a validity window.");

        var key = AdaStaking.StakeKeyHash(address);
        var withdrawal = rewards > 0 ? new AdaTransfer.Withdrawal(AdaStaking.RewardAccount(key), rewards) : null;
        var built = Balance(utxos, AdaTransfer.DecodeAddress(address), ttl, certificate, withdrawal, deposit, refund);
        if (built is not { } tx)
            return (null, $"Not enough ADA. This needs {Ada(deposit)} ADA for the deposit, the fee, and at least 1 ADA left in the wallet.");

        // A delegation has no amount of its own: what it puts to work is the balance left after the fee and deposit.
        var shown = amount ?? utxos.Aggregate(0UL, (sum, u) => sum + u.Value) - deposit - tx.Fee;
        return (new StakeQuote("ADA", action, shown / 1_000_000m, counterparty,
            new AdaStakePayload(tx.Body, key, tx.Fee, deposit, refund)), null);
    }

    /// <summary>
    /// Chooses inputs and the fee so that inputs + rewards + refund = change + fee + deposit, with one output:
    /// the change, back to <paramref name="self"/>. Null when the coins do not cover it.
    /// </summary>
    public static (byte[] Body, ulong Fee, ulong Change)? Balance(
        IReadOnlyList<CardanoTransactionSender.Utxo> utxos, byte[] self, ulong ttl,
        AdaStaking.Certificate? certificate, AdaTransfer.Withdrawal? withdrawal, ulong deposit, ulong refund)
    {
        var ordered = utxos.OrderByDescending(u => u.Value).ToList();
        ulong fee = 0;
        while (true)
        {
            var inputs = new List<AdaTransfer.TxInput>();
            var total = refund + (withdrawal?.Coin ?? 0);
            var needed = deposit + fee + CardanoTransactionSender.MinUtxo;
            foreach (var u in ordered)
            {
                // At least one input always: it is what makes the transaction unique.
                if (inputs.Count > 0 && total >= needed) break;
                inputs.Add(new AdaTransfer.TxInput(u.TxHash, u.Index));
                total += u.Value;
            }
            if (inputs.Count == 0 || total < needed) return null;

            var change = total - deposit - fee;
            var body = AdaTransfer.BuildBody(inputs, [new AdaTransfer.TxOutput(self, change)], fee, ttl, certificate, withdrawal);
            var size = AdaTransfer.BuildSignedTx(body, [(new byte[32], new byte[64]), (new byte[32], new byte[64])]).Length;
            var required = CardanoTransactionSender.MinFee(size);
            if (fee >= required) return (body, fee, change);
            fee = required;   // only ever grows, so this ends
        }
    }

    /// <summary>Signs with the payment key and the stake key, and submits. Refuses keys this quote was not built for.</summary>
    public async Task<StakeOutcome> SignAndBroadcastAsync(
        StakeQuote quote, byte[] paymentKey, byte[] stakeKey, CancellationToken ct = default)
    {
        if (quote.Payload is not AdaStakePayload payload) return new StakeOutcome(false, null, "Not a Cardano staking transaction.");
        var stakePublic = AdaKeys.PublicKey(stakeKey);
        if (!AdaKeys.KeyHash(stakePublic).AsSpan().SequenceEqual(payload.StakeKeyHash))
            return new StakeOutcome(false, null, "The stake key does not match this wallet's address. Nothing was sent.");

        var hash = AdaTransfer.HashBody(payload.Body);
        var signed = AdaTransfer.BuildSignedTx(payload.Body,
        [
            (AdaKeys.PublicKey(paymentKey), AdaTransfer.Sign(paymentKey, hash)),
            (stakePublic, AdaTransfer.Sign(stakeKey, hash)),
        ]);
        var (ok, txId, error, unclear) = await CardanoTransactionSender.SubmitAsync(signed, hash, ct);
        return new StakeOutcome(ok, txId, error, unclear);
    }

    // ---- reading -----------------------------------------------------------------------------------

    /// <summary>
    /// Koios's <c>account_info</c>. An empty list is a stake key the chain has never seen — a real "not
    /// staking". A row that lacks a figure is unknown, never zero.
    /// </summary>
    public static AdaStakePosition? ParseAccount(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array) return null;
        if (root.GetArrayLength() == 0) return AdaStakePosition.None;
        var row = root[0];
        if (Text(row, "status") is not ("registered" or "not registered") || Lovelace(row, "utxo") is not { } balance) return null;
        if (Text(row, "status") == "not registered") return AdaStakePosition.None with { Balance = balance };
        if (Lovelace(row, "withdrawable_balance") is not { } rewards || Lovelace(row, "deposit") is not { } deposit) return null;
        return new AdaStakePosition(true, Text(row, "delegated_pool"), Text(row, "delegated_drep") is not null, balance, rewards, deposit);
    }

    /// <summary>Rows of <c>pool_list</c> that carry everything the form shows; a retiring pool is left out.</summary>
    public static IReadOnlyList<AdaPool> ParsePools(JsonElement root)
    {
        var list = new List<AdaPool>();
        foreach (var row in root.EnumerateArray())
        {
            if (Text(row, "pool_status") != "registered" ||
                row.TryGetProperty("retiring_epoch", out var retiring) && retiring.ValueKind != JsonValueKind.Null) continue;
            if (Text(row, "pool_id_bech32") is { } id && Lovelace(row, "active_stake") is { } stake &&
                Lovelace(row, "fixed_cost") is { } cost &&
                row.TryGetProperty("margin", out var margin) && margin.ValueKind == JsonValueKind.Number)
                list.Add(new AdaPool(id, Text(row, "ticker"), stake, decimal.Round((decimal)margin.GetDouble() * 100, 2), cost, null));
        }

        return list;
    }

    /// <summary>How full each pool is, in percent, from <c>pool_info</c>.</summary>
    public static IReadOnlyDictionary<string, decimal> ParseSaturation(JsonElement root)
    {
        var map = new Dictionary<string, decimal>(StringComparer.Ordinal);
        if (root.ValueKind != JsonValueKind.Array) return map;
        foreach (var row in root.EnumerateArray())
            if (Text(row, "pool_id_bech32") is { } id &&
                row.TryGetProperty("live_saturation", out var s) && s.ValueKind == JsonValueKind.Number)
                map[id] = (decimal)s.GetDouble();
        return map;
    }

    /// <summary>
    /// From the newest epoch whose rewards are known (they are counted only after it ends):
    /// rewards ÷ active stake × epochs a year (an epoch is five days).
    /// </summary>
    public static decimal? YieldFrom(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array) return null;
        foreach (var epoch in root.EnumerateArray())
            if (Lovelace(epoch, "total_rewards") is > 0 and { } rewards && Lovelace(epoch, "active_stake") is > 0 and { } stake)
                return decimal.Round((decimal)rewards / stake * 73.05m * 100, 2);
        return null;
    }

    private static async Task<ulong?> KeyDepositAsync(CancellationToken ct)
    {
        using var doc = await GetAsync("epoch_params?select=epoch_no,key_deposit&order=epoch_no.desc&limit=1", ct);
        return doc is { RootElement: { ValueKind: JsonValueKind.Array } root } && root.GetArrayLength() == 1
            ? Lovelace(root[0], "key_deposit") : null;
    }

    private static string? Text(JsonElement row, string name) =>
        row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static ulong? Lovelace(JsonElement row, string name) =>
        ulong.TryParse(Text(row, name), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static Task<JsonDocument?> GetAsync(string path, CancellationToken ct, HttpClient? http = null) =>
        AskAsync(() => (http ?? Read).GetAsync($"{CardanoTransactionSender.Koios}/{path}", ct), ct);

    private static Task<JsonDocument?> PostAsync(string path, object body, CancellationToken ct, HttpClient? http = null) =>
        AskAsync(() => (http ?? Read).PostAsJsonAsync($"{CardanoTransactionSender.Koios}/{path}", body, ct), ct);

    private static async Task<JsonDocument?> AskAsync(Func<Task<HttpResponseMessage>> send, CancellationToken ct)
    {
        try
        {
            using var res = await send();
            return res.IsSuccessStatusCode ? JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct)) : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    private static string Ada(ulong lovelace) => (lovelace / 1_000_000m).ToString("0.######", CultureInfo.InvariantCulture);
}
