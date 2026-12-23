using System.Numerics;
using System.Text.Json;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// Two things a Nano node must not be able to do to a payment: change what is sent by reporting a wrong
/// balance (a send block says what is LEFT), and make a block that may have gone out look refused. The
/// node here is scripted and hashes blocks the way a real one does.
/// </summary>
public sealed class NanoSendCheckTests
{
    private static readonly byte[] Key =
        Convert.FromHexString("781186FB9EF17DB6E3D1056550D9FAE5D5BBADA6A6BC370E4CBB938B1DC71DA3");

    private static readonly byte[] PublicKey = NanoAccounts.PublicKey(Key);
    private static readonly string Me = NanoAccounts.Address(PublicKey);
    private static readonly BigInteger Xno = BigInteger.Pow(10, 30);

    private const string To = "nano_1natrium1o3z5519ifou7xii8crpxpk8y65qmkih8e8bpsjri651oza8imdd";
    private static readonly byte[] Representative = NanoAccounts.TryDecode(To)!;
    private static readonly byte[] Earlier = Enumerable.Repeat((byte)0x11, 32).ToArray();
    private static readonly byte[] Link = Enumerable.Repeat((byte)0x22, 32).ToArray();
    private static readonly byte[] Waiting = Enumerable.Repeat((byte)0x33, 32).ToArray();

    /// <summary>The account's latest block, holding 5 XNO.</summary>
    private static readonly byte[] Frontier = NanoBlocks.Hash(PublicKey, Earlier, Representative, 5 * Xno, Link);

    /// <summary>What the fake node says. The honest defaults are the account as it really is.</summary>
    private sealed class Node
    {
        public BigInteger Reported = 5 * Xno;
        public BigInteger InLatestBlock = 5 * Xno;
        public string LatestType = "state";
        public string Receivable = """{"blocks":""}""";

        /// <summary>What <c>process</c> answers; null hashes the block and takes it, as a node does.</summary>
        public Func<HttpResponseMessage>? Process;

        /// <summary>Whether a block that was published can be read back afterwards.</summary>
        public bool Holds;

        public List<JsonElement> Published { get; } = [];
        public ScriptedNetwork Network { get; }
        public InstantTime Clock { get; } = new(DateTimeOffset.UnixEpoch);

        public Node() => Network = new ScriptedNetwork((_, body) => Answer(body));

        public NanoSender Sender() => new(Network.Client(), Clock, (_, _, _) => 0UL);

        private HttpResponseMessage Answer(string body)
        {
            var request = JsonDocument.Parse(body).RootElement;
            switch (request.GetProperty("action").GetString())
            {
                case "account_info":
                    return ScriptedNetwork.Json(
                        $$"""{"frontier":"{{Convert.ToHexString(Frontier)}}","balance":"{{Reported}}","representative":"{{To}}"}""");
                case "receivable":
                    return ScriptedNetwork.Json(Receivable);
                case "block_info":
                    var asked = request.GetProperty("hash").GetString()!;
                    if (asked == Convert.ToHexString(Frontier))
                        return Block(LatestType, Earlier, InLatestBlock, Link);
                    var sent = Published.FirstOrDefault(p => Hash(p) == asked);
                    return Holds && sent.ValueKind == JsonValueKind.Object
                        ? Block("state", Convert.FromHexString(sent.GetProperty("previous").GetString()!),
                            BigInteger.Parse(sent.GetProperty("balance").GetString()!),
                            Convert.FromHexString(sent.GetProperty("link").GetString()!))
                        : ScriptedNetwork.Json("""{"error":"Block not found"}""");
                case "process":
                    var block = request.GetProperty("block").Clone();
                    Published.Add(block);
                    return Process?.Invoke() ?? ScriptedNetwork.Json($$"""{"hash":"{{Hash(block)}}"}""");
                default:
                    return ScriptedNetwork.Json("""{"error":"Unknown command"}""");
            }
        }

        private static HttpResponseMessage Block(string type, byte[] previous, BigInteger balance, byte[] link) =>
            ScriptedNetwork.Json($$$"""
                {"contents":{"type":"{{{type}}}","account":"{{{Me}}}","previous":"{{{Convert.ToHexString(previous)}}}",
                 "representative":"{{{To}}}","balance":"{{{balance}}}","link":"{{{Convert.ToHexString(link)}}}"}}
                """);

        public static string Hash(JsonElement block) => Convert.ToHexString(NanoBlocks.Hash(
            PublicKey,
            Convert.FromHexString(block.GetProperty("previous").GetString()!),
            Representative,
            BigInteger.Parse(block.GetProperty("balance").GetString()!),
            Convert.FromHexString(block.GetProperty("link").GetString()!)));
    }

