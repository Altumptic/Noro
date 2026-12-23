using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Infrastructure.Network;
using Xunit.Abstractions;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>A public Electrum server against a public Esplora one (roadmap P1.5). <c>Category=Live</c>: CI skips it.</summary>
[Trait("Category", "Live")]
[Collection(LiveNetworkCollection.Name)]
public sealed class ElectrumLiveTests(ITestOutputHelper output)
{
    private const string Electrum = "ssl://electrum.blockstream.info:50002";
    private const string Esplora = "https://blockstream.info/api";

    // A public vanity address (it spells pi), never a wallet of ours: it holds coins to compare and its history
    // is short enough for a public Esplora to answer in time (a busy address is not).
    private const string Address = "3P14159f73E4gFr7JterCCQh9QjiTjiZrG";

    [Fact]
    public async Task An_electrum_server_and_an_esplora_one_say_the_same()
    {
        PublicHttp.SetProxy(null);
        PublicHttp.SetRequireProxy(false);
        ChainEndpoints.ClearAll();

        var check = await EndpointProbe.CheckAsync("BTC", Electrum);
        Assert.True(check.Ok, check.Problem);
        output.WriteLine($"block {check.BlockHeight}, {check.Milliseconds} ms");

        var a = await new EsploraUtxoExplorer(Electrum).GetUtxosAsync(Address, default);
        var b = await new EsploraUtxoExplorer(Esplora).GetUtxosAsync(Address, default);
        Assert.Equal(b.Where(c => c.Confirmed).OrderBy(c => c.TxId).ThenBy(c => c.Vout), a.Where(c => c.Confirmed).OrderBy(c => c.TxId).ThenBy(c => c.Vout));

        var own = new HashSet<string> { Address };
        var client = new OnChainHistoryClient();
        var x = await client.GetEsploraAsync(Electrum, Address, own, "BTC", "", default);
        var y = await client.GetEsploraAsync(Esplora, Address, own, "BTC", "", default);
        // A page is 25 over Electrum; a public Esplora may put more on its first one. Every entry of the
        // Electrum page must read the same there.
        Assert.Equal(Math.Min(25, y.Count), x.Count);
        Assert.Subset(y.Select(t => (t.Hash, t.Kind, t.Amount)).ToHashSet(), x.Select(t => (t.Hash, t.Kind, t.Amount)).ToHashSet());
        Assert.NotEmpty(a);
        output.WriteLine($"{a.Count} coins, {x.Count} transactions agree");
    }
}
