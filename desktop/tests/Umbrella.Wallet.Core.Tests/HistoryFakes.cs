using System.Net;
using System.Text;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>Explorers that answer from a function, so a history read never leaves this process.</summary>
internal sealed class FakeExplorers : HttpMessageHandler
{
    private readonly Func<string, string, (int Status, string Body)?> _answer;
    private readonly List<string> _asked = [];

    /// <param name="answer">Given the URL and the request's body; null is a server that does not answer.</param>
    public FakeExplorers(Func<string, string, (int Status, string Body)?> answer) => _answer = answer;

    /// <summary>Every request made: the URL, then the body when there was one.</summary>
    public IReadOnlyList<string> Asked
    {
        get { lock (_asked) return _asked.ToList(); }
    }

    public HttpClient Client => new(this, disposeHandler: false);

    public static (int, string) Ok(string body) => (200, body);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.AbsoluteUri;
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (_asked) _asked.Add(body.Length > 0 ? url + " " + body : url);
        if (_answer(url, body) is not { } answer) throw new HttpRequestException("no answer");
        return new HttpResponseMessage((HttpStatusCode)answer.Status)
        {
            Content = new StringContent(answer.Body, Encoding.UTF8, "application/json"),
        };
    }
}

/// <summary>
/// Readers that ask the shipped servers (through a fake) rather than the address every test points them at,
/// and put that back afterwards.
/// </summary>
public abstract class ShippedServers : IDisposable
{
    protected ShippedServers()
    {
        ChainEndpoints.ClearAll();
        ExplorerHttp.ForgetBenches();
    }

    public void Dispose()
    {
        ExplorerHttp.ForgetBenches();
        TestDataIsolation.GoOffline();
        GC.SuppressFinalize(this);
    }
}
