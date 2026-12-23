using System.Globalization;
using System.Net.Http.Json;
using System.Numerics;
using System.Text.Json;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Safety;

namespace Umbrella.Wallet.Infrastructure.Network;

/// <summary>What a Nano send will do, read from the node before anything is signed.</summary>
/// <param name="Receivable">Payments sent to this account and not pocketed yet, largest first — the ones
/// to pocket before sending, because a Nano account can only spend what its own chain has received.</param>
/// <param name="ToPocket">How many of <paramref name="Receivable"/> the send needs pocketed first.</param>
public sealed record NanoSendQuote(
    string From, string To, decimal Amount, BigInteger AmountRaw, NanoAccountState? State,
    IReadOnlyList<NanoReceivable> Receivable, int ToPocket, string Representative);

/// <summary>A send's outcome. <see cref="Unclear"/>: a block went out and the node did not say whether it
/// took it — never retried, because a new block on the same chain would conflict or pay twice.</summary>
public sealed record NanoSendResult(bool Ok, string? Hash, string? Error, bool Unclear = false);

/// <summary>
/// Sends XNO: pockets the payments the send needs (receive blocks), then publishes the send block.
///
/// <para>Every block is built, signed and given its proof of work here (<see cref="NanoBlocks"/>): the
/// hash pinned to a mainnet block, the signature to the Nano documentation's own, the work computed on
/// this computer — public nodes either charge for <c>work_generate</c> or rate-limit it, and work done
/// here asks nobody. Only the finished blocks go out, to the node the balance comes from.</para>
///
/// <para>There is no fee. A new account's first block names a representative — the one its first
/// payment's sender uses, so the choice is the network's own, not this wallet's.</para>
///
/// <para>The node is not taken at its word for the balance: the account's latest block is read and its
/// hash recomputed (<see cref="NanoBlocks.ReadStateBlock"/>), because a send block says what is LEFT.</para>
/// </summary>
/// <param name="work">Proof of work for a root and a threshold; a test supplies its own.</param>
public sealed class NanoSender(
    HttpClient? http = null, TimeProvider? time = null, Func<byte[], ulong, CancellationToken, ulong>? work = null)
{
    private HttpClient Http => http ?? PublicHttp.For(PublicHttp.NetworkPurpose.Broadcast);
    private TimeProvider Time => time ?? TimeProvider.System;
    private Func<byte[], ulong, CancellationToken, ulong> Work => work ?? NanoBlocks.GenerateWork;

    private const string NoAnswer = "The Nano node did not answer — try again in a moment.";

    /// <summary>When no first payment names one: a long-running public representative.</summary>
    public const string FallbackRepresentative = "nano_1natrium1o3z5519ifou7xii8crpxpk8y65qmkih8e8bpsjri651oza8imdd";

    private static string Root => ChainEndpoints.Resolve("XNO", "https://rpc.nano.to");

    private static readonly BigInteger RawPerXno = BigInteger.Pow(10, 30);

    /// <summary>1.5 XNO → 1500000000000000000000000000000 raw, exactly (anything past 30 decimals is cut).</summary>
    public static BigInteger ToRaw(decimal xno)
    {
        if (xno <= 0) return BigInteger.Zero;
        var text = xno.ToString("0.##############################", CultureInfo.InvariantCulture);
        var dot = text.IndexOf('.');
        var whole = dot < 0 ? text : text[..dot];
        var frac = dot < 0 ? "" : text[(dot + 1)..];
        frac = frac.Length > 30 ? frac[..30] : frac.PadRight(30, '0');
        return BigInteger.Parse(whole + frac, CultureInfo.InvariantCulture);
    }

    public async Task<(NanoSendQuote? Quote, string? Error)> PrepareAsync(
        string from, string to, decimal amount, CancellationToken ct = default)
    {
        var destination = NanoAccounts.Normalize(to);
        if (destination is null) return (null, "That is not a Nano address (nano_…).");
        var amountRaw = ToRaw(amount);
        if (amountRaw <= 0) return (null, "Enter an amount above zero.");

        using var info = await PostAsync(NanoBlocks.AccountInfoRequest(NanoAccounts.Normalize(from)!), ct);
        if (info is null) return (null, NoAnswer);
        var state = NanoBlocks.ParseAccountInfo(info.RootElement, out var unopened);
        if (state is null && !unopened) return (null, "The Nano node could not read this account.");
        if (state is not null)
        {
            using var latest = await PostAsync(NanoBlocks.BlockInfoRequest(state.Frontier), ct);
            if (latest is null) return (null, NoAnswer);
            var block = NanoBlocks.ReadStateBlock(latest.RootElement, NanoAccounts.TryDecode(from)!, state.Frontier);
            if (block is null || block.Value.Balance != state.Balance)
                return (null, "The Nano node's figures for this account do not match its latest block. Nothing was sent.");
            state = state with { Representative = block.Value.Representative };
        }

        using var pending = await PostAsync(NanoBlocks.ReceivableRequest(NanoAccounts.Normalize(from)!), ct);
        var receivable = pending is null ? [] : NanoBlocks.ParseReceivable(pending.RootElement);

        var balance = state?.Balance ?? BigInteger.Zero;
        var toPocket = 0;
        foreach (var r in receivable)
        {
            if (balance >= amountRaw) break;
            balance += r.Amount;
            toPocket++;
        }
        if (balance < amountRaw)
            return (null, $"Not enough XNO: the account holds {NanoAccounts.ToXno(balance)} XNO, received payments included.");

        var representative = state?.Representative;
        if (representative is null && receivable.Count > 0)
            representative = await RepresentativeOfAsync(receivable[0].Hash, ct);
        representative ??= FallbackRepresentative;

        return (new NanoSendQuote(NanoAccounts.Normalize(from)!, destination, amount, amountRaw, state, receivable, toPocket,
            representative), null);
    }

    /// <summary>
    /// Pockets what the send needs, then sends. <paramref name="progress"/> hears each step: "pocket"
    /// with the count, "work", "publish".
    /// </summary>
    public async Task<NanoSendResult> SendAsync(
        byte[] privateKey, NanoSendQuote quote, IProgress<(string Step, int Index, int Count)>? progress = null,
        CancellationToken ct = default)
    {
        var publicKey = NanoAccounts.PublicKey(privateKey);
        if (NanoAccounts.Address(publicKey) != quote.From)
            return new NanoSendResult(false, null, "The key does not match the account being sent from.");

        var previous = quote.State?.Frontier ?? new byte[32];
        var balance = quote.State?.Balance ?? BigInteger.Zero;

        for (var i = 0; i < quote.ToPocket; i++)
        {
            var pay = quote.Receivable[i];
            progress?.Report(("pocket", i + 1, quote.ToPocket));
            balance += pay.Amount;
            var nonce = await Task.Run(() => Work(
                NanoBlocks.WorkRoot(previous, publicKey), NanoBlocks.ReceiveThreshold, ct), ct);
            var block = NanoBlocks.Build(privateKey, previous, quote.Representative, balance, pay.Hash, nonce);
            var opening = previous.All(b => b == 0);
            var (taken, _, _) = await ProcessAsync(block, opening ? "open" : "receive", ct);
            // Whatever happened to this receive block, the payment itself was never built.
            if (!taken)
                return new NanoSendResult(false, null,
                    "A received payment could not be pocketed first, so your payment was not sent. Try again in a moment.");
            previous = block.Hash;
        }

        progress?.Report(("work", 0, 0));
        var sendWork = await Task.Run(() => Work(previous, NanoBlocks.SendThreshold, ct), ct);
        var send = NanoBlocks.Build(privateKey, previous, quote.Representative, balance - quote.AmountRaw,
            NanoAccounts.TryDecode(quote.To)!, sendWork);

        progress?.Report(("publish", 0, 0));
        var (sent, sendError, sendUnclear) = await ProcessAsync(send, "send", ct);
        var id = Convert.ToHexString(send.Hash);
        // An unclear send keeps the block's hash: it is what the user looks up before trying again.
        return new NanoSendResult(sent, sent || sendUnclear ? id : null, sendError, sendUnclear);
    }

    /// <summary>
    /// Publishes a block. Taken means the node named THIS block, or said "Old block" (it went out
    /// earlier). A refusal is only the node's own verdict on the block; anything else — no answer, a
    /// busy or broken gateway, words that are not about the block — is followed by asking the node for
    /// the block itself, and stays unclear when it does not have it.
    /// </summary>
    private async Task<(bool Taken, string? Error, bool Unclear)> ProcessAsync(
        NanoStateBlock block, string subtype, CancellationToken ct)
    {
        string why;
        try
        {
            using var response = await Http.PostAsJsonAsync(Root, NanoBlocks.ProcessRequest(block, subtype), ct);
            var status = (int)response.StatusCode;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var hash = NanoBlocks.ParseProcessed(doc.RootElement, out var error);
            if (string.Equals(hash, Convert.ToHexString(block.Hash), StringComparison.OrdinalIgnoreCase))
                return (true, null, false);
            if (error is not null && error.Contains("Old block", StringComparison.OrdinalIgnoreCase))
                return (true, null, false);
            if (error is not null && status != 429 && status < 500 && NanoBlocks.IsRefusal(error))
                return (false, $"The Nano node refused the block: {error}", false);
            why = error is null
                ? "The Nano node's answer could not be read. Check the account before sending again."
                : $"The Nano node did not say whether it took the block ({error}). Check the account before sending again.";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (JsonException)
        {
            why = "The Nano node's answer could not be read. Check the account before sending again.";
        }
        catch (Exception ex)
        {
            // The block may have reached the node before the connection failed.
            why = $"No answer from the Nano node ({ex.Message}). Check the account before sending again.";
        }

        return await HoldsAsync(block, ct) ? (true, null, false) : (false, why, true);
    }

    /// <summary>Asks a few times whether the node has the block after all.</summary>
    private async Task<bool> HoldsAsync(NanoStateBlock block, CancellationToken ct)
    {
        var account = NanoAccounts.TryDecode(block.Account)!;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), Time, ct);
            using var doc = await PostAsync(NanoBlocks.BlockInfoRequest(block.Hash), ct);
            if (doc is not null && NanoBlocks.ReadStateBlock(doc.RootElement, account, block.Hash) is not null)
                return true;
        }

        return false;
    }

    /// <summary>The representative named by the account that sent a block — for a new account's first block.</summary>
    private async Task<string?> RepresentativeOfAsync(byte[] blockHash, CancellationToken ct)
    {
        using var doc = await PostAsync(new { action = "block_info", json_block = "true", hash = Convert.ToHexString(blockHash) }, ct);
        if (doc is null || !doc.RootElement.TryGetProperty("contents", out var contents)) return null;
        var rep = contents.TryGetProperty("representative", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
        return NanoAccounts.Normalize(rep);
    }

    private async Task<JsonDocument?> PostAsync(object request, CancellationToken ct)
    {
        try
        {
            using var res = await Http.PostAsJsonAsync(Root, request, ct);
            if (!res.IsSuccessStatusCode) return null;
            return JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }
}
