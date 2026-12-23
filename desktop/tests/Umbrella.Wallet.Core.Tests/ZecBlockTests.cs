using System.Net;
using System.Text;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// ZecBlock as the source behind Blockchair (and 3xpl) for transparent Zcash. The answers are the ones
/// api.zecblock.com gave on 2026-12-23, trimmed.
///
/// What matters most is what is NOT an answer: an error, a short list or a server's vague "failed" must
/// stay "unknown", never become an empty wallet or a refused payment.
/// </summary>
public sealed class ZecBlockTests
{
    private const string Address = "t1VpYecBW4UudbGcy4ufh61eWxQCoFaUrPs";
    private const string MinerAddress = "t1MKn34KBa8Xh4g8qU8psibBXvURafphVn7";
    private const string EmptiedAddress = "t1XVXWCvpMgBvUaed4XDqWtgQgJSu1Ghz7F";
    private const string TxId = "a325f22652ec80c8b25dfe2e7a6e7f1733c8f962f1527db8a3d3beb90d9c8324";
    private const string Cursor = "eyJ2IjoyLCJhIjoiUlVOcnU5TS1RNk5nMFAtcCIsInQiOiJiMTJiNWVkZDRlNDlmOTc1YzBjNWUzYmY3Mjg4NDE3MTIyYzNlOTYyM2JmNDkwMTM4ZDVlZGQ5M2NmNDZjNWY5IiwibyI6MH0";

    private const string FirstPage = """
        {"data":{"address":"t1VpYecBW4UudbGcy4ufh61eWxQCoFaUrPs","basis":"confirmed","snapshotHeight":3706040,"snapshotHash":"0000000000d7bb8894393a2e2f647897206ddef92301560a083af1f21fde2657","totalCount":4,"totalValueZat":"413664","utxos":[{"txid":"a325f22652ec80c8b25dfe2e7a6e7f1733c8f962f1527db8a3d3beb90d9c8324","vout":1,"valueZat":"110000","height":469893,"confirmations":3236148,"coinbase":false,"scriptPubKey":"76a914830d757ba80713c3091016c034d04038fe5fa00d88ac","scriptPubKeySource":"derived"},{"txid":"b12b5edd4e49f975c0c5e3bf7288417122c3e9623bf490138d5edd93cf46c5f9","vout":0,"valueZat":"14794","height":509685,"confirmations":3196356,"coinbase":false,"scriptPubKey":"76a914830d757ba80713c3091016c034d04038fe5fa00d88ac","scriptPubKeySource":"derived"}],"pagination":{"limit":2,"hasNext":true,"nextCursor":"eyJ2IjoyLCJhIjoiUlVOcnU5TS1RNk5nMFAtcCIsInQiOiJiMTJiNWVkZDRlNDlmOTc1YzBjNWUzYmY3Mjg4NDE3MTIyYzNlOTYyM2JmNDkwMTM4ZDVlZGQ5M2NmNDZjNWY5IiwibyI6MH0"}}}
        """;

    private const string LastPage = """
        {"data":{"address":"t1VpYecBW4UudbGcy4ufh61eWxQCoFaUrPs","basis":"confirmed","snapshotHeight":3706040,"snapshotHash":"0000000000d7bb8894393a2e2f647897206ddef92301560a083af1f21fde2657","totalCount":4,"totalValueZat":"413664","utxos":[{"txid":"bfb9e82df616c53c3eec58ba6cb7f33c70931ba21e6b50753959399e0d7e77a3","vout":0,"valueZat":"178870","height":3178392,"confirmations":527649,"coinbase":false,"scriptPubKey":"76a914830d757ba80713c3091016c034d04038fe5fa00d88ac","scriptPubKeySource":"derived"},{"txid":"cbeecf86763141df8dde37b74c9751416a4ec3c269296cb89c8dc1c4979e9f29","vout":1,"valueZat":"110000","height":469891,"confirmations":3236150,"coinbase":false,"scriptPubKey":"76a914830d757ba80713c3091016c034d04038fe5fa00d88ac","scriptPubKeySource":"derived"}],"pagination":{"limit":2,"hasNext":false,"nextCursor":null}}}
        """;

    /// <summary>Two of a mining payout address's coins, one of them a coinbase; the totals are restated for the two.</summary>
    private const string WithCoinbase = """
        {"data":{"address":"t1MKn34KBa8Xh4g8qU8psibBXvURafphVn7","basis":"confirmed","snapshotHeight":3706040,"snapshotHash":"0000000000d7bb8894393a2e2f647897206ddef92301560a083af1f21fde2657","totalCount":2,"totalValueZat":"41837187","utxos":[{"txid":"1068d6f20c1081d48fbe4ad4e527779936ad55ba9ee21388c8f7db4b672b985d","vout":0,"valueZat":"170519","height":3523035,"confirmations":183006,"coinbase":false,"scriptPubKey":"76a91425db9091e9786867e536f70089a5102523ab1d6a88ac","scriptPubKeySource":"stored"},{"txid":"1a0ea5f8153f16c9609f7515644a745d18c3a34e86384058a6559854dfaf6bcc","vout":0,"valueZat":"41666668","height":3706030,"confirmations":11,"coinbase":true,"scriptPubKey":"76a91425db9091e9786867e536f70089a5102523ab1d6a88ac","scriptPubKeySource":"stored"}],"pagination":{"limit":1000,"hasNext":false,"nextCursor":null}}}
        """;

