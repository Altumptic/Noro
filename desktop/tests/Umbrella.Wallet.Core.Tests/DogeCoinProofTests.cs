using NBitcoin;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Core.Utxo;
using Umbrella.Wallet.Infrastructure;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// A Dogecoin signature does not cover what the spent coin is worth: a server that understates one would send
/// the difference to the miner. The sender reads each coin's own transaction and refuses when they disagree.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class DogeCoinProofTests : IDisposable
{
    private const string Phrase =
        "abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon about";
    private const long Held = 500_000_000;   // 5 DOGE

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"noro-doge-{Guid.NewGuid():N}");
    private readonly HdAddressDeriver _deriver = new();

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { /* best effort */ }
    }

    /// <summary>A transaction that paid this wallet's first address, and the coin it made.</summary>
    private (Transaction Source, OwnedUtxo Coin) Funding()
    {
        var path = new UtxoDerivationPath(ChainId.Doge, 0, 0);
        var account = _deriver.DeriveUtxoAccount(Phrase, path);
        var network = HdAddressDeriver.BitcoinLikeParams(ChainId.Doge).Item3;
        var source = network.CreateTransaction();
        source.Inputs.Add(new OutPoint(uint256.Parse(new string('b', 64)), 1));
        source.Outputs.Add(Money.Satoshis(Held), account.ScriptPubKey);
        return (source, new OwnedUtxo(path, account.Address, source.GetHash().ToString(), 0, Held, true));
    }

    private (BitcoinTransactionSender Sender, ScriptedNetwork Network) Wired(
        Func<Transaction, HttpResponseMessage> source)
    {
        var (funding, _) = Funding();
        var network = new ScriptedNetwork((request, _) =>
            request.Method == HttpMethod.Post ? ScriptedNetwork.Json("{\"error\":\"no\"}", 400)
            : request.RequestUri!.Query.Contains("includeHex", StringComparison.Ordinal) ? source(funding)
            : ScriptedNetwork.Json("Transaction not found", 404));
        return (new BitcoinTransactionSender(_deriver, network.Client(), new InstantTime(DateTimeOffset.UtcNow)), network);
    }

    private async Task<(bool Ok, string? Error, ScriptedNetwork Network)> SendAsync(
        Func<Transaction, HttpResponseMessage> source, long claimed = Held)
    {
        var (sender, network) = Wired(source);
        var (ok, error) = await PayAsync(sender, claimed);
        return (ok, error, network);
    }

    private async Task<(bool Ok, string? Error)> PayAsync(BitcoinTransactionSender sender, long claimed = Held)
    {
        var (_, coin) = Funding();
        var to = _deriver.DeriveReceiveAddress(Phrase, ChainId.Doge, 7).Address;
        var request = new UtxoSpendRequest(ChainId.Doge, to, 100_000_000, 1000);
        var (plan, planError) = new HdUtxoSpender(_deriver).PlanSpend(ChainId.Doge, [coin with { ValueSat = claimed }], request);
        Assert.True(plan is not null, planError);

        Directory.CreateDirectory(_directory);
        var (ok, _, error, _) = await sender.SignAndBroadcastHdAsync(
            Phrase, WalletDataKey.For("main", Phrase), new AddressIndexStore(Path.Combine(_directory, "index.json")),
            "DOGE", plan!, request);
        return (ok, error);
    }

    private static HttpResponseMessage Hex(Transaction tx) => ScriptedNetwork.Json($"{{\"hex\":\"{tx.ToHex()}\"}}");

    private static int Posts(ScriptedNetwork network) => network.BodiesTo("/txs/push").Count;

    [Fact]
    public async Task A_coin_that_is_what_the_server_said_is_signed_and_sent()
    {
        var (_, error, network) = await SendAsync(Hex);

        Assert.Equal(1, Posts(network));
        Assert.DoesNotContain("could not be checked", error ?? string.Empty);
    }

    [Fact]
    public async Task An_understated_coin_is_never_signed()
    {
        var (ok, error, network) = await SendAsync(Hex, claimed: Held - 200_000_000);

        Assert.False(ok);
        Assert.Equal(BitcoinTransactionSender.CoinMisstated, error);
        Assert.Equal(0, Posts(network));
    }

    [Fact]
    public async Task A_transaction_that_is_not_the_one_named_is_not_believed()
    {
        var (ok, error, network) = await SendAsync(tx =>
        {
            var other = tx.Clone();
            other.Outputs[0].Value = Money.Satoshis(Held - 200_000_000);
            return Hex(other);
        }, claimed: Held - 200_000_000);

        Assert.False(ok);
        Assert.Equal(BitcoinTransactionSender.CoinMisstated, error);
        Assert.Equal(0, Posts(network));
    }

    [Fact]
    public async Task A_coin_proven_once_is_not_asked_about_again()
    {
        var asked = 0;
        var (sender, network) = Wired(tx => ++asked == 1 ? Hex(tx) : ScriptedNetwork.Json("{}", 429));

        await PayAsync(sender);
        var (_, error) = await PayAsync(sender);

        Assert.Equal(1, asked);
        Assert.Equal(2, Posts(network));
        Assert.NotEqual(BitcoinTransactionSender.CoinUnread, error);
    }

    [Fact]
    public async Task The_server_the_user_chose_is_the_one_asked_and_sent_to()
    {
        var before = ChainEndpoints.OverrideFor("DOGE");
        ChainEndpoints.SetOverride("DOGE", "https://doge.example.org");
        try
        {
            var (_, _, network) = await SendAsync(Hex);

            Assert.Equal(1, Posts(network));
            Assert.All(network.Asked, a => Assert.StartsWith("https://doge.example.org/v1/doge/main/", a.Url));
        }
        finally
        {
            ChainEndpoints.SetOverride("DOGE", before);
        }
    }

    [Theory]
    [InlineData("{\"error\":\"Limits reached\"}", 429)]
    [InlineData("{\"hex\":\"zz\"}", 200)]
    [InlineData("{}", 200)]
    public async Task A_coin_that_cannot_be_checked_is_not_signed(string body, int status)
    {
        var (ok, error, network) = await SendAsync(_ => ScriptedNetwork.Json(body, status));

        Assert.False(ok);
        Assert.Equal(BitcoinTransactionSender.CoinUnread, error);
        Assert.Equal(0, Posts(network));
    }
}
