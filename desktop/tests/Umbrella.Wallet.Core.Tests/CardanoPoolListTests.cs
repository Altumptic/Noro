using System.Net;
using System.Text;
using System.Text.Json;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// The Cardano pool list: asked about 80 pools at once, the free index took over a minute and the screen had no
/// pools at all (seen live, 2026-12-23). It is asked in small groups.
/// </summary>
public sealed class CardanoPoolListTests
{
    private sealed class Index(Func<int, bool> answers) : HttpMessageHandler
    {
        public List<int> Groups { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("pool_list", StringComparison.Ordinal))
            {
                return Json(Enumerable.Range(0, 100).Select(i => new
                {
                    pool_id_bech32 = $"pool{i:000}",
                    ticker = "T",
                    margin = 0.01,
                    fixed_cost = "340000000",
                    active_stake = (1_000_000 - i).ToString(),
                    pool_status = "registered",
                    retiring_epoch = (int?)null,
                }));
            }

            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var ids = body.RootElement.GetProperty("_pool_bech32_ids").EnumerateArray().Select(e => e.GetString()!).ToList();
            int number;
            lock (Groups)
            {
                number = Groups.Count;
                Groups.Add(ids.Count);
            }

            return answers(number)
                ? Json(ids.Select(id => new { pool_id_bech32 = id, live_saturation = 40.0 }))
                : new HttpResponseMessage(HttpStatusCode.GatewayTimeout);
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json"),
        };
    }

    [Fact]
    public async Task The_details_are_asked_in_groups_small_enough_to_be_answered()
    {
        var index = new Index(_ => true);

        var pools = await new CardanoStakingClient(new HttpClient(index)).PoolsAsync();

        Assert.Equal(40, pools.Count);
        Assert.Equal(80, index.Groups.Sum());
        Assert.All(index.Groups, size => Assert.InRange(size, 1, 30));
    }

    [Fact]
    public async Task One_group_without_an_answer_does_not_empty_the_list()
    {
        var index = new Index(number => number != 0);

        var pools = await new CardanoStakingClient(new HttpClient(index)).PoolsAsync();

        Assert.NotEmpty(pools);
        Assert.All(pools, p => Assert.Equal(40m, p.Saturation));
    }
}
