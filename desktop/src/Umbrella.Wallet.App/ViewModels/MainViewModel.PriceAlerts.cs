using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>
/// Price alerts (roadmap M.3), checked against the prices every market refresh already reads: no extra
/// request, and no server learns which coin is watched. They work while the wallet is open, and say so.
/// </summary>
public partial class MainViewModel
{
    public ObservableCollection<PriceAlert> PriceAlerts { get; } = [];

    public bool HasPriceAlerts => PriceAlerts.Count > 0;

    [ObservableProperty] private string _priceAlertInput = string.Empty;

    /// <summary>Why the last price was not accepted; empty when it was.</summary>
    [ObservableProperty] private string _priceAlertError = string.Empty;

    /// <summary>The alert is typed in the currency the prices are shown in; its code stands beside the box.</summary>
    public string PriceAlertCurrency => Fx.Code;

    partial void OnPriceAlertInputChanged(string value) => PriceAlertError = string.Empty;

    private void LoadPriceAlerts()
    {
        PriceAlerts.Clear();
        foreach (var alert in PriceAlert.Read(_uiSettings.PriceAlerts)) PriceAlerts.Add(alert);
        OnPropertyChanged(nameof(HasPriceAlerts));
        OnPropertyChanged(nameof(PriceAlertCurrency));
    }

    /// <summary>Watches the open coin. Whether to wait for a rise or a fall follows from today's price.</summary>
    [RelayCommand]
    private void AddPriceAlert()
    {
        var row = Market.FirstOrDefault(m => m.Symbol == SelectedMarketSymbol);
        if (row is not { HasPrice: true })
        {
            PriceAlertError = Loc.Instance["alert.noPrice"];
            return;
        }

        if (!PriceAlert.TryReadPrice(PriceAlertInput, out var typed))
        {
            PriceAlertError = Loc.Instance["alert.badPrice"];
            return;
        }

        if (PriceAlerts.Count >= PriceAlert.MaxAlerts)
        {
            PriceAlertError = string.Format(Loc.Instance["alert.tooMany"], PriceAlert.MaxAlerts);
            return;
        }

        var target = decimal.Round(typed / Fx.Rate, 12);
        var now = (decimal)row.Price;
        if (target <= 0 || target == now)
        {
            PriceAlertError = Loc.Instance["alert.badPrice"];
            return;
        }

        var alert = new PriceAlert(row.Symbol, Above: target > now, target);
        if (!PriceAlerts.Contains(alert)) PriceAlerts.Add(alert);
        PriceAlertInput = string.Empty;
        SavePriceAlerts();
    }

    [RelayCommand]
    private void RemovePriceAlert(PriceAlert? alert)
    {
        if (alert is not null && PriceAlerts.Remove(alert)) SavePriceAlerts();
    }

    /// <summary>Marks the alerts these fresh prices reach. A reached one stays listed until it is dismissed,
    /// because the notice itself is gone in seconds and may appear while nobody is looking.</summary>
    public void CheckPriceAlerts(IReadOnlyDictionary<string, decimal> pricesUsd)
    {
        var reached = new List<string>();
        for (var i = 0; i < PriceAlerts.Count; i++)
        {
            var alert = PriceAlerts[i];
            if (alert.Reached || !pricesUsd.TryGetValue(alert.Symbol, out var price) || !alert.IsMetBy(price)) continue;
            PriceAlerts[i] = alert with { Reached = true };
            reached.Add(alert.Label);
        }

        if (reached.Count == 0) return;
        SavePriceAlerts();
        ShowToast(string.Format(Loc.Instance["alert.reached"], string.Join(", ", reached)), isError: false);
    }

    private void SavePriceAlerts()
    {
        _uiSettings.PriceAlerts = PriceAlert.Write(PriceAlerts);
        _uiSettings.Save();
        OnPropertyChanged(nameof(HasPriceAlerts));
    }
}
