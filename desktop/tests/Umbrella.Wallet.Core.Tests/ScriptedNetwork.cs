using System.Net;
using System.Text;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>A server for a sender's tests: answers each request by a rule and keeps what it was asked, so a
/// test can say how many times a signed transaction went out and with which bytes. Nothing reaches a network.</summary>
internal sealed class ScriptedNetwork(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
{
    public List<(string Url, string Body)> Asked { get; } = [];

    public HttpClient Client() => new(this) { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>The bodies sent to addresses containing <paramref name="part"/>.</summary>
    public List<string> BodiesTo(string part) =>
        Asked.Where(a => a.Url.Contains(part, StringComparison.Ordinal)).Select(a => a.Body).ToList();

    public static HttpResponseMessage Json(string body, int status = 200) =>
        new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Html(string body, int status = 200) =>
        new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "text/html") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (Asked) Asked.Add((request.RequestUri!.ToString(), body));
        return answer(request, body);
    }
}

/// <summary>A clock whose waits are over at once, and which remembers them: a sender that asks again after
/// two and then five seconds is tested in no time.</summary>
internal sealed class InstantTime(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public List<TimeSpan> Waits { get; } = [];

    public override DateTimeOffset GetUtcNow() => _now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Waits.Add(dueTime);
        _now += dueTime;
        ThreadPool.QueueUserWorkItem(_ => callback(state));
        return new Done();
    }

    private sealed class Done : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
