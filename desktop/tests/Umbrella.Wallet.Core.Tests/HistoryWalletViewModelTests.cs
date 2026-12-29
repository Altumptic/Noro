using System.Text.RegularExpressions;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.Infrastructure;
using Umbrella.Wallet.Infrastructure.Network;
using static Umbrella.Wallet.Core.Tests.FakeExplorers;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// History as the Activity screen reads it: the older pages belong to the open wallet and go with it, a source
/// that did not answer is named rather than passed over, and a swap keeps both of its sides.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class HistoryWalletViewModelTests : IDisposable
{
    private const string Password = "umbrella-history-pages-2026";
    private const string DuressPassword = "umbrella-history-decoy-pw-2026";
    private const string DecoyPhrase = "legal winner thank year wave sausage worth useful legal winner thank yellow";
    private const string Watched = "bc1qcr8te4kr609gcawutmrza0j4xv80jy8z306fyu";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"umbrella-history-vm-{Guid.NewGuid():N}");
    private string VaultPath => Path.Combine(_dir, "vault.json");

    public void Dispose()
    {
        TestDataIsolation.RestoreBaselineSettings();
        new HistoryStore().Clear();
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch { /* best effort */ }
    }

    private MainViewModel NewViewModel(FakeExplorers net)
    {
        TestDataIsolation.RestoreBaselineSettings();
        return new MainViewModel(new EncryptedFileSeedVault(VaultPath))
        {
            HistoryForTest = () => new WalletHistory(net.Client),
        };
    }

    /// <summary>The history read starts after the unlock returns; wait for it to start and finish.</summary>
    private static async Task HistoryReadAsync(MainViewModel vm)
    {
        for (var i = 0; i < 100 && !vm.HistoryLoading && !vm.HistorySynced; i++) await Task.Delay(100);
        for (var i = 0; i < 900 && vm.HistoryLoading; i++) await Task.Delay(100);
        Assert.False(vm.HistoryLoading);
    }

    /// <summary>Presses "show more" until every row read is on screen, when "load older" is offered.</summary>
    private static void ShowEverything(MainViewModel vm)
    {
        for (var i = 0; i < 50 && !vm.CanLoadOlder; i++) vm.ShowMoreActivityCommand.Execute(null);
    }

    // Bitcoin and Litecoin over Esplora (a full page, so there is more), XRP with a marker and Nano with a
    // "previous" block: a cursor in each of the three readers a wallet has.
    private static (int, string)? PagedExplorers(string url, string body)
    {
        if (Regex.Match(url, "/address/([^/?]+)/txs(/chain/.*)?$") is { Success: true } esplora)
        {
            var address = esplora.Groups[1].Value;
            if (esplora.Groups[2].Success) return Ok("[]");
            return Ok("[" + string.Join(',', Enumerable.Range(0, 25).Select(n =>
                $$"""{"txid":"{{address}}-{{n}}","status":{"confirmed":true,"block_time":{{1_700_000_000 - n}}},"vin":[],"vout":[{"scriptpubkey_address":"{{address}}","value":1000}]}""")) + "]");
        }

        if (body.Contains("\"account_tx\""))
        {
            var account = Regex.Match(body, "\"account\":\"([^\"]+)\"").Groups[1].Value;
            var marker = body.Contains("\"marker\"") ? "" : ",\"marker\":{\"ledger\":1,\"seq\":1}";
            var txs = body.Contains("\"marker\"") ? "" :
                $$"""{"validated":true,"tx_json":{"TransactionType":"Payment","Account":"rPayer","Destination":"{{account}}","date":700000000},"meta":{"TransactionResult":"tesSUCCESS","delivered_amount":"1000000"},"hash":"xrp-{{account}}"}""";
            return Ok($$"""{"result":{"status":"success","transactions":[{{txs}}]{{marker}}} }""");
        }

        if (body.Contains("\"account_history\""))
        {
            return Ok(body.Contains("\"head\"")
                ? """{"history":[]}"""
                : """{"history":[],"previous":"BLOCK"}""");
        }

        return null;
    }

    private static HashSet<string> AddressesAsked(IEnumerable<string> asked) =>
        asked.SelectMany(q => Regex.Matches(q, "/address/([^/?]+)/txs|\"account\":\"([^\"]+)\""))
            .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
            .ToHashSet(StringComparer.Ordinal);

    [Fact]
    public async Task Another_wallet_is_never_asked_about_with_the_previous_wallets_pages()
    {
        var net = new FakeExplorers(PagedExplorers);
        var vm = NewViewModel(net);
        vm.Password = Password;
        vm.ConfirmPassword = Password;
        await vm.CreateWalletCommand.ExecuteAsync(null);
        vm.ConfirmPhraseBackupCommand.Execute(null);
        await HistoryReadAsync(vm);
        await new EncryptedFileSeedVault(VaultPath).AddDuressWalletAsync(Password, DecoyPhrase, DuressPassword);

        // The owner's wallet has read page one, and has a page two to offer.
        ShowEverything(vm);
        Assert.True(vm.CanLoadOlder);
        var owners = AddressesAsked(net.Asked);
        Assert.Contains(owners, a => a.StartsWith('r'));           // XRP
        Assert.Contains(owners, a => a.StartsWith("nano_"));       // Nano
        Assert.Contains(owners, a => a.StartsWith("bc1"));         // Bitcoin

        // Another wallet, before page two was ever asked for.
        vm.LockVault();
        Assert.False(vm.CanLoadOlder);
        vm.Password = DuressPassword;
        await vm.UnlockCommand.ExecuteAsync(null);
        Assert.True(vm.IsUnlocked);
        var before = net.Asked.Count;
        await HistoryReadAsync(vm);
        ShowEverything(vm);
        Assert.True(vm.CanLoadOlder);
        await vm.LoadOlderHistoryCommand.ExecuteAsync(null);

        var afterSwitch = net.Asked.Skip(before).ToList();
        Assert.Contains(afterSwitch, q => q.Contains("/txs/chain/"));   // the decoy's own page two was read
        Assert.Contains(afterSwitch, q => q.Contains("\"marker\""));
        Assert.DoesNotContain(afterSwitch, q => owners.Any(q.Contains));

        // Clearing the history forgets the places too.
        vm.ClearHistoryCommand.Execute(null);
        Assert.False(vm.CanLoadOlder);
    }

    [Fact]
    public async Task A_refresh_names_the_coin_nobody_answered_about_and_keeps_what_was_read()
    {
        var answering = true;
        var net = new FakeExplorers((url, _) => answering && url.EndsWith($"/address/{Watched}/txs", StringComparison.Ordinal)
            ? Ok($$"""[{"txid":"w1","status":{"confirmed":true,"block_time":1700000000},"vin":[],"vout":[{"scriptpubkey_address":"{{Watched}}","value":1000}]}]""")
            : null);
        var vm = NewViewModel(net);
        vm.GoToWatchCommand.Execute(null);
        vm.WatchSpecInput = Watched;
        vm.Password = Password;
        vm.ConfirmPassword = Password;
        await vm.ImportWatchWalletCommand.ExecuteAsync(null);
        await BackgroundRefresh.SettleAsync(vm);
        await HistoryReadAsync(vm);

        await vm.RefreshHistoryCommand.ExecuteAsync(null);
        Assert.Equal((Loc.Instance["activity.synced"], false), (vm.Toast, vm.ToastIsError));
        Assert.False(vm.HasHistoryStale);
        var synced = vm.LastHistorySync;

        answering = false;
        await vm.RefreshHistoryCommand.ExecuteAsync(null);

        Assert.Equal("BTC", vm.HistoryStaleCoins);
        Assert.Equal((string.Format(Loc.Instance["activity.stale"], "BTC"), true), (vm.Toast, vm.ToastIsError));
        Assert.True(vm.HasHistoryGaps);
        Assert.Contains(vm.HistoryStaleNote, vm.HistoryGapNote);
        Assert.Contains(vm.Transactions, r => r.TxId == "w1");
        Assert.Equal(synced, vm.LastHistorySync);

        answering = true;
        await vm.RefreshHistoryCommand.ExecuteAsync(null);
        Assert.False(vm.HasHistoryStale);

        vm.LockVault();
        Assert.Equal(string.Empty, vm.HistoryStaleCoins);
    }

    [Fact]
    public async Task Both_sides_of_a_swap_are_listed_though_they_share_a_transaction()
    {
        var net = new FakeExplorers((_, _) => null);
        var vm = NewViewModel(net);
        vm.Password = Password;
        vm.ConfirmPassword = Password;
        await vm.CreateWalletCommand.ExecuteAsync(null);
        vm.ConfirmPhraseBackupCommand.Execute(null);
        await HistoryReadAsync(vm);

        var phrase = await new EncryptedFileSeedVault(VaultPath).UnlockAsync(Password);
        const string link = "https://etherscan.io/tx/0xswap";
        new HistoryStore().Save(WalletDataKey.For(vm.Wallets.Single(w => w.IsActive).Id, phrase),
        [
            new ChainTx("Sent", "ETH", "1", "0xpool", 1_700_000_000_000, link, "0xswap"),
            new ChainTx("Received", "USDC", "3000", "0xpool", 1_700_000_000_000, link, "0xswap"),
        ]);
        vm.LockVault();
        vm.Password = Password;
        await vm.UnlockCommand.ExecuteAsync(null);
        await HistoryReadAsync(vm);

        Assert.Equal(["ETH", "USDC"], vm.Transactions.Where(r => r.Explorer == link).Select(r => r.Asset).Order());
        Assert.Equal(["ETH", "USDC"], vm.FilteredActivity.Where(r => r.Explorer == link).Select(r => r.Asset).Order());
    }
}
