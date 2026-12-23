using System.Reflection;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Utxo;
using Umbrella.Wallet.Infrastructure;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// A balance refresh keeps a partial coin scan when it has nothing better. Sending used to treat that
/// kept scan as the answer and say "not synced" until some later refresh happened to finish; it now walks
/// the addresses again, as the PSBT screen does.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class SendRescanTests : IDisposable
{
    private const string Password = "umbrella-rescan-2026";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"umbrella-rescan-{Guid.NewGuid():N}");
    private readonly string? _proxyBefore = PublicHttp.ActiveProxy;

    /// <summary>An explorer that answers: no address of this wallet was ever used.</summary>
    private sealed class EmptyExplorer : IUtxoExplorer
    {
        public int Asked;

        /// <summary>The one address that has history, when a test needs one.</summary>
        public string? Used;

        public Action? OnFirstQuestion;

        public Task<AddressActivity> GetActivityAsync(string address, CancellationToken ct)
        {
            if (Interlocked.Increment(ref Asked) == 1) OnFirstQuestion?.Invoke();
            return Task.FromResult(new AddressActivity(address == Used, address == Used ? 2 : 0));
        }

        public Task<IReadOnlyList<ExplorerUtxo>> GetUtxosAsync(string address, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ExplorerUtxo>>([]);
    }

    private static T Field<T>(MainViewModel vm, string name) =>
        (T)typeof(MainViewModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm)!;

    private async Task<(MainViewModel Vm, EmptyExplorer Explorer, Dictionary<string, UtxoScanResult> Scans)> PartlyScannedAsync()
    {
        TestDataIsolation.RestoreBaselineSettings();
        var vm = new MainViewModel(new EncryptedFileSeedVault(Path.Combine(_directory, "vault.json")));
        vm.Password = Password;
        vm.ConfirmPassword = Password;
        await vm.CreateWalletCommand.ExecuteAsync(null);
        vm.ConfirmPhraseBackupCommand.Execute(null);
        await BackgroundRefresh.SettleAsync(vm);

        // A route the send gate accepts; nothing listens there, so nothing leaves this machine.
        PublicHttp.SetProxy("socks5://127.0.0.1:1");

        var explorer = new EmptyExplorer();
        typeof(MainViewModel).GetField("_spendExplorer", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(vm, (Func<string, IUtxoExplorer>)(_ => explorer));
        var scans = Field<Dictionary<string, UtxoScanResult>>(vm, "_utxoScans");
        scans["BTC"] = new UtxoScanResult(ChainId.Btc, [], 0, 0, null, null, [], true);
        return (vm, explorer, scans);
    }

    public void Dispose()
    {
        PublicHttp.SetProxy(_proxyBefore);
        try { Directory.Delete(_directory, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public async Task Reviewing_a_send_walks_again_over_a_partial_scan()
    {
        var (vm, explorer, scans) = await PartlyScannedAsync();

        vm.SendChain = "BTC";
        vm.SendTo = "bc1qar0srrr7xfkvy5l643lydnw9re59gtzzwf5mdq";
        vm.SendAmount = "0.001";
        await vm.PrepareSendCommand.ExecuteAsync(null);

        Assert.True(explorer.Asked > 0);
        Assert.False(scans["BTC"].Partial);
        Assert.NotEqual(Loc.Instance["send.errNotSynced"], vm.SendError);
    }

    [Fact]
    public async Task Choosing_coins_walks_again_over_a_partial_scan()
    {
        var (vm, explorer, scans) = await PartlyScannedAsync();

        vm.SendChain = "BTC";
        await vm.LoadCoinControlCommand.ExecuteAsync(null);

        Assert.True(explorer.Asked > 0);
        Assert.False(scans["BTC"].Partial);
        Assert.NotEqual(Loc.Instance["send.errNotSyncedCoins"], vm.SendError);
    }

    [Fact]
    public async Task A_walk_that_ends_after_the_wallet_locked_keeps_nothing()
    {
        var (vm, explorer, scans) = await PartlyScannedAsync();
        explorer.OnFirstQuestion = vm.LockVault;

        vm.SendChain = "BTC";
        await vm.LoadCoinControlCommand.ExecuteAsync(null);

        // What the lock forgot stays forgotten: the next wallet opened must not spend from these coins.
        Assert.False(vm.IsUnlocked);
        Assert.False(scans.ContainsKey("BTC"));
        Assert.Empty(vm.CoinControlUtxos);
    }

    [Fact]
    public async Task A_change_address_the_walk_found_used_is_not_handed_out_again()
    {
        var (vm, explorer, _) = await PartlyScannedAsync();
        explorer.Used = new HdAddressDeriver()
            .DeriveBitcoinLikeAt(Field<string>(vm, "_unlockedMnemonic"), ChainId.Btc, change: 1, index: 3).Address;

        vm.SendChain = "BTC";
        await vm.LoadCoinControlCommand.ExecuteAsync(null);

        var store = Field<AddressIndexStore>(vm, "_addrIndex");
        Assert.Equal(4u, store.ReserveNextChangeIndex(Field<WalletDataKey>(vm, "_dataKey"), "BTC"));
    }
}
