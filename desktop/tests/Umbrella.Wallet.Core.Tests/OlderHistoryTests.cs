using System.Net;
using System.Net.Sockets;
using System.Text;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>The pages behind the first (roadmap P1.4): each asked for once, only when asked, to the beginning.</summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class OlderHistoryTests : IDisposable
{
    // The suite runs with every request refused; the only server here is on this machine.
    public OlderHistoryTests() => PublicHttp.SetRequireProxy(false);

    public void Dispose() => TestDataIsolation.GoOffline();

    private const string Me = "bc1qme";

    private static string Tx(int n) =>
        $$"""{"txid":"tx{{n}}","status":{"confirmed":true,"block_time":{{2_000_000_000 - n}}},"vin":[],"vout":[{"scriptpubkey_address":"{{Me}}","value":1000}]}""";

    private static string Page(int from, int count) => $"[{string.Join(',', Enumerable.Range(from, count).Select(Tx))}]";

    [Fact]
    public async Task Bitcoin_is_read_back_to_its_first_transaction_a_page_at_a_time()
    {
        var refuse = false;
        var asked = new List<string>();
        using var server = new Server(path =>
        {
            lock (asked) asked.Add(path);
            return refuse ? null : path switch
            {
                $"/address/{Me}/txs" => Page(0, 25),
                $"/address/{Me}/txs/chain/tx24" => Page(25, 25),
                $"/address/{Me}/txs/chain/tx49" => Page(50, 3),
                _ => null,
            };
        });
        var client = new OnChainHistoryClient();

        Assert.Equal(25, (await client.GetEsploraAsync(server.Root, Me, "BTC", "https://x/")).Rows.Count);
        Assert.True(client.HasOlder);
        Assert.Single(asked);   // nothing older is asked for before the user asks

        var second = await client.ReadOlderAsync();
        Assert.Equal(("tx25", 25, true), (second.Rows[0].Hash, second.Rows.Count, second.Complete));

        // A refresh reads the first page again and does not send the user back to page two.
        await client.GetEsploraAsync(server.Root, Me, "BTC", "https://x/");

        // A refusal loses nothing: the same page is asked for next time.
        refuse = true;
        var refused = await client.ReadOlderAsync();
        Assert.Equal((0, false), (refused.Rows.Count, refused.Complete));
        Assert.True(client.HasOlder);
        refuse = false;

        var last = await client.ReadOlderAsync();
        Assert.Equal(["tx50", "tx51", "tx52"], last.Rows.Select(r => r.Hash));
        Assert.False(client.HasOlder);
    }

    [Fact]
    public void A_page_that_is_not_full_is_the_last()
    {
        Assert.Null(OnChainHistoryClient.EsploraNext(Page(0, 24)));
        Assert.Equal("tx24", OnChainHistoryClient.EsploraNext(Page(0, 25)));
        Assert.Equal("abc", OnChainHistoryClient.TronNext("""{"data":[],"meta":{"fingerprint":"abc"}}"""));
        Assert.Null(OnChainHistoryClient.TronNext("""{"data":[],"meta":{"at":1}}"""));
    }

    private sealed class Server : IDisposable
    {
        private readonly HttpListener _listener = new();

        public Server(Func<string, string?> answer)
        {
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                Root = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
            }

            _listener.Prefixes.Add(Root + "/");
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext context;
                    try { context = await _listener.GetContextAsync(); }
                    catch (Exception) when (!_listener.IsListening) { return; }
                    var body = answer(context.Request.Url!.AbsolutePath);
                    context.Response.StatusCode = body is null ? 400 : 200;
                    await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(body ?? ""));
                    context.Response.Close();
                }
            });
        }

        public string Root { get; }

        public void Dispose() => _listener.Close();
    }
}
