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
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Seed;
using Umbrella.Wallet.Core.Utxo;
using Umbrella.Wallet.Infrastructure;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>
/// The activity feed: local events, on-chain history, the filters over them, and explorer links.
///
/// Split out of MainViewModel.cs (roadmap §8.3.1) as a partial class: the code is unchanged
/// and still one type, so nothing about behaviour moved with it — only the file it lives in.
/// </summary>
public partial class MainViewModel
{
    private ActivityRowViewModel? PushActivity(string kind, string asset, string amount, string counter, string when,
        string? explorer = null, string status = "Confirmed",
        string? retryTo = null, string? retryAmount = null, string? retryChain = null,
        string? txId = null, string? note = null)
    {
        // UI-preference changes (theme, currency, language, layout, animations…) are not wallet events —
        // logging them turned the activity feed into a developer log. Only real events (transactions,
        // security actions) belong here, so Settings-category entries are dropped.
        if (string.Equals(kind, "Settings", StringComparison.OrdinalIgnoreCase)) return null;

        // Real timestamp so persisted history reads correctly after a restart (callers pass "now").
        var isNow = string.Equals(when, "now", StringComparison.OrdinalIgnoreCase);
        var stamp = isNow
            ? DateTime.Now.ToString("MMM d · HH:mm", Fx.Culture)
            : when;
        var unixMs = isNow ? DateTimeOffset.Now.ToUnixTimeMilliseconds() : 0;
        // A transfer belongs to the wallet it was made from; what the device did (unlock, Tor, settings)
        // belongs to every wallet on it.
        var walletId = kind is "Sent" or "Received" or "Swap" or "Staked" ? _registry.Active?.Id : null;

        // A transfer keeps the other side's WHOLE address, and shows it shortened. Only the shortened
        // form used to be kept, so the wallet could never recognise an address it had already paid
        // ("first send to this address", every time) nor a look-alike of one.
        string? counterFull = null;
        if (kind is "Sent" or "Received" && LooksLikeAnAddress(counter))
        {
            counterFull = counter.Trim();
            counter = Shorten(counterFull);
        }

        txId ??= walletId is null ? null : ActivityRowViewModel.TxIdFromExplorer(explorer);
        var pushed = new ActivityRowViewModel(kind, asset, amount, counter, stamp, explorer,
            status, unixMs, retryTo, retryAmount, retryChain, txId, note ?? TxNoteFor(txId), walletId, counterFull);
        Activity.Insert(0, pushed);
        while (Activity.Count > 60) Activity.RemoveAt(Activity.Count - 1);

        RebuildRecentActivity();
        RebuildActivityAssets();
        RebuildFilteredActivity();
        RebuildTransactions();
        OnPropertyChanged(nameof(HasActivity));
        PersistActivity();
        if (walletId is not null) PortfolioMovesChanged();   // a transfer just made is part of the balance's story
        return pushed;
    }

    /// <summary>The Portfolio rail's five most-recent events — from the MERGED feed (local + on-chain),
    /// so real transactions surface there too, not just in-app actions.</summary>
    private void RebuildRecentActivity()
    {
        // "Recent transactions" lists transfers. It listed every event, so a wallet that had just been
        // unlocked twice showed two "Security · unlocked" rows under that heading and no money at all.
        RecentActivity.Clear();
        foreach (var row in Decorate(MergedActivity().Where(r => r.IsTransaction).Take(5), dayHeaders: false))
            RecentActivity.Add(row);
        OnPropertyChanged(nameof(HasRecentActivity));
    }

    /// <summary>False until there is something to list in the home screen's recent transactions.</summary>
    public bool HasRecentActivity => RecentActivity.Count > 0;

    /// <summary>Seals the open wallet's feed into its own file; nothing is written while locked.</summary>
    private void PersistActivity()
    {
        if (_dataKey is not { } key) return;
        _activityStore.Save(key, Activity.Select(a =>
            new ActivityStore.Entry(a.Kind, a.Asset, a.Amount, a.Counterparty, a.When, a.Explorer, a.Status,
                a.UnixMs, a.WalletId, a.CounterpartyFull)));
    }

