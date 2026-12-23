using System.Text.Json;
using NBitcoin;
using NBitcoin.DataEncoders;
using NBitcoin.Secp256k1;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Payments;
using Umbrella.Wallet.Core.Utxo;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>Paying a BIP-352 Silent Payment address: the BIP's own vectors, then a whole signed payment.</summary>
public sealed class SilentPaymentTests
{
    private const string Phrase =
        "abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon about";

    /// <summary>The receiver of BIP-352's first vector, and their two private keys.</summary>
    private const string Receiver =
        "sp1qqgste7k9hx0qftg6qmwlkqtwuy6cycyavzmzj85c6qdfhjdpdjtdgqjuexzk6murw56suy3e0rd2cgqvycxttddwsvgxe2usfpxumr70xc9pkqwv";
    private const string ScanKey = "0f694e068028a717f8af6b9411f9a133dd3565258714cc226594b34db90c1f2c";
    private const string SpendPub = "025cc9856d6f8375350e123978daac200c260cb5b5ae83106cab90484dcd8fcf36";

    private static readonly HdAddressDeriver Deriver = new();
    private static readonly HdUtxoSpender Spender = new(Deriver);

    /// <summary>Vectors with an input a wallet like this one never holds: uncompressed keys, odd scripts,
    /// a script-path Taproot coin. They test which inputs a RECEIVER must skip.</summary>
    private static readonly string[] NotOurInputs =
    [
        "Single recipient: taproot input with NUMS point",
        "P2PKH and P2WPKH Uncompressed Keys are skipped",
        "Skip invalid P2SH inputs",
        "No valid inputs, sender generates no outputs",
    ];

    public static TheoryData<string> Vectors()
    {
        var names = new TheoryData<string>();
        foreach (var c in Cases()) names.Add(c.GetProperty("comment").GetString()!);
        return names;
    }

