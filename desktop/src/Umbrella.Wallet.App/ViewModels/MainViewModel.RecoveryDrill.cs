using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Umbrella.Wallet.Core.Seed;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>Settings → Backup: "Practise a recovery" (roadmap Q.5, <see cref="RecoveryDrill"/>). Three steps: write
/// the words down, lose the practice wallet, bring it back from paper. The real wallet is not involved.</summary>
public partial class MainViewModel
{
    private RecoveryDrill? _drill;

    [ObservableProperty] private string _drillInput = string.Empty;
    [ObservableProperty] private string _drillResult = string.Empty;
    [ObservableProperty] private bool _drillOk;

    public bool DrillIdle => _drill is null;
    public bool DrillWriting => _drill?.Phrase is not null;
    public bool DrillRestoring => _drill is { Phrase: null };
    public string DrillPhrase => _drill?.Phrase ?? string.Empty;
    public string DrillAddresses => _drill is null ? string.Empty : string.Join(Environment.NewLine, _drill.Addresses);
    public string DrillColor => DrillOk ? "UmPos" : "UmWarn";
    public bool HasDrillResult => DrillResult.Length > 0;

    partial void OnDrillOkChanged(bool value) => OnPropertyChanged(nameof(DrillColor));
    partial void OnDrillResultChanged(string value) => OnPropertyChanged(nameof(HasDrillResult));

    [RelayCommand]
    private void StartDrill() => SetDrill(new RecoveryDrill());

    [RelayCommand]
    private void LoseDrillWallet()
    {
        _drill?.Lose();
        SetDrill(_drill);
    }

    [RelayCommand]
    private void RestoreDrillWallet()
    {
        if (_drill is not { Phrase: null } drill) return;
        var outcome = drill.Restore(DrillInput);
        DrillOk = outcome == DrillOutcome.Restored;
        DrillResult = Loc.Instance[outcome switch
        {
            DrillOutcome.Restored => "drill.ok",
            DrillOutcome.NotAPhrase => "drill.notPhrase",
            DrillOutcome.OtherWallet => "drill.other",
            _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
        }];
        if (DrillOk) DrillInput = string.Empty;
    }

    /// <summary>Ends the practice and forgets it, on request and on lock.</summary>
    [RelayCommand]
    private void EndDrill() => SetDrill(null);

    private void SetDrill(RecoveryDrill? drill)
    {
        _drill = drill;
        DrillInput = string.Empty;
        DrillResult = string.Empty;
        DrillOk = false;
        OnPropertyChanged(nameof(DrillIdle));
        OnPropertyChanged(nameof(DrillWriting));
        OnPropertyChanged(nameof(DrillRestoring));
        OnPropertyChanged(nameof(DrillPhrase));
        OnPropertyChanged(nameof(DrillAddresses));
    }
}