    /// <summary>Loads the saved activity/transaction history from the data folder into the feeds.</summary>
    private void LoadActivity()
    {
        Activity.Clear();
        var droppedNoise = false;
        var key = _dataKey;
        var activeWallet = key?.WalletId;
        var saved = key is null ? [] : _activityStore.Load(key, _registry.Wallets.Select(w => w.Id).ToList());
        ActivityStore.Entry? prev = null;
        foreach (var e in saved)
        {
            // Each wallet's file holds its own rows; one that says otherwise is not listed here.
            if (e.WalletId is { Length: > 0 } owner && !string.Equals(owner, activeWallet, StringComparison.Ordinal))
                continue;
            // Purge legacy UI-preference noise that older builds logged ("Theme Appearance changed",
            // "Settings … changed") so the feed reads as real wallet events, not a developer log.
            if (string.Equals(e.Kind, "Theme", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(e.Kind, "Settings", StringComparison.OrdinalIgnoreCase))
            {
                droppedNoise = true;
                continue;
            }
            // Collapse a run of identical LOCAL events (e.g. repeated "Vault unlocked" from each launch)
            // into a single row. On-chain rows carry an explorer link, so distinct transactions with the
            // same amount are never merged.
            if (prev is not null
                && string.IsNullOrEmpty(e.Explorer) && string.IsNullOrEmpty(prev.Explorer)
                && string.Equals(prev.Kind, e.Kind, StringComparison.OrdinalIgnoreCase)
                && string.Equals(prev.Asset, e.Asset, StringComparison.OrdinalIgnoreCase)
                && string.Equals(prev.Amount, e.Amount, StringComparison.OrdinalIgnoreCase)
                && string.Equals(prev.Counterparty, e.Counterparty, StringComparison.OrdinalIgnoreCase))
            {
                droppedNoise = true;
                prev = e;
                continue;
            }
            var savedId = e.Kind is "Sent" or "Received" or "Swap" or "Staked"
                ? ActivityRowViewModel.TxIdFromExplorer(e.Explorer)
                : null;
            Activity.Add(new ActivityRowViewModel(e.Kind, e.Asset, e.Amount, e.Counterparty, e.When, e.Explorer, e.Status,
                e.UnixMs, TxId: savedId, Note: TxNoteFor(savedId), WalletId: e.WalletId, CounterpartyFull: e.CounterpartyFull));
            prev = e;
        }
        if (droppedNoise) PersistActivity(); // rewrite the cleaned history so the noise never returns
        RebuildRecentActivity();
        RebuildActivityAssets();
        RebuildFilteredActivity();
        RebuildTransactions();
        OnPropertyChanged(nameof(HasActivity));
    }

    public bool HasFilteredActivity => FilteredActivity.Count > 0;

    // --- Honest coverage (roadmap P1.10) --------------------------------------------------------
    // The feed shows what this wallet did plus whatever history an explorer will give us. For a chain
    // with no history reader, a transaction made anywhere else — or before this wallet existed — is
    // simply not here. An empty feed then reads as "nothing happened" when it means "nobody asked",
    // which is the same shape of lie as a zero balance on an unreachable explorer.

    /// <summary>"DOGE, ZEC" — the coins this wallet holds whose history is not read.</summary>
    [ObservableProperty] private string _historyGapCoins = string.Empty;

    public bool HasHistoryGaps => HistoryGapCoins.Length > 0 || HasHistoryStale;

    /// <summary>
    /// The note shown under the Activity header: the coins whose history is not read at all, and below them
    /// the ones nobody answered about last time.
    /// </summary>
    public string HistoryGapNote => string.Join('\n', new[]
    {
        HistoryGapCoins.Length > 0 ? string.Format(Loc.Instance["activity.partial"], HistoryGapCoins) : string.Empty,
        HistoryStaleNote,
    }.Where(line => line.Length > 0));

    /// <summary>
    /// "ETH, XRP": coins whose explorers did not answer at the last read. What was read before is still listed;
    /// without saying so, "nobody answered" looks exactly like "nothing new happened".
    /// </summary>
    [ObservableProperty] private string _historyStaleCoins = string.Empty;

    public bool HasHistoryStale => HistoryStaleCoins.Length > 0;

    public string HistoryStaleNote =>
        HasHistoryStale ? string.Format(Loc.Instance["activity.stale"], HistoryStaleCoins) : string.Empty;

    partial void OnHistoryStaleCoinsChanged(string value)
    {
        OnPropertyChanged(nameof(HasHistoryStale));
        OnPropertyChanged(nameof(HistoryStaleNote));
        OnPropertyChanged(nameof(HasHistoryGaps));
        OnPropertyChanged(nameof(HistoryGapNote));
    }

    partial void OnHistoryGapCoinsChanged(string value)
    {
        OnPropertyChanged(nameof(HasHistoryGaps));
        OnPropertyChanged(nameof(HistoryGapNote));
    }

    /// <summary>
    /// Recomputes which held coins have no history reader, from the capability catalog — so this can
    /// never claim coverage the code does not have, and never keep warning about a chain once one is
    /// wired up.
    /// </summary>
    private void RefreshHistoryCoverage()
    {
        var accounts = Accounts.ToArray();
        var held = accounts
            .Where(a => a.SupportStatus is "Ready" or "Receive only" && IsRealAddress(a.Address))
            .Select(a => a.Symbol);

        // EVM networks read at the Ethereum address that nothing serves a history for without a key
        // (Fantom, Cronos) are named too, once the wallet holds something there: their rows carry the
        // coin's name, which the catalog alone would not flag.
        var evmGaps = accounts
            .Where(a => a.Derivation == EvmSideDerivation && a.Amount > 0 &&
                        !OnChainHistoryClient.HasEvmSideHistory(a.Chain) && !_keyedOk.Contains(a.Chain))
            .Select(a => $"{a.Symbol} ({a.Chain})")
            .Distinct(StringComparer.OrdinalIgnoreCase);

        // And tokens on a network whose token transfers nothing serves without a key (BNB Chain).
        var tokenGaps = accounts
            .Where(a => a.Derivation.StartsWith("ERC20 on ", StringComparison.Ordinal) && a.Amount > 0 &&
                        !a.IsSuspectedSpam && !OnChainHistoryClient.HasEvmTokenHistory(a.Chain) &&
                        !_keyedOk.Contains(a.Chain + ":tokens"))
            .Select(a => $"{a.Symbol} ({a.Chain})")
            .Distinct(StringComparer.OrdinalIgnoreCase);

        HistoryGapCoins = string.Join(", ", HistoryCoverage.WithoutHistory(held).Concat(evmGaps).Concat(tokenGaps));
    }

    /// <summary>The merged feed (roadmap §6): local events plus real on-chain history, deduped by explorer
    /// link, newest first — the single source the Activity screen renders and every filter narrows.</summary>
    private IEnumerable<ActivityRowViewModel> MergedActivity()
    {
        var merged = new List<ActivityRowViewModel>(Activity);
        merged.AddRange(ChainRowsNotLoggedHere(Activity));

        // Newest first across BOTH sources. The local events were listed first and the chain's after
        // them, so a September unlock sat above an October transfer. A row with no timestamp (written
        // before timestamps existed) keeps its place at the end.
        return merged
            .Select((row, i) => (row, i))
            .OrderByDescending(x => x.row.UnixMs > 0)
            .ThenByDescending(x => x.row.UnixMs)
            .ThenBy(x => x.i)
            .Select(x => x.row)
            .ToList();
    }

    /// <summary>
    /// The rows as shown: a transfer gets "≈ $x" from today's price, and with <paramref name="dayHeaders"/>
    /// the first event of each day carries "Today" / "Yesterday" / its date.
    /// </summary>
    private IEnumerable<ActivityRowViewModel> Decorate(IEnumerable<ActivityRowViewModel> rows, bool dayHeaders)
    {
        var prices = Accounts.Where(a => a.Price > 0)
            .GroupBy(a => a.Symbol, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Price, StringComparer.OrdinalIgnoreCase);
        var names = AddressNames();
        DateTime? lastDay = null;
        foreach (var source in rows)
        {
            // The name the user gave the other side, and whether this is the row being written on.
            var row = source;
            var name = row.CounterpartyFull is { Length: > 0 } full && names.TryGetValue(full, out var saved) ? saved : null;
            var editing = IsEditingNote && row.CanAnnotate && row.EditKey == NoteEditingKey;
            if (name != row.CounterpartyLabel || editing != row.IsEditingNote)
                row = row with { CounterpartyLabel = name, IsEditingNote = editing };

            string? fiat = null;
            if (row.IsTransaction && prices.TryGetValue(row.Asset, out var price) &&
                decimal.TryParse(row.Amount.TrimStart('+', '-'), System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.InvariantCulture, out var amount) && amount > 0 &&
                (double)amount * price >= 0.01)   // dust would only read "≈ $0.00"
                fiat = "≈ " + Fx.Money((double)amount * price);

            string? header = null;
            if (dayHeaders && row.UnixMs > 0)
            {
                var day = DateTimeOffset.FromUnixTimeMilliseconds(row.UnixMs).LocalDateTime.Date;
                if (day != lastDay)
                {
                    header = day == DateTime.Today ? Loc.Instance["activity.today"]
                        : day == DateTime.Today.AddDays(-1) ? Loc.Instance["activity.yesterday"]
                        : day.ToString(day.Year == DateTime.Today.Year ? "d MMMM" : "d MMMM yyyy", Fx.Culture);
                    lastDay = day;
                }
            }

            yield return fiat is null && header is null ? row : row with { FiatLabel = fiat, DayHeader = header };
        }
    }

    /// <summary>Rebuilds the asset dropdown from whatever assets the feed currently holds, keeping "All"
    /// first and dropping a selection that no longer exists.</summary>
    private void RebuildActivityAssets()
    {
        var assets = MergedActivity()
            .Where(a => a.IsTransaction && !string.IsNullOrWhiteSpace(a.Asset))
            .Select(a => a.Asset)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(a => a, StringComparer.OrdinalIgnoreCase)
            .ToList();

        ActivityAssets.Clear();
        ActivityAssets.Add("All");
        foreach (var a in assets) ActivityAssets.Add(a);
        if (!ActivityAssets.Contains(ActivityAssetFilter, StringComparer.OrdinalIgnoreCase))
            ActivityAssetFilter = "All";
    }

    private void RebuildFilteredActivity()
    {
        // Date cutoff (unix ms). Rows with an unknown timestamp (0) are always kept — never hide history
        // just because it predates the timestamped format.
        long cutoff = ActivityDateFilter switch
        {
            "Last 24h" => DateTimeOffset.Now.AddDays(-1).ToUnixTimeMilliseconds(),
            "Last 7 days" => DateTimeOffset.Now.AddDays(-7).ToUnixTimeMilliseconds(),
            "Last 30 days" => DateTimeOffset.Now.AddDays(-30).ToUnixTimeMilliseconds(),
            _ => 0,
        };

        FilteredActivity.Clear();
        var matching = MergedActivity().Where(row =>
            (ActivityFilter == "All" || row.Category == ActivityFilter) &&
            (ActivityAssetFilter == "All" || string.Equals(row.Asset, ActivityAssetFilter, StringComparison.OrdinalIgnoreCase)) &&
            (ActivityStatusFilter == "All" || string.Equals(row.Status, ActivityStatusFilter, StringComparison.OrdinalIgnoreCase)) &&
            !(cutoff > 0 && row.UnixMs > 0 && row.UnixMs < cutoff)).ToList();
        // A page at a time. Every row is a card with its own buttons, and the list is rebuilt whenever
        // anything is recorded — a failed send, an unlock. Drawing a year of history each time is what
        // made the wallet stall after one; the rest is one press away, and the CSV export has all of it.
        foreach (var row in Decorate(matching.Take(_activityShown), dayHeaders: true)) FilteredActivity.Add(row);
        ActivityNotShown = Math.Max(0, matching.Count - _activityShown);
        OnPropertyChanged(nameof(HasFilteredActivity));
    }

    /// <summary>How many rows the Activity list draws before "show more".</summary>
    public const int ActivityPageSize = 80;

    private int _activityShown = ActivityPageSize;

    /// <summary>Rows that match the filters and are not drawn yet.</summary>
    [ObservableProperty] private int _activityNotShown;

    public bool HasMoreActivity => ActivityNotShown > 0;

    public string MoreActivityLabel => string.Format(Loc.Instance["activity.showMore"], ActivityNotShown);

    partial void OnActivityNotShownChanged(int value)
    {
        OnPropertyChanged(nameof(HasMoreActivity));
        OnPropertyChanged(nameof(CanLoadOlder));
        OnPropertyChanged(nameof(MoreActivityLabel));
    }

    [RelayCommand]
    private void ShowMoreActivity()
    {
        _activityShown += ActivityPageSize * 3;
        RebuildFilteredActivity();
    }

    /// <summary>True when an explorer said it has more than it gave, and everything read is on screen.</summary>
    public bool CanLoadOlder => IsUnlocked && ActivityNotShown == 0 && !HistoryLoading && _history.HasOlder;

    /// <summary>
    /// One page further back in every source that has one. Only on this press: each page is another question
    /// about the address.
    /// </summary>
    [RelayCommand]
    private async Task LoadOlderHistoryAsync()
    {
        if (!CanLoadOlder) return;
        var epoch = _lockEpoch;
        var load = ++_historyLoad;
        var dataKey = _dataKey;
        var history = _history;
        HistoryLoading = true;
        try
        {
            var (older, complete) = await history.ReadOlderAsync();
            if (epoch != _lockEpoch || history != _history) return;
            var kept = dataKey is null ? [] : await Task.Run(() => _historyStore.Load(dataKey));
            if (epoch != _lockEpoch || history != _history) return;
            var all = HistoryStore.Merge(older, kept);
            if (dataKey is not null) _historyStore.Save(dataKey, all);
            _activityShown += older.Count;
            ShowOnChainHistory(all);
            if (!complete) ShowToast(Loc.Instance["activity.olderFail"], isError: true);
        }
        catch (OperationCanceledException) when (history.Closed.IsCancellationRequested)
        {
            // The wallet was closed while its pages were being read.
        }
        finally
        {
            if (load == _historyLoad) HistoryLoading = false;
        }
    }

    partial void OnHistoryLoadingChanged(bool value) => OnPropertyChanged(nameof(CanLoadOlder));

    private void RebuildTransactions()
    {
        Transactions.Clear();
        var local = Activity.Where(a => a.IsTransaction).ToList();
        foreach (var row in local) Transactions.Add(row);
        // Real on-chain history for the user's own addresses — skip any already logged locally.
        foreach (var row in ChainRowsNotLoggedHere(local)) Transactions.Add(row);
        OnPropertyChanged(nameof(HasTransactions));
    }

    /// <summary>The chain's rows, without those whose transaction this wallet logged itself.</summary>
    private IEnumerable<ActivityRowViewModel> ChainRowsNotLoggedHere(IEnumerable<ActivityRowViewModel> local)
    {
        var logged = local.Where(r => r.Explorer is { Length: > 0 })
            .Select(r => r.Explorer!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _onChainRows.Where(r => r.Explorer is not { Length: > 0 } link || !logged.Contains(link));
    }

    /// <summary>Fetches real on-chain transaction history for the user's own addresses, so transactions
    /// made before the wallet was opened still appear. Covers BTC, LTC and BCH across EVERY issued receive
    /// address (not just #0, so funds received on a rotated address still show), plus ETH and TRON
    /// (TRC-20 incl. USDT). Best-effort and keyless; runs through the same Tor/proxy route as balances,
    /// and is deduped by explorer link so a tx seen on two of the user's addresses appears once.</summary>
    /// <returns>
    /// The coins nobody answered about, "" when every source did. Null when there is nothing to tell the user:
    /// no wallet, or the one this read was for is no longer open.
    /// </returns>
    private async Task<string?> LoadOnChainHistoryAsync()
    {
        if (string.IsNullOrEmpty(_unlockedMnemonic)) return null;
        // The wallet this load is for. It runs for seconds, fire-and-forget; if the wallet is locked or
        // switched meanwhile, its rows belong to a wallet no longer on screen and are not written.
        var epoch = _lockEpoch;
        var history = _history;
        var load = ++_historyLoad;
        string? stale = null;
        // Decrypt this wallet's private transaction notes first, so each row is built with its note.
        await LoadTxNotesAsync();
        HistoryLoading = true;
        RefreshHistoryCoverage();                       // say up front which coins are not being read
        OnPropertyChanged(nameof(HasFilteredActivity)); // let the "loading" state show immediately
        try
        {
            var mnemonic = _unlockedMnemonic!;
            var dataKey = _dataKey;

            // What this wallet has read before is on screen at once, and stays whatever the explorers
            // answer this time: a server that is rate-limiting today must not make last month vanish.
            // Decrypting up to 3,000 kept rows is done off the UI thread too.
            var kept = dataKey is null ? [] : await Task.Run(() => _historyStore.Load(dataKey));
            if (epoch != _lockEpoch || history != _history) return null;
            if (_onChainRows.Count == 0 && kept.Count > 0)
            {
                ShowOnChainHistory(kept);
                HistorySynced = true;
            }
            var knownSolana = kept.Where(t => t.Asset == "SOL" && t.Hash.Length > 0)
                .Select(t => t.Hash).ToHashSet(StringComparer.Ordinal);

            // Every chain is read at the same time. One after another, the list waited for the SUM of
            // every explorer's round-trip (a dozen of them, more over Tor); together it waits for the
            // slowest one.
            var reads = new List<(string Coin, Task<HistoryRead> Read)>();

            // A watch-only wallet (H.5) reads what it watches; there is no phrase to derive from.
            if (IsWatchWallet) reads.AddRange(WatchHistoryReads(knownSolana));
            else
            {
                // BTC / LTC / BCH / DOGE: every address the wallet has used — receive AND change, every
                // branch (Taproot included) — each transaction judged against the whole set, so change
                // coming back is netted out of "sent" and a spend funded only by change still appears
                // (roadmap P0.1). Capped per branch so a huge index never fans out into hundreds of calls.
                // Deriving every script to the scan horizon on four chains is real work (about a tenth of a
                // second, more on a slow machine): off the UI thread, so the window answers at once (N.3).
                var plans = await Task.Run(() =>
                {
                    var list = new List<(string Symbol, HistoryAddressPlan Plan)>();
                    foreach (var (sym, chain) in new[] { ("BTC", ChainId.Btc), ("LTC", ChainId.Ltc), ("BCH", ChainId.Bch), ("DOGE", ChainId.Doge) })
                    {
                        try
                        {
                            var floors = _addrIndex.FloorsFor(dataKey!, sym);
                            var own = Umbrella.Wallet.Core.Psbt.OwnScripts.For(_deriver, mnemonic, chain, floors);
                            var (_, _, network, _) = HdAddressDeriver.BitcoinLikeParams(chain);
                            list.Add((sym, HistoryAddresses.Plan(own, floors, network)));
                        }
                        catch
                        {
                            list.Add((sym, null!));   // not read this time, and said so below
                        }
                    }
                    return list;
                });
                if (epoch != _lockEpoch || history != _history) return null;   // locked or switched while the scripts were derived
                foreach (var (sym, plan) in plans)
                {
                    if (plan is not null) reads.Add(UtxoHistoryRead(sym, plan));
                    else if (!_isTonWallet && !_isMoneroWallet) reads.Add((sym, Task.FromResult(HistoryRead.NoAnswer)));
                }

                // Off the UI thread, like the plans above.
                var addresses = await Task.Run(() => SingleAddressChains.Append(ChainId.Eth).Distinct().ToDictionary(c => c, chain =>
                {
                    try { return _deriver.DeriveReceiveAddress(mnemonic, chain).Address; }
                    catch { return null; }
                }));
                if (epoch != _lockEpoch || history != _history) return null;

                // The single-address chains, each from the server its balance comes from.
                foreach (var single in SingleAddressChains)
                {
                    if (single == ChainId.Eth) continue;   // below, with the networks read at its address
                    if (addresses[single] is { Length: > 0 } address) reads.AddRange(SingleAddressHistoryReads(single, address, knownSolana));
                }
                if (addresses[ChainId.Eth] is { Length: > 0 } eth)
                {
                    reads.Add(("ETH", history.Chains.GetEthereumAsync(eth, history.Closed)));
                    // The other EVM networks with a keyless indexer — only where this wallet holds something,
                    // so each indexer learns the 0x address only for a network it is used on.
                    var held = Accounts.ToArray()
                        .Where(a => a.Derivation == EvmSideDerivation && a.Amount > 0)
                        .Select(a => a.Chain)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var (network, api, asset, explorer) in OnChainHistoryClient.EvmSideHistory)
                        if (held.Contains(network))
                            reads.Add((SideCoin(network, asset), history.Chains.GetEvmAsync(eth, api, asset, explorer, history.Closed)));
                    // Base, Arbitrum, Linea, BNB Chain, Polygon: no Etherscan-shaped indexer answers without
                    // a key, 3xpl does — under the same rule, only where something is held.
                    foreach (var (network, chain, asset, explorer) in OnChainHistoryClient.EvmSideEvents)
                        if (held.Contains(network))
                            reads.Add((SideCoin(network, asset), history.Chains.GetEvmEventsAsync(eth, chain, asset, explorer, history.Closed)));

                    // Tokens (roadmap N.15): per network, the transfers of the tokens Holdings shows — their
                    // contracts only, never a folded-away look-alike — under the same rule: only where held.
                    foreach (var network in Accounts.ToArray()
                                 .Where(a => a.Derivation.StartsWith("ERC20 on ", StringComparison.Ordinal) &&
                                             a.Contract.Length > 0 && a.Amount > 0 && !a.IsSuspectedSpam)
                                 .GroupBy(a => a.Chain, StringComparer.OrdinalIgnoreCase))
                    {
                        var tokens = network
                            .Select(a => new OnChainHistoryClient.HeldToken(a.Contract, a.Symbol, a.TokenDecimals))
                            .ToList();
                        reads.Add(($"{string.Join(", ", tokens.Select(t => t.Symbol).Distinct())} ({network.Key})",
                            history.Chains.GetEvmTokenHistoryAsync(eth, network.Key, tokens, history.Closed)));
                    }

                    // Where nothing answers without a key, the user's own (N.15).
                    reads.AddRange(KeyedHistoryReads(eth, held));
                }
            }

            var answers = await Task.WhenAll(reads.Select(r => QuietRead(r.Read)));
            var fresh = answers.SelectMany(a => a.Rows).ToList();
            RefreshHistoryCoverage();   // a keyed read that answered takes its network off the list

            if (epoch != _lockEpoch || history != _history) return null;
            stale = string.Join(", ", reads.Zip(answers)
                .Where(x => !x.Second.Complete && x.First.Coin.Length > 0)
                .Select(x => x.First.Coin)
                .Distinct(StringComparer.OrdinalIgnoreCase));
            if (load == _historyLoad) HistoryStaleCoins = stale;

            // This read together with every earlier one, each transaction once.
            IReadOnlyList<ChainTx> all = [];
            UiWork.Time("history-merge-save", () =>
            {
                all = HistoryStore.Merge(fresh, kept);
                if (dataKey is not null) _historyStore.Save(dataKey, all);
            });
            ShowOnChainHistory(all);
            // The stamp says when something was last heard, not when something was last asked.
            if (answers.Length == 0 || answers.Any(a => a.Complete || a.Rows.Count > 0))
                LastHistorySync = DateTime.Now.ToString("MMM d · HH:mm", Fx.Culture);
        }
        catch
        {
            // History is a read-only nicety — never let it disrupt the wallet.
        }
        finally
        {
            // The latest load owns the spinner — a stale one that nothing replaced included, so a lock
            // mid-load can never leave "fetching…" on screen for a wallet that starts no load of its own.
            if (load == _historyLoad) HistoryLoading = false;
            if (epoch == _lockEpoch) HistorySynced = true;
        }

        return stale;
    }

    /// <summary>What a network read at the Ethereum address is called in the "not refreshed" note.</summary>
    private static string SideCoin(string network, string asset) => asset == "ETH" ? $"ETH ({network})" : asset;

    /// <summary>The chains whose history is read at one address, each from the server its balance uses.</summary>
    private static readonly ChainId[] SingleAddressChains =
    [
        ChainId.Tron, ChainId.Eth, ChainId.Ton, ChainId.Ada, ChainId.Sol, ChainId.Xrp, ChainId.Xlm,
        ChainId.Near, ChainId.Atom, ChainId.Dot, ChainId.Nano, ChainId.Dcr, ChainId.Zec,
    ];

    /// <summary>
    /// The history reads for one address — the wallet's own on a single-address chain, or one a
    /// watch-only wallet watches. Ethereum is its native transfers only here; the networks read at the
    /// same 0x address are added where the wallet holds something on them.
    ///
    /// A watched Bitcoin, Litecoin, Bitcoin Cash or Dogecoin address is read like a wallet's own UTXO
    /// addresses, with itself as the only address that counts as its own. It used to fall through to
    /// nothing, and Activity stayed empty for an address with transfers (review on #169).
    /// </summary>
    private List<(string Coin, Task<HistoryRead> Read)> SingleAddressHistoryReads(ChainId chain, string address, HashSet<string> knownSolana)
    {
        var history = _history;
        var ct = history.Closed;
        var coin = SymbolFor(chain);
        return chain switch
        {
            ChainId.Btc or ChainId.Ltc or ChainId.Bch or ChainId.Doge =>
                [UtxoHistoryRead(UtxoSymbol(chain)!, new HistoryAddressPlan([address], new HashSet<string>(StringComparer.Ordinal) { address }))],
            ChainId.Tron => [(coin, history.Chains.GetTronTrc20Async(address, ct: ct)), (coin, history.Chains.GetTronNativeAsync(address, ct: ct))],
            ChainId.Eth => [(coin, history.Chains.GetEthereumAsync(address, ct))],
            ChainId.Ton => [(coin, history.Chains.GetTonAsync(address, ct: ct))],
            ChainId.Ada => [(coin, history.Chains.GetCardanoAsync(address, ct: ct))],
            ChainId.Sol => [(coin, history.Chains.GetSolanaAsync(address, knownSolana, ct: ct))],
            ChainId.Xrp => [(coin, history.Accounts.GetXrpAsync(address, ct: ct))],
            ChainId.Xlm => [(coin, history.Accounts.GetStellarAsync(address, ct: ct))],
            ChainId.Near => [(coin, history.Accounts.GetNearAsync(address, ct: ct))],
            ChainId.Atom => [(coin, history.Accounts.GetCosmosAsync(address, ct: ct))],
            ChainId.Dot => [(coin, history.Accounts.GetPolkadotAsync(address, ct: ct))],
            ChainId.Nano => [(coin, history.Coins.GetNanoAsync(address, ct: ct))],
            ChainId.Dcr => [(coin, history.Coins.GetDecredAsync([address], ct: ct))],
            ChainId.Zec => [(coin, history.Coins.GetZcashAsync(address, ct))],
            _ => [],
        };
    }

    /// <summary>This wallet's on-chain history as read so far, kept between runs (see <see cref="HistoryStore"/>).</summary>
    private readonly HistoryStore _historyStore = new();

    /// <summary>
    /// Puts chain rows on screen: newest first, a transaction that touches two of the user's own addresses
    /// listed once, and a local "Pending" row whose transaction the chain now lists marked confirmed.
    /// </summary>
    private void ShowOnChainHistory(IReadOnlyList<ChainTx> transactions) =>
        UiWork.Time($"history-rows ({transactions.Count})", () => ShowOnChainHistoryCore(transactions));

    private void ShowOnChainHistoryCore(IReadOnlyList<ChainTx> transactions)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<ActivityRowViewModel>(transactions.Count);
        foreach (var t in transactions.OrderByDescending(t => t.UnixMs))
        {
            // One row per explorer link: a transaction seen through two of the user's addresses, or by two
            // readers (a TRC-20 transfer is also a TRON transaction), is one event.
            if (t.Explorer.Length > 0 && !seen.Add(t.Explorer)) continue;
            rows.Add(ToActivityRow(t));
        }

        _onChainRows.Clear();
        _onChainRows.AddRange(rows);
        ConfirmLocalRowsSeenOnChain();
        RebuildActivityAssets();
        RebuildFilteredActivity();
        RebuildRecentActivity(); // on-chain history just arrived — refresh the Portfolio rail too
        RebuildTransactions();
        PortfolioMovesChanged(); // and the balance chart is drawn through these transfers
        EvaluateSendSafety();    // an address being typed may turn out to be one already paid
    }

