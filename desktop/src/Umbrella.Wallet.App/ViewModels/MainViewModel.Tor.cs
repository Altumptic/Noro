using Avalonia.Controls;
using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QRCoder;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Amounts;
using Umbrella.Wallet.Core.Seed;
using Umbrella.Wallet.Core.Utxo;
using Umbrella.Wallet.Infrastructure;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>Starting, stopping and retrying Tor.</summary>
public partial class MainViewModel
{
    /// <summary>
    /// Starts/stops the Tor client that ships with the app and routes ALL public traffic
    /// (balances, prices, broadcasts) through it. Nothing external needs to be installed.
    /// </summary>
    [RelayCommand]
    private async Task ApplyTorAsync()
    {
        // Remember what was asked for (not what a failed start falls back to), for the next launch.
        if (_uiSettings.TorEnabled != TorEnabled)
        {
            _uiSettings.TorEnabled = TorEnabled;
            _uiSettings.Save();
        }

        if (!TorEnabled)
        {
            _tor.Stop();
            // Fall back to the custom proxy if the user has one, otherwise go direct.
            var fallback = EffectiveCustomProxy();
            PublicHttp.SetProxy(fallback);
            RefreshConnectionChip();
            TorStatus = fallback is null
                ? Loc.Instance["torstat.direct"]
                : string.Format(Loc.Instance["torstat.proxy"], fallback);
            TorStatusColor = Theming.WarnHex;
            if (IsUnlocked) PushActivity("Security", "Tor", "off", "direct connection", "now");
            OnPropertyChanged(nameof(TorOnlyStatus)); // Tor-only + Tor off = clearnet now blocked
            _ = RefreshMarketAsync();
            return;
        }

        // Tor and a custom proxy are mutually exclusive — turning Tor on takes over the route.
        if (CustomProxyEnabled)
        {
            CustomProxyEnabled = false;
            ProxyStatus = "Off · Tor is handling the route";
        }

        if (!EmbeddedTorService.IsBundlePresent)
        {
            TorStatus = Loc.Instance["torstat.missing"];
            TorStatusColor = Theming.DangerHex;
            TorEnabled = false;
            return;
        }

        TorStatusColor = Theming.MutedHex;
        TorStatus = Loc.Instance["torstat.starting"];
        TorStarting = true;
        RefreshConnectionChip();
        var progress = new Progress<string>(message =>
            TorStatus = TorPercent(message) is { } pct ? string.Format(Loc.Instance["torstat.progress"], pct) : message);
        bool ok;
        string resultMessage;
        try
        {
            (ok, resultMessage) = await _tor.StartAsync(progress);
        }
        finally
        {
            TorStarting = false;
        }
        if (!ok)
        {
            TorStatus = string.Format(Loc.Instance["torstat.failed"], resultMessage);
            TorStatusColor = Theming.DangerHex;
            TorEnabled = false;
            PublicHttp.SetProxy(null);
            RefreshConnectionChip();
            // Tor-only with no Tor is a wallet that can read nothing, so it tries again by itself — a
            // network that was down a moment ago is the usual reason — a few times, further apart.
            if (TorOnly && StartTorAutomatically && _torRetries < 5) _ = RetryTorLaterAsync(++_torRetries);
            return;
        }

        _torRetries = 0;
        PublicHttp.SetProxy(_tor.ProxyUri);
        RefreshConnectionChip();
        TorStatus = Loc.Instance["torstat.ready"];
        TorStatusColor = Theming.OkHex;
        if (IsUnlocked) PushActivity("Security", "Tor", "on", "IP hidden from explorers", "now");
        OnPropertyChanged(nameof(TorOnlyStatus));
        _ = RefreshMarketAsync();
        if (IsUnlocked) _ = RefreshLiveDataAsync();
    }

    /// <summary>Failed Tor starts in a row this session (reset when one succeeds).</summary>
    private int _torRetries;

    private async Task RetryTorLaterAsync(int attempt)
    {
        await Task.Delay(TimeSpan.FromSeconds(Math.Min(300, 20 * attempt * attempt)));
        if (!TorOnly || TorEnabled || CustomProxyEnabled) return;
        TorEnabled = true;
        await ApplyTorAsync();
    }

    /// <summary>The percentage in the Tor service's "Tor bootstrapping… N%" progress line.</summary>
    private static int? TorPercent(string message)
    {
        var end = message.LastIndexOf('%');
        if (end <= 0) return null;
        var start = end - 1;
        while (start >= 0 && char.IsDigit(message[start])) start--;
        return int.TryParse(message.AsSpan(start + 1, end - start - 1), out var pct) ? pct : null;
    }

    /// <summary>Stops the bundled Tor process — called when the window closes.</summary>
    public void ShutdownTor() => _tor.Stop();
}
