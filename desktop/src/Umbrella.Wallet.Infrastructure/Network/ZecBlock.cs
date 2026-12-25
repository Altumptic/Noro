using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Umbrella.Wallet.Core.Chains;

namespace Umbrella.Wallet.Infrastructure.Network;

/// <summary>
/// ZecBlock's keyless Zcash API: asked for a transparent address only when the sources before it gave no
/// answer. Without it, a ZEC send depended on Blockchair alone, which blacklists busy IPs (Tor exits
/// among them) — the balance could still be read, from 3xpl, and not be spent.
///
/// Its allowance is shared by everyone who asks without a key, so it is a fallback, never a first source.
/// Every amount is zatoshi, sent as a decimal string. It lists CONFIRMED coins only: one that a transaction
/// still in the mempool is spending can be listed, and a second spend of it is refused by the network.
/// </summary>
public static class ZecBlock
{
    public const string Root = "https://api.zecblock.com/v1";

    /// <summary>The most coins it gives in one page.</summary>
    private const int PageSize = 1000;

    /// <summary>Where the paging gives up. An address with more coins than this is an error, not a short list.</summary>
    private const int MaxPages = 20;

    /// <summary>One page of an address's coins, with what the server says the whole list adds up to.</summary>
    public sealed record UtxoPage(
        IReadOnlyList<ZcashUtxo> Spendable, int Listed, ulong ListedZat,
        long TotalCount, ulong TotalZat, long TipHeight, string? NextCursor);

