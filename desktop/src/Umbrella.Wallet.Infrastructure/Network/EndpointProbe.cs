using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Umbrella.Wallet.Infrastructure.Network;

/// <summary>What asking a server found: whether it answered, how long it took, and the newest block it
/// knows when the chain has a cheap way to say. <paramref name="CertificateSha256"/> is set when the only
/// trouble was a certificate this device does not trust, so the user can compare it with their own.</summary>
public sealed record EndpointCheck(
    bool Ok, int Milliseconds, long? BlockHeight, string Problem, string? CertificateSha256 = null, bool OtherNetwork = false);

/// <summary>
/// "Does the server I typed actually work?" — one small request, sent the way the wallet's own chain
/// reads are sent (same client, so Tor, the proxy and the kill-switch apply), before the user relies on
/// it. Nothing about the wallet is sent: no address, only "what is your latest block".
/// </summary>
public static class EndpointProbe
{
    private static HttpClient Http => PublicHttp.For(PublicHttp.NetworkPurpose.ChainData);

    public static async Task<EndpointCheck> CheckAsync(string symbol, string baseUrl, CancellationToken ct = default)
    {
        var root = baseUrl.TrimEnd('/');
        var clock = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            switch (symbol.ToUpperInvariant())
            {
                case "BTC" or "LTC":
                {
                    using var res = await Http.GetAsync($"{root}/blocks/tip/height", deadline.Token);
                    var text = await res.Content.ReadAsStringAsync(deadline.Token);

                    // A server of another network answers just as readily, and every address on it is empty.
                    using var first = await Http.GetAsync($"{root}/block-height/0", deadline.Token);
                    var genesis = symbol.Equals("LTC", StringComparison.OrdinalIgnoreCase)
                        ? NBitcoin.Altcoins.Litecoin.Instance.Mainnet.GenesisHash
                        : NBitcoin.Network.Main.GenesisHash;
                    if (first.IsSuccessStatusCode &&
                        NBitcoin.uint256.TryParse((await first.Content.ReadAsStringAsync(deadline.Token)).Trim(), out var held) && held != genesis)
                        return new EndpointCheck(false, Elapsed(clock), null, "another network", OtherNetwork: true);

                    return res.IsSuccessStatusCode && long.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var height)
                        ? new EndpointCheck(true, Elapsed(clock), height, string.Empty)
                        : new EndpointCheck(false, Elapsed(clock), null, $"HTTP {(int)res.StatusCode}");
                }

                case "ETH":
                {
                    using var body = new StringContent(
                        """{"jsonrpc":"2.0","method":"eth_blockNumber","params":[],"id":1}""", Encoding.UTF8, "application/json");
                    using var res = await Http.PostAsync(root, body, deadline.Token);
                    var text = await res.Content.ReadAsStringAsync(deadline.Token);
                    return res.IsSuccessStatusCode && EthHeight(text) is { } height
                        ? new EndpointCheck(true, Elapsed(clock), height, string.Empty)
                        : new EndpointCheck(false, Elapsed(clock), null, $"HTTP {(int)res.StatusCode}");
                }

                default:
                {
                    // No common cheap question for the others: any answer that is not a server error
                    // means something is there and talking.
                    using var res = await Http.GetAsync(root, deadline.Token);
                    return (int)res.StatusCode < 500
                        ? new EndpointCheck(true, Elapsed(clock), null, string.Empty)
                        : new EndpointCheck(false, Elapsed(clock), null, $"HTTP {(int)res.StatusCode}");
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new EndpointCheck(false, Elapsed(clock), null, "timeout");
        }
        catch (ElectrumCertificateException ex)
        {
            return new EndpointCheck(false, Elapsed(clock), null, ex.Message, ex.Sha256);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or UriFormatException)
        {
            return new EndpointCheck(false, Elapsed(clock), null, ex.Message);
        }
    }

    /// <summary>The block number in an eth_blockNumber answer, or null when it is not one.</summary>
    public static long? EthHeight(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var result) || result.GetString() is not { } hex ||
                !hex.StartsWith("0x", StringComparison.Ordinal))
                return null;
            return long.TryParse(hex.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n) ? n : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static int Elapsed(Stopwatch clock) => (int)clock.ElapsedMilliseconds;
}