    private static async Task<NanoSendResult> SendOneAsync(Node node)
    {
        var sender = node.Sender();
        var (quote, error) = await sender.PrepareAsync(Me, To, 1m);
        Assert.True(quote is not null, error);
        return await sender.SendAsync(Key, quote);
    }

    [Fact]
    public async Task A_send_leaves_exactly_the_balance_of_the_latest_block_less_the_amount()
    {
        var node = new Node();

        var result = await SendOneAsync(node);

        Assert.True(result.Ok, result.Error);
        var block = Assert.Single(node.Published);
        Assert.Equal((4 * Xno).ToString(), block.GetProperty("balance").GetString());
        Assert.Equal(Node.Hash(block), result.Hash);
    }

    [Theory]
    // The node's figure is lower than its own latest block says: 4 XNO would go instead of 1.
    [InlineData(2, 5, "state")]
    // Both figures lowered: the block then no longer hashes to the frontier it is claimed to be.
    [InlineData(2, 2, "state")]
    // An old-style block does not state a balance this way, so nothing can be proven from it.
    [InlineData(5, 5, "receive")]
    public async Task A_balance_the_latest_block_does_not_prove_stops_the_send(int reported, int inBlock, string type)
    {
        var node = new Node { Reported = reported * Xno, InLatestBlock = inBlock * Xno, LatestType = type };

        var (quote, error) = await node.Sender().PrepareAsync(Me, To, 1m);

        Assert.Null(quote);
        Assert.Contains("Nothing was sent", error);
    }

    [Theory]
    [InlineData(429, """{"error":"Rate limit reached"}""")]
    [InlineData(502, """{"error":"Bad gateway"}""")]
    [InlineData(429, """{"error":"Fork"}""")]
    [InlineData(503, "<html>Service unavailable</html>")]
    [InlineData(200, """{"error":"Unable to reach the node"}""")]
    [InlineData(200, """{"error":"Gap previous block"}""")]
    [InlineData(200, """{"hash":"0000000000000000000000000000000000000000000000000000000000000000"}""")]
    public async Task An_answer_that_does_not_decide_is_unclear_after_looking_the_block_up(int status, string body)
    {
        var node = new Node { Process = () => ScriptedNetwork.Json(body, status) };

        var result = await SendOneAsync(node);

        Assert.False(result.Ok);
        Assert.True(result.Unclear);
        Assert.Contains("Check the account before sending again", result.Error);
        Assert.Equal(Node.Hash(Assert.Single(node.Published)), result.Hash);   // published once, id kept
        Assert.Equal(3, node.Clock.Waits.Count);
    }

    [Theory]
    [InlineData(429, """{"error":"Rate limit reached"}""")]
    [InlineData(200, "<html>oops</html>")]
    public async Task A_block_the_node_turns_out_to_hold_was_sent(int status, string body)
    {
        var node = new Node { Process = () => ScriptedNetwork.Json(body, status), Holds = true };

        var result = await SendOneAsync(node);

        Assert.True(result.Ok, result.Error);
        Assert.Equal(Node.Hash(Assert.Single(node.Published)), result.Hash);
    }

    [Fact]
    public async Task A_node_that_already_has_the_block_has_sent_it()
    {
        var node = new Node { Process = () => ScriptedNetwork.Json("""{"error":"Old block"}""") };

        var result = await SendOneAsync(node);

        Assert.True(result.Ok, result.Error);
    }

    [Fact]
    public async Task The_nodes_own_verdict_on_the_block_is_a_refusal()
    {
        var node = new Node { Process = () => ScriptedNetwork.Json("""{"error":"Fork"}""") };

        var result = await SendOneAsync(node);

        Assert.False(result.Ok);
        Assert.False(result.Unclear);
        Assert.Null(result.Hash);
        Assert.Contains("refused", result.Error);
        Assert.Empty(node.Clock.Waits);
    }

    [Fact]
    public async Task A_payment_that_could_not_pocket_first_is_not_reported_as_possibly_sent()
    {
        // 5 XNO held, 6 to send, 2 waiting: the receive goes first and its answer is lost.
        var node = new Node
        {
            Receivable = $$$"""{"blocks":{"{{{Convert.ToHexString(Waiting)}}}":"{{{2 * Xno}}}"}}""",
            Process = () => ScriptedNetwork.Html("<html>bad gateway</html>", 502),
        };
        var sender = node.Sender();
        var (quote, error) = await sender.PrepareAsync(Me, To, 6m);
        Assert.True(quote is not null, error);

        var result = await sender.SendAsync(Key, quote);

        Assert.False(result.Ok);
        Assert.False(result.Unclear);
        Assert.Contains("your payment was not sent", result.Error);
        Assert.Single(node.Published);   // the send block was never built
    }
}
