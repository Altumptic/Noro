using System.Reflection;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>Moving between wallets, and choosing what each one looks like, through the commands the buttons use.</summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class WalletSwitchingTests : IDisposable
{
    private const string Password = "umbrella-test-vault-2026";
    private const string SavingsPhrase = "legal winner thank year wave sausage worth useful legal winner thank yellow";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"noro-switch-{Guid.NewGuid():N}");

    public WalletSwitchingTests() => Directory.CreateDirectory(Path.Combine(_dir, "wallets"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private WalletRegistry Registry() => new(
        Path.Combine(_dir, "wallets.json"), Path.Combine(_dir, "vault.json"),
        id => Path.Combine(_dir, "wallets", id + ".vault.json"));

    /// <summary>A view model with "Main wallet" open and a second wallet, "Savings", beside it.</summary>
    private async Task<(MainViewModel Vm, string Main, string Savings)> TwoWalletsAsync(string? savingsPassword = null)
    {
        TestDataIsolation.RestoreBaselineSettings();
        var vm = new MainViewModel(Registry());
        vm.Password = Password;
        vm.ConfirmPassword = Password;
        await vm.CreateWalletCommand.ExecuteAsync(null);
        vm.ConfirmPhraseBackupCommand.Execute(null);
        var main = vm.Wallets.Single(w => w.IsActive).Id;

        if (savingsPassword is null)
        {
            vm.NewWalletLabel = "Savings";
            vm.BeginAddWalletCommand.Execute(null);
            await vm.CreateWalletCommand.ExecuteAsync(null);
            vm.ConfirmPhraseBackupCommand.Execute(null);
            var added = vm.Wallets.Single(w => w.IsActive).Id;
            await vm.SwitchWalletCommand.ExecuteAsync(main);
            return (vm, main, added);
        }

        // A wallet brought over with its own password: written beside the list the view model reads.
        var other = Registry().Add("Savings");
        await new EncryptedFileSeedVault(Registry().VaultPathFor(other)).CreateAsync(SavingsPhrase, savingsPassword);
        var fresh = new MainViewModel(Registry());
        fresh.Password = Password;
        await fresh.UnlockCommand.ExecuteAsync(null);
        return (fresh, main, other.Id);
    }

    private static SessionVaultKeys? KeysOf(MainViewModel vm) =>
        (SessionVaultKeys?)typeof(MainViewModel)
            .GetField("_vaultKeys", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm);

    [Fact]
    public async Task A_switch_says_what_it_is_opening_and_counts_once_it_has()
    {
        var (vm, _, savings) = await TwoWalletsAsync();
        var before = vm.WalletSwitches;
        vm.IsWalletSheetOpen = true;

        var switching = vm.SwitchWalletCommand.ExecuteAsync(savings);

        Assert.True(vm.IsSwitchingWallet);
        Assert.Contains("Savings", vm.SwitchingNotice, StringComparison.Ordinal);
        Assert.False(vm.IsWalletSheetOpen);
        await switching;
        Assert.False(vm.IsSwitchingWallet);
        Assert.Equal(before + 1, vm.WalletSwitches);
        Assert.Equal("Savings", vm.ActiveWalletLabel);
    }

    [Fact]
    public async Task The_keys_worked_out_while_switching_are_gone_after_a_lock()
    {
        var (vm, main, savings) = await TwoWalletsAsync();
        await vm.SwitchWalletCommand.ExecuteAsync(savings);
        await vm.SwitchWalletCommand.ExecuteAsync(main);
        var keys = KeysOf(vm);
        Assert.NotNull(keys);
        Assert.True(keys!.Count > 0);

        vm.LockVault();

        Assert.Null(KeysOf(vm));
        Assert.Equal(0, keys.Count);
        Assert.False(keys.Serves(Password, null));
    }

    [Fact]
    public async Task A_wallet_with_its_own_password_is_asked_for_it_by_name()
    {
        var (vm, _, savings) = await TwoWalletsAsync(savingsPassword: "a different password 456");
        Assert.True(vm.IsUnlocked);

        await vm.SwitchWalletCommand.ExecuteAsync(savings);

        Assert.False(vm.IsUnlocked);
        Assert.Contains("Savings", vm.StatusMessage, StringComparison.Ordinal);
        Assert.Equal("Savings", vm.ActiveWalletLabel);
        Assert.Null(KeysOf(vm));
        Assert.Equal(0, vm.WalletSwitches);
    }

    // ---- the other wallets' figures --------------------------------------------------------------------

    private static string TotalOf(MainViewModel vm, string wallet) => vm.Wallets.Single(w => w.Id == wallet).TotalLabel!;

    [Fact]
    public async Task A_token_that_only_borrows_a_coins_ticker_is_not_priced_after_a_switch()
    {
        var (vm, main, savings) = await TwoWalletsAsync();
        vm.ShowAllWalletTotals = true;
        vm.Market.Add(new MarketRowViewModel("USDT", "Tether", 1.0, 0, true, true));
        var trx = vm.Accounts.First(a => a.Symbol == "TRX" && a.Contract.Length == 0);
        // Sent to the wallet by a stranger: a token calling itself USDT, on a contract nobody knows.
        vm.Accounts.Add(new WalletAccountViewModel(
            "USDT", "Tether USD", "Receive only", trx.Address, "TRC20 on TRON", 0, 1_000_000, trx.Chain, 0, false,
            BalanceRead.Live, "TFakeToken1111111111111111111111111", 6));

        await vm.SwitchWalletCommand.ExecuteAsync(savings);
        if (vm.Market.All(m => m.Symbol != "USDT")) vm.Market.Add(new MarketRowViewModel("USDT", "Tether", 1.0, 0, true, true));
        typeof(MainViewModel).GetMethod("RefreshWalletList", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);

        Assert.DoesNotContain("000,000", TotalOf(vm, main), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wallet_nothing_could_be_read_for_shows_a_dash_not_zero()
    {
        // Tests run with no route out, so every read fails: as on a machine that is offline.
        var (vm, _, savings) = await TwoWalletsAsync(savingsPassword: Password);
        vm.ShowAllWalletTotals = true;

        await (Task)typeof(MainViewModel)
            .GetMethod("RefreshOtherWalletTotalsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(vm, [true])!;

        Assert.Equal("—", TotalOf(vm, savings));
        Assert.Contains("≥", vm.AllWalletsTotalLabel, StringComparison.Ordinal);
    }

    // ---- changing the password ----------------------------------------------------------------------

    private const string NewPassword = "another-password-2027";

    private async Task<bool> OpensWith(string walletId, string password)
    {
        var vault = new EncryptedFileSeedVault(Registry().VaultPathFor(Registry().Wallets.Single(w => w.Id == walletId)));
        try { await vault.UnlockAsync(password); return true; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static void TypeNewPassword(MainViewModel vm)
    {
        vm.ChangePwCurrent = Password;
        vm.ChangePwNew = vm.ChangePwConfirm = NewPassword;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_lock_in_the_middle_of_a_password_change_still_changes_every_wallet(bool withKeyFile)
    {
        var keyFile = withKeyFile ? KeyFileFactor.Parse(KeyFileFactor.NewFile()) : null;
        KeyFileFactor.Use(keyFile);
        try
        {
            var (vm, main, savings) = await TwoWalletsAsync();
            TypeNewPassword(vm);

            var change = vm.ChangePasswordCommand.ExecuteAsync(null);
            vm.LockVault();   // idle, minimised or Ctrl+L while the vaults are being written
            await change;

            KeyFileFactor.Use(keyFile);
            Assert.True(await OpensWith(main, NewPassword));
            Assert.True(await OpensWith(savings, NewPassword));
            Assert.False(await OpensWith(savings, Password));
            KeyFileFactor.Use(null);   // and each still asks for the key file it had
            Assert.Equal(!withKeyFile, await OpensWith(main, NewPassword));
            Assert.Equal(!withKeyFile, await OpensWith(savings, NewPassword));
        }
        finally
        {
            KeyFileFactor.Use(null);
        }
    }

    [Fact]
    public async Task No_wallet_is_switched_to_while_the_password_is_being_changed()
    {
        var (vm, main, savings) = await TwoWalletsAsync();
        TypeNewPassword(vm);

        var change = vm.ChangePasswordCommand.ExecuteAsync(null);
        await vm.SwitchWalletCommand.ExecuteAsync(savings);
        await change;

        Assert.True(vm.IsUnlocked);
        Assert.Equal(main, vm.Wallets.Single(w => w.IsActive).Id);
        Assert.Empty(vm.ChangePwCurrent);
        await vm.SwitchWalletCommand.ExecuteAsync(savings);   // and afterwards it switches, on the new password
        Assert.True(vm.IsUnlocked);
        Assert.Equal(savings, vm.Wallets.Single(w => w.IsActive).Id);
    }

    [Fact]
    public async Task A_search_does_not_make_an_incomplete_total_look_complete()
    {
        var (vm, main, _) = await TwoWalletsAsync();
        vm.ShowAllWalletTotals = true;
        for (var i = 0; i < vm.Accounts.Count; i++)
            vm.Accounts[i] = vm.Accounts[i] with { Amount = 0, Balance = BalanceRead.Unknown };

        vm.SearchQuery = "nothing matches this";
        typeof(MainViewModel).GetMethod("RefreshWalletList", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);

        Assert.True(vm.IsTotalIncomplete);
        Assert.Equal("—", TotalOf(vm, main));   // nothing read is not a balance of nothing
    }

    // ---- the picture picker ----------------------------------------------------------------------------

    [Fact]
    public async Task A_picture_chosen_for_another_wallet_shows_in_its_row_and_follows_it_when_opened()
    {
        var (vm, _, savings) = await TwoWalletsAsync();

        vm.EditAvatarCommand.Execute(savings);
        Assert.True(vm.IsAvatarEditorOpen);
        Assert.Contains("Savings", vm.AvatarEditorTitle, StringComparison.Ordinal);
        Assert.True(vm.AvatarChoices.First().IsChosen);   // the letter, until something else is picked

        vm.ChooseAvatarCommand.Execute("art:moon");

        Assert.Equal("art:moon", vm.Wallets.Single(w => w.Id == savings).Avatar);
        Assert.Null(vm.ActiveWalletAvatar);                // the open wallet is untouched
        Assert.True(vm.AvatarChoices.Single(c => c.Key == "art:moon").IsChosen);

        await vm.SwitchWalletCommand.ExecuteAsync(savings);
        Assert.Equal("art:moon", vm.ActiveWalletAvatar);

        vm.EditAvatarCommand.Execute(savings);
        vm.ChooseAvatarCommand.Execute("letter");
        Assert.Null(vm.ActiveWalletAvatar);
    }

    [Fact]
    public async Task The_picker_closes_when_pressed_again_and_on_lock()
    {
        var (vm, main, _) = await TwoWalletsAsync();

        vm.EditAvatarCommand.Execute(main);
        vm.EditAvatarCommand.Execute(main);
        Assert.False(vm.IsAvatarEditorOpen);

        vm.EditAvatarCommand.Execute(main);
        vm.LockVault();
        Assert.False(vm.IsAvatarEditorOpen);
    }

    [Fact]
    public async Task A_file_that_is_no_picture_changes_nothing_and_says_so()
    {
        var (vm, main, _) = await TwoWalletsAsync();
        var path = Path.Combine(_dir, "notes.png");
        await File.WriteAllTextAsync(path, "not a picture");
        vm.PickImageAsync = () => Task.FromResult<string?>(path);
        vm.EditAvatarCommand.Execute(main);

        await vm.ChooseAvatarPictureCommand.ExecuteAsync(null);

        Assert.Null(vm.ActiveWalletAvatar);
        Assert.True(vm.ToastIsError);
    }

    [Fact]
    public async Task A_picture_chosen_while_the_wallet_locked_is_not_kept()
    {
        var (vm, main, _) = await TwoWalletsAsync();
        using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(8, 8));
        using var image = surface.Snapshot();
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var path = Path.Combine(_dir, "photo.png");
        await File.WriteAllBytesAsync(path, data.ToArray());
        vm.PickImageAsync = () =>
        {
            vm.LockVault();   // auto-lock while the file dialog was open
            return Task.FromResult<string?>(path);
        };
        vm.EditAvatarCommand.Execute(main);

        await vm.ChooseAvatarPictureCommand.ExecuteAsync(null);

        Assert.Null(Registry().Wallets.Single(w => w.Id == main).Avatar);
    }
}
