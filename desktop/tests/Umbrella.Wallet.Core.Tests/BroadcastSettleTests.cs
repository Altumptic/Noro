using System.Text.Json;
using NBitcoin;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Core.Utxo;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// What a sender tells the user after handing a signed transaction over, with scripted servers. "Sent" needs
/// the answer to name the transaction; "refused" needs a node's own words, and is not believed on its own
/// when an earlier server went silent holding the same bytes — the network is asked first.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class BroadcastSettleTests : IDisposable
{
    private const string Phrase =
        "abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon about";

    /// <summary>The suite points every chain at a closed port; these tests need the shipped server lists,
    /// which the scripted handler then answers for. Nothing reaches a network either way.</summary>
    private static readonly string[] Shipped = ["BTC", "LTC", "DCR"];

    private readonly Dictionary<string, string?> _before = new();

    public BroadcastSettleTests()
    {
        foreach (var symbol in Shipped)
        {
            _before[symbol] = ChainEndpoints.OverrideFor(symbol);
            ChainEndpoints.SetOverride(symbol, null);
        }

        ExplorerHttp.ForgetBenches();
    }

    public void Dispose()
    {
        foreach (var (symbol, url) in _before) ChainEndpoints.SetOverride(symbol, url);
        ExplorerHttp.ForgetBenches();
    }

    private static InstantTime Clock() => new(DateTimeOffset.UnixEpoch);

    private static HttpResponseMessage Silent() => throw new HttpRequestException("timed out");

    private static int Posts(ScriptedNetwork network) => network.Asked.Count(a => a.Body.Length > 0);

    private static int Lookups(ScriptedNetwork network) => network.Asked.Count(a => a.Body.Length == 0);

    // --- Bitcoin family --------------------------------------------------------------------------------

    /// <summary>Something to hand over: nothing about a broadcast depends on the signatures in it.</summary>
    private static Transaction Spend()
    {
        var tx = NBitcoin.Network.Main.CreateTransaction();
        tx.Inputs.Add(new OutPoint(uint256.Parse(new string('a', 64)), 0));
        tx.Outputs.Add(Money.Satoshis(10_000), new Key().PubKey.GetScriptPubKey(ScriptPubKeyType.Segwit));
        return tx;
    }

    private static async Task<(bool Ok, string? Error, ScriptedNetwork Network, string TxId)> Bitcoin(
        string symbol, Func<int, HttpResponseMessage> push, Func<string, HttpResponseMessage> lookup)
    {
        var tx = Spend();
        var txid = tx.GetHash().ToString();
        var pushes = 0;
        var network = new ScriptedNetwork((request, _) =>
            request.Method == HttpMethod.Get ? lookup(txid) : push(Interlocked.Increment(ref pushes)));
        var sender = new BitcoinTransactionSender(new HdAddressDeriver(), network.Client(), Clock());

        var (ok, _, error) = await sender.BroadcastSignedAsync(symbol, tx);
        return (ok, error, network, txid);
    }

    private static HttpResponseMessage NotFound(string txid) => ScriptedNetwork.Json("Transaction not found", 404);

    private const string Refusal = "sendrawtransaction RPC error: min relay fee not met";

    [Fact]
    public async Task A_bitcoin_refusal_from_the_first_server_asked_is_believed()
    {
        var (ok, error, network, _) = await Bitcoin("BTC", _ => ScriptedNetwork.Json(Refusal, 400), NotFound);

        Assert.False(ok);
        Assert.Contains("rejected", error);
        Assert.Equal(1, Posts(network));
        Assert.Equal(0, Lookups(network));
    }

    [Fact]
    public async Task A_bitcoin_refusal_after_a_silent_server_is_looked_up_and_left_unclear()
    {
        var (ok, error, network, txid) = await Bitcoin(
            "BTC", n => n == 1 ? Silent() : ScriptedNetwork.Json(Refusal, 400), NotFound);

        Assert.False(ok);
        Assert.DoesNotContain("rejected", error);
        Assert.Contains($"{txid} may already be in the mempool", error);
        Assert.Equal(2, Posts(network));
        Assert.True(Lookups(network) > 0);
    }

    [Theory]
    [InlineData(503, false)]   // BlockCypher broke: it may hold the transaction
    [InlineData(429, true)]    // out of requests: it never took it, so Bitcore's "no" stands
    public async Task A_litecoin_refusal_counts_only_when_the_first_server_cannot_have_it(int first, bool refused)
    {
        var (ok, error, _, _) = await Bitcoin(
            "LTC",
            n => n == 1 ? ScriptedNetwork.Json("{\"error\":\"Limits reached\"}", first) : ScriptedNetwork.Json(Refusal, 400),
            NotFound);

        Assert.False(ok);
        Assert.Equal(refused, error!.Contains("rejected"));
        Assert.Equal(!refused, error.Contains("may already be in the mempool"));
    }

    [Fact]
    public async Task A_web_page_with_status_200_is_not_a_sent_bitcoin_payment()
    {
        var (ok, error, _, _) = await Bitcoin(
            "BTC", _ => ScriptedNetwork.Html("<html>Checking your browser</html>"), NotFound);

        Assert.False(ok);
        Assert.Contains("may already be in the mempool", error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_lost_bitcoin_answer_is_settled_only_by_the_transaction_itself(bool own)
    {
        var (ok, _, _, _) = await Bitcoin(
            "BTC",
            _ => Silent(),
            txid => own
                ? ScriptedNetwork.Json($$"""{"txid":"{{txid}}"}""")
                : ScriptedNetwork.Html($"<html>no such page /tx/{txid}</html>"));

        Assert.Equal(own, ok);
    }

    // --- Decred ----------------------------------------------------------------------------------------

    private static async Task<(DcrSendResult Result, ScriptedNetwork Network)> Decred(
        Func<int, HttpResponseMessage> push, Func<string, HttpResponseMessage> lookup)
    {
        using var key = new HdAddressDeriver().DeriveDecredKey(Phrase);
        var from = DecredAddress.FromPublicKey(key.PubKey.ToBytes());
        const string to = "DsRTa49EFdRBukVF6oMRLcFaNKYo49SCnAi";
        var quote = new DcrSendQuote(from, to, 0.0025m, 250_000, 7_800, 0.000078m, ChangeAtoms: 0,
            [new DecredUtxo(new string('a', 64), 0, 257_800, 1_000_000, 3, 0)],
            DecredTransactions.ScriptFor(from)!, DecredTransactions.ScriptFor(to)!, ChangeSweptToFee: true);

        var pushes = 0;
        var network = new ScriptedNetwork((request, _) => request.Method == HttpMethod.Get
            ? lookup(request.RequestUri!.Segments[^1])
            : push(Interlocked.Increment(ref pushes)));

        return (await new DecredTransactionSender(network.Client(), Clock()).SignAndBroadcastAsync(quote, key), network);
    }

    private const string DcrRefusal = "rejected transaction: failed to validate input 0";

    [Fact]
    public async Task A_decred_refusal_from_the_first_server_is_believed()
    {
        var (result, network) = await Decred(_ => ScriptedNetwork.Json(DcrRefusal, 400), NotFound);

        Assert.False(result.Ok);
        Assert.False(result.Unclear);
        Assert.Equal(0, Lookups(network));
    }

    [Fact]
    public async Task A_decred_refusal_after_a_silent_server_is_unclear()
    {
        var (result, network) = await Decred(
            n => n == 1 ? Silent() : ScriptedNetwork.Json(DcrRefusal, 400), NotFound);

        Assert.False(result.Ok);
        Assert.True(result.Unclear);
        Assert.NotNull(result.TxId);
        Assert.Equal(2, Posts(network));
        Assert.True(Lookups(network) > 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_decred_web_page_is_neither_an_acceptance_nor_a_finding(bool inTheEnd)
    {
        var (result, _) = await Decred(
            _ => ScriptedNetwork.Html("<html>Just a moment...</html>"),
            txid => inTheEnd
                ? ScriptedNetwork.Json($$"""{"txid":"{{txid}}"}""")
                : ScriptedNetwork.Html("<html>Just a moment...</html>"));

        Assert.Equal(inTheEnd, result.Ok);
        Assert.Equal(!inTheEnd, result.Unclear);
    }

    [Theory]
    [InlineData("<html>Just a moment...</html>")]
    [InlineData("{\"error\":\"maintenance\"}")]   // JSON, but not a list of coins
    public async Task A_decred_read_that_is_not_an_answer_goes_to_the_next_server(string first)
    {
        using var key = new HdAddressDeriver().DeriveDecredKey(Phrase);
        var from = DecredAddress.FromPublicKey(key.PubKey.ToBytes());
        var network = new ScriptedNetwork((request, _) => request.RequestUri!.Host == "dcrdata.decred.org"
            ? ScriptedNetwork.Html(first)
            : ScriptedNetwork.Json("[]"));

        var (quote, error) = await new DecredTransactionSender(network.Client(), Clock())
            .PrepareAsync(from, "DsRTa49EFdRBukVF6oMRLcFaNKYo49SCnAi", 0.001m);

        // The second server said there are no coins, which is an answer about the address.
        Assert.Null(quote);
        Assert.DoesNotContain("could not be read", error);
        Assert.Equal(2, network.Asked.Count);
    }

    // --- Ethereum and its side networks ------------------------------------------------------------------

    private static async Task<(EthSendResult Result, ScriptedNetwork Network)> Evm(
        Func<HttpResponseMessage> first, Func<HttpResponseMessage> second, Func<string, string>? lookup = null)
    {
        var network = new ScriptedNetwork((request, body) =>
        {
            using var sent = JsonDocument.Parse(body);
            var method = sent.RootElement.GetProperty("method").GetString();
            if (method == "eth_getTransactionByHash")
                return ScriptedNetwork.Json(lookup?.Invoke(sent.RootElement.GetProperty("params")[0].GetString()!) ?? """{"result":null}""");
            return request.RequestUri!.Host == "a.invalid" ? first() : second();
        });
        var quote = new EthSendQuote(
            "0x0000000000000000000000000000000000000001", "0x0000000000000000000000000000000000000002",
            0.1m, 100_000_000_000_000_000, 0, 1_000_000_000, 0.000021m, "https://a.invalid",
            Rpcs: ["https://a.invalid", "https://b.invalid"]);

        var result = await new EthTransactionSender(network.Client(), Clock())
            .SignAndBroadcastAsync(quote, Enumerable.Repeat((byte)1, 32).ToArray());
        return (result, network);
    }

    private static HttpResponseMessage Error(string message, int status = 200) =>
        ScriptedNetwork.Json($$"""{"error":{"code":-32000,"message":"{{message}}"} }""", status);

    [Theory]
    [InlineData(502, "bad gateway")]
    [InlineData(200, "something this wallet has not seen")]
    public async Task An_evm_refusal_after_an_unclear_node_is_unclear(int status, string words)
    {
        var (result, network) = await Evm(() => Error(words, status), () => Error("insufficient funds for gas"));

        Assert.False(result.Ok);
        Assert.True(result.Unclear);
        Assert.Contains(network.Asked, a => a.Body.Contains("eth_getTransactionByHash"));
    }

    [Theory]
    [InlineData(200)]   // the first node says so itself
    [InlineData(429)]   // the first node was too busy to take it
    public async Task An_evm_refusal_is_believed_when_no_node_can_have_it(int status)
    {
        var (result, network) = await Evm(
            () => Error(status == 200 ? "insufficient funds for gas" : "rate limited", status),
            () => Error("insufficient funds for gas"));

        Assert.False(result.Ok);
        Assert.False(result.Unclear);
        Assert.DoesNotContain(network.Asked, a => a.Body.Contains("eth_getTransactionByHash"));
    }

    [Theory]
    [InlineData("{\"result\":{\"hash\":\"HASH\"}}", true)]
    [InlineData("{\"result\":{}}", false)]                                    // an object, but not a transaction
    [InlineData("{\"result\":{\"hash\":\"0x0000000000000000000000000000000000000000000000000000000000000000\"}}", false)]
    public async Task An_evm_lookup_counts_only_when_it_returns_this_transaction(string answer, bool found)
    {
        var (result, _) = await Evm(
            () => Error("bad gateway", 502), () => Error("bad gateway", 502), hash => answer.Replace("HASH", hash));

        Assert.Equal(found, result.Ok);
        Assert.Equal(!found, result.Unclear);
    }

    // --- Cardano -----------------------------------------------------------------------------------------

    private const string AdaId = "3462440762722d8ea8e4e6597ded7178f95a09e9c445f30f25a0ed23b8f5afbd";

    [Theory]
    [InlineData(202, "\"" + AdaId + "\"", UtxoBroadcastAnswer.Accepted)]
    [InlineData(200, "<html>Just a moment...</html>", UtxoBroadcastAnswer.Unclear)]
    [InlineData(200, "\"ab\"", UtxoBroadcastAnswer.Unclear)]
    [InlineData(400, "ConwayUtxowFailure (UtxoFailure (BadInputsUTxO ..))", UtxoBroadcastAnswer.Rejected)]
    [InlineData(503, "BadInputsUTxO", UtxoBroadcastAnswer.Unclear)]
    [InlineData(429, "Too many requests", UtxoBroadcastAnswer.Unclear)]
    public void Cardano_takes_a_transaction_only_by_naming_it(int status, string body, UtxoBroadcastAnswer expected) =>
        Assert.Equal(expected, CardanoTransactionSender.ReadSubmit(status, body, AdaId));

    [Theory]
    [InlineData("[{\"tx_hash\":\"" + AdaId + "\",\"block_height\":1}]", true)]
    [InlineData("[]", false)]
    [InlineData("[{\"tx_hash\":\"ab\"}]", false)]
    [InlineData("[{\"message\":\"try later\"}]", false)]
    [InlineData("<html>Just a moment...</html>", false)]
    public void A_cardano_lookup_counts_only_when_it_lists_this_transaction(string body, bool found) =>
        Assert.Equal(found, CardanoTransactionSender.IsListed(body, AdaId));
}
