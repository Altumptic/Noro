using System.Diagnostics;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// With Tor-only armed and Tor down, every request is refused on this machine. BlockCypher is spaced
/// at 400 ms a request, and a Litecoin or Dogecoin scan falls back to it, so each refused lookup still
/// waited its turn first: seven to nine seconds a scan for an answer known at once, on every refresh
/// and every wallet switch (3xpl's 1.1 s spacing added more for single-address balances). The refusal
/// now comes before the wait.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class KillSwitchFailFastTests
{
    [Fact]
    public async Task A_refused_request_does_not_wait_its_turn_at_a_spaced_server()
    {
        var proxyBefore = PublicHttp.ActiveProxy;
        var requireBefore = PublicHttp.RequireProxy;
        try
        {
            PublicHttp.SetProxy(null);
            PublicHttp.SetRequireProxy(true);
            var http = PublicHttp.For(PublicHttp.NetworkPurpose.ChainData);
            Assert.True(PublicHttp.RefusesEveryConnection(http));

            var clock = Stopwatch.StartNew();
            for (var i = 0; i < 20; i++)
            {
                var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
                    ExplorerHttp.GetAsync(http, $"https://api.blockcypher.com/v1/ltc/main/addrs/a{i}/balance", CancellationToken.None));
                Assert.Equal(PublicHttp.KillSwitchRefusal, ex.Message);
            }

            // Spaced, twenty requests take at least 7.6 s. Refused up front, a few milliseconds.
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"took {clock.Elapsed}");
        }
        finally
        {
            PublicHttp.SetRequireProxy(requireBefore);
            PublicHttp.SetProxy(proxyBefore);
        }
    }

    [Fact]
    public async Task A_refused_request_does_not_wait_out_3xpls_spacing_either()
    {
        var proxyBefore = PublicHttp.ActiveProxy;
        var requireBefore = PublicHttp.RequireProxy;
        try
        {
            PublicHttp.SetProxy(null);
            PublicHttp.SetRequireProxy(true);
            var http = PublicHttp.For(PublicHttp.NetworkPurpose.ChainData);

            var clock = Stopwatch.StartNew();
            for (var i = 0; i < 5; i++)
            {
                await Assert.ThrowsAsync<HttpRequestException>(() =>
                    ThreeXpl.GetAsync(http, $"{ThreeXpl.Root}/x{i}", CancellationToken.None));
            }

            // Spaced, five requests take at least 4.4 s.
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"took {clock.Elapsed}");
        }
        finally
        {
            PublicHttp.SetRequireProxy(requireBefore);
            PublicHttp.SetProxy(proxyBefore);
        }
    }

    [Fact]
    public void Only_a_client_built_with_the_kill_switch_and_no_proxy_counts_as_refusing()
    {
        var proxyBefore = PublicHttp.ActiveProxy;
        var requireBefore = PublicHttp.RequireProxy;
        try
        {
            PublicHttp.SetRequireProxy(true);
            PublicHttp.SetProxy("socks5://127.0.0.1:1");
            Assert.False(PublicHttp.RefusesEveryConnection(PublicHttp.For(PublicHttp.NetworkPurpose.ChainData)));

            PublicHttp.SetProxy(null);
            PublicHttp.SetRequireProxy(false);
            Assert.False(PublicHttp.RefusesEveryConnection(PublicHttp.For(PublicHttp.NetworkPurpose.ChainData)));

            using var other = new HttpClient();
            Assert.False(PublicHttp.RefusesEveryConnection(other));
        }
        finally
        {
            PublicHttp.SetRequireProxy(requireBefore);
            PublicHttp.SetProxy(proxyBefore);
        }
    }
}
