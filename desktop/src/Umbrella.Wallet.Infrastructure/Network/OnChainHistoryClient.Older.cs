using System.Collections.Concurrent;
using System.Text.Json;

namespace Umbrella.Wallet.Infrastructure.Network;

/// <summary>
/// The pages behind the first one. A source whose first page came back full leaves here how to ask for the
/// next; nothing is asked until the user does.
/// </summary>
public sealed partial class OnChainHistoryClient
{
    /// <summary>Esplora: 25 confirmed transactions a page.</summary>
    internal const int EsploraPage = 25;

    /// <summary>One source's next page: its rows, or null when no answer came (it is then kept to ask again).</summary>
    private delegate Task<IReadOnlyList<ChainTx>?> NextPage(CancellationToken ct);

    /// <summary>By source and address. A null value is a source read to its beginning.</summary>
    private readonly ConcurrentDictionary<string, NextPage?> _older = new(StringComparer.Ordinal);

    /// <summary>True when some source has a page that was not read.</summary>
    public bool HasOlder => _older.Values.Any(next => next is not null);

    /// <summary>One more page from every source that has one. Complete is false when one did not answer.</summary>
    public async Task<(IReadOnlyList<ChainTx> Rows, bool Complete)> ReadOlderAsync(CancellationToken ct = default)
    {
        var pages = await Task.WhenAll(_older.Values.OfType<NextPage>().Select(async next =>
        {
            try { return await next(ct); }
            catch (Exception) when (!ct.IsCancellationRequested) { return null; }
        }));
        return (pages.OfType<IReadOnlyList<ChainTx>>().SelectMany(rows => rows).ToList(), pages.All(p => p is not null));
    }

    /// <summary>A first page is read again at every refresh and must not take the user back to page two.</summary>
    private void Remember(string source, bool first, NextPage? next)
    {
        if (first) _older.TryAdd(source, next);
        else _older[source] = next;
    }

    /// <summary>The last transaction of a full Esplora page, which the next page starts after; null when it was not full.</summary>
    public static string? EsploraNext(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
        var confirmed = doc.RootElement.EnumerateArray()
            .Where(tx => tx.TryGetProperty("status", out var s) && s.TryGetProperty("confirmed", out var c) && c.ValueKind == JsonValueKind.True)
            .ToList();
        return confirmed.Count >= EsploraPage && confirmed[^1].TryGetProperty("txid", out var id) ? id.GetString() : null;
    }

    /// <summary>TronGrid's own cursor; null on the last page.</summary>
    public static string? TronNext(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("meta", out var meta) && meta.TryGetProperty("fingerprint", out var f)
               && f.GetString() is { Length: > 0 } cursor ? cursor : null;
    }

    private void RememberTron(string source, string url, string json, Func<string, List<ChainTx>> parse, bool first) =>
        Remember(source, first, TronNext(json) is not { } cursor ? null : async ct =>
        {
            using var res = await Http.GetAsync($"{url}&fingerprint={Uri.EscapeDataString(cursor)}", ct);
            if (!res.IsSuccessStatusCode) return null;
            var body = await res.Content.ReadAsStringAsync(ct);
            RememberTron(source, url, body, parse, first: false);
            return parse(body);
        });

    private void RememberEthereum(string address, string json, int page)
    {
        using var doc = JsonDocument.Parse(json);
        var full = doc.RootElement.GetProperty("result").GetArrayLength() >= HistoryPage.Evm;
        Remember("ETH:" + address, first: page == 1, !full ? null : async ct =>
        {
            var url = "https://eth.blockscout.com/api?module=account&action=txlist" +
                      $"&address={Uri.EscapeDataString(address)}&sort=desc&page={page + 1}&offset={HistoryPage.Evm}";
            using var res = await Http.GetAsync(url, ct);
            if (!res.IsSuccessStatusCode) return null;
            var body = await res.Content.ReadAsStringAsync(ct);
            if (!IsTxlist(body)) return null;
            RememberEthereum(address, body, page + 1);
            return ParseEvmTxlist(body, address, "ETH", "https://etherscan.io/tx/", 18);
        });
    }
}
