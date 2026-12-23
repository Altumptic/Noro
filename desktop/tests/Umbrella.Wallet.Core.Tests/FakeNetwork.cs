using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// Stands in for every public server at once. It takes the place of the wallet's one shared client, so
/// the code under test is the shipped code — the same readers, the same order of servers — and only the
/// answers are made up. Whatever <see cref="Answer"/> does not answer is refused at once, the way a dead
/// host refuses: definite, so nothing waits and asks again.
///
/// The shared client and the servers chosen per chain are process-wide: use it only in a class of
/// <see cref="SharedAppStateCollection"/>. Make the view model first — building one can rebuild the client.
/// </summary>
internal sealed class FakeNetwork : HttpMessageHandler
{
    private static readonly FieldInfo Shared =
        typeof(PublicHttp).GetField("_shared", BindingFlags.Static | BindingFlags.NonPublic)!;

    private readonly object? _shared;

    /// <summary>The answer to a request, given its address and body; null refuses the connection.</summary>
    public Func<string, string, HttpResponseMessage?> Answer { get; set; }

    /// <summary>Awaited before the answer is given: a server that is slow, or says nothing at all.</summary>
    public Func<string, string, CancellationToken, Task>? Before { get; set; }

    /// <summary>Every request made, in order: "GET https://…" or "POST https://… body".</summary>
    public ConcurrentQueue<string> Asked { get; } = new();

    public FakeNetwork(Func<string, string, HttpResponseMessage?>? answer = null)
    {
        Answer = answer ?? ((_, _) => null);
        _shared = Shared.GetValue(null);
        Shared.SetValue(null, new HttpClient(this, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(20) });
        ChainEndpoints.ClearAll();
        ExplorerHttp.ForgetBenches();
    }

    public int CountOf(string part) => Asked.Count(a => a.Contains(part, StringComparison.OrdinalIgnoreCase));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = request.RequestUri!.ToString();
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
        Asked.Enqueue($"{request.Method} {url} {body}".TrimEnd());
        if (Before is { } before) await before(url, body, ct);
        return Answer(url, body) ??
               throw new HttpRequestException("refused", new SocketException((int)SocketError.ConnectionRefused));
    }

    public static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Status(int code, string body = "") =>
        new((HttpStatusCode)code) { Content = new StringContent(body) };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Shared.SetValue(null, _shared);
            ExplorerHttp.ForgetBenches();
            TestDataIsolation.PointEveryChainAtNothing();
        }

        base.Dispose(disposing);
    }
}
