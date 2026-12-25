using NBitcoin;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Psbt;
using Umbrella.Wallet.Core.Utxo;
using Umbrella.Wallet.Core.Watch;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// Signing where the keys never meet a network (roadmap P2.6): a computer that knows only the account's public key
/// makes the payment, and the holder of the phrase checks it from the PSBT alone. Every refusal here is a lie the
/// computer could tell (docs/COLD_SIGNING_THREAT_MODEL.md).
/// </summary>
public sealed class ColdReviewerTests
{
    private const string Phrase = "abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon about";
    private const string Destination = "bc1qar0srrr7xfkvy5l643lydnw9re59gtzzwf5mdq";
    private static readonly HdAddressDeriver Deriver = new();
    private static readonly OwnScripts Own = OwnScripts.For(Deriver, Phrase, ChainId.Btc, UtxoScanFloors.None);
    private static readonly HDFingerprint Master = new Mnemonic(Phrase).DeriveExtKey().GetPublicKey().GetHDFingerPrint();

    /// <summary>What the computer makes: it holds the account's public key and nothing else.</summary>
    private static PSBT FromComputer(bool taproot = false, long amount = 70_000, double rate = 5, uint changeIndex = 2, Action<Transaction>? alter = null)
    {
        var account = taproot ? "86'/0'/0'" : "84'/0'/0'";
        var xpub = new Mnemonic(Phrase).DeriveExtKey().Derive(new KeyPath(account)).Neuter().ToString(Network.Main);
        var source = new XpubAddressSource(new WatchXpub(ChainId.Btc, xpub, taproot ? WatchScript.Taproot : WatchScript.Segwit, Master.ToString(), account));

        var made = Network.Main.CreateTransaction();
        made.Inputs.Add(new OutPoint(uint256.One, 0));
        made.Outputs.Add(Money.Satoshis(100_000), source.ScriptAt(0, 3));
        var psbt = WatchPsbt.Build(source,
            [new(new UtxoDerivationPath(ChainId.Btc, 0, 3), source.At(0, 3, UtxoScriptKind.Default).Address, made.GetHash().ToString(), 0, 100_000, true)],
            Destination, amount, rate, changeIndex).Psbt!;
        Assert.Null(WatchPsbt.AddPrevious(psbt, new Dictionary<string, byte[]> { [made.GetHash().ToString()] = made.ToBytes() }));
        if (alter is null) return PSBT.Load(psbt.ToBytes(), Network.Main);

        // The computer rewrites the payment itself, and keeps every true-looking label.
        var tx = psbt.GetGlobalTransaction();
        alter(tx);
        var altered = PSBT.FromTransaction(tx, Network.Main);
        altered.Inputs[0].NonWitnessUtxo = made;
        for (var i = 0; i < altered.Outputs.Count; i++)
            foreach (var (key, path) in psbt.Outputs[i].HDKeyPaths) altered.Outputs[i].AddKeyPath(key, path);
        return altered;
    }

    private static (PsbtReview Review, IReadOnlyList<OwnedUtxo> Coins) Review(PSBT psbt) => ColdReviewer.Review(psbt, Own, Master, Network.Main);

    private static void Refused(PSBT psbt, string reason)
    {
        var (review, coins) = Review(psbt);
        Assert.False(review.CanSign);
        Assert.Empty(coins);
        Assert.Contains(review.Problems, p => p.Contains(reason, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_true_payment_is_shown_exactly_and_signed_without_a_network(bool taproot)
    {
        var psbt = FromComputer(taproot);
        var (review, coins) = Review(psbt);

        Assert.True(review.CanSign, string.Join("; ", review.Problems));
        Assert.Equal(70_000, Assert.Single(review.Outputs, o => !o.Ours).ValueSat);
        Assert.Equal(Destination, Assert.Single(review.Outputs, o => !o.Ours).Destination);
        Assert.Equal(100_000 - review.Outputs.Sum(o => o.ValueSat), review.FeeSat);

        var (signed, count, complete, error) = new HdUtxoSpender(Deriver).SignOwnInputs(Phrase, psbt, coins);
        Assert.Null(error);
        Assert.True(complete);
        Assert.Equal(1, count);
        // What comes back is the payment that was asked for.
        Assert.Equal(psbt.GetGlobalTransaction().GetHash(), signed!.ExtractTransaction().GetHash());
    }

    [Fact]
    public void An_amount_without_its_proof_is_refused()
    {
        var bare = FromComputer();
        bare.Inputs[0].NonWitnessUtxo = null;
        Refused(bare, "amount cannot be checked");

        // One satoshi more changes the transaction's id, so it is no longer the one the input spends.
        var lied = FromComputer();
        var made = lied.Inputs[0].NonWitnessUtxo!.Clone();
        made.Outputs[0].Value += Money.Satoshis(1);
        var bytes = PSBT.FromTransaction(lied.GetGlobalTransaction(), Network.Main);
        bytes.Inputs[0].NonWitnessUtxo = made;
        Refused(bytes, "amount cannot be checked");
    }

    [Fact]
    public void Change_that_goes_elsewhere_under_a_true_label_is_refused() =>
        Refused(FromComputer(alter: tx =>
        {
            var change = tx.Outputs.First(o => Own.Contains(o.ScriptPubKey));
            change.ScriptPubKey = new Key().PubKey.GetScriptPubKey(ScriptPubKeyType.Segwit);
        }), "marked as yours");

    [Fact]
    public void Change_to_an_index_nobody_would_look_at_is_refused() =>
        Refused(FromComputer(changeIndex: 5_000), "marked as yours");

    [Fact]
    public void A_coin_of_somebody_else_is_refused()
    {
        var other = OwnScripts.For(Deriver, "legal winner thank year wave sausage worth useful legal winner thank yellow", ChainId.Btc, UtxoScanFloors.None);
        var (review, coins) = ColdReviewer.Review(FromComputer(), other, default, Network.Main);
        Assert.False(review.CanSign);
        Assert.Empty(coins);
        Assert.Contains(review.Problems, p => p.Contains("not a coin of this wallet", StringComparison.Ordinal));
    }

    [Fact]
    public void A_signature_over_a_part_is_refused()
    {
        var psbt = FromComputer();
        psbt.Inputs[0].SighashType = SigHash.None;
        Refused(psbt, "does not cover the whole transaction");
    }

    [Fact]
    public void A_fee_out_of_proportion_is_called_out()
    {
        Assert.Empty(Review(FromComputer()).Review.Warnings);
        Assert.Contains(Review(FromComputer(amount: 5_000)).Review.Warnings, w => w.Contains("of the payment", StringComparison.Ordinal));
        Assert.Contains(Review(FromComputer(amount: 5_000, rate: 600)).Review.Warnings, w => w.Contains("sat/vB", StringComparison.Ordinal));
    }
}
