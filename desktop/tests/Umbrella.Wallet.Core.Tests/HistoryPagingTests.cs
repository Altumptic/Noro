using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Infrastructure.Network;
using static Umbrella.Wallet.Core.Tests.FakeExplorers;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// The pages behind the first, for every source that can give them (roadmap P1.4). Each is asked for only when
/// the user asks, with the source's own cursor, and a transaction a page cuts in two is listed once, whole.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class HistoryPagingTests : ShippedServers
{
    // ---- XRP, Stellar, Nano: a cursor, and the spare servers (reliability-11) ----------------------------

    private static string XrpTx(string hash, string drops) =>
        $$"""{"validated":true,"tx_json":{"TransactionType":"Payment","Account":"rPayer","Destination":"rMe","date":800000000},"meta":{"TransactionResult":"tesSUCCESS","delivered_amount":"{{drops}}"},"hash":"{{hash}}"}""";

    private static string XrpPage(string? marker, params string[] txs) =>
        "{\"result\":{\"status\":\"success\",\"transactions\":[" + string.Join(',', txs) + "]" +
        (marker is null ? "" : ",\"marker\":" + marker) + "}}";

    [Fact]
    public async Task Xrp_is_asked_of_a_spare_server_and_its_older_pages_of_the_one_that_gave_the_marker()
    {
        var net = new FakeExplorers((url, body) =>
        {
            if (!url.StartsWith("https://s2.ripple.com:51234", StringComparison.Ordinal)) return null;   // the others are down
            return Ok(body.Contains("\"marker\"")
                ? XrpPage(null, XrpTx("OLD", "2000000"))
                : XrpPage("""{"ledger":7,"seq":1}""", XrpTx("NEW", "1000000")));
        });
        var history = new WalletHistory(net.Client);

        var first = await history.Accounts.GetXrpAsync("rMe");

        Assert.Equal(("NEW", true), (Assert.Single(first.Rows).Hash, first.Complete));
        Assert.StartsWith("https://xrplcluster.com", net.Asked[0]);
        Assert.True(history.HasOlder);

        var older = await history.ReadOlderAsync();

        Assert.Equal("OLD", Assert.Single(older.Rows).Hash);
        Assert.StartsWith("https://s2.ripple.com:51234", net.Asked[^1]);
        Assert.Contains("\"marker\":{\"ledger\":7,\"seq\":1}", net.Asked[^1]);
        Assert.False(history.HasOlder);
    }

    [Fact]
    public async Task An_xrp_account_the_ledger_does_not_know_is_empty_and_an_error_is_not()
    {
        var unknown = new FakeExplorers((_, _) => Ok("""{"result":{"status":"error","error":"actNotFound"}}"""));
        var busy = new FakeExplorers((_, _) => Ok("""{"result":{"status":"error","error":"slowDown"}}"""));

        var empty = await new WalletHistory(unknown.Client).Accounts.GetXrpAsync("rMe");
        var refused = await new WalletHistory(busy.Client).Accounts.GetXrpAsync("rMe");

        Assert.Equal((0, true), (empty.Rows.Count, empty.Complete));
        Assert.Equal((0, false), (refused.Rows.Count, refused.Complete));
        Assert.Equal(3, busy.Asked.Count);   // every listed server, before giving up
    }

    [Fact]
    public async Task A_server_the_user_chose_is_the_only_one_asked()
    {
        ChainEndpoints.SetOverride("XRP", "https://my-ripple.example");
        ChainEndpoints.SetOverride("XLM", "https://my-horizon.example");
        ChainEndpoints.SetOverride("XNO", "https://my-nano.example");
        var net = new FakeExplorers((_, _) => null);
        var history = new WalletHistory(net.Client);

        await history.Accounts.GetXrpAsync("rMe");
        await history.Accounts.GetStellarAsync("GME");
        await history.Coins.GetNanoAsync("nano_1me");

        Assert.Equal(3, net.Asked.Count);
        Assert.All(net.Asked, url => Assert.StartsWith("https://my-", url));
    }

    private static string Payment(string hash, int amount, int token, string day = "03") =>
        $$"""{"type":"payment","asset_type":"native","from":"GPAYER","to":"GME","amount":"{{amount}}.0000000","transaction_hash":"{{hash}}","created_at":"2026-01-{{day}}T00:00:00Z","paging_token":"{{token}}"}""";

    private static string Horizon(params string[] records) => "{\"_embedded\":{\"records\":[" + string.Join(',', records) + "]}}";

    [Fact]
    public async Task Stellar_is_read_from_a_spare_and_a_transaction_cut_by_a_page_is_added_up()
    {
        var net = new FakeExplorers((url, _) =>
        {
            if (!url.StartsWith("https://horizon.stellar.lobstr.co", StringComparison.Ordinal)) return (503, "");
            if (url.Contains("cursor=20")) return Ok(Horizon(Payment("B", 2, 19, "02"), Payment("C", 5, 10, "01")));
            if (url.Contains("cursor=10")) return Ok(Horizon());
            return Ok(Horizon(Payment("A", 7, 30), Payment("B", 1, 20, "02")));
        });
        var history = new WalletHistory(net.Client);

        var first = await history.Accounts.GetStellarAsync("GME", limit: 2);
        var second = await history.ReadOlderAsync();
        var third = await history.ReadOlderAsync();

        Assert.Equal(["A"], first.Rows.Select(r => r.Hash));             // B may have more on the next page
        Assert.Equal(("B", "3"), (Assert.Single(second.Rows).Hash, second.Rows[0].Amount));
        Assert.Equal(("C", "5"), (Assert.Single(third.Rows).Hash, third.Rows[0].Amount));
        Assert.False(history.HasOlder);
    }

    [Fact]
    public async Task A_stellar_address_with_no_account_is_empty_but_a_missing_web_page_is_not_an_answer()
    {
        var unknown = new FakeExplorers((_, _) => (404, """{"type":"https://stellar.org/horizon-errors/not_found","status":404}"""));
        var broken = new FakeExplorers((_, _) => (404, "<html>not found</html>"));

        Assert.True((await new WalletHistory(unknown.Client).Accounts.GetStellarAsync("GME")).Complete);
        Assert.False((await new WalletHistory(broken.Client).Accounts.GetStellarAsync("GME")).Complete);
    }

    private static string Nano(string? previous, params string[] hashes) =>
        "{\"history\":[" + string.Join(',', hashes.Select(h =>
            $$"""{"type":"receive","account":"nano_1payer","amount":"1000000000000000000000000000000","hash":"{{h}}","local_timestamp":"1700000000","confirmed":"true"}""")) +
        "]" + (previous is null ? "" : $",\"previous\":\"{previous}\"") + "}";

    [Fact]
    public async Task Nano_goes_on_from_the_block_before_the_oldest_at_whichever_node_answers()
    {
        var net = new FakeExplorers((url, body) =>
        {
            if (!url.StartsWith("https://nanoslo.0x.no", StringComparison.Ordinal)) return (429, "");
            return Ok(body.Contains("\"head\":\"P1\"") ? Nano(null, "OLD") : Nano("P1", "NEW"));
        });
        var history = new WalletHistory(net.Client);

        var first = await history.Coins.GetNanoAsync("nano_1me", count: 1);
        var older = await history.ReadOlderAsync();

        Assert.Equal("NEW", Assert.Single(first.Rows).Hash);
        Assert.Equal(("OLD", true), (Assert.Single(older.Rows).Hash, older.Complete));
        Assert.False(history.HasOlder);
    }

    // ---- NEAR: a cursor, and a second indexer (reliability-16) -------------------------------------------

    private static string NearTx(string hash) =>
        $$"""{"signer_account_id":"payer.near","receiver_account_id":"me.near","transaction_hash":"{{hash}}","block_timestamp":"1700000000000000000","outcomes":{"status":true},"actions":[{"action":"TRANSFER","deposit":"1000000000000000000000000"}]}""";

    [Fact]
    public async Task Near_follows_the_indexers_cursor()
    {
        var net = new FakeExplorers((url, _) => Ok(url.Contains("cursor=c2")
            ? "{\"txns\":[" + NearTx("H2") + "]}"
            : "{\"cursor\":\"c2\",\"txns\":[" + NearTx("H1") + "]}"));
        var history = new WalletHistory(net.Client);

        var first = await history.Accounts.GetNearAsync("me.near", limit: 1);
        var older = await history.ReadOlderAsync();

        Assert.Equal("H1", Assert.Single(first.Rows).Hash);
        Assert.Equal("H2", Assert.Single(older.Rows).Hash);
    }

    private static string FastNearTx(string hash, string receiptStatus = "SuccessValue") =>
        $$"""{"transaction":{"hash":"{{hash}}","signer_id":"payer.near","receiver_id":"me.near","actions":[{"Transfer":{"deposit":"2500000000000000000000000"} }]},"execution_outcome":{"block_timestamp":1700000000000000000,"outcome":{"status":{"SuccessReceiptId":"r"} } },"receipts":[{"execution_outcome":{"outcome":{"status":{"{{receiptStatus}}":""} } } }]}""";

    private static (int, string)? FastNear(string url, string body)
    {
        if (url.StartsWith("https://api.nearblocks.io", StringComparison.Ordinal)) return (429, "");
        if (url == "https://tx.main.fastnear.com/v0/account")
        {
            return Ok("""{"account_txs":[{"transaction_hash":"IN","is_receiver":true,"is_success":true},{"transaction_hash":"NAMED","is_receiver":false,"is_signer":false,"is_success":true},{"transaction_hash":"FAILED","is_receiver":true,"is_success":false}]}""");
        }

        return Ok("{\"transactions\":[" + FastNearTx("IN") + "]}");
    }

    [Fact]
    public async Task Near_is_read_from_fastnear_when_the_indexer_refuses()
    {
        var net = new FakeExplorers(FastNear);

        var read = await new WalletHistory(net.Client).Accounts.GetNearAsync("me.near");

        var row = Assert.Single(read.Rows);
        Assert.Equal(("IN", "2.5", "Received", "payer.near", true), (row.Hash, row.Amount, row.Kind, row.Counterparty, read.Complete));
        Assert.Equal(1_700_000_000_000, row.UnixMs);
        Assert.Contains("""{"tx_hashes":["IN"]}""", net.Asked[^1]);   // only what could be a transfer of this account
    }

    [Fact]
    public async Task With_a_near_server_of_the_users_own_no_second_indexer_is_told_the_account()
    {
        ChainEndpoints.SetOverride("NEAR", "https://my-near.example");
        var net = new FakeExplorers(FastNear);

        var read = await new WalletHistory(net.Client).Accounts.GetNearAsync("me.near");

        Assert.False(read.Complete);
        Assert.DoesNotContain(net.Asked, url => url.Contains("fastnear", StringComparison.Ordinal));
    }

    [Fact]
    public void A_near_transfer_the_receiver_refused_is_not_listed()
    {
        var rows = AccountHistoryClient.ParseFastNear("{\"transactions\":[" + FastNearTx("REFUNDED", "Failure") + "]}", "me.near");

        Assert.Empty(rows!);
        Assert.Null(AccountHistoryClient.ParseFastNear("""{"error":"busy"}""", "me.near"));
    }

    // ---- Cosmos: pages per direction; the archive that refuses is not asked first again (reliability-16) ----

    private static string CosmosPage(long total, string from, string to, string hash) =>
        $$"""{"txs":[{"body":{"messages":[{"@type":"/cosmos.bank.v1beta1.MsgSend","from_address":"{{from}}","to_address":"{{to}}","amount":[{"denom":"uatom","amount":"1000000"}]}]} }],"tx_responses":[{"code":0,"txhash":"{{hash}}","timestamp":"2026-01-02T00:00:00Z"}],"total":"{{total}}"}""";

    [Fact]
    public async Task Cosmos_pages_each_direction_and_stops_asking_the_refusing_archive_first()
    {
        var net = new FakeExplorers((url, _) =>
        {
            if (url.StartsWith(AccountHistoryClient.CosmosArchive, StringComparison.Ordinal)) return (403, "tx search is disabled");
            var second = url.Contains("&page=2&");
            return url.Contains("message.sender")
                ? Ok(CosmosPage(2, "cosmos1me", "cosmos1you", second ? "OUT2" : "OUT1"))
                : Ok(CosmosPage(1, "cosmos1you", "cosmos1me", "IN1"));
        });
        var history = new WalletHistory(net.Client);

        var first = await history.Accounts.GetCosmosAsync("cosmos1me", limit: 1);
        var older = await history.ReadOlderAsync();

        Assert.Equal(["IN1", "OUT1"], first.Rows.Select(r => r.Hash).Order());
        Assert.True(first.Complete);
        Assert.Equal("OUT2", Assert.Single(older.Rows).Hash);
        Assert.False(history.HasOlder);
        // The archive refused the first search and was not asked before the others again.
        Assert.Single(net.Asked, url => url.StartsWith(AccountHistoryClient.CosmosArchive, StringComparison.Ordinal));
    }

    // ---- Polkadot: numbered pages of transfers ----------------------------------------------------------

    private static string Dot(int block, int eventIndex, int dots) =>
        $$"""{"isNativeAsset":true,"from":"PAYER","to":"ME","balance":"{{dots}}0000000000","indexer":{"blockHeight":{{block}},"blockTime":{{block * 1000}},"eventIndex":{{eventIndex}},"extrinsicIndex":1} }""";

    private static string Items(params string[] items) => "{\"items\":[" + string.Join(',', items) + "]}";

    [Fact]
    public async Task A_polkadot_batch_split_by_a_page_is_one_row_with_the_whole_amount()
    {
        var net = new FakeExplorers((url, _) =>
        {
            if (!url.StartsWith(AccountHistoryClient.StatescanAssetHub, StringComparison.Ordinal) || url.Contains("/extrinsics")) return Ok(Items());
            if (url.Contains("page=0&")) return Ok(Items(Dot(200, 0, 7), Dot(100, 2, 1)));
            if (url.Contains("page=1&")) return Ok(Items(Dot(100, 1, 2), Dot(50, 0, 4)));
            return Ok(Items());
        });
        var history = new WalletHistory(net.Client);

        var first = await history.Accounts.GetPolkadotAsync("ME", limit: 2);
        var second = await history.ReadOlderAsync();
        var third = await history.ReadOlderAsync();

        Assert.Equal(["7"], first.Rows.Select(r => r.Amount));                 // block 100 is not all read yet
        Assert.Equal(["7", "3"], second.Rows.Select(r => r.Amount));
        Assert.Equal(["7", "3", "4"], third.Rows.Select(r => r.Amount));
        Assert.False(history.HasOlder);
    }

    // ---- The EVM, TRON, TON, Cardano, Solana, Bitcoin Cash, Decred --------------------------------------

    private static string EthTx(int n, int block, string value = "1000000000000000000") =>
        $$"""{"hash":"0x{{n}}","blockNumber":"{{block}}","timeStamp":"{{1_700_000_000 - n}}","from":"0xpayer","to":"0xme","value":"{{value}}","isError":"0"}""";

    private static string Txlist(IEnumerable<string> entries) => "{\"status\":\"1\",\"message\":\"OK\",\"result\":[" + string.Join(',', entries) + "]}";

    [Fact]
    public async Task Ethereum_is_read_a_numbered_page_at_a_time()
    {
        var net = new FakeExplorers((url, _) => Ok(url.Contains("page=2&")
            ? Txlist([EthTx(500, 1)])
            : Txlist(Enumerable.Range(0, HistoryPage.Evm).Select(n => EthTx(n, 1000 - n)))));
        var history = new WalletHistory(net.Client);

        var first = await history.Chains.GetEthereumAsync("0xme");
        var older = await history.ReadOlderAsync();

        Assert.Equal(HistoryPage.Evm, first.Rows.Count);
        Assert.Equal("0x500", Assert.Single(older.Rows).Hash);
        Assert.False(history.HasOlder);
    }

    private static string TokenTx(string hash, int block, int amount) =>
        $$"""{"hash":"{{hash}}","blockNumber":"{{block}}","timeStamp":"{{1_700_000_000 + block}}","from":"0xpayer","to":"0xme","value":"{{amount}}000000","contractAddress":"0xusdc"}""";

    [Fact]
    public async Task Token_transfers_go_on_from_a_block_so_a_transaction_a_page_cuts_is_whole()
    {
        var full = Enumerable.Range(0, HistoryPage.Evm - 1).Select(n => TokenTx("0x" + n, 1000 - n, 1))
            .Append(TokenTx("0xcut", 500, 2));
        var net = new FakeExplorers((url, _) => Ok(url.Contains("endblock=500")
            ? Txlist([TokenTx("0xcut", 500, 2), TokenTx("0xcut", 500, 3), TokenTx("0xold", 400, 4)])
            : Txlist(full)));
        var history = new WalletHistory(net.Client);
        IReadOnlyList<OnChainHistoryClient.HeldToken> tokens = [new("0xUSDC", "USDC", 6)];

        var first = await history.Chains.GetEvmTokenHistoryAsync("0xme", "Ethereum", tokens);
        var older = await history.ReadOlderAsync();

        Assert.DoesNotContain(first.Rows, r => r.Hash == "0xcut");
        Assert.Equal(HistoryPage.Evm - 1, first.Rows.Count);
        Assert.Equal([("0xcut", "5"), ("0xold", "4")], older.Rows.Select(r => (r.Hash, r.Amount)));
        Assert.False(history.HasOlder);
    }

    private static string Trc20(string hash, int amount) =>
        $$"""{"transaction_id":"{{hash}}","from":"TPAYER","to":"TME","value":"{{amount}}000000","block_timestamp":1700000000000,"token_info":{"symbol":"USDT","decimals":6} }""";

    [Fact]
    public async Task Tron_follows_its_fingerprint_and_adds_up_a_split_transaction()
    {
        ChainEndpoints.SetOverride("TRX", "https://tron.example");
        var net = new FakeExplorers((url, _) => Ok(url.Contains("fingerprint=f1")
            ? "{\"data\":[" + Trc20("B", 2) + "," + Trc20("C", 9) + "],\"meta\":{}}"
            : "{\"data\":[" + Trc20("A", 7) + "," + Trc20("B", 1) + "],\"meta\":{\"fingerprint\":\"f1\"}}"));
        var history = new WalletHistory(net.Client);

        var first = await history.Chains.GetTronTrc20Async("TME");
        var older = await history.ReadOlderAsync();

        Assert.Equal([("A", "7")], first.Rows.Select(r => (r.Hash, r.Amount)));
        Assert.Equal([("B", "3"), ("C", "9")], older.Rows.Select(r => (r.Hash, r.Amount)));
        Assert.False(history.HasOlder);
    }

    private static string TonTx(int n) =>
        $$"""{"transaction_id":{"lt":"{{n}}","hash":"h{{n}}="},"utime":{{1_700_000_000 + n}},"in_msg":{"source":"EQpayer","value":"1000000000"},"out_msgs":[]}""";

    [Fact]
    public async Task Ton_goes_on_from_the_last_transaction_and_does_not_repeat_it()
    {
        var net = new FakeExplorers((url, _) => Ok("{\"ok\":true,\"result\":[" + (
            url.Contains("lt=2&") ? TonTx(2) + "," + TonTx(1) : url.Contains("lt=1&") ? TonTx(1) : TonTx(3) + "," + TonTx(2)) + "]}"));
        var history = new WalletHistory(net.Client);

        var first = await history.Chains.GetTonAsync("UQme", limit: 2);
        var second = await history.ReadOlderAsync();
        var third = await history.ReadOlderAsync();

        Assert.Equal(["h3=", "h2="], first.Rows.Select(r => r.Hash));
        Assert.Equal(["h1="], second.Rows.Select(r => r.Hash));
        Assert.Contains("hash=h2%3D", net.Asked[1]);
        Assert.Empty(third.Rows);
        Assert.False(history.HasOlder);
    }

    [Fact]
    public async Task Cardano_is_read_by_offset_and_asks_for_what_the_transactions_spent()
    {
        var net = new FakeExplorers((url, body) =>
        {
            if (url.Contains("/address_txs"))
                return Ok(url.Contains("offset=1") ? """[{"tx_hash":"b"}]""" : """[{"tx_hash":"a"}]""");
            // Koios leaves the inputs out unless they are asked for; without them every send read as a receipt.
            var inputs = body.Contains("\"_inputs\":true")
                ? """[{"payment_addr":{"bech32":"addr1me"},"value":"9000000"}]"""
                : "[]";
            var hash = body.Contains("\"a\"") ? "a" : "b";
            return Ok($$"""[{"tx_hash":"{{hash}}","tx_timestamp":1700000000,"inputs":{{inputs}},"outputs":[{"payment_addr":{"bech32":"addr1you"},"value":"5000000"},{"payment_addr":{"bech32":"addr1me"},"value":"3800000"}]}]""");
        });
        var history = new WalletHistory(net.Client);

        var first = await history.Chains.GetCardanoAsync("addr1me", limit: 1);
        var older = await history.ReadOlderAsync();

        var row = Assert.Single(first.Rows);
        Assert.Equal(("Sent", "5", "addr1you"), (row.Kind, row.Amount, row.Counterparty));
        Assert.Equal("b", Assert.Single(older.Rows).Hash);
    }

    [Fact]
    public async Task Solana_lists_from_the_last_signature_read()
    {
        ChainEndpoints.SetOverride("SOL", "https://sol.example");
        var net = new FakeExplorers((_, body) =>
        {
            if (body.Contains("getSignaturesForAddress"))
            {
                var names = body.Contains("\"before\":\"s2\"") ? new[] { "s3" } : ["s1", "s2", "s3"];
                return Ok("{\"result\":[" + string.Join(',', names.Select(n => $$"""{"signature":"{{n}}","err":null}""")) + "]}");
            }

            var wanted = new[] { "s1", "s2", "s3" }.Where(n => body.Contains($"\"{n}\""));
            return Ok("[" + string.Join(',', wanted.Select(n =>
                $$"""{"result":{"blockTime":1700000000,"meta":{"err":null,"fee":5000,"preBalances":[2000000000,0],"postBalances":[1000000000,999995000]},"transaction":{"signatures":["{{n}}"],"message":{"accountKeys":["payer","me"]} } } }""")) + "]");
        });
        var history = new WalletHistory(net.Client);

        var first = await history.Chains.GetSolanaAsync("me", maxNew: 2);
        var older = await history.ReadOlderAsync();

        Assert.Equal(["s1", "s2"], first.Rows.Select(r => r.Hash));
        Assert.Equal(["s3"], older.Rows.Select(r => r.Hash));
        Assert.False(history.HasOlder);
    }

    private static string BchTx(string id) =>
        $$"""{"txid":"{{id}}","time":1700000000,"inputs":[{"address":"bitcoincash:payer","value":2000}],"outputs":[{"address":"bitcoincash:me","value":1000}]}""";

    [Fact]
    public async Task Bitcoin_cash_is_read_by_offset()
    {
        var net = new FakeExplorers((url, _) => Ok(url.Contains("offset=2") ? "[" + BchTx("c") + "]" : "[" + BchTx("a") + "," + BchTx("b") + "]"));
        var history = new WalletHistory(net.Client);

        var first = await history.Chains.GetBitcoinCashAsync("bitcoincash:me", limit: 2);
        var older = await history.ReadOlderAsync();

        Assert.Equal(["a", "b"], first.Rows.Select(r => r.Hash));
        Assert.Equal(["c"], older.Rows.Select(r => r.Hash));
        Assert.False(history.HasOlder);
    }

    private static string Insight(int total, params string[] ids) =>
        "{\"totalItems\":" + total + ",\"items\":[" + string.Join(',', ids.Select(id =>
            $$$"""{"txid":"{{{id}}}","time":1700000000,"vin":[{"addr":"DsPayer","value":2}],"vout":[{"value":"1.5","scriptPubKey":{"addresses":["DsMe"]}}]}""")) + "]}";

    [Fact]
    public async Task Decred_is_read_from_one_offset_to_the_next_until_the_count_is_reached()
    {
        var net = new FakeExplorers((url, _) => Ok(url.Contains("from=2&to=4") ? Insight(3, "c") : Insight(3, "a", "b")));
        var history = new WalletHistory(net.Client);

        var first = await history.Coins.GetDecredAsync(["DsMe"], count: 2);
        var older = await history.ReadOlderAsync();

        Assert.Equal(["a", "b"], first.Rows.Select(r => r.Hash));
        Assert.Equal(["c"], older.Rows.Select(r => r.Hash));
        Assert.False(history.HasOlder);
    }

    // ---- Zcash, Dogecoin, Litecoin: events added up across pages and addresses (reliability-9) -----------

    private static string Event(string module, string tx, long block, long effect, int key = 1) =>
        $$"""{"block":{{block}},"transaction":"{{tx}}","sort_key":{{key}},"time":"2024-01-01T00:00:00Z","currency":"{{module.Split('-')[0]}}","effect":"{{(effect > 0 ? "+" : "")}}{{effect}}","failed":false,"extra":null}""";

    private static string Events(string module, IEnumerable<string> events) =>
        "{\"data\":{\"events\":{\"" + module + "\":[" + string.Join(',', events) + "]}}}";

    [Fact]
    public async Task Zcash_older_than_blockchairs_newest_comes_from_3xpl()
    {
        var listed = string.Join(',', Enumerable.Range(0, 25).Select(n =>
            $$"""{"hash":"t{{n}}","time":"2026-01-01 00:00:00","balance_change":100000000}"""));
        var net = new FakeExplorers((url, _) => Ok(url.Contains("blockchair")
            ? "{\"data\":{\"t1me\":{\"transactions\":[" + listed + "]}}}"
            : Events("zcash-main", [Event("zcash-main", "t24", 900, 100000000), Event("zcash-main", "older", 100, -50000000)])));
        var history = new WalletHistory(net.Client);

        var first = await history.Coins.GetZcashAsync("t1me");
        Assert.DoesNotContain(net.Asked, url => url.Contains("3xpl", StringComparison.Ordinal));
        var older = await history.ReadOlderAsync();

        Assert.Equal(25, first.Rows.Count);
        Assert.Contains(older.Rows, r => (r.Hash, r.Kind, r.Amount) == ("older", "Sent", "0.5"));
        Assert.False(history.HasOlder);
    }

    private static bool Is3xpl(string url) => url.StartsWith("https://sandbox-api.3xpl.com", StringComparison.Ordinal);

    [Fact]
    public async Task Dogecoin_is_asked_of_3xpl_and_change_between_addresses_is_netted()
    {
        var net = new FakeExplorers((url, _) => Is3xpl(url)
            ? Ok(Events("dogecoin-main", url.Contains("/address/DA?")
                ? [Event("dogecoin-main", "pay", 500, -10_000_000_000)]
                : [Event("dogecoin-main", "pay", 500, 9_500_000_000, 2)]))
            : (500, ""));
        var history = new WalletHistory(net.Client);

        var read = await history.Coins.GetDogecoinAsync(["DA", "DB"]);

        var row = Assert.Single(read.Rows);
        Assert.Equal(("Sent", "5", true), (row.Kind, row.Amount, read.Complete));
        Assert.Equal("https://live.blockcypher.com/doge/tx/pay", row.Explorer);
        Assert.All(net.Asked, url => Assert.True(Is3xpl(url)));   // BlockCypher's allowance is left alone
    }

    [Fact]
    public async Task A_dogecoin_transaction_a_page_cuts_is_listed_once_the_rest_is_read()
    {
        // A hundred events fill a page; the last of them is half of a transaction.
        var page = Enumerable.Range(0, 99).Select(n => Event("dogecoin-main", "r" + n, 1000 - n, 100_000_000))
            .Append(Event("dogecoin-main", "split", 500, -300_000_000, 1));
        var net = new FakeExplorers((url, _) => Ok(Events("dogecoin-main", url.Contains("page=-1")
            ? [Event("dogecoin-main", "split", 500, -200_000_000, 2), Event("dogecoin-main", "first", 10, 700_000_000)]
            : page)));
        var history = new WalletHistory(net.Client);

        var first = await history.Coins.GetDogecoinAsync(["DA"]);
        Assert.DoesNotContain(first.Rows, r => r.Hash == "split");
        Assert.True(history.HasOlder);

        var older = await history.ReadOlderAsync();

        Assert.Contains(older.Rows, r => (r.Hash, r.Kind, r.Amount) == ("split", "Sent", "5"));
        Assert.Contains(older.Rows, r => r.Hash == "first");
        Assert.Equal(older.Rows.Count, older.Rows.Select(r => r.Hash).Distinct().Count());
        Assert.False(history.HasOlder);
    }

    [Fact]
    public async Task Blockcypher_is_asked_no_more_once_it_says_too_many_requests()
    {
        var net = new FakeExplorers((url, _) => Is3xpl(url) ? (500, "") : (429, ""));
        var history = new WalletHistory(net.Client);

        var read = await history.Coins.GetLitecoinAsync(["LA", "LB", "LC"]);
        await history.Coins.GetLitecoinAsync(["LA", "LB", "LC"]);

        Assert.False(read.Complete);
        Assert.Single(net.Asked, url => url.StartsWith("https://api.blockcypher.com", StringComparison.Ordinal));
    }

    private static string Blockcypher(string address, string tx, long value) =>
        $$"""{"address":"{{address}}","txrefs":[{"tx_hash":"{{tx}}","block_height":10,"tx_input_n":-1,"tx_output_n":0,"value":{{value}},"confirmed":"2024-01-01T00:00:00Z"}]}""";

    [Fact]
    public async Task Blockcypher_fills_in_only_the_addresses_3xpl_did_not_answer()
    {
        var net = new FakeExplorers((url, _) =>
        {
            if (Is3xpl(url)) return url.Contains("/address/LA?") ? Ok(Events("litecoin-main", [Event("litecoin-main", "a", 20, 100_000_000)])) : (500, "");
            return Ok(Blockcypher("LB", "b", 200_000_000));
        });

        var read = await new WalletHistory(net.Client).Coins.GetLitecoinAsync(["LA", "LB"]);

        Assert.True(read.Complete);
        Assert.Equal([("a", "1"), ("b", "2")], read.Rows.Select(r => (r.Hash, r.Amount)));
        var blockcypher = Assert.Single(net.Asked, url => url.StartsWith("https://api.blockcypher.com", StringComparison.Ordinal));
        Assert.Contains("/ltc/main/addrs/LB?", blockcypher);
    }

    [Fact]
    public async Task A_chosen_dogecoin_server_is_the_only_one_asked()
    {
        ChainEndpoints.SetOverride("DOGE", "https://my-doge.example");
        var net = new FakeExplorers((_, _) => Ok(Blockcypher("DA", "a", 100_000_000)));

        var read = await new WalletHistory(net.Client).Coins.GetDogecoinAsync(["DA"]);

        Assert.Equal("a", Assert.Single(read.Rows).Hash);
        Assert.All(net.Asked, url => Assert.StartsWith("https://my-doge.example/v1/doge/main/addrs/DA?", url));
    }
}