    /// <summary>
    /// Every spendable coin at the address and the chain tip they were read at; null when any page could
    /// not be read or the pages do not add up to the server's own total. A partial list is never returned:
    /// it would read as a smaller wallet.
    /// </summary>
    public static async Task<(IReadOnlyList<ZcashUtxo> Utxos, long TipHeight)?> GetUtxosAsync(
        Func<string, CancellationToken, Task<string?>> ask, string address, CancellationToken ct)
    {
        var coins = new List<ZcashUtxo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var listed = 0;
        ulong listedZat = 0;
        string? cursor = null;

        for (var page = 0; page < MaxPages; page++)
        {
            var url = $"{Root}/addresses/{Uri.EscapeDataString(address)}/utxos?limit={PageSize}" +
                      (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");
            if (await ask(url, ct) is not { } json || ParseUtxoPage(json, address) is not { } answer) return null;

            coins.AddRange(answer.Spendable);
            listed += answer.Listed;
            listedZat = checked(listedZat + answer.ListedZat);

            if (answer.NextCursor is null)
            {
                // A block that lands between two pages can change the list under the reader.
                if (listed != answer.TotalCount || listedZat != answer.TotalZat) return null;
                return coins.All(c => seen.Add($"{c.TxId}:{c.Index}")) ? (coins, answer.TipHeight) : null;
            }

            cursor = answer.NextCursor;
        }

        return null;
    }

    /// <summary>
    /// One <c>/addresses/{address}/utxos</c> answer; null when it is not one, or when any coin in it cannot
    /// be read — a skipped coin would be a silent hole in the wallet.
    ///
    /// Coinbase coins are counted but not offered. Zcash lets one be spent only into a shielded pool, and
    /// only after 100 blocks, so a transparent transaction that includes one is refused whole.
    /// </summary>
    public static UtxoPage? ParseUtxoPage(string json, string address)
    {
        using var doc = JsonDocument.Parse(json);
        if (!TryData(doc, out var data) || !IsAbout(data, address) ||
            !data.TryGetProperty("utxos", out var list) || list.ValueKind != JsonValueKind.Array ||
            !data.TryGetProperty("totalCount", out var tc) || !TryInt64(tc, out var totalCount) ||
            !data.TryGetProperty("totalValueZat", out var tv) || !TryZat(tv, out var totalZat) ||
            !data.TryGetProperty("snapshotHeight", out var sh) || !TryInt64(sh, out var tip) || tip <= 0 ||
            !data.TryGetProperty("pagination", out var paging) || paging.ValueKind != JsonValueKind.Object ||
            !paging.TryGetProperty("hasNext", out var more) || !IsBool(more))
            return null;

        string? next = null;
        if (more.GetBoolean())
        {
            if (!paging.TryGetProperty("nextCursor", out var nc) || nc.ValueKind != JsonValueKind.String ||
                nc.GetString() is not { Length: > 0 } cursor)
                return null;
            next = cursor;
        }

        var spendable = new List<ZcashUtxo>();
        var listed = 0;
        ulong listedZat = 0;
        foreach (var u in list.EnumerateArray())
        {
            if (u.ValueKind != JsonValueKind.Object ||
                !u.TryGetProperty("txid", out var t) || t.ValueKind != JsonValueKind.String ||
                t.GetString() is not { Length: 64 } txId || !txId.All(char.IsAsciiHexDigit) ||
                !u.TryGetProperty("vout", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetUInt32(out var index) ||
                !u.TryGetProperty("valueZat", out var z) || !TryZat(z, out var value) ||
                !u.TryGetProperty("height", out var h) || !TryInt64(h, out var height) || height < 0 ||
                !u.TryGetProperty("coinbase", out var coinbase) || !IsBool(coinbase))
                return null;

            listed++;
            listedZat = checked(listedZat + value);
            if (!coinbase.GetBoolean()) spendable.Add(new ZcashUtxo(txId, index, value, height));
        }

        return new UtxoPage(spendable, listed, listedZat, totalCount, totalZat, tip, next);
    }

    /// <summary>
    /// A transparent balance in zatoshi from <c>/addresses/{address}</c>. An address with no history answers
    /// a real "0"; anything that is not an answer about THIS address is null.
    /// </summary>
    public static ulong? ParseBalanceZat(string json, string address)
    {
        using var doc = JsonDocument.Parse(json);
        return TryData(doc, out var data) && IsAbout(data, address) &&
               data.TryGetProperty("balance", out var balance) && TryZat(balance, out var zat)
            ? zat : null;
    }

    /// <summary>
    /// The transactions in the same <c>/addresses/{address}</c> answer, newest first: txid, signed effect on
    /// the address in zatoshi, and block time in seconds. Null when it is not an answer about this address.
    /// </summary>
    public static List<(string TxId, long NetZat, long UnixSeconds)>? ParseHistory(string json, string address)
    {
        using var doc = JsonDocument.Parse(json);
        if (!TryData(doc, out var data) || !IsAbout(data, address) ||
            !data.TryGetProperty("transactions", out var txs) || txs.ValueKind != JsonValueKind.Array)
            return null;

        var rows = new List<(string, long, long)>();
        foreach (var tx in txs.EnumerateArray())
        {
            if (tx.ValueKind != JsonValueKind.Object ||
                !tx.TryGetProperty("txid", out var t) || t.ValueKind != JsonValueKind.String ||
                t.GetString() is not { Length: 64 } txId ||
                !tx.TryGetProperty("netChange", out var n) || !TryInt64(n, out var net) ||
                !tx.TryGetProperty("blockTime", out var b) || !TryInt64(b, out var seconds))
                return null;
            rows.Add((txId, net, seconds));
        }

        return rows;
    }

    /// <summary>
    /// Hands over an already signed transaction. True only when the server says its node took it and names
    /// this same transaction. Everything else is "no answer", never "refused": a 409 means
    /// the network already has the transaction, and the lookup that follows an unclear answer confirms that.
    /// </summary>
    public static async Task<bool> BroadcastAsync(HttpClient http, string rawHex, string txId, CancellationToken ct)
    {
        using var res = await http.PostAsJsonAsync($"{Root}/transactions/broadcast", new { rawTx = rawHex }, ct);
        return res.IsSuccessStatusCode && IsAccepted(await res.Content.ReadAsStringAsync(ct), txId);
    }

    /// <summary>True when a broadcast answer says this very transaction was taken.</summary>
    public static bool IsAccepted(string json, string txId)
    {
        using var doc = JsonDocument.Parse(json);
        return TryData(doc, out var data) &&
               data.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True &&
               NamesTransaction(data, txId);
    }

    /// <summary>True when the server can produce the transaction by its id.</summary>
    public static async Task<bool> HasTransactionAsync(HttpClient http, string txId, CancellationToken ct)
    {
        var json = await GetAsync(http, $"{Root}/transactions/{txId}/raw", ct);
        if (json is null) return false;
        using var doc = JsonDocument.Parse(json);
        return TryData(doc, out var data) && NamesTransaction(data, txId);
    }

    /// <summary>The body of a successful answer; null when it was refused or failed.</summary>
    public static async Task<string?> GetAsync(HttpClient http, string url, CancellationToken ct)
    {
        using var res = await http.GetAsync(url, ct);
        return res.IsSuccessStatusCode ? await res.Content.ReadAsStringAsync(ct) : null;
    }

    private static bool TryData(JsonDocument doc, out JsonElement data)
    {
        data = default;
        return doc.RootElement.ValueKind == JsonValueKind.Object &&
               doc.RootElement.TryGetProperty("data", out data) && data.ValueKind == JsonValueKind.Object;
    }

    private static bool IsAbout(JsonElement data, string address) =>
        data.TryGetProperty("address", out var a) && a.ValueKind == JsonValueKind.String &&
        string.Equals(a.GetString(), address, StringComparison.Ordinal);

    private static bool NamesTransaction(JsonElement data, string txId) =>
        data.TryGetProperty("txid", out var t) && t.ValueKind == JsonValueKind.String &&
        string.Equals(t.GetString(), txId, StringComparison.OrdinalIgnoreCase);

    private static bool IsBool(JsonElement e) => e.ValueKind is JsonValueKind.True or JsonValueKind.False;

    /// <summary>Zatoshi as the API sends them: a string of digits, and nothing else.</summary>
    private static bool TryZat(JsonElement e, out ulong zatoshi)
    {
        zatoshi = 0;
        return e.ValueKind == JsonValueKind.String &&
               ulong.TryParse(e.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out zatoshi);
    }

    private static bool TryInt64(JsonElement e, out long value)
    {
        value = 0;
        return e.ValueKind switch
        {
            JsonValueKind.Number => e.TryGetInt64(out value),
            JsonValueKind.String => long.TryParse(e.GetString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value),
            _ => false,
        };
    }
}
