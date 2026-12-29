using System.Globalization;
using System.Numerics;
using System.Text.Json;

namespace Umbrella.Wallet.Infrastructure.Network;

/// <summary>
/// 3xpl's keyless API, asked the way it will answer.
///
/// It turns away requests that arrive closer together than about half a second ("429 Too Many
/// Requests") — measured 2026-10-10: of five sent at once, two were refused; the same five a little
/// apart were all answered. The wallet reads several networks from it in one refresh, so every request
/// to it goes through here: one at a time, spaced, and asked once more when it is refused all the same
/// (another user of the same Tor exit may have used up the moment).
/// </summary>
public static class ThreeXpl
{
    public const string Root = "https://sandbox-api.3xpl.com";

    /// <summary>The least time between two requests.</summary>
    public static readonly TimeSpan Spacing = TimeSpan.FromMilliseconds(1_100);

    /// <summary>How long a refused request waits before it is asked again.</summary>
    public static readonly TimeSpan RefusedWait = TimeSpan.FromSeconds(3);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTimeOffset _last = DateTimeOffset.MinValue;

    /// <summary>The body of a successful answer; null when it was refused, failed, or was no answer.</summary>
    public static Task<string?> GetAsync(HttpClient http, string url, CancellationToken ct)
    {
        // Refused by the kill-switch on this machine: the 1.1 s spacing would only delay that answer.
        if (PublicHttp.RefusesEveryConnection(http))
            return Task.FromException<string?>(new HttpRequestException(PublicHttp.KillSwitchRefusal));

        return GetAsync(async (u, c) =>
        {
            using var res = await http.GetAsync(u, c);
            return ((int)res.StatusCode, res.IsSuccessStatusCode ? await res.Content.ReadAsStringAsync(c) : null);
        }, url, Spacing, RefusedWait, ct);
    }

    /// <summary>The same, over any way of asking — which is what the tests drive.</summary>
    public static async Task<string?> GetAsync(
        Func<string, CancellationToken, Task<(int Status, string? Body)>> ask, string url,
        TimeSpan spacing, TimeSpan refusedWait, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await Gate.WaitAsync(ct);
            int status;
            try
            {
                var wait = _last + (attempt == 0 ? spacing : refusedWait) - DateTimeOffset.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                string? body;
                try
                {
                    (status, body) = await ask(url, ct);
                }
                finally
                {
                    _last = DateTimeOffset.UtcNow;
                }

                if (status is >= 200 and < 300) return body;
            }
            finally
            {
                Gate.Release();
            }

            if (status != 429) return null;   // refused for a reason asking again will not change
        }

        return null;
    }

    // --- What changed an address's balance ------------------------------------------------------------

    /// <summary>
    /// One page of the changes to an address's balance in one module: page 0 is the newest, 1, 2, … the ones
    /// behind it. Behind the first page the API wants the module named and the number negative (page=-1);
    /// without the minus it counts from the oldest (checked 2026-12-23). Null when there was no answer.
    /// </summary>
    internal static async Task<MovementPage?> EventsAsync(
        HttpClient http, string chain, string module, string address, int limit, int page,
        Func<JsonElement, Movement?> take, CancellationToken ct)
    {
        var url = $"{Root}/{chain}/address/{Uri.EscapeDataString(address)}?data=events&from={module}&limit={limit}" +
                  (page > 0 ? $"&page=-{page}" : "");
        var json = await GetAsync(http, url, ct);   // one at a time: it refuses a burst
        return json is null ? null : ParseEvents(json, module, limit, take);
    }

    /// <summary>The events of <paramref name="module"/> in an answer; null when it carries no such list.</summary>
    /// <param name="take">The change an event is, or null when it is not one to count.</param>
    internal static MovementPage? ParseEvents(string json, string module, int limit, Func<JsonElement, Movement?> take)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Object ||
            !events.TryGetProperty(module, out var list) || list.ValueKind != JsonValueKind.Array)
            return null;

        var movements = new List<Movement>();
        var oldest = MovementLedger.Unconfirmed;
        foreach (var e in list.EnumerateArray())
        {
            oldest = Math.Min(oldest, Block(e));
            if (take(e) is { } movement) movements.Add(movement);
        }

        return new MovementPage(movements, oldest, list.GetArrayLength() >= limit);
    }

    /// <summary>An event as a change in <paramref name="asset"/>; null for a failed one or one that says no amount.</summary>
    internal static Movement? Movement(JsonElement e, string asset)
    {
        if (e.TryGetProperty("failed", out var failed) && failed.ValueKind == JsonValueKind.True) return null;
        var hash = Text(e, "transaction");
        var effect = Text(e, "effect");
        if (hash.Length == 0 ||
            !BigInteger.TryParse(effect, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)) return null;

        var at = DateTimeOffset.TryParse(Text(e, "time"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time.ToUnixTimeMilliseconds() : 0;
        var index = e.TryGetProperty("sort_key", out var key) ? key.GetRawText() : "";
        return new Movement(hash, asset, $"{hash}/{index}/{Text(e, "currency")}/{effect}", value, Block(e), at);
    }

    private static long Block(JsonElement e) =>
        e.TryGetProperty("block", out var block) && block.ValueKind == JsonValueKind.Number && block.TryGetInt64(out var number) && number >= 0
            ? number : MovementLedger.Unconfirmed;

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
}
