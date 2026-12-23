using System.Text.Json;
using System.Text.RegularExpressions;

namespace Umbrella.Wallet.Core.Utxo;

/// <summary>What an explorer's answer to a raw transaction means.</summary>
public enum UtxoBroadcastAnswer
{
    /// <summary>The network has it — accepted now, or already there from an earlier attempt.</summary>
    Accepted,
    /// <summary>Refused by consensus or policy: it cannot be in a block, and nothing was spent.</summary>
    Rejected,
    /// <summary>No usable answer. It may be in the mempool; only the chain can settle it.</summary>
    Unclear,
}

/// <summary>
/// Reading a UTXO explorer's answer to a broadcast (Esplora, Haskoin, BlockCypher, Bitcore, Blockchair,
/// dcrdata).
///
/// Two answers look like failures and are not. "Already in the mempool" is the transaction being
/// exactly where it was meant to go — the explorers return it with a 400. And a connection that dies
/// after the request has gone says nothing at all about whether the transaction was relayed.
///
/// Calling either of those a failure is how a wallet pays twice: the user presses Retry, the coins
/// that funded the first transaction now look spent, a DIFFERENT set of coins is chosen, and both
/// transactions confirm.
///
/// The opposite mistake is as bad: a web page, a rate limit or a broken server read as "sent". So
/// success needs the answer to name THIS transaction, and a refusal needs a node's own words.
/// </summary>
public static class UtxoBroadcast
{
    /// <summary>The explorer already had this transaction.</summary>
    private static readonly string[] AlreadyThere =
    [
        "already in mempool", "txn-already-in-mempool", "txn-already-known", "already known", "already-known",
        "transaction already in block chain", "duplicate transaction", "transaction already in the mempool",
        "transaction outputs already in utxo set",     // bitcoind's later wording for -27
        "already have transaction",                    // dcrd
    ];

    /// <summary>bitcoind's -27 ("already in chain"), only as an error code: the same digits sit in any
    /// date written with a 27th.</summary>
    private static readonly Regex CodeMinus27 = new(@"code\W{0,4}-27(?!\d)", RegexOptions.CultureInvariant);

    /// <summary>BlockCypher's "Transaction with hash … already exists". Other things "already exist" too.</summary>
    private static readonly Regex TransactionExists =
        new(@"transaction.{0,100}already exists", RegexOptions.CultureInvariant | RegexOptions.Singleline);

    /// <summary>Refusals a node makes on its own terms: the transaction never entered a block.</summary>
    private static readonly string[] Refusals =
    [
        "bad-txns", "missingorspent", "min relay fee not met", "insufficient fee", "mempool min fee not met",
        "dust", "non-final", "non-mandatory-script-verify-flag", "mandatory-script-verify-flag-failed",
        "scriptsig", "too-long-mempool-chain", "tx-size", "absurdly-high-fee",
        "sendrawtransaction rpc error", "invalid transaction", "decode failed",
        // dcrd, through dcrdata: unreadable bytes, a fraud proof that disagrees with the coin, a fee
        // under the relay floor, a failed signature, coins it does not know.
        "failed to deserialize", "fraud check", "under the required amount", "script validation failed",
        "orphan transaction", "failed to validate input",
        // Every other mempool rule dcrd enforces is worded "rejected transaction <id>: …". Its two
        // answers that are not refusals — already there, or a conflicting spend — are read above.
        "rejected transaction",
    ];

    /// <param name="status">The HTTP status, when the caller has it.</param>
    /// <param name="txId">The id of the transaction that was sent. Without it no 2xx counts as success.</param>
    public static UtxoBroadcastAnswer Classify(bool httpSuccess, string? body, int? status = null, string? txId = null)
    {
        var text = (body ?? "").Trim().ToLowerInvariant();

        // A limit (429, Blockchair's 430), a server that broke, or a web page where an answer belongs says
        // nothing about the transaction, whatever words happen to be in it.
        if (status is 429 or 430 or >= 500 || text.StartsWith('<')) return UtxoBroadcastAnswer.Unclear;

        // Asked first: a good answer carries addresses and ids, and one of those can spell a refusal.
        if (httpSuccess && txId is { Length: > 0 } &&
            text.Contains(txId.ToLowerInvariant(), StringComparison.Ordinal) && !CarriesError(text))
            return UtxoBroadcastAnswer.Accepted;

        // "Already in the mempool" is the answer that matters most, and it arrives as an error.
        if (AlreadyThere.Any(n => text.Contains(n, StringComparison.Ordinal)) ||
            CodeMinus27.IsMatch(text) || TransactionExists.IsMatch(text))
            return UtxoBroadcastAnswer.Accepted;

        if (text.Length == 0) return UtxoBroadcastAnswer.Unclear;

        // A conflicting spend is a refusal of THIS transaction, but it also means some other transaction
        // is spending those coins — which may well be this same send, relayed a moment ago.
        if (text.Contains("txn-mempool-conflict", StringComparison.Ordinal) ||
            text.Contains("already spent by", StringComparison.Ordinal))   // dcrd's wording of the same
            return UtxoBroadcastAnswer.Unclear;

        return Refusals.Any(n => text.Contains(n, StringComparison.Ordinal))
            ? UtxoBroadcastAnswer.Rejected
            : UtxoBroadcastAnswer.Unclear;
    }

    /// <summary>Whether a lookup's answer is this transaction: its own JSON, naming the id. A 200 alone is
    /// what a challenge page answers too.</summary>
    public static bool IsTransaction(string? body, string txId)
    {
        try
        {
            using var doc = JsonDocument.Parse(body ?? "");
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            foreach (var name in (string[])["txid", "hash"])
                if (root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String &&
                    string.Equals(p.GetString(), txId, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>A JSON answer with something in "error" or "errors" is not a success, whatever it names.</summary>
    private static bool CarriesError(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            return doc.RootElement.EnumerateObject().Any(p =>
                p.Name is "error" or "errors" &&
                p.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.False) &&
                !(p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() == 0) &&
                !(p.Value.ValueKind == JsonValueKind.String && p.Value.GetString()!.Length == 0));
        }
        catch (JsonException)
        {
            return false;   // a bare id as text
        }
    }
}
