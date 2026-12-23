using System.Text;
using System.Text.Json;
using NBitcoin;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Payjoin;
using Umbrella.Wallet.Core.Utxo;

namespace Umbrella.Wallet.Infrastructure.Network;

public sealed record BtcSendQuote(
    string Symbol,
    string From,
    string To,
    decimal Amount,
    long AmountSat,
    long FeeSat,
    decimal FeeAmount,
    int InputCount,
    string Explorer,
    string? DevFeeAddress = null,
    long DevFeeSat = 0,
    // Optional OP_RETURN data (<=80 bytes) — carries a THORChain swap memo, without which a swap
    // deposit would be seen as a plain transfer and the funds lost.
    string? Memo = null);

/// <summary>
/// How a PayJoin attempt ended (roadmap P2.2).
///
/// <see cref="UsedPayjoin"/> false with <see cref="Ok"/> true means the PayJoin failed and the original
/// payment — exactly what the user reviewed — was broadcast instead; <see cref="PayjoinFailure"/> says
/// why. <see cref="OriginalLeftDevice"/> is the fact that matters when even that broadcast fails: the
/// receiver already holds a signed copy of the payment, so it may still be broadcast, and offering a
/// "retry" would risk paying twice.
/// </summary>
public sealed record PayjoinOutcome(
    bool Ok,
    string? TxId,
    string? Error,
    bool UsedPayjoin,
    string? PayjoinFailure,
    long FeeContributionSat,
    bool OriginalLeftDevice);

/// <summary>
/// Real BTC / LTC sending over Esplora-style public explorers. UTXOs are discovered across EVERY
/// address the wallet controls (external + internal) by the caller's scan, the transaction is built
/// and signed LOCALLY with NBitcoin — each input with its own HD key — and only the signed hex is
/// broadcast. Change returns to a fresh internal (change) address, not a reused public one.
/// </summary>
public sealed class BitcoinTransactionSender
{
    private static HttpClient Shared => PublicHttp.For(PublicHttp.NetworkPurpose.Broadcast);

    private readonly HdAddressDeriver _deriver;
    private readonly HdUtxoSpender _spender;
    private readonly HttpClient? _http;
    private readonly TimeProvider _time;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long[]> _provenOutputs =
        new(StringComparer.OrdinalIgnoreCase);

