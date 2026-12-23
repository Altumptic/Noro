using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// monero-wallet-rpc takes its route once, as <c>--proxy</c> on its command line. Before these checks, a
/// route change while it ran (Tor switched on, Tor-only armed, a custom proxy) moved every other request
/// of the wallet but left the daemon syncing with its node from the real IP address, while the status
/// line said the IP was hidden. The service now stops the daemon whenever the route it was launched
/// with is no longer the wallet's route, and <see cref="MoneroRpcService.StartAsync"/> launches it again
/// on the current one.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class MoneroRouteChangeTests
{
    private const string Tor = "socks5://127.0.0.1:9150";
    private const string TorOtherPort = "socks5://127.0.0.1:9250";

    [Theory]
    // launched with, active now, kill-switch → must stop
    [InlineData(null, null, false, false)]            // direct, still direct
    [InlineData(Tor, Tor, false, false)]              // Tor, still the same Tor
    [InlineData(Tor, Tor, true, false)]               // Tor, kill-switch armed: already safe
    [InlineData(null, Tor, false, true)]              // Tor switched on while the daemon ran direct
    [InlineData(null, null, true, true)]              // Tor-only armed while the daemon ran direct
    [InlineData(Tor, null, false, true)]              // Tor switched off: follow the user's route
    [InlineData(Tor, TorOtherPort, false, true)]      // Tor restarted on another port
    public void A_daemon_runs_only_on_the_route_it_was_launched_with(
        string? launched, string? active, bool requireProxy, bool expectedStale)
    {
        Assert.Equal(expectedStale, MoneroRpcService.RouteIsStale(launched, active, requireProxy));
    }

    [Fact]
    public void Every_route_change_is_announced()
    {
        var proxyBefore = PublicHttp.ActiveProxy;
        var requireBefore = PublicHttp.RequireProxy;
        var raised = 0;
        void Count() => raised++;
        PublicHttp.RouteChanged += Count;
        try
        {
            PublicHttp.SetProxy("socks5://127.0.0.1:1");
            Assert.Equal(1, raised);

            PublicHttp.SetRequireProxy(!requireBefore);
            Assert.Equal(2, raised);

            // Setting the kill-switch to the value it already has is not a change.
            PublicHttp.SetRequireProxy(!requireBefore);
            Assert.Equal(2, raised);
        }
        finally
        {
            PublicHttp.RouteChanged -= Count;
            PublicHttp.SetRequireProxy(requireBefore);
            PublicHttp.SetProxy(proxyBefore);
        }
    }

    [Fact]
    public void A_service_that_is_not_running_is_not_stopped_by_a_route_change()
    {
        var proxyBefore = PublicHttp.ActiveProxy;
        using var service = new MoneroRpcService();
        var stopped = 0;
        service.StoppedForRouteChange += () => stopped++;
        try
        {
            PublicHttp.SetProxy("socks5://127.0.0.1:1");
            Assert.Equal(0, stopped);
            Assert.False(service.IsRunning);
        }
        finally
        {
            PublicHttp.SetProxy(proxyBefore);
        }
    }
}