    private const string NoCoins = """
        {"data":{"address":"t1XVXWCvpMgBvUaed4XDqWtgQgJSu1Ghz7F","basis":"confirmed","snapshotHeight":3706040,"snapshotHash":"0000000000d7bb8894393a2e2f647897206ddef92301560a083af1f21fde2657","totalCount":0,"totalValueZat":"0","utxos":[],"pagination":{"limit":100,"hasNext":false,"nextCursor":null}}}
        """;

    private const string AddressAnswer = """
        {"data":{"address":"t1XVXWCvpMgBvUaed4XDqWtgQgJSu1Ghz7F","balance":"0","balanceZat":"0","totalReceived":"237107","totalReceivedZat":"237107","totalSent":"237107","totalSentZat":"237107","txCount":22,"firstSeen":"1537192063","lastSeen":"1797940745","transactions":[{"txid":"5dfedc7ed7f99be4ba8a41a769d2a615730da53dcdf7d3106c1159a3012acd87","blockHeight":3703515,"blockTime":"1797940745","size":206,"txIndex":4,"hasSapling":false,"hasOrchard":false,"hasIronwood":false,"hasBonsai":false,"inputValue":4504,"outputValue":0,"netChange":-4504,"counterparty":"t1bVSofRZWzFGe1aFvmwBRELAcxL8CWWzjQ","senderCount":0,"recipientCount":1},{"txid":"de20e3b2a375461919af3cd39432509e5efa196cf0a76758e9fa907429642744","blockHeight":3694928,"blockTime":"1797726096","size":9199,"txIndex":2,"hasSapling":false,"hasOrchard":true,"hasIronwood":false,"hasBonsai":false,"inputValue":0,"outputValue":4504,"netChange":4504,"counterparty":null,"senderCount":0,"recipientCount":0}],"pagination":{"page":1,"limit":2,"total":22,"hasNext":true}}}
        """;

    private const string Failed = """
        {"type":"https://zecblock.com/docs#error-validation-error","title":"Validation Error","status":400,"detail":"Failed to broadcast transaction","instance":"/v1/transactions/broadcast"}
        """;

    // ---- coins ------------------------------------------------------------------------------------

    [Fact]
    public async Task Every_page_of_coins_is_read_with_the_tip()
    {
        var asked = new List<string>();
        var answer = await ZecBlock.GetUtxosAsync((url, _) =>
        {
            asked.Add(url);
            return Task.FromResult<string?>(asked.Count == 1 ? FirstPage : LastPage);
        }, Address, CancellationToken.None);

        Assert.NotNull(answer);
        Assert.Equal(4, answer.Value.Utxos.Count);
        Assert.Equal(413_664UL, answer.Value.Utxos.Aggregate(0UL, (sum, u) => sum + u.Zatoshi));
        Assert.Equal(new ZcashUtxo(TxId, 1, 110_000, 469_893), answer.Value.Utxos[0]);
        Assert.Equal(3706040, answer.Value.TipHeight);
        Assert.Equal(2, asked.Count);
        Assert.DoesNotContain("cursor", asked[0]);
        Assert.EndsWith("&cursor=" + Cursor, asked[1]);
    }

    [Fact]
    public async Task A_page_that_cannot_be_read_is_never_a_shorter_list()
    {
        // The second page is refused.
        var page = 0;
        Assert.Null(await ZecBlock.GetUtxosAsync(
            (_, _) => Task.FromResult(page++ == 0 ? FirstPage : null), Address, CancellationToken.None));

        // The pages do not add up to the server's own total.
        Assert.Null(await ZecBlock.GetUtxosAsync(
            (_, _) => Task.FromResult<string?>(LastPage), Address, CancellationToken.None));

        // The same coins come back for ever.
        Assert.Null(await ZecBlock.GetUtxosAsync(
            (_, _) => Task.FromResult<string?>(FirstPage), Address, CancellationToken.None));
    }

    [Fact]
    public async Task An_address_without_coins_is_an_empty_list_and_an_error_is_none()
    {
        var empty = await ZecBlock.GetUtxosAsync(
            (_, _) => Task.FromResult<string?>(NoCoins), EmptiedAddress, CancellationToken.None);
        Assert.NotNull(empty);
        Assert.Empty(empty.Value.Utxos);

        Assert.Null(ZecBlock.ParseUtxoPage(Failed, Address));
        Assert.Null(ZecBlock.ParseUtxoPage(NoCoins, Address));   // an answer about another address
    }

