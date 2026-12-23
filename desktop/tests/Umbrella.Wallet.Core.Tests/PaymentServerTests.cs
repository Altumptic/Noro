using System.Reflection;
using System.Runtime.CompilerServices;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Infrastructure;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>The review names the server that is handed the payment first (roadmap Q.4).</summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class PaymentServerTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"umbrella-server-{Guid.NewGuid():N}");
    private readonly string? _proxy = PublicHttp.ActiveProxy;
    private readonly bool _relay = BitcoinTransactionSender.PrivateRelay;

    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    private MainViewModel NewViewModel() => new(new EncryptedFileSeedVault(Path.Combine(_directory, "vault.json")));

    public static IEnumerable<object[]> Quotes() => typeof(MainViewModel).GetFields(Hidden)
        .Where(f => f.FieldType.Name.EndsWith("SendQuote", StringComparison.Ordinal))
        .Select(f => new object[] { f.Name });

    /// <summary>A quote with nothing but a coin and, where its sender keeps one, a server.</summary>
    private static bool Review(MainViewModel vm, string field, string symbol = "BTC")
    {
        var info = typeof(MainViewModel).GetField(field, Hidden)!;
        var quote = RuntimeHelpers.GetUninitializedObject(info.FieldType);
        info.FieldType.GetProperty("Symbol")?.SetValue(quote, symbol);
        var server = new[] { "Server", "Rpc", "Horizon" }.Select(info.FieldType.GetProperty).FirstOrDefault(p => p is not null);
        server?.SetValue(quote, "https://quoted.example/rpc");
        info.SetValue(vm, quote);
        vm.HasSendQuote = false;
        vm.HasSendQuote = true;
        return server is not null;
    }

    [Theory]
    [MemberData(nameof(Quotes))]
    public void Every_kind_of_payment_names_a_server_the_wallet_declares(string field)
    {
        PublicHttp.SetProxy(null);
        var vm = NewViewModel();
        Assert.Empty(vm.SendServerNote);

        var quoted = Review(vm, field);
        var host = vm.SendServerNote.Split(' ')[^1].TrimEnd('.');
        Assert.Equal(string.Format(Loc.Instance["route.firstServer"], host), vm.SendServerNote);
        if (quoted) Assert.Equal("quoted.example", host);
        else Assert.True(NetworkCounterpartyCatalog.IsDeclared(host), $"{field}: '{host}' is not in the network catalog");

        vm.HasSendQuote = false;
        Assert.Empty(vm.SendServerNote);
    }

    [Fact]
    public void All_fifteen_quotes_are_found() => Assert.Equal(15, Quotes().Count());

    [Fact]
    public void A_private_broadcast_says_that_a_random_node_comes_first()
    {
        var vm = NewViewModel();
        BitcoinTransactionSender.PrivateRelay = true;
        PublicHttp.SetProxy("socks5://127.0.0.1:1");

        foreach (var (symbol, relayed) in new[] { ("BTC", true), ("LTC", true), ("DOGE", true), ("BCH", false) })
        {
            Review(vm, "_btcQuote", symbol);
            var host = new Uri(BitcoinTransactionSender.FirstServer(symbol)).Host;
            Assert.Equal(string.Format(Loc.Instance[relayed ? "route.firstNode" : "route.firstServer"], host), vm.SendServerNote);
        }

        // Switched off, the server gets it directly.
        BitcoinTransactionSender.PrivateRelay = false;
        Review(vm, "_btcQuote");
        Assert.Equal(string.Format(Loc.Instance["route.firstServer"], new Uri(BitcoinTransactionSender.FirstServer("BTC")).Host), vm.SendServerNote);
    }

    [Fact]
    public void A_server_the_user_chose_is_the_one_named()
    {
        PublicHttp.SetProxy(null);
        var before = ChainEndpoints.OverrideFor("LTC");
        try
        {
            ChainEndpoints.SetOverride("LTC", "https://my-own.example");
            var vm = NewViewModel();   // loads the saved choices first
            ChainEndpoints.SetOverride("LTC", "https://my-own.example");
            Review(vm, "_btcQuote", "LTC");
            Assert.Contains("my-own.example", vm.SendServerNote);
        }
        finally
        {
            ChainEndpoints.SetOverride("LTC", before);
        }
    }

    public void Dispose()
    {
        PublicHttp.SetProxy(_proxy);
        BitcoinTransactionSender.PrivateRelay = _relay;
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
