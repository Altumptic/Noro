using System.Numerics;
using System.Text;
using System.Text.Json;
using NBitcoin;
using Umbrella.Wallet.App;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// TronGrid builds every TRON transaction this wallet signs, so what it built is compared with what the user
/// reviewed before the key is used. The two honest answers below came from TronGrid (createtransaction and
/// triggersmartcontract, read only, public addresses, 2026-12-23); every other one is what a server that
/// wanted the coins, or that was broken, could have sent instead.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class TronTransactionCheckTests
{
    private const string Me = "TU3kjFuhtEo42tsCBtfYUAZxoqQ4yuSLQ5";
    private const string Payee = "TJvaAeFb8Lykt9RQcVyyTFN2iDvGMuyD4M";
    private const string Usdt = "TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t";
    private const string Thief = "TLyqzVGLV1srkB7dToTAEqgDSfPtXRJZYH";

    /// <summary>1.5 TRX from <see cref="Me"/> to <see cref="Payee"/>, as TronGrid built it.</summary>
    private const string TransferHex =
        "0a02dabe2208ea6498cb6d906ade40e0e98e99aa345a67080112630a2d747970652e676f6f676c65617069732e636f6d2f70726f746f636f6c2e" +
        "5472616e73666572436f6e747261637412320a1541c64e69acde1c7b16c2a3efcdbbdaa96c3644c2b312154162398d516b555ac64af24416e05c" +
        "199c0182304818e0c65b70b8998b99aa34";
    private const string TransferId = "38c70bdd3823df1e3c95907879732f9048ece301e15b4f291a69bb8923993bb3";
    private static readonly DateTimeOffset TransferMade = DateTimeOffset.FromUnixTimeMilliseconds(1_798_033_296_568);

    /// <summary>1 USDT from <see cref="Me"/> to <see cref="Payee"/>, fee limit 40 TRX, as TronGrid built it.</summary>
    private const string TokenHex =
        "0a02dac22208c99d3a573a4f5fbc40c0c78f99aa345aae01081f12a9010a31747970652e676f6f676c65617069732e636f6d2f70726f746f636f" +
        "6c2e54726967676572536d617274436f6e747261637412740a1541c64e69acde1c7b16c2a3efcdbbdaa96c3644c2b3121541a614f803b6fd7809" +
        "86a42c78ec9c7f77e6ded13c2244a9059cbb00000000000000000000000062398d516b555ac64af24416e05c199c0182304800000000000000000000" +
        "000000000000000000000000000000000000000f424070ab8a8c99aa34900180b48913";
    private const string TokenId = "244026becd2d65e0b0d18d1377b7061f4406da3b682ca8180371d2d6775e2556";
    private static readonly DateTimeOffset TokenMade = DateTimeOffset.FromUnixTimeMilliseconds(1_798_033_311_019);

    // ---------------- the bytes ----------------

    [Fact]
    public void The_transactions_tron_really_built_are_read_back_exactly()
    {
        var transfer = Convert.FromHexString(TransferHex);
        var token = Convert.FromHexString(TokenHex);

        Assert.Equal(TransferId, TronTransactions.TxId(transfer));
        Assert.Equal(TokenId, TronTransactions.TxId(token));
        Assert.Null(CheckTrx(transfer));
        Assert.Null(CheckUsdt(token));
        Assert.Equal(TransferHex, Convert.ToHexString(new Trx().Raw()), ignoreCase: true);     // the builder below is faithful
        Assert.Equal(TokenHex, Convert.ToHexString(new Token().Raw()), ignoreCase: true);

        // Each is refused as the other, and as any other payment.
        Assert.NotNull(CheckTrx(token));
        Assert.NotNull(CheckUsdt(transfer));
        Assert.NotNull(TronTransactions.CheckTransfer(transfer, A(Me), A(Payee), 1_500_001, TransferMade));
        Assert.NotNull(TronTransactions.CheckTransfer(transfer, A(Me), A(Thief), 1_500_000, TransferMade));
        Assert.NotNull(TronTransactions.CheckTokenTransfer(token, A(Me), A(Usdt), A(Payee), 1_000_001, 40_000_000, TokenMade));
    }

    public static TheoryData<string> AlteredTransfers => new(TrxCases.Keys);

    /// <summary>Everything about a TRX payment a server could change, one thing at a time.</summary>
    private static readonly Dictionary<string, Func<byte[]>> TrxCases = new()
    {
        ["another recipient"] = () => new Trx { To = A(Thief) }.Raw(),
        ["another amount"] = () => new Trx { Sun = 150_000_000 }.Raw(),
        ["no amount"] = () => new Trx { Value = Join(Bytes(1, A(Me)), Bytes(2, A(Payee))) }.Raw(),
        ["another payer"] = () => new Trx { Owner = A(Thief) }.Raw(),
        ["the recipient twice, the second one theirs"] = () =>
            new Trx { Value = Join(Bytes(1, A(Me)), Bytes(2, A(Payee)), Bytes(2, A(Thief)), Number(3, 1_500_000)) }.Raw(),
        ["an unknown field in the transfer"] = () =>
            new Trx { Value = Join(Bytes(1, A(Me)), Bytes(2, A(Payee)), Number(3, 1_500_000), Number(9, 1)) }.Raw(),
        ["a fixed-width field a reader might skip"] = () =>
            new Trx { Value = Join(Bytes(1, A(Me)), Bytes(2, A(Payee)), Number(3, 1_500_000), [0x31, 1, 2, 3, 4, 5, 6, 7, 8]) }.Raw(),
        ["another contract type"] = () => new Trx { Type = TronTransactions.FreezeBalanceV2 }.Raw(),
        ["a type and a parameter that disagree"] = () => new Trx { Name = "TriggerSmartContract" }.Raw(),
        ["a permission id"] = () => new Trx { ContractExtra = Number(5, 2) }.Raw(),
        ["a contract name"] = () => new Trx { ContractExtra = Bytes(4, "x"u8.ToArray()) }.Raw(),
        ["a second contract"] = () => new Trx { Extra = new Trx { To = A(Thief) }.Contract() }.Raw(),
        ["a note"] = () => new Trx { Extra = Bytes(10, "hello"u8.ToArray()) }.Raw(),
        ["an authority"] = () => new Trx { Extra = Bytes(9, [1]) }.Raw(),
        ["a script"] = () => new Trx { Extra = Bytes(12, [1]) }.Raw(),
        ["a fee limit on a plain transfer"] = () => new Trx { Extra = Number(18, 1) }.Raw(),
        ["no expiry"] = () => new Trx { Expires = null }.Raw(),
        ["an expiry a day away"] = () => new Trx { Expires = TransferMade.AddDays(1) }.Raw(),
        ["an expiry long past"] = () => new Trx { Expires = TransferMade.AddDays(-1) }.Raw(),
        ["no contract at all"] = () => Join(Bytes(1, [1, 2]), Number(8, 1_798_033_356_000)),
        ["nothing"] = () => [],
    };

    [Theory]
    [MemberData(nameof(AlteredTransfers))]
    public async Task A_trx_payment_that_was_altered_is_never_signed(string altered)
    {
        var raw = TrxCases[altered]();
        Assert.NotNull(CheckTrx(raw));

        // Altered when the quote is made: no quote. Altered after the review: refused right before signing.
        var server = Server(raw);
        var (quote, error) = await Sender(server, TransferMade).PrepareAsync("TRX", Me, Payee, 1.5m);
        Assert.Null(quote);
        AssertNothingSigned(error, altered);

        var honest = Server(Convert.FromHexString(TransferHex));
        var sender = Sender(honest, TransferMade);
        var (reviewed, _) = await sender.PrepareAsync("TRX", Me, Payee, 1.5m);
        var result = await sender.SignAndBroadcastAsync(reviewed! with { RawTransactionJson = Answer(raw) }, new Key());
        Assert.False(result.Ok);
        Assert.False(result.Unclear);
        AssertNothingSigned(result.Error, altered);
        Assert.Empty(honest.BodiesTo("broadcasttransaction"));
    }

    public static TheoryData<string> AlteredTokenTransfers => new(TokenCases.Keys);

    /// <summary>Everything about a token payment a server could change, one thing at a time.</summary>
    private static readonly Dictionary<string, Func<byte[]>> TokenCases = new()
    {
        ["another token"] = () => new Token { ContractAddress = A(Thief) }.Raw(),
        ["another payer"] = () => new Token { Owner = A(Thief) }.Raw(),
        ["another recipient"] = () => new Token { To = A(Thief) }.Raw(),
        ["another amount"] = () => new Token { Units = 1_000_000_000 }.Raw(),
        ["approve instead of transfer"] = () => new Token { Selector = "095ea7b3" }.Raw(),
        ["a recipient with something in front of it"] = () => new Token { Padding = 1 }.Raw(),
        ["more data after the call"] = () => new Token { After = new byte[32] }.Raw(),
        ["no call data"] = () => new Token { Data = [] }.Raw(),
        ["TRX sent with the call"] = () => new Token { ValueExtra = Number(3, 5_000_000) }.Raw(),
        ["another token sent with the call"] = () => new Token { ValueExtra = Join(Number(5, 7), Number(6, 1_000_001)) }.Raw(),
        ["a higher fee limit"] = () => new Token { FeeLimit = 1_000_000_000 }.Raw(),
        ["a fee limit too low to finish"] = () => new Token { FeeLimit = 1 }.Raw(),
        ["no fee limit"] = () => new Token { FeeLimit = null }.Raw(),
        ["a permission id"] = () => new Token { ContractExtra = Number(5, 2) }.Raw(),
        ["a note"] = () => new Token { Extra = Bytes(10, "hello"u8.ToArray()) }.Raw(),
        ["a TRX transfer instead"] = () => new Trx { To = A(Thief) }.Raw(),
        ["an expiry a day away"] = () => new Token { Expires = TokenMade.AddDays(1) }.Raw(),
    };

    [Theory]
    [MemberData(nameof(AlteredTokenTransfers))]
    public async Task A_token_payment_that_was_altered_is_never_signed(string altered)
    {
        var raw = TokenCases[altered]();
        Assert.NotNull(CheckUsdt(raw));

        var server = Server(raw);
        var (quote, error) = await Sender(server, TokenMade).PrepareAsync("USDT", Me, Payee, 1m);
        Assert.Null(quote);
        AssertNothingSigned(error, altered);

        var honest = Server(Convert.FromHexString(TokenHex));
        var sender = Sender(honest, TokenMade);
        var (reviewed, _) = await sender.PrepareAsync("USDT", Me, Payee, 1m);
        var result = await sender.SignAndBroadcastAsync(reviewed! with { RawTransactionJson = Answer(raw) }, new Key());
        AssertNothingSigned(result.Error, altered);
        Assert.Empty(honest.BodiesTo("broadcasttransaction"));
    }

    // ---------------- the sender ----------------

    [Fact]
    public async Task A_device_whose_clock_is_hours_out_is_told_to_check_it()
    {
        var sender = Sender(Server(Convert.FromHexString(TransferHex)), TransferMade.AddHours(3));

        var (quote, error) = await sender.PrepareAsync("TRX", Me, Payee, 1.5m);

        Assert.Null(quote);
        Assert.Equal("senderr.trxClock", SendErrorText.ExactKeyFor(error ?? ""));
    }

    [Fact]
    public async Task An_honest_payment_is_signed_over_the_id_of_the_checked_bytes_and_sent_once()
    {
        foreach (var (symbol, amount, hex, id, made) in new[]
                 {
                     ("TRX", 1.5m, TransferHex, TransferId, TransferMade),
                     ("USDT", 1m, TokenHex, TokenId, TokenMade),
                 })
        {
            var server = Server(Convert.FromHexString(hex));
            var sender = Sender(server, made);
            var key = new Key();

            var (quote, error) = await sender.PrepareAsync(symbol, Me, Payee, amount);
            Assert.True(quote is not null, error);
            var result = await sender.SignAndBroadcastAsync(quote!, key);

            Assert.True(result.Ok, result.Error);
            Assert.Equal(id, result.TxId);
            using var sent = JsonDocument.Parse(Assert.Single(server.BodiesTo("broadcasttransaction")));
            var signature = Convert.FromHexString(sent.RootElement.GetProperty("signature")[0].GetString()!);
            var recovered = PubKey.RecoverCompact(new uint256(Convert.FromHexString(id)), new CompactSignature(signature[64], signature[..64]));
            Assert.Equal(key.PubKey.Decompress(), recovered.Decompress());
        }
    }

    [Fact]
    public async Task An_id_that_is_not_the_hash_of_the_bytes_is_refused()
    {
        // The bytes are what was asked for; the id, which is what gets signed, belongs to something else.
        var server = new ScriptedNetwork((_, _) => ScriptedNetwork.Json(Answer(Convert.FromHexString(TransferHex), id: TokenId)));

        var (quote, error) = await Sender(server, TransferMade).PrepareAsync("TRX", Me, Payee, 1.5m);

        Assert.Null(quote);
        AssertNothingSigned(error);
    }

    [Theory]
    [InlineData("<html>busy</html>")]
    [InlineData("[]")]
    [InlineData("""{"txID":"38c70bdd"}""")]
    [InlineData("""{"txID":1,"raw_data_hex":2}""")]
    [InlineData("""{"txID":"38c70bdd","raw_data_hex":"zz"}""")]
    [InlineData("""{"Error":"Validate TransferContract error, balance is not sufficient."}""")]
    public async Task An_answer_that_is_no_transaction_gives_no_quote(string body)
    {
        var (quote, error) = await Sender(new ScriptedNetwork((_, _) => ScriptedNetwork.Json(body)), TransferMade)
            .PrepareAsync("TRX", Me, Payee, 1.5m);

        Assert.Null(quote);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Equal(body.Contains("sufficient", StringComparison.Ordinal), SendErrorText.CategoryOf(error!) == "funds");
    }

    [Fact]
    public async Task A_transaction_nobody_compared_cannot_be_signed()
    {
        var server = Server(Convert.FromHexString(TransferHex));
        var quote = new TronSendQuote("TRX", Me, Payee, 1.5m, false, Answer(Convert.FromHexString(TransferHex)));

        var result = await Sender(server, TransferMade).SignAndBroadcastAsync(quote, new Key());

        Assert.False(result.Ok);
        Assert.Empty(server.Asked);
    }

    [Fact]
    public async Task Acceptance_must_name_this_transaction_and_so_must_the_lookup()
    {
        // "Yes" to another transaction, and a lookup that finds another: neither says this one went out.
        var other = $$"""{"result":true,"txid":"{{TokenId}}"}""";
        var server = Server(Convert.FromHexString(TransferHex), broadcast: other, lookup: $$"""{"txID":"{{TokenId}}"}""");
        var time = new InstantTime(TransferMade);
        var sender = new TronTransactionSender(server.Client(), time);
        var (quote, _) = await sender.PrepareAsync("TRX", Me, Payee, 1.5m);

        var unclear = await sender.SignAndBroadcastAsync(quote!, new Key());

        Assert.Equal((false, true), (unclear.Ok, unclear.Unclear));
        Assert.Contains(TransferId, unclear.Error);
        Assert.Equal(5, time.Waits.Count);
        Assert.Single(server.BodiesTo("broadcasttransaction"));

        // The same answer, and the lookup finds it: it was sent.
        server = Server(Convert.FromHexString(TransferHex), broadcast: "<html>busy</html>", lookup: $$"""{"txID":"{{TransferId}}"}""");
        sender = Sender(server, TransferMade);
        (quote, _) = await sender.PrepareAsync("TRX", Me, Payee, 1.5m);
        Assert.True((await sender.SignAndBroadcastAsync(quote!, new Key())).Ok);
        Assert.Single(server.BodiesTo("broadcasttransaction"));
    }

    // ---------------- staking takes the same path ----------------

    [Fact]
    public async Task A_stake_is_checked_when_it_is_made_and_again_before_it_is_signed()
    {
        var value = Join(Bytes(1, A(Me)), Number(2, 5_000_000), Number(3, 1));
        Trx Freeze() => new() { Type = TronTransactions.FreezeBalanceV2, Name = "FreezeBalanceV2Contract", Value = value };

        var server = Server(Freeze().Raw());
        var client = new TronStakingClient(server.Client(), new InstantTime(TransferMade));
        var (quote, error) = await client.FreezeAsync(Me, 5m);
        Assert.True(quote is not null, error);
        Assert.True((await client.SignAndBroadcastAsync(quote!, new Key())).Ok);

        var swapped = quote! with { Payload = (TronSendQuote)quote.Payload with { RawTransactionJson = Answer(new Trx { To = A(Thief) }.Raw()) } };
        AssertNothingSigned((await client.SignAndBroadcastAsync(swapped, new Key())).Error);
        Assert.Single(server.BodiesTo("broadcasttransaction"));

        foreach (var altered in new[]
                 {
                     Freeze() with { Extra = Bytes(10, "note"u8.ToArray()) },
                     Freeze() with { Extra = Number(18, 1_000_000) },
                     Freeze() with { ContractExtra = Number(5, 2) },
                     Freeze() with { Expires = TransferMade.AddDays(1) },
                     Freeze() with { Value = Join(value, Number(4, 1)) },
                 })
        {
            var (none, why) = await new TronStakingClient(Server(altered.Raw()).Client(), new InstantTime(TransferMade)).FreezeAsync(Me, 5m);
            Assert.Null(none);
            AssertNothingSigned(why, altered.Expires == TransferMade.AddDays(1) ? "an expiry a day away" : "");
        }
    }

    // ---------------- what the user reads ----------------

    [Fact]
    public void The_refusal_and_the_fee_ceiling_are_said_in_every_language()
    {
        var before = Loc.Instance.CurrentCode;
        try
        {
            const string refusal = "TRON's server answered with a different transaction than the one you asked for (x). Nothing was signed or sent.";
            Assert.Equal("senderr.trxDifferent", SendErrorText.ExactKeyFor(refusal));
            var ceiling = (TronTransactionSender.FeeLimitSun / TronStaking.SunPerTrx).ToString();
            foreach (var code in new[] { "en", "uk", "ru", "zh", "es", "de" })
            {
                Loc.Instance.CurrentCode = code;
                Assert.Contains(ceiling + " TRX", Loc.Instance["send.trc20Fee"]);
            }
        }
        finally
        {
            Loc.Instance.CurrentCode = before;
        }
    }

    // ---------------- helpers ----------------

    /// <summary>Refused in the wallet's words. A wrong expiry gets its own, which point at the clock.</summary>
    private static void AssertNothingSigned(string? error, string altered = "") =>
        Assert.Equal(altered.StartsWith("an expiry", StringComparison.Ordinal) ? "senderr.trxClock" : "senderr.trxDifferent", SendErrorText.ExactKeyFor(error ?? ""));

    private static string? CheckTrx(byte[] raw) => TronTransactions.CheckTransfer(raw, A(Me), A(Payee), 1_500_000, TransferMade);

    private static string? CheckUsdt(byte[] raw) =>
        TronTransactions.CheckTokenTransfer(raw, A(Me), A(Usdt), A(Payee), 1_000_000, 40_000_000, TokenMade);

    private static TronTransactionSender Sender(ScriptedNetwork server, DateTimeOffset now) => new(server.Client(), new InstantTime(now));

    private static byte[] A(string address) => TronStakingClient.Address21(address);

    private static string Answer(byte[] raw, string? id = null) =>
        $$"""{"visible":true,"txID":"{{id ?? TronTransactions.TxId(raw)}}","raw_data":{},"raw_data_hex":"{{Convert.ToHexString(raw)}}"}""";

    /// <summary>TronGrid, as the wallet uses it, with the transaction it builds chosen by the test.</summary>
    private static ScriptedNetwork Server(byte[] raw, string? broadcast = null, string? lookup = null) => new((request, _) =>
        ScriptedNetwork.Json(request.RequestUri!.AbsolutePath switch
        {
            "/wallet/createtransaction" or "/wallet/freezebalancev2" => Answer(raw),
            "/wallet/triggersmartcontract" => $$"""{"result":{"result":true},"transaction":{{Answer(raw)}}}""",
            "/wallet/triggerconstantcontract" => """{"constant_result":["00000000000000000000000000000000000000000000000000000000ffffffff"]}""",
            "/wallet/broadcasttransaction" => broadcast ?? $$"""{"result":true,"txid":"{{TronTransactions.TxId(raw)}}"}""",
            "/wallet/gettransactionbyid" => lookup ?? "{}",
            var other => throw new InvalidOperationException(other),
        }));

    /// <summary>A TRX payment's bytes, each part of which can be made wrong.</summary>
    private sealed record Trx
    {
        public byte[] Owner { get; init; } = A(Me);
        public byte[] To { get; init; } = A(Payee);
        public ulong Sun { get; init; } = 1_500_000;
        public byte[]? Value { get; init; }
        public int Type { get; init; } = TronTransactions.Transfer;
        public string Name { get; init; } = "TransferContract";
        public byte[] ContractExtra { get; init; } = [];
        public byte[] Extra { get; init; } = [];
        public DateTimeOffset? Expires { get; init; } = DateTimeOffset.FromUnixTimeMilliseconds(1_798_033_356_000);

        public byte[] Contract() => TronTransactionCheckTests.Contract(
            Type, Name, Value ?? Join(Bytes(1, Owner), Bytes(2, To), Number(3, Sun)), ContractExtra);

        public byte[] Raw() => Join(
            Bytes(1, [0xda, 0xbe]), Bytes(4, Convert.FromHexString("ea6498cb6d906ade")), Expiry(Expires),
            Contract(), Number(14, (ulong)TransferMade.ToUnixTimeMilliseconds()), Extra);
    }

    /// <summary>A token payment's bytes, each part of which can be made wrong.</summary>
    private sealed record Token
    {
        public byte[] Owner { get; init; } = A(Me);
        public byte[] ContractAddress { get; init; } = A(Usdt);
        public byte[] To { get; init; } = A(Payee);
        public BigInteger Units { get; init; } = 1_000_000;
        public string Selector { get; init; } = "a9059cbb";
        public byte Padding { get; init; }
        public byte[] After { get; init; } = [];
        public byte[]? Data { get; init; }
        public byte[] ValueExtra { get; init; } = [];
        public byte[] ContractExtra { get; init; } = [];
        public byte[] Extra { get; init; } = [];
        public ulong? FeeLimit { get; init; } = 40_000_000;
        public DateTimeOffset? Expires { get; init; } = DateTimeOffset.FromUnixTimeMilliseconds(1_798_033_368_000);

        public byte[] Raw()
        {
            var units = Convert.FromHexString(Units.ToString("x").PadLeft(64, '0')[^64..]);
            var data = Data ?? Join(Convert.FromHexString(Selector), [Padding], new byte[11], To[1..], units, After);
            var value = Join(Bytes(1, Owner), Bytes(2, ContractAddress), Bytes(4, data), ValueExtra);
            return Join(
                Bytes(1, [0xda, 0xc2]), Bytes(4, Convert.FromHexString("c99d3a573a4f5fbc")), Expiry(Expires),
                Contract(TronTransactions.TriggerSmart, "TriggerSmartContract", value, ContractExtra),
                Number(14, (ulong)TokenMade.ToUnixTimeMilliseconds()), Extra,
                FeeLimit is { } limit ? Number(18, limit) : []);
        }
    }

    private static byte[] Contract(int type, string name, byte[] value, byte[] extra) => Bytes(11, Join(
        Number(1, (ulong)type),
        Bytes(2, Join(Bytes(1, Encoding.ASCII.GetBytes("type.googleapis.com/protocol." + name)), Bytes(2, value))),
        extra));

    private static byte[] Expiry(DateTimeOffset? at) => at is { } t ? Number(8, (ulong)t.ToUnixTimeMilliseconds()) : [];
    private static byte[] Bytes(int field, byte[] value) => Join(Varint(((ulong)field << 3) | 2), Varint((ulong)value.Length), value);
    private static byte[] Number(int field, ulong value) => Join(Varint((ulong)field << 3), Varint(value));
    private static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    private static byte[] Varint(ulong value)
    {
        var bytes = new List<byte>();
        for (; value >= 0x80; value >>= 7) bytes.Add((byte)(value | 0x80));
        bytes.Add((byte)value);
        return [.. bytes];
    }
}
