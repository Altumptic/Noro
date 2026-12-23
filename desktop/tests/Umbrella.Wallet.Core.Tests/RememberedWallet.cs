using System.Reflection;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// A wallet that has been used before: imported from a known phrase, locked, and with the balances its
/// last session saved. <see cref="OpenAsync"/> unlocks it the way a user does and waits for the refresh.
/// </summary>
internal sealed class RememberedWallet : IDisposable
{
    public const string Phrase =
        "abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon about";

    // The first addresses of that phrase, as every wallet derives them.
    public const string Btc = "bc1qcr8te4kr609gcawutmrza0j4xv80jy8z306fyu";
    public const string Eth = "0x9858EfFD232B4033E47d90003D41EC34EcaEda94";

    private const string Password = "umbrella-remembered-2026";

    private readonly string _dir;
    private readonly string _id;

    /// <summary>Opens this wallet's own records. Taken while it was open: a watch-only wallet's secret is
    /// made at import and is nowhere else.</summary>
    private readonly WalletDataKey _key;

    public MainViewModel Vm { get; }

    private RememberedWallet(MainViewModel vm, string id, string dir)
    {
        (Vm, _id, _dir) = (vm, id, dir);
        _key = Field<WalletDataKey>(vm, "_dataKey");
    }

    /// <summary>The wallet, locked. <paramref name="coins"/> limits it to a few coins, which keeps a test
    /// to the servers it is about.</summary>
    public static Task<RememberedWallet> CreateAsync(params string[] coins) => CreateAsync(
        vm =>
        {
            vm.GoToImportCommand.Execute(null);
            vm.ImportPhrase = Phrase;
        },
        vm => vm.ImportWalletCommand.ExecuteAsync(null),
        coins);

    /// <summary>A watch-only wallet over <paramref name="spec"/>, locked.</summary>
    public static Task<RememberedWallet> CreateWatchAsync(string spec) => CreateAsync(
        vm =>
        {
            vm.GoToWatchCommand.Execute(null);
            vm.WatchSpecInput = spec;
        },
        vm => vm.ImportWatchWalletCommand.ExecuteAsync(null),
        []);

    private static async Task<RememberedWallet> CreateAsync(
        Action<MainViewModel> fillIn, Func<MainViewModel, Task> submit, string[] coins)
    {
        TestDataIsolation.RestoreBaselineSettings();
        var dir = Path.Combine(Path.GetTempPath(), $"umbrella-remembered-{Guid.NewGuid():N}");
        var vm = new MainViewModel(new EncryptedFileSeedVault(Path.Combine(dir, "vault.json")));
        fillIn(vm);
        vm.Password = Password;
        vm.ConfirmPassword = Password;
        await submit(vm);
        Assert.True(vm.IsUnlocked, vm.FormError);
        await BackgroundRefresh.SettleAsync(vm);

        var id = vm.Wallets.Single(w => w.IsActive).Id;
        if (coins.Length > 0) Field<WalletRegistry>(vm, "_registry").SetCoins(id, coins);
        var wallet = new RememberedWallet(vm, id, dir);
        vm.LockVault();
        return wallet;
    }

    /// <summary>What the last session left behind.</summary>
    public void Remember(params BalanceStore.Entry[] entries) => new BalanceStore().Save(_key, entries);

    /// <summary>A file in an older shape, written as it was: sealed like any other.</summary>
    public void RememberRaw<T>(T entries) =>
        _key.Write(Path.Combine(AppPaths.DataRoot, "balances", _key.FileName), entries, "phobia-balances-v1");

    /// <summary>What this session has saved for the next one.</summary>
    public IReadOnlyList<BalanceStore.Entry> Saved() => new BalanceStore().Load(_key);

    public async Task OpenAsync()
    {
        Vm.Password = Password;
        await Vm.UnlockCommand.ExecuteAsync(null);
        Assert.True(Vm.IsUnlocked, Vm.FormError);
        await BackgroundRefresh.SettleAsync(Vm);
    }

    public async Task RefreshAsync()
    {
        await Vm.RefreshLiveDataCommand.ExecuteAsync(null);
        await BackgroundRefresh.SettleAsync(Vm);
    }

    public WalletAccountViewModel Row(string symbol, string? chain = null) =>
        Vm.Accounts.Single(a => a.Symbol == symbol && (chain is null || a.Chain == chain));

    public static T Field<T>(MainViewModel vm, string name) =>
        (T)typeof(MainViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;

    public void Dispose()
    {
        try { Vm.LockVault(); } catch { /* best effort */ }
        TestDataIsolation.RestoreBaselineSettings();
        foreach (var folder in new[] { "activity", "balances", "swaps", "watched", "found" })
        foreach (var file in WalletDataKey.FilesOf(Path.Combine(AppPaths.DataRoot, folder), _id))
        {
            try { File.Delete(file); } catch { /* best effort */ }
        }

        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch { /* best effort */ }
    }
}