    private static IEnumerable<JsonElement> Cases() => JsonDocument.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "bip352-sending-vectors.json")))
        .RootElement.GetProperty("cases").EnumerateArray()
        .Where(c => !NotOurInputs.Contains(c.GetProperty("comment").GetString()));

    [Theory]
    [MemberData(nameof(Vectors))]
    public void The_outputs_are_the_ones_the_BIP_gives(string comment)
    {
        var c = Cases().Single(x => x.GetProperty("comment").GetString() == comment);
        var inputs = c.GetProperty("vin").EnumerateArray().Select(v => new SilentPaymentInput(
            new OutPoint(uint256.Parse(v.GetProperty("txid").GetString()), v.GetProperty("vout").GetUInt32()),
            ECPrivKey.Create(Encoders.Hex.DecodeData(v.GetProperty("private_key").GetString())),
            v.GetProperty("script").GetString()!.StartsWith("5120", StringComparison.Ordinal))).ToList();
        var recipients = new List<SilentPaymentAddress>();
        foreach (var r in c.GetProperty("recipients").EnumerateArray())
        {
            Assert.True(SilentPaymentAddress.TryParse(r.GetProperty("address").GetString(), out var address));
            for (var i = 0; i < r.GetProperty("count").GetInt32(); i++) recipients.Add(address!);
        }

        // Several sets are valid when one receiver has several addresses: the order among them is free.
        var expected = c.GetProperty("outputs").EnumerateArray()
            .Select(set => set.EnumerateArray().Select(o => o.GetString()!).Order().ToList()).ToList();
        if (expected.All(set => set.Count == 0))
        {
            Assert.Throws<InvalidOperationException>(() => SilentPayment.OutputsFor(inputs, recipients));
            return;
        }

        var made = SilentPayment.OutputsFor(inputs, recipients).Select(s => s.ToHex()["5120".Length..]).Order().ToList();
        Assert.Contains(expected, set => set.SequenceEqual(made));
    }

    [Fact]
    public void An_address_with_one_wrong_character_is_refused()
    {
        Assert.True(SilentPaymentAddress.TryParse(Receiver, out _));
        Assert.True(SilentPaymentAddress.TryParse(Receiver.ToUpperInvariant(), out _));
        for (var i = 4; i < Receiver.Length; i++)
        {
            var wrong = Receiver[..i] + (Receiver[i] == 'q' ? 'p' : 'q') + Receiver[(i + 1)..];
            Assert.False(SilentPaymentAddress.TryParse(wrong, out _), $"accepted with character {i} changed");
        }

        Assert.False(SilentPaymentAddress.TryParse(Receiver[..^1], out _));
        Assert.False(SilentPaymentAddress.TryParse("bc1qw508d6qejxtdg4y5r3zarvary0c5xw7kv8f3t4", out _));
        Assert.False(SilentPaymentAddress.TryParse("t" + Receiver, out _));   // testnet's tsp1…
        Assert.Equal(AddressValidity.Valid, AddressInspector.Inspect(Receiver).Validity);
        Assert.Equal(AddressValidity.Invalid, AddressInspector.Inspect(Receiver[..^1] + "q").Validity);
        Assert.False(DestinationAddressCheck.IsProbablyWrongNetwork("BTC", Receiver));
        Assert.True(DestinationAddressCheck.IsProbablyWrongNetwork("LTC", Receiver));
    }

    /// <summary>The receiver's side, from the BIP: with only their scan key and the published transaction,
    /// they must find the payment. Run for SegWit coins, Taproot coins and both together.</summary>
    [Theory]
    [InlineData(new[] { UtxoScriptKind.Default }, true)]
    [InlineData(new[] { UtxoScriptKind.Default, UtxoScriptKind.Default, UtxoScriptKind.Default }, true)]
    [InlineData(new[] { UtxoScriptKind.Taproot, UtxoScriptKind.Taproot, UtxoScriptKind.Taproot, UtxoScriptKind.Taproot }, true)]
    [InlineData(new[] { UtxoScriptKind.Default, UtxoScriptKind.Taproot, UtxoScriptKind.Taproot }, true)]
    [InlineData(new[] { UtxoScriptKind.Taproot, UtxoScriptKind.Default }, false)]
    public void The_receiver_finds_a_payment_this_wallet_signed(UtxoScriptKind[] kinds, bool change)
    {
        var coins = kinds.Select((kind, i) => Coin(kind, (uint)i, 100_000 - i)).ToList();
        var request = new UtxoSpendRequest(ChainId.Btc, Receiver,
            coins.Sum(c => c.ValueSat) - (change ? 20_000 : 900), FeeRateSatPerVByte: 2);
        var (plan, planError) = Spender.PlanSpend(ChainId.Btc, coins, request);
        Assert.Null(planError);
        Assert.Equal(coins.Count, plan!.Inputs.Count);
        Assert.Equal(change, plan.NeedsChange);

        var changeAddress = change ? Deriver.DeriveBitcoinLikeAt(Phrase, ChainId.Btc, 1, 7, kind: plan.ChangeKind).Address : null;
        var (tx, error) = Spender.BuildSigned(Phrase, plan, request, changeAddress);
        Assert.Null(error);
        Assert.Equal(change ? 2 : 1, tx!.Outputs.Count);

        var paid = Assert.Single(tx.Outputs, o => o.ScriptPubKey == ReceiverLooksFor(tx, coins));
        Assert.Equal(request.AmountSat, paid.Value.Satoshi);
        // The fee was planned for the size the transaction really has.
        Assert.True(plan.FeeSat >= tx.GetVirtualSize() * 1.9, $"{plan.FeeSat} sat for {tx.GetVirtualSize()} vB");
    }

    [Fact]
    public void Two_payments_to_one_address_do_not_look_alike()
    {
        Script Pay(uint index)
        {
            var request = new UtxoSpendRequest(ChainId.Btc, Receiver, 99_500, 2);
            var (plan, _) = Spender.PlanSpend(ChainId.Btc, [Coin(UtxoScriptKind.Default, index, 100_000)], request);
            return Spender.BuildSigned(Phrase, plan!, request, null).Tx!.Outputs[0].ScriptPubKey;
        }

        Assert.NotEqual(Pay(0), Pay(1));
    }

    [Fact]
    public void What_would_change_its_coins_afterwards_is_refused()
    {
        var request = new UtxoSpendRequest(ChainId.Btc, Receiver, 99_500, 2);
        var (plan, _) = Spender.PlanSpend(ChainId.Btc, [Coin(UtxoScriptKind.Default, 0, 100_000)], request);
        Assert.Null(Spender.BuildOriginalPsbt(Phrase, plan!, request, null).Psbt);
        Assert.Null(Spender.BuildUnsignedPsbt(Phrase, plan!, request, null, null).Psbt);

        // And no other coin takes one: it is Bitcoin's.
        var litecoin = request with { Chain = ChainId.Ltc };
        Assert.Null(Spender.PlanSpend(ChainId.Ltc, [Coin(UtxoScriptKind.Default, 0, 100_000)], litecoin).Plan);
    }

    [Fact]
    public void A_payment_link_may_carry_one()
    {
        const string ordinary = "bc1qw508d6qejxtdg4y5r3zarvary0c5xw7kv8f3t4";
        string Address(string link)
        {
            Assert.True(Bip21Uri.TryParse(link, out var payment, out var error), error);
            return payment!.Address;
        }

        Assert.Equal(Receiver, Address($"bitcoin:?sp={Receiver}&amount=0.1"));
        Assert.Equal(Receiver, Address($"bitcoin:{ordinary}?sp={Receiver}"));
        // A PayJoin needs the ordinary address.
        Assert.Equal(ordinary, Address($"bitcoin:{ordinary}?sp={Receiver}&pj=https%3A%2F%2Fpay.example.com%2Fpj"));
        Assert.False(Bip21Uri.TryParse($"bitcoin:{ordinary}?sp={Receiver[..^1]}q", out _, out var damaged));
        Assert.Contains("damaged", damaged);
        Assert.False(Bip21Uri.TryParse("bitcoin:?amount=1", out _, out _));
    }

    private static OwnedUtxo Coin(UtxoScriptKind kind, uint index, long sat)
    {
        var account = Deriver.DeriveBitcoinLikeAt(Phrase, ChainId.Btc, 0, index, kind: kind);
        return new OwnedUtxo(account.Path, account.Address, new uint256(NBitcoin.Crypto.Hashes.DoubleSHA256RawBytes([(byte)index, (byte)kind], 0, 2)).ToString(),
            (int)index, sat, true);
    }

    /// <summary>BIP-352's scanning, written from the receiver's side: public keys from the spent coins
    /// (x-only and taken as even for Taproot), never a private key of the sender.</summary>
    private static Script ReceiverLooksFor(Transaction tx, IReadOnlyList<OwnedUtxo> spent)
    {
        var keys = tx.Inputs.Select(i =>
        {
            var coin = spent.Single(c => c.TxId == i.PrevOut.Hash.ToString() && c.Vout == i.PrevOut.N);
            var script = BitcoinAddress.Create(coin.Address, NBitcoin.Network.Main).ScriptPubKey.ToBytes();
            var bytes = coin.Path.IsTaproot ? [2, .. script[2..]] : i.WitScript[1];
            Assert.True(ECPubKey.TryCreate(bytes, Context.Instance, out _, out var key));
            return key!;
        }).ToArray();
        Assert.True(ECPubKey.TryCombine(Context.Instance, keys, out var sum));

        var smallest = tx.Inputs.Select(i => i.PrevOut.ToBytes()).OrderBy(b => Convert.ToHexString(b), StringComparer.Ordinal).First();
        var inputHash = Tagged("BIP0352/Inputs", [.. smallest, .. sum!.ToBytes()]);
        var shared = sum.TweakMul(inputHash).TweakMul(Encoders.Hex.DecodeData(ScanKey)).ToBytes();
        Assert.True(ECPubKey.TryCreate(Encoders.Hex.DecodeData(SpendPub), Context.Instance, out _, out var spend));
        var output = spend!.AddTweak(Tagged("BIP0352/SharedSecret", [.. shared, 0, 0, 0, 0])).ToXOnlyPubKey().ToBytes();
        return new Script(OpcodeType.OP_1, Op.GetPushOp(output));
    }

    private static byte[] Tagged(string tag, byte[] data)
    {
        var name = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(tag));
        return System.Security.Cryptography.SHA256.HashData([.. name, .. name, .. data]);
    }
}