    public BitcoinTransactionSender(HdAddressDeriver? deriver = null, HttpClient? http = null, TimeProvider? time = null)
    {
        _deriver = deriver ?? new HdAddressDeriver();
        _spender = new HdUtxoSpender(_deriver);
        _http = http;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>For the broadcast and the lookups after it; fee estimates use the shared client.</summary>
    private HttpClient Http => _http ?? Shared;

    private static ChainId ChainOf(string symbol) => symbol.ToUpperInvariant() switch
    {
        "BTC" => ChainId.Btc,
        "LTC" => ChainId.Ltc,
        "DOGE" => ChainId.Doge,
        "BCH" => ChainId.Bch,
        _ => throw new NotSupportedException($"{symbol} is not a UTXO chain handled here."),
    };

    public static string ExplorerFor(string symbol) => symbol.ToUpperInvariant() switch
    {
        // The same server the balance was read from — the user's choice, or mempool.space.
        "BTC" => EsploraUtxoExplorer.BaseUrlFor("BTC"),
        // Litecoin: the user's own Esplora when they chose one; otherwise BlockCypher for fee + broadcast,
        // with Bitcore behind it (litecoinspace, the old default, stopped answering in October 2026).
        "LTC" => Umbrella.Wallet.Core.Safety.ChainEndpoints.OverrideFor("LTC") is not null
            ? EsploraUtxoExplorer.BaseUrlFor("LTC")
            : "https://api.blockcypher.com/v1/ltc/main",
        // Dogecoin has no Esplora instance; BlockCypher supplies fee + broadcast, or the server the user chose
        // in its place — the same one the coins were read from.
        "DOGE" => Umbrella.Wallet.Core.Safety.ChainEndpoints.Resolve("DOGE", BlockCypherUtxoExplorer.DefaultRoot)
            + "/v1/doge/main",
        // Bitcoin Cash has no Esplora either, and Blockchair rate-limits; Haskoin supplies UTXOs + broadcast.
        "BCH" => Umbrella.Wallet.Core.Safety.ChainEndpoints.Resolve("BCH", HaskoinUtxoExplorer.DefaultRoot) + "/bch",
        _ => throw new NotSupportedException($"No explorer for {symbol}."),
    };

    private static bool IsBlockCypher(string symbol) => symbol.ToUpperInvariant() switch
    {
        "DOGE" => true,
        "LTC" => Umbrella.Wallet.Core.Safety.ChainEndpoints.OverrideFor("LTC") is null,
        _ => false,
    };

    /// <summary>
    /// The Esplora servers a Bitcoin send may use, in order: just the user's when they chose one, otherwise
    /// every shipped one, healthy first. Bitcore stands behind them (<see cref="UsesBitcoreBackup"/>).
    /// </summary>
    private static IReadOnlyList<string> EsploraHosts(string symbol) =>
        UsesBitcoreBackup(symbol)
            ? ExplorerHttp.HealthyFirst(EsploraUtxoExplorer.BasesFor("BTC"))
            : [ExplorerFor(symbol)];

    /// <summary>Bitcoin with no server of the user's: Bitcore is the last resort for fee, broadcast and the
    /// "did it arrive" check. (Dogecoin and Litecoin reach Bitcore through the BlockCypher path.)</summary>
    private static bool UsesBitcoreBackup(string symbol) =>
        symbol.Equals("BTC", StringComparison.OrdinalIgnoreCase) &&
        Umbrella.Wallet.Core.Safety.ChainEndpoints.OverrideFor("BTC") is null;

    /// <summary>BCH broadcasts + fee go through Haskoin (its own POST /transactions and a fixed fee).</summary>
    private static bool IsHaskoin(string symbol) => symbol.ToUpperInvariant() == "BCH";

    /// <summary>
    /// HD-aware quote: plans a spend over UTXOs already discovered across EVERY address the wallet
    /// controls (supplied by the caller's scan), fetching only the live fee rate. Change is planned
    /// for a fresh internal address, reserved later at broadcast time. Nothing is signed here.
    /// </summary>
    public async Task<(BtcSendQuote? Quote, UtxoSpendPlan? Plan, UtxoSpendRequest? Request, string? Error)>
        PrepareHdAsync(
            string symbol,
            IReadOnlyList<OwnedUtxo> utxos,
            string primaryFromAddress,
            string toAddress,
            decimal amount,
            string? devFeeAddress = null,
            decimal devFeeAmount = 0m,
            string? memo = null,
            FeeLevel feeLevel = FeeLevel.Standard,
            CancellationToken ct = default)
    {
        ChainId chain;
        string explorer;
        try
        {
            chain = ChainOf(symbol);
            explorer = ExplorerFor(symbol);
        }
        catch (NotSupportedException ex)
        {
            return (null, null, null, ex.Message);
        }

        if (amount <= 0) return (null, null, null, "Amount must be positive.");

        var feeRate = await FetchFeeRateAsync(symbol.ToUpperInvariant(), explorer, feeLevel, ct);
        var amountSat = (long)(amount * 100_000_000m);
        var devFeeSat = devFeeAmount > 0 ? (long)(devFeeAmount * 100_000_000m) : 0;

        var request = new UtxoSpendRequest(chain, toAddress, amountSat, feeRate, devFeeSat, devFeeAddress, memo);
        var (plan, error) = _spender.PlanSpend(chain, utxos, request);
        if (plan is null) return (null, null, null, error);

        var quote = new BtcSendQuote(
            symbol.ToUpperInvariant(), primaryFromAddress, toAddress, amount, plan.AmountSat,
            plan.FeeSat, plan.FeeSat / 100_000_000m, plan.Inputs.Count, explorer,
            plan.DevFeeSat > 0 ? devFeeAddress : null, plan.DevFeeSat,
            string.IsNullOrEmpty(memo) ? null : memo);

        return (quote, plan, request, null);
    }

    /// <summary>
    /// Signs the planned spend across all its input addresses and broadcasts it. If the plan has
    /// change, the next internal index is durably reserved BEFORE broadcast (throws on write failure)
    /// and the change is sent there — a fresh address, never a reused public one.
    /// </summary>
    public async Task<(bool Ok, string? TxId, string? Error, bool Unclear)> SignAndBroadcastHdAsync(
        string mnemonic,
        WalletDataKey key,
        AddressIndexStore store,
        string symbol,
        UtxoSpendPlan plan,
        UtxoSpendRequest request,
        CancellationToken ct = default)
    {
        try
        {
            // Before an address is reserved or anything is signed.
            if (plan.Chain == ChainId.Doge && await UnprovenCoinAsync(symbol, plan, ct) is { } unproven)
                return (false, null, unproven, false);

            var changeAddress = ReserveChangeAddress(mnemonic, key, store, symbol, plan);

            var (tx, error) = _spender.BuildSigned(mnemonic, plan, request, changeAddress);
            // Nothing has left this device yet, so a failure here is plainly a failure.
            if (tx is null) return (false, null, error, false);

            return await BroadcastAsync(symbol, tx, ct);
        }
        catch (Exception ex)
        {
            return (false, null, $"Send failed: {ex.Message}", false);
        }
    }

    public const string CoinUnread =
        "A coin could not be checked against the transaction that made it. Nothing was sent; try again.";

    public const string CoinMisstated =
        "The server gives a coin a value that the transaction which made it does not show. Nothing was sent.";

    /// <summary>
    /// Dogecoin's signature does not cover what a coin is worth: a server that understated one would have the
    /// difference go to the miner as fee. So each coin's own transaction is read, checked to be the one its id
    /// names, and asked what that output really holds. (Segregated Witness, Bitcoin Cash, Zcash and Decred
    /// sign or verify the value, so a false one there only makes a transaction the network refuses.)
    /// Null when every coin is what the plan says.
    /// </summary>
    private async Task<string?> UnprovenCoinAsync(string symbol, UtxoSpendPlan plan, CancellationToken ct)
    {
        foreach (var spent in plan.Inputs.GroupBy(i => i.TxId, StringComparer.OrdinalIgnoreCase))
        {
            // A transaction proven once is proven for good: its id is the hash of what it says. So a payment made of
            // many coins gets further on every try instead of starting over when the server stops answering.
            if (!_provenOutputs.TryGetValue(spent.Key, out var outputs))
            {
                RawTransaction source;
                try
                {
                    using var res = await ExplorerHttp.GetAsync(
                        Http, $"{ExplorerFor(symbol)}/txs/{Uri.EscapeDataString(spent.Key)}?includeHex=true", ct);
                    res.EnsureSuccessStatusCode();
                    using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                    source = RawTransaction.Parse(Convert.FromHexString(doc.RootElement.GetProperty("hex").GetString()!));
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    return CoinUnread;
                }

                if (!source.TxId.Equals(spent.Key, StringComparison.OrdinalIgnoreCase)) return CoinMisstated;
                _provenOutputs[spent.Key] = outputs = source.Outputs.Select(o => o.Value).ToArray();
            }

            if (spent.Any(i => i.Vout < 0 || i.Vout >= outputs.Length || outputs[i.Vout] != i.ValueSat))
                return CoinMisstated;
        }

        return null;
    }

    /// <summary>
    /// Change returns to the same branch the inputs came from, and its index is reserved on THAT
    /// branch's counter — a Taproot change address derived from the SegWit counter would be an address
    /// the scanner does not look for (roadmap P2.1). Reserved and persisted before anything is signed.
    /// </summary>
    private string? ReserveChangeAddress(
        string mnemonic, WalletDataKey key, AddressIndexStore store, string symbol, UtxoSpendPlan plan) =>
        ReserveChange(mnemonic, key, store, symbol, plan).Address;

    private (string? Address, UtxoDerivationPath? Path) ReserveChange(
        string mnemonic, WalletDataKey key, AddressIndexStore store, string symbol, UtxoSpendPlan plan)
    {
        if (!plan.NeedsChange) return (null, null);

        var branch = AddressIndexStore.BranchKey(symbol, plan.ChangeKind);
        var index = store.ReserveNextChangeIndex(key, branch);
        var account = _deriver.DeriveBitcoinLikeAt(mnemonic, plan.Chain, change: 1, index: index, kind: plan.ChangeKind);
        return (account.Address, account.Path);
    }

    /// <summary>
    /// The reviewed payment as an unsigned PSBT (roadmap H.1). The change index is reserved exactly as
    /// for a real send: whichever wallet ends up signing and broadcasting this, the change lands on an
    /// address this wallet's scan will find.
    /// </summary>
    public (PSBT? Psbt, string? Error) ExportUnsignedPsbt(
        string mnemonic, WalletDataKey key, AddressIndexStore store, string symbol,
        UtxoSpendPlan plan, UtxoSpendRequest request)
    {
        if (!symbol.Equals("BTC", StringComparison.OrdinalIgnoreCase))
            return (null, "PSBT export is for Bitcoin.");

        try
        {
            var (changeAddress, changePath) = ReserveChange(mnemonic, key, store, symbol, plan);
            return _spender.BuildUnsignedPsbt(mnemonic, plan, request, changeAddress, changePath);
        }
        catch (Exception ex)
        {
            return (null, $"Export failed: {ex.Message}");
        }
    }

    /// <summary>Broadcasts a transaction that was signed elsewhere in the app — a completed PSBT.</summary>
    public Task<(bool Ok, string? TxId, string? Error)> BroadcastSignedAsync(
        string symbol, Transaction tx, CancellationToken ct = default) => ThreeAsync(BroadcastAsync(symbol, tx, ct));

    private static async Task<(bool Ok, string? TxId, string? Error)> ThreeAsync(
        Task<(bool Ok, string? TxId, string? Error, bool Unclear)> task)
    {
        var (ok, txid, error, _) = await task;
        return (ok, txid, error);
    }

    /// <summary>
    /// True when a PayJoin can be attempted for this plan: Bitcoin, and every input of one script
    /// type. A payment that already mixes types cannot be made to look uniform by the receiver, and
    /// contacting the receiver at all would hand it the inputs for nothing.
    /// </summary>
    /// <summary>The upper bound on what a PayJoin receiver may take from the change, as shown on the
    /// review screen. The same number caps the offer actually sent.</summary>
    public static long PayjoinOfferCapSat(UtxoSpendPlan plan, UtxoSpendRequest request) =>
        plan.NeedsChange && plan.Inputs.Count > 0
            ? PayjoinPlanner.OfferCapSat(
                request.FeeRateSatPerVByte, HdUtxoSpender.InputVirtualSize(plan.Chain, plan.Inputs[0].Path.Kind))
            : 0;

    public static bool CanAttemptPayjoin(string symbol, UtxoSpendPlan plan, UtxoSpendRequest request) =>
        !HdUtxoSpender.IsSilent(request) &&   // tied to exactly these coins (BIP-352)
        symbol.Equals("BTC", StringComparison.OrdinalIgnoreCase) &&
        plan.Inputs.Count > 0 &&
        plan.Inputs.Select(i => i.Path.Kind).Distinct().Count() == 1;

    /// <summary>
    /// Sends a Bitcoin payment as a PayJoin (BIP-78, sender side), falling back to the reviewed payment.
    ///
    /// The receiver is sent the original — signed, complete, broadcastable — and may answer with a
    /// proposal that adds a coin of its own. That proposal is signed only if
    /// <see cref="PayjoinProposalChecker"/> accepts it, and broadcast only if every input verifies and
    /// the fee rate holds. On ANY failure along the way the original is broadcast instead: the receiver
    /// already has it and may broadcast it anyway, and it is exactly what the user reviewed.
    /// </summary>
    public async Task<PayjoinOutcome> SignAndBroadcastPayjoinAsync(
        string mnemonic,
        WalletDataKey key,
        AddressIndexStore store,
        string symbol,
        UtxoSpendPlan plan,
        UtxoSpendRequest request,
        Uri endpoint,
        CancellationToken ct = default)
    {
        PSBT? original;
        Transaction? originalTx;
        PayjoinParameters parameters;
        int inputVsize;

        try
        {
            if (!CanAttemptPayjoin(symbol, plan, request))
            {
                var (ok, txid, error, _) = await SignAndBroadcastHdAsync(mnemonic, key, store, symbol, plan, request, ct);
                return new PayjoinOutcome(ok, txid, error, false,
                    "PayJoin was not attempted: this payment spends more than one kind of address, or goes to a Silent Payment address.", 0, false);
            }

            var changeAddress = ReserveChangeAddress(mnemonic, key, store, symbol, plan);

            string? buildError;
            (original, originalTx, buildError) = _spender.BuildOriginalPsbt(mnemonic, plan, request, changeAddress);
            if (original is null || originalTx is null)
                return new PayjoinOutcome(false, null, buildError, false, null, 0, false);

            inputVsize = HdUtxoSpender.InputVirtualSize(plan.Chain, plan.Inputs[0].Path.Kind);
            var changeScript = changeAddress is null
                ? null
                : BitcoinAddress.Create(changeAddress, NBitcoin.Network.Main).ScriptPubKey;
            parameters = PayjoinPlanner.ParametersFor(
                originalTx, original.GetFee().Satoshi, changeScript, inputVsize, HdUtxoSpender.DustSatFor(plan.Chain),
                offerCapSat: PayjoinOfferCapSat(plan, request));
        }
        catch (Exception ex)
        {
            // Nothing has left the device yet: the original was never sent anywhere.
            return new PayjoinOutcome(false, null, $"Send failed: {ex.Message}", false, null, 0, false);
        }

        // From here on the original has been — or is about to be — handed to the receiver.
        string failure;
        try
        {
            var (proposal, requestError) = await PayjoinClient.RequestAsync(endpoint, original, parameters, ct);
            if (proposal is null)
            {
                failure = requestError ?? "The receiver did not answer.";
            }
            else
            {
                var paymentScript = BitcoinAddress.Create(request.ToAddress, NBitcoin.Network.Main).ScriptPubKey;
                var check = PayjoinProposalChecker.Check(original, proposal, paymentScript, parameters, inputVsize);

                if (!check.Ok)
                {
                    failure = check.Reason ?? "The receiver's proposal failed a check.";
                }
                else
                {
                    var (payjoinTx, fee, signError) = _spender.SignPayjoinProposal(mnemonic, plan, original, proposal);
                    var rateError = payjoinTx is null
                        ? null
                        : PayjoinProposalChecker.CheckFinalFeeRate(payjoinTx, fee, parameters.MinFeeRateSatPerVByte);

                    if (payjoinTx is null) failure = signError ?? "The PayJoin could not be signed.";
                    else if (rateError is not null) failure = rateError;
                    else
                    {
                        var (ok, txid, broadcastError, _) = await BroadcastAsync(symbol, payjoinTx, ct);
                        if (ok) return new PayjoinOutcome(true, txid, null, true, null, check.FeeContributionSat, true);
                        failure = $"The network refused the PayJoin transaction: {broadcastError}";
                    }
                }
            }
        }
        catch (Exception ex)
        {
            failure = ex is OperationCanceledException ? "The receiver did not answer in time." : ex.Message;
        }

        var (sent, originalTxId, originalError, _) = await BroadcastAsync(symbol, originalTx, CancellationToken.None);
        return new PayjoinOutcome(sent, originalTxId, originalError, false, failure, 0, OriginalLeftDevice: true);
    }

    /// <summary>Hands a signed transaction to the chain's explorer and returns its id.</summary>
    /// <summary>
    /// Sends the signed transaction and says honestly how that ended.
    ///
    /// The transaction id is fixed the moment it is signed, so it is known before anything is sent. An
    /// explorer answering "already in the mempool" (which it does with a 400) means the network HAS it;
    /// a refusal on consensus grounds means it never will. Anything else — a dead connection, a 502, a
    /// message nobody here has seen — is unclear, and then the explorer is asked about this exact id
    /// instead of the user being told it failed and offered a retry that could spend other coins.
    /// </summary>
    private async Task<(bool Ok, string? TxId, string? Error, bool Unclear)> BroadcastAsync(
        string symbol, Transaction tx, CancellationToken ct)
    {
        var txid = tx.GetHash().ToString();

        // Private broadcast first (roadmap P2.4): one random node of the network, over a circuit of its
        // own — then the explorers are asked whether the network carried it. Only through Tor or a
        // proxy: going direct, the node would learn the IP exactly as the explorer does.
        if (PrivateRelay && RelayNetwork(symbol) is { } network &&
            PublicHttp.ActiveProxy is { } proxy && Uri.TryCreate(proxy, UriKind.Absolute, out var proxyUri))
        {
            if (await PeerRelay.RelayThroughProxyAsync(network, tx, proxyUri, ct) &&
                await SettleAsync(symbol, txid, string.Empty, ct) is { Ok: true } seen)
            {
                Routes[txid] = BroadcastRoute.Peer;
                return seen;
            }
            // Not carried, or not seen yet: the explorer below gets the same signed bytes — one
            // transaction id either way, so sending it twice can never pay twice.
        }

        var result = await BroadcastToExplorerAsync(symbol, tx, txid, ct);
        if (result.Ok) Routes[txid] = BroadcastRoute.Explorer;
        return result;
    }

    /// <summary>
    /// Private broadcast (P2.4): on unless the user turned it off. It only ever runs with Tor or a proxy
    /// active; without one this switch changes nothing.
    /// </summary>
    public static bool PrivateRelay { get; set; } = true;

    /// <summary>How each transaction broadcast this session first left the device.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, BroadcastRoute> Routes = new();

    public static BroadcastRoute? RouteOf(string txid) => Routes.TryGetValue(txid, out var r) ? r : null;

    /// <summary>The networks a transaction can be relayed on: Bitcoin, Litecoin and Dogecoin.</summary>
    private static NBitcoin.Network? RelayNetwork(string symbol) => symbol.ToUpperInvariant() switch
    {
        "BTC" => NBitcoin.Network.Main,
        "LTC" => NBitcoin.Altcoins.Litecoin.Instance.Mainnet,
        "DOGE" => NBitcoin.Altcoins.Dogecoin.Instance.Mainnet,
        _ => null,
    };

    private async Task<(bool Ok, string? TxId, string? Error, bool Unclear)> BroadcastToExplorerAsync(
        string symbol, Transaction tx, string txid, CancellationToken ct)
    {
        var hex = tx.ToHex();
        bool httpOk;
        string body;
        int? status = null;
        // A server that may have taken the bytes without saying so: a later "no" is then not the last word.
        var silent = false;
        UtxoBroadcastAnswer Read() => UtxoBroadcast.Classify(httpOk, body, status, txid);

        try
        {
            if (IsHaskoin(symbol))
            {
                using var content = new StringContent(hex, Encoding.ASCII, "text/plain");
                using var res = await Http.PostAsync($"{ExplorerFor(symbol)}/transactions", content, ct);
                (httpOk, status) = (res.IsSuccessStatusCode, (int)res.StatusCode);
                body = (await res.Content.ReadAsStringAsync(ct)).Trim();
            }
            else if (IsBlockCypher(symbol))
            {
                var refused = false;
                try
                {
                    using var content = new StringContent($"{{\"tx\":\"{hex}\"}}", Encoding.UTF8, "application/json");
                    using var res = await Http.PostAsync($"{ExplorerFor(symbol)}/txs/push", content, ct);
                    (httpOk, status) = (res.IsSuccessStatusCode, (int)res.StatusCode);
                    body = (await res.Content.ReadAsStringAsync(ct)).Trim();
                    refused = (int)res.StatusCode == 429 || (int)res.StatusCode >= 500;
                    silent = (int)res.StatusCode >= 500;   // a 429 did not take it; a broken server may have
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    (httpOk, status, body, refused, silent) = (false, null, "", true, true);
                }

                // BlockCypher's free tier runs out ("Limits reached", 429) — the same signed bytes then go
                // through BitPay's Bitcore. Sending one transaction twice is harmless: it has one txid.
                if (refused && Umbrella.Wallet.Core.Safety.ChainEndpoints.OverrideFor(symbol) is null)
                {
                    using var content = new StringContent($"{{\"rawTx\":\"{hex}\"}}", Encoding.UTF8, "application/json");
                    using var res = await Http.PostAsync($"{BitcoreUtxoExplorer.BaseFor(symbol)}/tx/send", content, ct);
                    (httpOk, status) = (res.IsSuccessStatusCode, (int)res.StatusCode);
                    body = (await res.Content.ReadAsStringAsync(ct)).Trim();
                }
            }
            else
            {
                // Each Esplora in turn until one gives a clear answer - accepted, or a definite "no" that
                // every node would give. A server that hangs or says "not now" hands over to the next; the
                // signed bytes are the same everywhere, so there is only ever one transaction id.
                (httpOk, body) = (false, "");
                foreach (var host in EsploraHosts(symbol))
                {
                    try
                    {
                        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        deadline.CancelAfter(ExplorerHttp.AttemptDeadline + TimeSpan.FromSeconds(7));
                        using var content = new StringContent(hex, Encoding.UTF8, "text/plain");
                        using var res = await Http.PostAsync($"{host}/tx", content, deadline.Token);
                        (httpOk, status) = (res.IsSuccessStatusCode, (int)res.StatusCode);
                        body = (await res.Content.ReadAsStringAsync(ct)).Trim();
                        if (Read() != UtxoBroadcastAnswer.Unclear) break;
                        silent |= status is not (429 or 430);
                        ExplorerHttp.Bench(host);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch
                    {
                        (httpOk, status, body, silent) = (false, null, "", true);
                        ExplorerHttp.Bench(host);   // not answering: the next server
                    }
                }

                if (Read() == UtxoBroadcastAnswer.Unclear && UsesBitcoreBackup(symbol))
                {
                    using var content = new StringContent($"{{\"rawTx\":\"{hex}\"}}", Encoding.UTF8, "application/json");
                    using var res = await Http.PostAsync($"{BitcoreUtxoExplorer.BaseFor(symbol)}/tx/send", content, ct);
                    (httpOk, status) = (res.IsSuccessStatusCode, (int)res.StatusCode);
                    body = (await res.Content.ReadAsStringAsync(ct)).Trim();
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The request may have reached the explorer before the connection died.
            return await SettleAsync(symbol, txid, $"The network did not answer ({ex.Message}).", ct);
        }

        switch (Read())
        {
            case UtxoBroadcastAnswer.Accepted:
                return (true, txid, null, false);
            case UtxoBroadcastAnswer.Rejected when !silent:
                return (false, null, $"Explorer rejected the transaction: {body}", false);
            default:
                return await SettleAsync(symbol, txid, $"The explorer's answer was unclear: {body}", ct);
        }
    }

    /// <summary>Asks the explorer whether this exact transaction is there before calling it anything.</summary>
    private async Task<(bool Ok, string? TxId, string? Error, bool Unclear)> SettleAsync(
        string symbol, string txid, string why, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(attempt == 0 ? 2 : 5), _time, ct);
            try
            {
                if (UsesBitcoreBackup(symbol))
                {
                    // Bitcoin: any shipped server, or Bitcore, that knows the transaction settles it. Asked
                    // side by side: the broadcast only gets here after handing the transaction to each of
                    // them, so none learns anything new, and a dead network costs one wait, not five.
                    using var round = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    round.CancelAfter(ExplorerHttp.AttemptDeadline);
                    var asks = EsploraHosts(symbol).Append(BitcoreUtxoExplorer.BaseFor(symbol))
                        .Select(host => KnowsAsync($"{host}/tx/{txid}", txid, round.Token))
                        .ToList();
                    while (asks.Count > 0)
                    {
                        var answered = await Task.WhenAny(asks);
                        asks.Remove(answered);
                        if (await answered)
                        {
                            round.Cancel();
                            return (true, txid, null, false);
                        }
                    }
                    ct.ThrowIfCancellationRequested();
                    continue;
                }

                var url = IsBlockCypher(symbol) ? $"{ExplorerFor(symbol)}/txs/{txid}" : $"{ExplorerFor(symbol)}/tx/{txid}";
                if (IsHaskoin(symbol)) url = $"{ExplorerFor(symbol)}/transaction/{txid}";
                if (await KnowsAsync(url, txid, ct)) return (true, txid, null, false);
                // BlockCypher out of requests is not "not there": ask Bitcore too.
                if (IsBlockCypher(symbol) && Umbrella.Wallet.Core.Safety.ChainEndpoints.OverrideFor(symbol) is null &&
                    await KnowsAsync($"{BitcoreUtxoExplorer.BaseFor(symbol)}/tx/{txid}", txid, ct))
                    return (true, txid, null, false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // keep asking
            }
        }

        return (false, txid,
            $"{why} The transaction {txid} may already be in the mempool — check it on an explorer before " +
            "sending again, because a second send would spend different coins and pay twice.",
            true);
    }

    /// <summary>Whether a server answers this transaction's URL with the transaction itself; anything else is
    /// "not known here".</summary>
    private async Task<bool> KnowsAsync(string url, string txid, CancellationToken ct)
    {
        try
        {
            using var res = await Http.GetAsync(url, ct);
            return res.IsSuccessStatusCode && UtxoBroadcast.IsTransaction(await res.Content.ReadAsStringAsync(ct), txid);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Economical sat/vB for the chosen <paramref name="level"/>. The network gives one "standard"
    /// estimate (Esplora's 6-block ~1h target, BlockCypher's medium rate, or a safe fixed rate for BCH);
    /// <see cref="FeeLevels.Adjust"/> scales it to Economy/Priority within the SAME safe band that clamps
    /// the standard rate for that chain, so no level can drop below the relay floor (which would strand
    /// the tx) or overpay past the cap. Standard is exactly the rate the wallet used before this selector.
    /// </summary>
    /// <summary>The sat/vB a payment on <paramref name="symbol"/> would pay at <paramref name="level"/> —
    /// the rate a send uses, for a payment made elsewhere (a watch-only wallet's PSBT, roadmap H.5).</summary>
    public static Task<double> FeeRateAsync(string symbol, FeeLevel level, CancellationToken ct) =>
        FetchFeeRateAsync(symbol.ToUpperInvariant(), ExplorerFor(symbol), level, ct);

    private static async Task<double> FetchFeeRateAsync(string symbol, string explorer, FeeLevel level, CancellationToken ct)
    {
        // Bitcoin Cash blocks are rarely full, so a low fixed rate confirms reliably and cheaply — no fee
        // API needed. 2 sat/vB sits safely above the 1 sat/byte relay minimum. A too-low fee only ever
        // gets a tx stuck (recoverable), never lost.
        if (IsHaskoin(symbol)) return FeeLevels.Adjust(2.0, level, 1.0, 20.0);

        if (IsBlockCypher(symbol) && symbol.Equals("LTC", StringComparison.OrdinalIgnoreCase))
        {
            // Litecoin through BlockCypher: fee-per-kB in litoshi, so /1000 is litoshi/vB. The same band and
            // default as the Esplora path (1 litoshi/vB is the network's relay floor).
            double ltc = 2.0;
            try
            {
                using var res = await Shared.GetAsync(explorer, ct);
                if (res.IsSuccessStatusCode)
                {
                    using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                    if (doc.RootElement.TryGetProperty("medium_fee_per_kb", out var f))
                        ltc = Math.Clamp(f.GetDouble() / 1000.0, 1.0, 200.0);
                }
            }
            catch
            {
                // fall through to the safe default
            }
            return FeeLevels.Adjust(ltc, level, 1.0, 200.0);
        }

        if (IsBlockCypher(symbol))
        {
            // BlockCypher returns fee-per-kB in satoshi. Convert to sat/vB and clamp to a safe Dogecoin
            // band: ~0.01 DOGE/kB (1000 sat/vB) is the floor today's nodes reliably accept; cap at
            // ~0.1 DOGE/kB so a spiky estimate can't overpay wildly. A too-low fee only gets the tx
            // stuck (recoverable), never lost. Levels scale within that same band.
            double doge = 1000.0; // 0.01 DOGE/kB default
            try
            {
                using var res = await Shared.GetAsync(explorer, ct);
                if (res.IsSuccessStatusCode)
                {
                    using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                    if (doc.RootElement.TryGetProperty("medium_fee_per_kb", out var f))
                        doge = Math.Clamp(f.GetDouble() / 1000.0, 1000.0, 10000.0);
                }
            }
            catch
            {
                // fall through to the safe default
            }
            return FeeLevels.Adjust(doge, level, 1000.0, 10000.0);
        }

        double standard = 2.0; // safe Esplora default
        try
        {
            var found = false;
            foreach (var host in EsploraHosts(symbol))
            {
                try
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    deadline.CancelAfter(ExplorerHttp.AttemptDeadline);
                    using var res = await Shared.GetAsync($"{host}/fee-estimates", deadline.Token);
                    if (!res.IsSuccessStatusCode) continue;
                    using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                    foreach (var target in new[] { "6", "10", "12", "3" })
                    {
                        if (doc.RootElement.TryGetProperty(target, out var rate))
                        {
                            standard = Math.Clamp(rate.GetDouble(), 1.0, 200.0);
                            found = true;
                            break;
                        }
                    }
                    if (found) break;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { /* the next server */ }
            }

            // Bitcore's estimate (BTC per kB for a 6-block target) when no Esplora answered.
            if (!found && UsesBitcoreBackup(symbol))
            {
                using var res = await Shared.GetAsync($"{BitcoreUtxoExplorer.BaseFor(symbol)}/fee/6", ct);
                if (res.IsSuccessStatusCode)
                {
                    using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                    if (doc.RootElement.TryGetProperty("feerate", out var perKb) && perKb.GetDouble() > 0)
                        standard = Math.Clamp(perKb.GetDouble() * 100_000.0, 1.0, 200.0);   // BTC/kB -> sat/vB
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // fall through to the default
        }

        return FeeLevels.Adjust(standard, level, 1.0, 200.0);
    }
}

/// <summary>How a transaction first left the device (roadmap P2.4).</summary>
public enum BroadcastRoute
{
    /// <summary>Handed to one random node of the network over a Tor circuit of its own.</summary>
    Peer,

    /// <summary>Posted to an explorer.</summary>
    Explorer,
}
