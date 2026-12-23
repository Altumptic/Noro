using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Umbrella.Wallet.Infrastructure.Network;
using Endpoints = global::Umbrella.Wallet.Core.Safety;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>Trying a server before relying on it, and moving a whole set of servers at once.</summary>
public partial class MainViewModel
{
    /// <summary>The shape of a server set; addresses, not words, so it is the same in every language.</summary>
    public string ServerSetExample => "BTC=https://…;ETH=https://…";

    [ObservableProperty] private string _endpointTestResult = string.Empty;
    [ObservableProperty] private string _endpointTestColor = Theming.MutedHex;
    [ObservableProperty] private bool _isTestingEndpoint;
    [ObservableProperty] private string _serverSetText = string.Empty;
    [ObservableProperty] private string _serverSetStatus = string.Empty;
    [ObservableProperty] private string _serverSetColor = Theming.MutedHex;

    /// <summary>Asks the typed server — or the one in use — for its latest block.</summary>
    [RelayCommand]
    private async Task TestEndpointAsync()
    {
        if (IsTestingEndpoint) return;
        var symbol = SelectedEndpointChain;
        string url;
        if (!string.IsNullOrWhiteSpace(CustomEndpoint))
        {
            var rejection = Endpoints.ChainEndpoints.Validate(symbol, CustomEndpoint, out url);
            if (rejection != Endpoints.EndpointRejection.None)
            {
                (EndpointTestResult, EndpointTestColor) = (Loc.Instance[RejectionKey(rejection)], Theming.DangerHex);
                return;
            }
        }
        else
        {
            url = Endpoints.ChainEndpoints.OverrideFor(symbol)
                  ?? (Endpoints.ChainEndpoints.Known.TryGetValue(symbol, out var known) && known.Count > 0 ? known[0].BaseUrl : string.Empty);
        }

        if (url.Length == 0) return;
        IsTestingEndpoint = true;
        (EndpointTestResult, EndpointTestColor) = (Loc.Instance["srv.testing"], Theming.MutedHex);
        try
        {
            var check = await EndpointProbe.CheckAsync(symbol, url);
            if (symbol != SelectedEndpointChain) return;   // moved on to another chain meanwhile
            (EndpointTestResult, EndpointTestColor) = check.CertificateSha256 is { } seen
                ? (string.Format(Loc.Instance["srv.certificate"], seen), Theming.DangerHex)
                : check.OtherNetwork
                ? (string.Format(Loc.Instance["srv.otherNetwork"], symbol), Theming.DangerHex)
                : !check.Ok
                ? (string.Format(Loc.Instance["srv.fail"], check.Problem), Theming.DangerHex)
                : check.BlockHeight is { } block
                    ? (string.Format(Loc.Instance["srv.ok"], check.Milliseconds, block), Theming.OkHex)
                    : (string.Format(Loc.Instance["srv.reachable"], check.Milliseconds), Theming.OkHex);
        }
        finally
        {
            IsTestingEndpoint = false;
        }
    }

    /// <summary>Writes the chosen servers as one line and copies it.</summary>
    [RelayCommand]
    private async Task CopyServerSetAsync()
    {
        ServerSetText = Endpoints.ChainEndpoints.Serialise();
        if (ServerSetText.Length == 0)
        {
            (ServerSetStatus, ServerSetColor) = (Loc.Instance["srv.setNone"], Theming.MutedHex);
            return;
        }

        await CopyTextAsync(ServerSetText);
        (ServerSetStatus, ServerSetColor) = (Loc.Instance["srv.setCopied"], Theming.OkHex);
    }

    [RelayCommand]
    private void ApplyServerSet()
    {
        if (!Endpoints.ChainEndpoints.TryApplySet(ServerSetText, out var applied, out var refused))
        {
            var what = refused.Count > 0 ? string.Join(", ", refused.Take(3)) : "—";
            (ServerSetStatus, ServerSetColor) = (string.Format(Loc.Instance["srv.setBad"], what), Theming.DangerHex);
            return;
        }

        _uiSettings.ChainEndpoints = Endpoints.ChainEndpoints.Serialise();
        _uiSettings.Save();
        _utxoScans.Clear();      // answered by the previous servers
        _lastUtxoScan.Clear();
        RebuildEndpointOptions();
        OnPropertyChanged(nameof(SelectedEndpointIsCustom));
        OnPropertyChanged(nameof(CustomEndpointCount));
        BuildCounterparties();
        (ServerSetStatus, ServerSetColor) = (string.Format(Loc.Instance["srv.setApplied"], applied), Theming.OkHex);
        if (IsUnlocked)
        {
            PushActivity("Security", "Endpoint", applied.ToString(), "server set", "now");
            _ = RefreshLiveDataAsync();
        }
    }
}