    /// <summary>A whole address, as opposed to a shortened one, a name or a sentence.</summary>
    private static bool LooksLikeAnAddress(string? text) =>
        text is { Length: >= 20 } && !text.Contains(' ') && !text.Contains('…') && !text.Contains("...");

    /// <summary>Address → the name the address book has for it (the first, when chains share an address).</summary>
    private Dictionary<string, string> AddressNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _addressBookAll.ToArray())
        {
            // An entry saved without a name is "labelled" with its own shortened address: not a name.
            if (string.IsNullOrWhiteSpace(entry.Label) || entry.Label == Shorten(entry.Address)) continue;
            names.TryAdd(entry.Address.Trim(), entry.Label.Trim());
        }
        return names;
    }

    /// <summary>
    /// A send this wallet recorded as "Pending" is confirmed once an explorer lists its transaction —
    /// until now the row said "Pending" for as long as it existed.
    /// </summary>
    private void ConfirmLocalRowsSeenOnChain()
    {
        if (_onChainRows.Count == 0) return;
        var onChain = _onChainRows.Where(r => r.Explorer is { Length: > 0 })
            .Select(r => r.Explorer!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changed = false;
        for (var i = 0; i < Activity.Count; i++)
        {
            var row = Activity[i];
            if (row.Status != "Pending" || row.Explorer is not { Length: > 0 } link || !onChain.Contains(link)) continue;
            Activity[i] = row with { Status = "Confirmed" };
            changed = true;
        }
        if (changed) PersistActivity();
    }

    /// <summary>A UTXO chain's history, its used addresses one after another: the explorers behind
    /// these (mempool.space, litecoinspace, Haskoin) turn a burst from one client away.</summary>
    /// <summary>The symbol of a UTXO chain whose history is read address by address; null for any other.</summary>
    public static string? UtxoSymbol(ChainId chain) => chain switch
    {
        ChainId.Btc => "BTC", ChainId.Ltc => "LTC", ChainId.Bch => "BCH", ChainId.Doge => "DOGE", _ => null,
    };

    /// <summary>
    /// One UTXO chain's history for a set of addresses, from the source its balance comes from. Dogecoin, and
    /// Litecoin unless the user chose their own Esplora server, are asked about the first ten addresses, not
    /// every one: their explorers allow few keyless requests.
    /// </summary>
    private (string Coin, Task<HistoryRead> Read) UtxoHistoryRead(string symbol, HistoryAddressPlan plan) => (symbol, symbol switch
    {
        "DOGE" => _history.Coins.GetDogecoinAsync(plan.Query.Take(10).ToList(), ct: _history.Closed),
        "LTC" when Umbrella.Wallet.Core.Safety.ChainEndpoints.OverrideFor("LTC") is null
            => _history.Coins.GetLitecoinAsync(plan.Query.Take(10).ToList(), ct: _history.Closed),
        _ => ReadUtxoHistoryAsync(symbol, plan),
    });

    private async Task<HistoryRead> ReadUtxoHistoryAsync(string symbol, HistoryAddressPlan plan)
    {
        var history = _history;   // this wallet's, even if another is opened before the last address is read
        var parts = new List<HistoryRead>();
        foreach (var addr in plan.Query)
        {
            parts.Add(symbol switch
            {
                "BTC" => await history.Chains.GetBitcoinAsync(addr, plan.Own, history.Closed),
                "LTC" => await history.Chains.GetLitecoinAsync(addr, plan.Own, history.Closed),
                _ => await history.Chains.GetBitcoinCashAsync(addr, plan.Own, ct: history.Closed),
            });
        }
        return HistoryRead.Together(parts);
    }

    /// <summary>One history source that fails is one coin not refreshed, never the whole list.</summary>
    private static async Task<HistoryRead> QuietRead(Task<HistoryRead> read)
    {
        try { return await read; }
        catch { return HistoryRead.NoAnswer; }
    }

    /// <summary>Counts history loads; only the newest one clears the loading flag.</summary>
    private int _historyLoad;

    /// <summary>User-triggered re-fetch of on-chain history, so the Activity feed and its last-sync
    /// stamp can be refreshed on demand (roadmap §6). Success is announced only when every source answered;
    /// otherwise the coins that could not be read are named, and what was read before stays.</summary>
    [RelayCommand]
    private async Task RefreshHistory()
    {
        StatusMessage = Loc.Instance["status.refreshingHistory"];
        if (await LoadOnChainHistoryAsync() is not { } stale) return;
        if (stale.Length == 0) ShowToast(Loc.Instance["activity.synced"], isError: false);
        else ShowToast(string.Format(Loc.Instance["activity.stale"], stale), isError: true);
    }

    /// <summary>Exports the transaction history to a CSV at a location the user picks — for taxes, records
    /// or a spreadsheet. Read-only and fully local: nothing is uploaded; the wallet writes only the file
    /// the user chose. Covers the merged money movements (local + on-chain, deduped), newest first.
    /// Best-effort — a cancelled dialog or a write error just shows a toast, never disrupts the wallet.</summary>
    [RelayCommand]
    private async Task ExportHistoryCsvAsync()
    {
        if (PickFileAsync is null) return;

        var rows = MergedActivity()
            .Where(r => r.IsTransaction)
            .Select(r => new HistoryCsvRow(
                r.When, r.Kind, r.Asset, r.Amount, r.Counterparty, r.Status, r.Explorer ?? string.Empty))
            .ToList();

        if (rows.Count == 0)
        {
            ShowToast(Loc.Instance["activity.exportEmpty"], isError: true);
            return;
        }

        var path = await PickFileAsync(HistoryCsv.SuggestedFileName(), true, "csv");
        if (string.IsNullOrWhiteSpace(path)) return; // the user cancelled the dialog

        try
        {
            var csv = HistoryCsv.Build(rows);
            // UTF-8 with BOM so a spreadsheet (Excel especially) reads non-ASCII labels correctly.
            await System.IO.File.WriteAllTextAsync(path, csv, new System.Text.UTF8Encoding(true));
            if (FinishSaveAsync is not null) await FinishSaveAsync(path);
            ShowToast(Loc.Instance["activity.exportOk"], isError: false);
            StatusMessage = string.Format(Loc.Instance["activity.exportDone"], rows.Count);
        }
        catch
        {
            ShowToast(Loc.Instance["activity.exportFail"], isError: true);
        }
    }

    /// <summary>Re-attempts a failed send. The broadcast never left the device, so this only re-opens the
    /// Send screen pre-filled with the original destination and amount — it deliberately does NOT
    /// auto-broadcast, so a transaction that actually went through can never be sent twice.</summary>
    [RelayCommand]
    private void RetrySend(ActivityRowViewModel? row)
    {
        if (row is null || !row.CanRetry) return;

        var asset = SendableAssets.FirstOrDefault(a =>
            string.Equals(a.Symbol, row.RetryChain, StringComparison.OrdinalIgnoreCase));
        if (asset is not null) SelectedSendAsset = asset;

        SendTo = row.RetryTo ?? string.Empty;
        SendAmount = row.RetryAmount ?? string.Empty;
        SendError = string.Empty;
        HasSendQuote = false;
        SelectSection("Send");
        StatusMessage = Loc.Instance["status.retryPrefilled"];
    }

    private ActivityRowViewModel ToActivityRow(ChainTx t)
    {
        var when = t.UnixMs > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(t.UnixMs).LocalDateTime.ToString("MMM d, HH:mm", Fx.Culture)
            : "";
        var counter = t.Counterparty.Length > 16
            ? $"{t.Counterparty[..8]}…{t.Counterparty[^6..]}"
            : t.Counterparty;
        // Signed number only; the asset shows in its own column now that Activity is merged.
        var amount = t.Kind == "Sent" ? $"-{t.Amount}" : $"+{t.Amount}";
        // Explorer history is fetched with only_confirmed, so these are settled — Status "Confirmed".
        // TxId carries the transaction hash so a private (encrypted) note can be attached to this row.
        return new ActivityRowViewModel(t.Kind, t.Asset, amount, counter, when, t.Explorer, "Confirmed", t.UnixMs,
            TxId: t.Hash, Note: TxNoteFor(t.Hash),
            CounterpartyFull: LooksLikeAnAddress(t.Counterparty) ? t.Counterparty.Trim() : null);
    }

    /// <summary>Copy a transaction's explorer link to the clipboard — deliberately not opened in
    /// the system browser, which would bypass Tor. Paste it into Tor Browser to view.</summary>
    [RelayCommand]
    private async Task CopyActivityLink(ActivityRowViewModel? row)
    {
        if (row?.Explorer is not { Length: > 0 } url) return;
        await CopyTextAsync(url);
        StatusMessage = Loc.Instance["status.explorerLinkCopied"];
        ShowToast(Loc.Instance["toast.linkCopied"], isError: false);
    }
}
