using Umbrella.Wallet.Core.Utxo;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// What an explorer's answer to a broadcast means.
///
/// The case that matters most reads like a failure: Esplora and the others return "already in the
/// mempool" with a 400. Calling that a failure is how a wallet pays twice — the user presses Retry,
/// the coins behind the first transaction now look spent, a different set is chosen, and both
/// transactions confirm. The messages below are the ones bitcoind and the explorers actually send.
/// </summary>
public sealed class UtxoBroadcastTests
{
    private const string Id = "3462440762722d8ea8e4e6597ded7178f95a09e9c445f30f25a0ed23b8f5afbd";

    [Theory]
    [InlineData(true, Id)]                                                         // Esplora: the id as text
    [InlineData(true, "{\"txid\":\"" + Id + "\"}")]                                  // Haskoin, Bitcore, dcrdata
    [InlineData(true, "{\"tx\":{\"hash\":\"" + Id + "\",\"inputs\":[]}}")]              // BlockCypher
    [InlineData(false, "sendrawtransaction RPC error -27: txn-already-in-mempool")]
    [InlineData(false, "sendrawtransaction RPC error: {\"code\":-27,\"message\":\"in chain\"}")]
    [InlineData(false, "Transaction outputs already in utxo set")]
    [InlineData(false, "{\"error\":\"Error validating transaction: Transaction with hash " + Id + " already exists.\"}")]
    [InlineData(false, "Transaction already in block chain")]
    [InlineData(false, "txn-already-known")]
    public void A_transaction_the_network_already_has_counts_as_sent(bool httpOk, string body) =>
        Assert.Equal(UtxoBroadcastAnswer.Accepted, UtxoBroadcast.Classify(httpOk, body, txId: Id));

    [Theory]
    // A 200 that does not name this transaction: a challenge page, another id, an empty answer.
    [InlineData(200, "<html><title>Just a moment...</title></html>")]
    [InlineData(200, "<!DOCTYPE html> " + Id)]
    [InlineData(200, "{\"txid\":\"ab\"}")]
    [InlineData(200, "OK")]
    [InlineData(200, "")]
    // It names the transaction, and also says something is wrong with it.
    [InlineData(200, "{\"error\":\"not relayed\",\"txid\":\"" + Id + "\"}")]
    // Digits of a date are not bitcoind's -27, and other things "already exist" too.
    [InlineData(400, "Service unavailable since 2026-12-27")]
    [InlineData(400, "A wallet with that name already exists")]
    // Limits and broken servers say nothing about the transaction, whatever words they use. The first
    // is the shape of Blockchair's 430, whose envelope carries its API "version".
    [InlineData(430, "{\"data\":null,\"context\":{\"code\":430,\"error\":\"blacklisted\",\"api\":{\"version\":\"2.0.95\"}}}")]
    [InlineData(429, "min relay fee not met")]
    [InlineData(503, "Service version 3 is down for maintenance")]
    [InlineData(500, "bad-txns-inputs-missingorspent")]
    public void An_answer_that_is_not_about_this_transaction_is_unclear(int status, string body) =>
        Assert.Equal(UtxoBroadcastAnswer.Unclear, UtxoBroadcast.Classify(status == 200, body, status, Id));

    [Fact]
    public void A_success_cannot_be_recognised_without_knowing_what_was_sent() =>
        Assert.Equal(UtxoBroadcastAnswer.Unclear, UtxoBroadcast.Classify(true, Id));

    [Theory]
    [InlineData("{\"txid\":\"" + Id + "\"}", true)]
    [InlineData("{\"hash\":\"" + Id + "\",\"confirmations\":0}", true)]
    [InlineData("{\"txid\":\"ab\"}", false)]
    [InlineData("<html>" + Id + "</html>", false)]
    [InlineData("{\"error\":\"Transaction " + Id + " not found\"}", false)]
    [InlineData("", false)]
    public void A_lookup_finds_the_transaction_only_in_its_own_record(string body, bool found) =>
        Assert.Equal(found, UtxoBroadcast.IsTransaction(body, Id));

    [Theory]
    [InlineData("sendrawtransaction RPC error: bad-txns-inputs-missingorspent")]
    [InlineData("min relay fee not met, 110 < 141")]
    [InlineData("dust")]
    [InlineData("non-mandatory-script-verify-flag (Signature must be zero for failed CHECK(MULTI)SIG operation)")]
    [InlineData("too-long-mempool-chain, too many descendants")]
    [InlineData("sendrawtransaction RPC error: {\"code\":-26,\"message\":\"version\"}")]
    public void A_refusal_on_consensus_or_policy_grounds_means_nothing_was_sent(string body) =>
        Assert.Equal(UtxoBroadcastAnswer.Rejected, UtxoBroadcast.Classify(httpSuccess: false, body));

    [Theory]
    [InlineData("")]                                   // a dead connection: no answer at all
    [InlineData("502 Bad Gateway")]
    [InlineData("Service Temporarily Unavailable")]
    [InlineData("txn-mempool-conflict")]               // something is spending these coins — possibly us
    [InlineData("some explorer wording nobody has seen")]
    public void Anything_else_is_unclear_and_must_not_be_offered_as_a_retry(string body) =>
        Assert.Equal(UtxoBroadcastAnswer.Unclear, UtxoBroadcast.Classify(httpSuccess: false, body));

    [Fact]
    public void An_answerless_failure_is_unclear_rather_than_rejected()
    {
        // The difference is the whole point: "rejected" invites a retry, "unclear" must not.
        Assert.Equal(UtxoBroadcastAnswer.Unclear, UtxoBroadcast.Classify(httpSuccess: false, null));
        Assert.NotEqual(UtxoBroadcastAnswer.Rejected, UtxoBroadcast.Classify(httpSuccess: false, null));
    }
}