    [Fact]
    public void A_coinbase_coin_is_counted_but_not_offered()
    {
        var page = ZecBlock.ParseUtxoPage(WithCoinbase, MinerAddress)!;
        Assert.Equal(2, page.Listed);
        Assert.Equal(page.TotalZat, page.ListedZat);
        Assert.Equal(170519UL, Assert.Single(page.Spendable).Zatoshi);
    }

    [Theory]
    [InlineData("\"valueZat\":\"110000\"", "\"valueZat\":\"0.0011\"")]
    [InlineData("\"valueZat\":\"110000\"", "\"valueZat\":\"-110000\"")]
    [InlineData("\"valueZat\":\"110000\"", "\"valueZat\":null")]
    [InlineData("\"vout\":1", "\"vout\":-1")]
    [InlineData("\"height\":469893", "\"height\":null")]
    [InlineData("\"hasNext\":true", "\"hasNext\":\"true\"")]
    public void A_coin_that_cannot_be_read_fails_the_page(string was, string now)
    {
        Assert.Contains(was, FirstPage);
        Assert.Null(ZecBlock.ParseUtxoPage(FirstPage.Replace(was, now), Address));
    }

    // ---- balance and history ----------------------------------------------------------------------

    [Fact]
    public void Balance_is_read_and_an_error_is_not_a_zero()
    {
        Assert.Equal(0UL, ZecBlock.ParseBalanceZat(AddressAnswer, EmptiedAddress));
        Assert.Equal(413_664UL, ZecBlock.ParseBalanceZat(
            $$$"""{"data":{"address":"{{{Address}}}","balance":"413664"}}""", Address));
        Assert.Null(ZecBlock.ParseBalanceZat(AddressAnswer, Address));
        Assert.Null(ZecBlock.ParseBalanceZat(Failed, Address));
    }

    [Fact]
    public void History_reads_each_transactions_effect_on_the_address()
    {
        var rows = CoinHistoryClient.ParseZecBlockZcash(AddressAnswer, EmptiedAddress);
        Assert.Equal(2, rows.Count);
        Assert.Equal(("Sent", "ZEC", "0.00004504"), (rows[0].Kind, rows[0].Asset, rows[0].Amount));
        Assert.Equal(1797940745000, rows[0].UnixMs);
        Assert.Equal("https://blockchair.com/zcash/transaction/5dfedc7ed7f99be4ba8a41a769d2a615730da53dcdf7d3106c1159a3012acd87", rows[0].Explorer);
        Assert.Equal(("Received", "0.00004504"), (rows[1].Kind, rows[1].Amount));

        Assert.Empty(CoinHistoryClient.ParseZecBlockZcash(Failed, EmptiedAddress));
    }

    // ---- broadcast --------------------------------------------------------------------------------

    [Fact]
    public async Task Broadcast_is_taken_only_when_the_node_names_this_transaction()
    {
        var sent = $$$"""{"data":{"success":true,"txid":"{{{TxId}}}"}}""";
        var http = new Answers(HttpStatusCode.OK, sent);
        Assert.True(await ZecBlock.BroadcastAsync(new HttpClient(http), "00ff", TxId, CancellationToken.None));
        Assert.Equal("https://api.zecblock.com/v1/transactions/broadcast", http.Url);
        Assert.Equal("""{"rawTx":"00ff"}""", http.Sent);

        // Its one wording for every failure, a success that names another transaction, and a server error.
        Assert.False(await Broadcast(HttpStatusCode.BadRequest, Failed));
        Assert.False(await Broadcast(HttpStatusCode.OK, sent.Replace("a325", "b325")));
        Assert.False(await Broadcast(HttpStatusCode.OK, sent.Replace("true", "false")));
        Assert.False(await Broadcast(HttpStatusCode.BadGateway, "<html>502</html>"));

        static Task<bool> Broadcast(HttpStatusCode status, string body) =>
            ZecBlock.BroadcastAsync(new HttpClient(new Answers(status, body)), "00ff", TxId, CancellationToken.None);
    }

    [Fact]
    public async Task A_transaction_is_found_only_when_its_own_id_comes_back()
    {
        var raw = $$$"""{"data":{"txid":"{{{TxId}}}","hex":"0400"}}""";
        Assert.True(await Has(HttpStatusCode.OK, raw));
        Assert.False(await Has(HttpStatusCode.OK, raw.Replace("a325", "b325")));
        Assert.False(await Has(HttpStatusCode.NotFound, Failed));

        static Task<bool> Has(HttpStatusCode status, string body) =>
            ZecBlock.HasTransactionAsync(new HttpClient(new Answers(status, body)), TxId, CancellationToken.None);
    }

    private sealed class Answers(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string? Url { get; private set; }
        public string? Sent { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Url = request.RequestUri!.ToString();
            Sent = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
