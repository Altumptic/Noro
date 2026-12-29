using System.Globalization;
using System.Text.Json;

namespace Umbrella.Wallet.Infrastructure.Network;

/// <summary>
/// What every source's pages are asked with. Where each one stopped is kept in <see cref="OlderPages"/>,
/// and nothing older is asked for until the user does.
/// </summary>
public sealed partial class OnChainHistoryClient
{
    /// <summary>Esplora: 25 confirmed transactions a page.</summary>
    internal const int EsploraPage = 25;

    /// <summary>True when some source has a page that was not read.</summary>
    public bool HasOlder => _older.Any;

    /// <summary>One more page from every source that has one.</summary>
    public Task<HistoryRead> ReadOlderAsync(CancellationToken ct = default) => _older.ReadAsync(ct);

    /// <summary>A 2xx body, or null: a refusal is not an answer.</summary>
    private async Task<string?> BodyAsync(string url, CancellationToken ct)
    {
        using var res = await Http.GetAsync(url, ct);
        return res.IsSuccessStatusCode ? await res.Content.ReadAsStringAsync(ct) : null;
    }

    private async Task<string?> PostJsonAsync(string url, string json, CancellationToken ct)
    {
        using var body = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var res = await Http.PostAsync(url, body, ct);
        return res.IsSuccessStatusCode ? await res.Content.ReadAsStringAsync(ct) : null;
    }

    /// <summary>
    /// How many entries the list in an answer holds — the answer itself, or the one under
    /// <paramref name="property"/>. Null when there is no list there: an error, a challenge page. A source
    /// that did not send its list has not said the list is empty.
    /// </summary>
    internal static int? ListLength(string json, string? property = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var list = doc.RootElement;
            if (property is not null && (list.ValueKind != JsonValueKind.Object || !list.TryGetProperty(property, out list)))
                return null;
            return list.ValueKind == JsonValueKind.Array ? list.GetArrayLength() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static long Number(string? cursor, long first) =>
        cursor is null ? first : long.Parse(cursor, CultureInfo.InvariantCulture);

    private static string Text(long number) => number.ToString(CultureInfo.InvariantCulture);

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
}
