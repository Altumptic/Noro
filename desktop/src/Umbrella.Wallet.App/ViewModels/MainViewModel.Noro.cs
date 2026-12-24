using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>
/// What the Noro home screens read from the wallet: the account chip (initial and short address) and the
/// safety tip. Only real state is shown — the tip counts the protections that are actually switched off,
/// and says nothing when they are all on.
/// </summary>
public sealed record NoroCheck(bool Ok, string Text)
{
    public string Mark => Ok ? "✓" : "!";
}

public partial class MainViewModel
{
    private bool _securityTipDismissed;

    /// <summary>A key of the on-screen number pad on the send form: edits whichever amount box is showing.
    /// The text it builds still goes through <c>AmountInput</c> like a typed amount.</summary>
    /// <summary>The number pad is for a phone: on Android, and in the phone layout on a desktop.</summary>
    public bool ShowAmountKeypad => IsPhone || MobileMode;

    [RelayCommand]
    private void PressAmountKey(string? key)
    {
        if (string.IsNullOrEmpty(key) || HasSwapPayment) return;
        if (SendAmountInFiat) SendFiatAmount = AmountKeypad.Press(SendFiatAmount, key);
        else SendAmount = AmountKeypad.Press(SendAmount, key);
    }

    /// <summary>The first letter of the open wallet's name, for its round avatar.</summary>
    public string ActiveWalletInitial
    {
        get
        {
            var label = ActiveWalletLabel;
            return string.IsNullOrWhiteSpace(label) ? "N" : label.Trim()[..1].ToUpperInvariant();
        }
    }

    /// <summary>The address people are paid at, shortened (0x7a3e…9F2c), or empty before it is known.</summary>
    public string ActiveAddressShort => Shorten(SelectedReceiveAddress);

    public bool HasActiveAddress => !string.IsNullOrEmpty(SelectedReceiveAddress);

    /// <summary>How many of the protections the Security Center scores are off right now.</summary>
    public int SecurityOffCount
    {
        get
        {
            var off = 0;
            if (!TorEnabled) off++;
            if (!TorOnly) off++;
            if (_uiSettings.AutoLockMinutes <= 0) off++;
            if (!LockOnMinimize) off++;
            if (!RequirePasswordForSend) off++;
            if (ClipboardAutoClearSeconds <= 0) off++;
            return off;
        }
    }

    /// <summary>The Market panel beside the wallet home needs a wide window.</summary>
    public bool ShowHomeRail => WindowWidth >= 1240 && !MobileMode;

    /// <summary>The wallet home runs wide; every other page keeps its reading width.</summary>
    public double WorkspaceMaxWidth => IsPortfolio ? 1400 : 1080;

    public bool ShowSecurityTip => IsUnlocked && !_securityTipDismissed && SecurityOffCount > 0;

    public string SecurityTipText => string.Format(Loc.Instance["noro.tipBody"], SecurityOffCount);

    // ---------------- the send review: what changes, and what Noro checked ----------------

    /// <summary>The ticker being sent, for the review's round mark.</summary>
    public string SendReviewSymbol
    {
        get
        {
            var parts = (SendReviewAmount ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 1 ? parts[^1] : string.Empty;
        }
    }

    public string SendReviewNetwork => SelectedSendAsset?.Network ?? string.Empty;

    /// <summary>
    /// The checks shown on the review. Every line comes from something the wallet really did: the
    /// look-alike and contact check of the address, the arithmetic of the simulation and its warnings,
    /// and whether this send would leave through Tor. Nothing here is claimed that was not checked.
    /// </summary>
    public IReadOnlyList<NoroCheck> SendChecks
    {
        get
        {
            var list = new List<NoroCheck>();
            if (SendSafetyShown)
            {
                var info = string.Equals(SendSafetyColor, Theming.InfoHex, StringComparison.OrdinalIgnoreCase);
                list.Add(new NoroCheck(info, info ? SendSafetyTitle : $"{SendSafetyTitle} {SendSafetyText}".Trim()));
            }
            else if (SendKnownContactShown)
            {
                list.Add(new NoroCheck(true, SendKnownContact));
            }
            else
            {
                list.Add(new NoroCheck(true, Loc.Instance["noro.chk.noLookalike"]));
            }

            if (SendSimulationWarnings.Count == 0)
                list.Add(new NoroCheck(true, Loc.Instance["noro.chk.amountOk"]));
            else
                foreach (var w in SendSimulationWarnings) list.Add(new NoroCheck(false, w));

            if (HasSendSimulation) list.Add(new NoroCheck(true, Loc.Instance["noro.chk.simulated"]));
            if (ShowSendClearnetNote) list.Add(new NoroCheck(false, Loc.Instance["send.clearnetNote"]));
            return list;
        }
    }

    public bool SendChecksClear => SendChecks.All(c => c.Ok);

    public string SendChecksTitle => Loc.Instance[SendChecksClear ? "noro.chk.clean" : "noro.chk.look"];

    [RelayCommand]
    private void DismissSecurityTip()
    {
        _securityTipDismissed = true;
        OnPropertyChanged(nameof(ShowSecurityTip));
    }

    private void HookNoro() => PropertyChanged += (_, e) =>
    {
        switch (e.PropertyName)
        {
            case nameof(SelectedReceiveAddress):
                OnPropertyChanged(nameof(ActiveAddressShort));
                OnPropertyChanged(nameof(HasActiveAddress));
                break;
            case nameof(ActiveSection):
                OnPropertyChanged(nameof(WorkspaceMaxWidth));
                break;
            case nameof(ActiveWalletLabel):
                OnPropertyChanged(nameof(ActiveWalletInitial));
                break;
            case nameof(HasSendReviewWarnings):
            case nameof(HasSendQuote):
            case nameof(SendSafetyShown):
            case nameof(SendKnownContactShown):
            case nameof(SendReviewTo):
            case nameof(SelectedSendAsset):
                OnPropertyChanged(nameof(SendChecks));
                OnPropertyChanged(nameof(SendChecksClear));
                OnPropertyChanged(nameof(SendChecksTitle));
                OnPropertyChanged(nameof(SendReviewSymbol));
                OnPropertyChanged(nameof(SendReviewNetwork));
                break;
            case nameof(SendReviewAmount):
                OnPropertyChanged(nameof(SendReviewSymbol));
                break;
            case nameof(IsUnlocked):
            case nameof(TorEnabled):
            case nameof(TorOnly):
            case nameof(RequirePasswordForSend):
            case nameof(LockOnMinimize):
                OnPropertyChanged(nameof(ShowSecurityTip));
                OnPropertyChanged(nameof(SecurityTipText));
                break;
        }
    };
}
