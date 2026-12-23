using System;
using System.Threading.Tasks;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>
/// One rebuild of the asset list for answers that arrive together.
///
/// A refresh asks every chain at once, and each answer used to rebuild the whole list, the total, the send
/// picker, staking and Connect for itself: up to about 28 times in the first seconds after an unlock, on the
/// thread that draws the window. Answers a moment apart are now shown together.
///
/// Only the network's answers wait. Whatever a person does — lock, unlock, switch, search, send — calls
/// <see cref="RefreshHoldings"/> and <see cref="RecalcBalance"/> directly and is on screen at once: another
/// wallet's rows must not stay up for even a tenth of a second.
/// </summary>
public partial class MainViewModel
{
    /// <summary>Too short to be noticed, long enough for a burst of answers.</summary>
    private static readonly TimeSpan RebuildGap = TimeSpan.FromMilliseconds(100);

    /// <summary>The list, and the total read from it, are behind the accounts. Two marks because the direct
    /// calls are two: each clears its own, and a rebuild that is no longer needed does not run.</summary>
    private bool _listDue, _totalDue;

    private bool _rebuildWaiting;

    /// <summary>An answer changed the accounts: the list and the total follow within <see cref="RebuildGap"/>.</summary>
    private void RefreshHoldingsSoon()
    {
        _listDue = _totalDue = true;
        // Without a running app (the view-model tests) there is no window to spare and no thread to come back to.
        if (Avalonia.Application.Current is null) { RebuildWhatIsDue(); return; }
        if (_rebuildWaiting) return;
        _rebuildWaiting = true;
        _ = RebuildAfterGapAsync();
    }

    private async Task RebuildAfterGapAsync()
    {
        await Task.Delay(RebuildGap);   // comes back on the UI thread
        _rebuildWaiting = false;
        RebuildWhatIsDue();
    }

    private void RebuildWhatIsDue()
    {
        if (_listDue) RefreshHoldings();
        if (_totalDue) RecalcBalance();
    }

    /// <summary>What makes an asset row the same row after a refresh. Not unique (two unknown tokens may share a
    /// ticker at one watched address), which costs a redraw and nothing else.</summary>
    private static (string, string, string, string) RowIdentity(HoldingRowViewModel row) =>
        (row.Symbol, row.SupportStatus, row.Address, row.Chain);
}
