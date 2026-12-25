using Umbrella.Wallet.App.ViewModels;
using Umbrella.Wallet.Core.Seed;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>The practice recovery (roadmap Q.5): only the words on paper bring the wallet back.</summary>
public sealed class RecoveryDrillTests
{
    [Fact]
    public void Only_the_written_words_bring_the_practice_wallet_back()
    {
        var drill = new RecoveryDrill();
        var paper = drill.Phrase!;
        Assert.Equal(12, paper.Split(' ').Length);
        Assert.Equal(3, drill.Addresses.Distinct().Count());
        Assert.NotEqual(paper, new RecoveryDrill().Phrase);

        drill.Lose();
        Assert.Null(drill.Phrase);
        Assert.Equal(DrillOutcome.Restored, drill.Restore(paper));
        Assert.Equal(DrillOutcome.Restored, drill.Restore("1. " + paper.ToUpperInvariant().Replace(" ", "\n2) ")));

        Assert.Equal(DrillOutcome.NotAPhrase, drill.Restore(null));
        Assert.Equal(DrillOutcome.NotAPhrase, drill.Restore(paper[..paper.LastIndexOf(' ')]));
        Assert.Equal(DrillOutcome.NotAPhrase, drill.Restore(paper + "x"));
        Assert.Equal(DrillOutcome.OtherWallet, drill.Restore(new RecoveryDrill().Phrase));
    }
}

[Collection(SharedAppStateCollection.Name)]
public sealed class RecoveryDrillScreenTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"noro-drill-{Guid.NewGuid():N}");

    public void Dispose()
    {
        TestDataIsolation.RestoreBaselineSettings();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void The_screen_goes_write_lose_restore_and_forgets_everything_at_the_end()
    {
        var vm = new MainViewModel(new EncryptedFileSeedVault(Path.Combine(_directory, "vault.json")));
        Assert.True(vm.DrillIdle);

        vm.StartDrillCommand.Execute(null);
        var paper = vm.DrillPhrase;
        Assert.True(vm.DrillWriting);
        Assert.NotEmpty(vm.DrillAddresses);

        vm.LoseDrillWalletCommand.Execute(null);
        Assert.True(vm.DrillRestoring);
        Assert.Empty(vm.DrillPhrase);

        vm.DrillInput = "not a phrase";
        vm.RestoreDrillWalletCommand.Execute(null);
        Assert.False(vm.DrillOk);
        Assert.True(vm.HasDrillResult);

        vm.DrillInput = paper;
        vm.RestoreDrillWalletCommand.Execute(null);
        Assert.True(vm.DrillOk);
        Assert.Empty(vm.DrillInput);

        vm.EndDrillCommand.Execute(null);
        Assert.True(vm.DrillIdle);
        Assert.Empty(vm.DrillAddresses);
    }
}
