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
    private const string Esplora = "https://mempool.space/api";

    // The BIP-173 example address: public, used by many, never a wallet of ours.
    private const string Address = "bc1qw508d6qejxtdg4y5r3zarvary0c5xw7kv8f3t4";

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
        // The newest page of each. An Electrum server is paged by 25 (ElectrumHandler); mempool.space
        // gives more on its first page, so the Electrum rows must all be among them, not equal them.
        Assert.Equal(25, x.Count);
        var theirs = y.Select(t => (t.Hash, t.Kind, t.Amount)).ToHashSet();
        Assert.All(x, t => Assert.Contains((t.Hash, t.Kind, t.Amount), theirs));
        output.WriteLine($"{a.Count} coins, {x.Count} transactions agree");
    }
}
