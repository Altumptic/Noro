using NBitcoin;
using Umbrella.Wallet.Core.Utxo;

namespace Umbrella.Wallet.Core.Psbt;

/// <summary>
/// Reviews a PSBT on a device that never sees the chain (roadmap P2.6; requirements C-2, C-3, C-5 and C-7 of
/// docs/COLD_SIGNING_THREAT_MODEL.md). No screen uses it yet.
///
/// <see cref="PsbtReviewer"/> trusts only coins the wallet's own scan found. Here the proof is the transaction
/// that made each coin: it must hash to the id the input spends, so nobody can misstate its value or script.
/// The coins proved this way then go through the same review as any other. It cannot tell whether a coin is
/// still unspent; if it is not, the network refuses the payment and nothing is lost.
/// </summary>
public static class ColdReviewer
{
    /// <summary>A fee above this share of what is paid out is called out, however small the rate.</summary>
    private const decimal LargeFeeShare = 0.1m;

    /// <summary>The review, and the proved coins to sign with (<see cref="HdUtxoSpender.SignOwnInputs"/>). Without
    /// a review that can be signed, there are no coins.</summary>
    public static (PsbtReview Review, IReadOnlyList<OwnedUtxo> Coins) Review(
        PSBT psbt, OwnScripts own, HDFingerprint master, Network network)
    {
        var problems = new List<string>();
        var coins = new List<OwnedUtxo>();

        foreach (var input in psbt.Inputs)
        {
            var n = input.Index + 1;
            if (input.NonWitnessUtxo is not { } made || made.GetHash() != input.PrevOut.Hash || input.PrevOut.N >= made.Outputs.Count)
            {
                problems.Add($"Input #{n} does not carry the transaction that made its coin, so its amount cannot be checked.");
                continue;
            }

            var coin = made.Outputs[(int)input.PrevOut.N];
            if (!own.TryGetPath(coin.ScriptPubKey, out var path))
            {
                problems.Add($"Input #{n} is not a coin of this wallet. This device signs only payments made entirely of its own coins.");
                continue;
            }

            coins.Add(new OwnedUtxo(path, coin.ScriptPubKey.GetDestinationAddress(network)!.ToString(),
                input.PrevOut.Hash.ToString(), (int)input.PrevOut.N, coin.Value.Satoshi, true));
        }

        // An output that names this wallet's key, at a script the wallet does not derive: a false "change" label,
        // or change sent to an index nobody will look at.
        foreach (var output in psbt.Outputs)
        {
            var claimsOurs = output.HDKeyPaths.Values.Any(p => p.MasterFingerprint == master) ||
                             output.HDTaprootKeyPaths.Values.Any(p => p.RootedKeyPath.MasterFingerprint == master);
            if (claimsOurs && !own.Contains(output.ScriptPubKey))
                problems.Add($"Output #{output.Index + 1} is marked as yours, but this wallet does not find that address among its own.");
        }

        var review = PsbtReviewer.Review(psbt, coins, own, network);
        var warnings = review.Warnings.ToList();
        var paid = review.Outputs.Where(o => !o.Ours).Sum(o => o.ValueSat);
        if (review.FeeSat is { } fee && paid > 0 && fee > paid * LargeFeeShare)
            warnings.Add($"The fee is {(decimal)fee / paid:P0} of the payment. Check it before signing.");

        review = review with { Problems = [.. problems, .. review.Problems], Warnings = warnings };
        return (review, review.CanSign ? coins : []);
    }
}
