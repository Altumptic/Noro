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

/// <summary>Reading balances, tokens and prices, and what is kept between runs.</summary>
public partial class MainViewModel
{
    private string ActiveWalletCacheKey => _registry.Active?.Id ?? "main";

    /// <summary>Identity of a cached holding. The network matters: ETH on mainnet, Arbitrum, Base,
    /// Optimism and Linea all carry the symbol "ETH" at the same 0x address and are five different
    /// balances.</summary>
    private static string CacheKey(string symbol, string address, string network) =>
        symbol + "|" + address + "|" + network;

    /// <summary>Apply the last-seen balances/prices for the active wallet so the total is right the
    /// instant it unlocks — before the live refresh returns — instead of flashing $0. Matched to
    /// accounts by symbol + address; the refresh overwrites with authoritative data moments later.</summary>
    private void RestoreCachedBalances()
    {
        if (_dataKey is not { } key) return;
        var cached = _balanceStore.Load(key);
        if (cached.Count == 0) return;

        // Grouped, not ToDictionary: this reads a file, and a file can hold two rows with the same key.
        // It already did - Ethereum and its L2 rollups all report symbol "ETH" at the SAME 0x address,
        // so a cache holding ETH on both Arbitrum and Base threw "an item with the same key has already
        // been added" and took the whole unlock down with it. A display cache must never be able to do
        // that, so the newest row wins and a malformed file costs nothing.
        var byKey = cached
            .GroupBy(e => CacheKey(e.Symbol, e.Address, e.Network), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

        var touched = false;
        for (var i = 0; i < Accounts.Count; i++)
        {
            var a = Accounts[i];
            // A watched account shows its next unused receive address, which moves: its row is the same
            // row by its account, not by the address it happened to show last time.
            var e = a.Derivation.StartsWith(WatchXpubPrefix, StringComparison.Ordinal)
                ? cached.LastOrDefault(c => c.Symbol == a.Symbol && c.Derivation == a.Derivation)
                : byKey.GetValueOrDefault(CacheKey(a.Symbol, a.Address, a.Chain));
            if (e is not null)
            {
                // Marked CACHED, not live: this is the last number the wallet saw, and until the
                // refresh answers it is not entitled to be presented as the current one (P0.6).
                Accounts[i] = a with
                {
                    Amount = e.Amount, Price = e.Price, Change24h = e.Change, Balance = BalanceRead.Cached,
                };
                touched = true;
            }
        }
        if (touched) { RefreshHoldings(); RecalcBalance(); }
    }

    /// <summary>"All wallets: $X" over the switcher list, when every wallet's balance is shown.</summary>
    [ObservableProperty] private string _allWalletsTotalLabel = string.Empty;

    /// <summary>Settings switch: every wallet's balance (as of its last refresh) in the wallet switcher.</summary>
    public bool ShowAllWalletTotals
    {
        get => _uiSettings.ShowAllWalletTotals;
        set
        {
            if (_uiSettings.ShowAllWalletTotals == value) return;
            _uiSettings.ShowAllWalletTotals = value;
            _uiSettings.Save();
            OnPropertyChanged();
            RefreshWalletList();
            if (value) _ = RefreshOtherWalletTotalsAsync(force: true);
            else _otherTotalsCts?.Cancel();
        }
    }

    /// <summary>A wallet's total in USD: the open one from what is on screen, any other from its last
    /// read, priced with today's prices where the market knows the coin. Null for a wallet never read.</summary>
    private double? WalletTotalUsd(string walletId, bool active)
    {
        // The rows on screen count only when they are this wallet's: in the middle of a switch they are
        // still the previous wallet's (or the locked placeholders), and the new wallet showed that figure.
        if (active && IsUnlocked && _accountsWalletKey == walletId) return WalletValueRows().Sum(v => v.Value);
        if (!_otherWalletBalances.TryGetValue(walletId, out var entries) || entries.Count == 0) return null;
        var prices = MarketPriceBook();
        return entries.Sum(e => e.Amount * (prices.TryGetValue(e.Symbol, out var p) ? p : e.Price));
    }

    /// <summary>Whose accounts are on screen: the wallet they were derived for, or null while locked.
    /// Balances are only ever saved under this key — never under whichever wallet is active by then.</summary>
    private string? _accountsWalletKey;

    /// <summary>Persist the current balances/prices so the next unlock/switch shows them instantly.</summary>
    private void SaveBalanceCache()
    {
        if (_accountsWalletKey is null || _accountsWalletKey != ActiveWalletCacheKey) return;
        if (_dataKey is not { } key || key.WalletId != _accountsWalletKey) return;
        // A balance nobody has read is not written down: saved with its price and 0, it came back at the
        // next unlock as a last known amount of nothing.
        var entries = Accounts
            .Where(a => a.Balance != BalanceRead.Unknown && (a.Amount > 0 || a.Price > 0))
            .Select(a => new BalanceStore.Entry(
                a.Symbol, a.Address, a.Amount, a.Price, a.Change24h, a.Chain, a.Derivation));
        _balanceStore.Save(key, entries);
        if (ShowAllWalletTotals) RefreshWalletList();   // the open wallet's figure in the switcher
    }

    /// <summary>
    /// Where an account's row is now. Rows are records, replaced on every update, so a row held across an
    /// await may have been swapped for a newer copy of itself; that copy is found by what identifies the
    /// account (coin, address, kind, network). -1 when the account has left the list.
    /// </summary>
    private int IndexOfAccount(WalletAccountViewModel row)
    {
        var at = Accounts.IndexOf(row);
        if (at >= 0) return at;
        for (var i = 0; i < Accounts.Count; i++)
        {
            var a = Accounts[i];
            if (a.Symbol == row.Symbol && a.Address == row.Address && a.SupportStatus == row.SupportStatus
                && a.Chain == row.Chain && a.Contract == row.Contract)
                return i;
        }
        return -1;
    }

    /// <summary>
    /// The row at the price in <paramref name="prices"/> — or unchanged when that answer did not include
    /// the coin. Writing the missing price as 0 is what made a holding (and the total) drop for a minute
    /// whenever one price source skipped a coin, then jump back at the next refresh.
    /// </summary>
    private static WalletAccountViewModel WithPrice(
        WalletAccountViewModel row, IReadOnlyDictionary<string, (decimal, decimal)>? prices)
    {
        if (prices is null || !prices.TryGetValue(row.Symbol, out var quote) || quote.Item1 <= 0m) return row;
        var (usd, change) = ((double)quote.Item1, (double)quote.Item2);
        return row.Price == usd && row.Change24h == change ? row : row with { Price = usd, Change24h = change };
    }

    /// <summary>How long to wait before each extra ask for the balances nobody answered for.</summary>
    private static readonly TimeSpan[] UnreadRetryDelays =
        [TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(25)];

    [RelayCommand]
    private async Task RefreshLiveDataAsync()
    {
        if (!IsUnlocked) return;
        _refreshCts?.Cancel();
        _refreshCts = new CancellationTokenSource();
        var mine = _refreshCts;
        var ct = _refreshCts.Token;
        IsRefreshing = true;
        StatusMessage = Loc.Instance["status.refreshingLive"];
        try
        {
            // Prices and balances are INDEPENDENT network calls — only the display joins them back up.
            // Awaiting prices first made every balance wait behind a price round-trip (up to the 20s
            // client timeout, more over Tor). Started together, the wait is the SLOWER of the two
            // instead of their sum. The prices are the market list's own (one fixed list for every
            // wallet, shared and reused for a few seconds), never a list built from what this wallet holds.
            var pricesTask = PricesAsync();

            // Fetch every account's balance CONCURRENTLY, then apply on the UI thread. Sequential
            // awaits here were the main reason the total took many seconds to appear after unlock /
            // wallet switch; firing them together cuts that to roughly the slowest single call.
            // (Receive-only chains TON/ADA have public balance APIs; XMR returns null safely.)
            // Every UTXO chain the wallet spends from is handled by the HD scan below (aggregated
            // across every address), not by the single-address balance call — otherwise change sent to
            // an internal address would vanish from the shown balance. That was still happening to BCH
            // and DOGE, which spend to change like the others but were being read one address deep.
            var balanceTargets = Accounts.ToList()
                .Where(a => a.SupportStatus is "Ready" or "Receive only" && ParseChain(a.Symbol) is not null
                            && !UtxoScanChains.Contains(a.Symbol, StringComparer.OrdinalIgnoreCase))
                .ToList();

            // Each balance is shown the moment its chain answers — at the newest price known then — rather
            // than after the slowest chain AND the price round-trip, which over Tor could hold every figure
            // back by most of a minute. Every continuation resumes on the UI thread, one at a time.
            IReadOnlyDictionary<string, (decimal, decimal)>? freshPrices = null;
            async Task ShowBalanceWhenRead(WalletAccountViewModel target)
            {
                ChainBalance? read;
                try { read = await _balances.GetBalanceAsync(ParseChain(target.Symbol)!.Value, target.Address, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch { read = null; }   // a reader that threw is a reader that did not answer
                if (ct.IsCancellationRequested) return;
                var idx = IndexOfAccount(target);
                if (idx < 0) return;
                var current = Accounts[idx];
                // A null result is a FAILED READ, never a zero balance — the client only returns null
                // when nobody answered. Keeping the old number and marking the row is the difference
                // between "we could not ask" and "there is nothing there" (MANIFESTO §4 / P0.6).
                var (amount, state) = BalanceReadout.Apply(read?.NativeAmount, current.Amount, current.Balance);
                if (read is not null) amount = WithPendingDebit(current, amount);
                Accounts[idx] = WithPrice(current with { Amount = amount, Balance = state }, freshPrices);
                RefreshHoldings();
                RecalcBalance();
            }
            var balancesTask = Task.WhenAll(balanceTargets.Select(ShowBalanceWhenRead));

            var prices = await pricesTask;

            // Every write below goes into THIS wallet's account list. A lock or a switch cancels this
            // token, and answers that arrive after it belong to a wallet no longer on screen — they are
            // dropped here and after each later await, never written into the next wallet's list.
            ct.ThrowIfCancellationRequested();

            freshPrices = prices;
            _priceUsd = prices; // snapshot for the Send fiat estimate
            OnPropertyChanged(nameof(SendAmountFiat));
            OnPropertyChanged(nameof(FiatInputAvailable)); // the fiat quick-entry appears once priced
            OnPropertyChanged(nameof(SendFiatCoinEquiv));
            NotifyReceiveFiat();                           // same for the Receive screen's USD field

            // The new prices onto this refresh's coin rows, balances read yet or not. (Token rows are
            // priced by their own passes below.)
            foreach (var target in balanceTargets)
            {
                var at = IndexOfAccount(target);
                if (at < 0) continue;
                var repriced = WithPrice(Accounts[at], prices);
                if (!ReferenceEquals(repriced, Accounts[at])) Accounts[at] = repriced;
            }
            // Monero is read by its own local service, not by this refresh: with the service off the
            // row must say so rather than inherit "the server did not answer".
            MarkMoneroUnreadReason();

            // Show the total from native balances immediately, before the slower token/NFT/watch passes.
            RefreshHoldings();
            RecalcBalance();

            // Everything below is network-bound and independent, so it runs AT ONCE rather than one
            // step after another (the Bitcoin-family address scan alone can take many seconds, and the
            // token reads used to wait for it). Each part updates the list and the total the moment
            // it answers, so the screen fills in progressively instead of all at the end. Every
            // continuation runs on the UI thread, so the account list is never written from two
            // threads; the cancellation token still drops answers for a wallet no longer open.
            var steps = new List<Task>
            {
                // BTC/LTC/BCH/DOGE/ZEC: scan every derived address (external + internal) and
                // aggregate — the balance shown is exactly the set the wallet can find and spend.
                RefreshUtxoWalletsAsync(prices, ct),
            };
            if (IsWatchWallet) steps.Add(RefreshWatchAccountsAsync(prices, ct));

            // The token reads nobody answered are asked again with the unread balances, further down.
            var silentTokens = new List<Func<Task<bool>>>();
            async Task ReadTokens(Func<Task<bool>> read)
            {
                if (await read()) return;
                lock (silentTokens) silentTokens.Add(read);
            }

            // Every TRC-20 token on our OWN derived TRON account — not just USDT.
            var tronAccount = Accounts.FirstOrDefault(a => a.Symbol == "TRX" && a.SupportStatus == "Ready");
            if (tronAccount is not null && IsRealAddress(tronAccount.Address))
                steps.Add(ReadTokens(() => AddTronTokenRowsAsync(tronAccount.Address, "Ready", prices, ct)));

            // ERC-20 tokens on our OWN Ethereum account, the native coins of the EVM side-chains, and
            // USDT/USDC on the other EVM networks — all at the same 0x address.
            var ethAccount = Accounts.FirstOrDefault(a => a.Symbol == "ETH" && a.SupportStatus == "Ready");
            if (ethAccount is not null && IsRealAddress(ethAccount.Address))
            {
                steps.Add(ReadTokens(() => AddEthTokenRowsAsync(ethAccount.Address, "Ready", prices, ct)));
                steps.Add(AddEvmSideRowsAsync(ethAccount.Address, prices, ct));
                steps.Add(AddEvmStablecoinRowsAsync(ethAccount.Address, prices, ct));
            }

            // SPL tokens at the wallet's Solana address (roadmap N.3).
            var solAccount = Accounts.FirstOrDefault(a => a.Symbol == "SOL" && a.SupportStatus == "Ready");
            if (solAccount is not null && IsRealAddress(solAccount.Address))
                steps.Add(ReadTokens(() => AddSolTokenRowsAsync(solAccount.Address, "Receive only", prices, ct)));

            // Jettons on our OWN TON account (USD-tether on TON among them).
            var tonAccount = Accounts.FirstOrDefault(a => a.Symbol == "TON" && a.SupportStatus == "Ready");
            if (tonAccount is not null && IsRealAddress(tonAccount.Address))
                steps.Add(ReadTokens(() => AddTonJettonRowsAsync(tonAccount.Address, "Receive only", prices, ct)));

            async Task ShowWhenDone(Task step)
            {
                try { await step; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { /* one source failing must not stop the others; its rows say what they know */ }
                if (ct.IsCancellationRequested) return;
                RefreshHoldings();
                RecalcBalance();
            }

            // The single-address balances still on their way are one more step: the scans above started
            // without waiting for them.
            await Task.WhenAll(steps.Select(ShowWhenDone).Append(ShowWhenDone(balancesTask)));
            ct.ThrowIfCancellationRequested();

            // Watch-only. The balance calls run CONCURRENTLY — awaiting them one address at a time made
            // the wait grow with the number of watched addresses (each up to the 20s client timeout).
            // Only the network phase is parallel; the rows are still applied one at a time on the UI
            // thread, so Accounts is never mutated from two places at once.
            // The phrase's accounts at other wallets' paths ride along as watch rows (see Discovery).
            var watchTargets = WatchAddresses.ToList().Concat(FoundWatchTargets()).Concat(WatchSpecTargets())
                .Select(w => (Watch: w, Chain: ParseChain(w.Chain)))
                .Where(x => x.Chain is not null)
                .ToList();
            var watchBalances = await Task.WhenAll(
                watchTargets.Select(x => _balances.GetBalanceAsync(x.Chain!.Value, x.Watch.Address, ct)));
            ct.ThrowIfCancellationRequested();

            for (var w = 0; w < watchTargets.Count; w++)
            {
                var watch = watchTargets[w].Watch;
                var chain = watchTargets[w].Chain;
                // Canonical ticker, never the raw user input — see SymbolFor.
                var nativeSymbol = SymbolFor(chain!.Value);
                var bal = watchBalances[w];
                var (usd, change) = prices.GetValueOrDefault(nativeSymbol);
                var existing = Accounts.FirstOrDefault(a =>
                    a.Address.Equals(watch.Address, StringComparison.OrdinalIgnoreCase) &&
                    a.Symbol == nativeSymbol);
                // Same rule as the wallet's own accounts: an unanswered lookup is not a zero balance.
                var (watchAmount, watchState) = BalanceReadout.Apply(
                    bal?.NativeAmount, existing?.Amount ?? 0, existing?.Balance ?? BalanceRead.Unknown);
                var row = new WalletAccountViewModel(
                    nativeSymbol,
                    string.IsNullOrWhiteSpace(watch.Label) ? $"Watch · {nativeSymbol}" : watch.Label,
                    "Watch",
                    watch.Address,
                    "external",
                    (double)usd,
                    watchAmount,
                    nativeSymbol,
                    (double)change,
                    Balance: watchState);
                if (existing is null) Accounts.Add(row);
                else
                {
                    var i = Accounts.IndexOf(existing);
                    Accounts[i] = row;
                }

                // A watched TRON address can hold any TRC-20 tokens — show them all, not just USDT.
                // A found account's tokens carry its name, so three "Tether USD" rows say whose they are.
                var owner = FoundOwner(watch.Address);
                if (IsTronLike(watch.Chain))
                {
                    await AddTronTokenRowsAsync(watch.Address, "Watch", prices, ct, owner);
                }
                else if (chain.Value == ChainId.Eth)
                {
                    await AddEthTokenRowsAsync(watch.Address, "Watch", prices, ct, owner);
                }
            }

            await RefreshExchangeBalancesAsync(ct);

            RefreshHoldings();
            RecalcBalance();
            SaveBalanceCache(); // remember these totals so the next unlock/switch is instant
            _lastLiveRefresh = DateTimeOffset.UtcNow;
            _ = RefreshOtherWalletTotalsAsync();   // the other wallets' figures, when that option is on
            MaybeDiscoverAutomatically(); // once per wallet: money at other wallets' paths

            // NFTs last, and deliberately AFTER the balance total is final and cached: they are display
            // detail, not money, so they must never delay the number the user actually came to see.
            if (ethAccount is not null && IsRealAddress(ethAccount.Address))
            {
                await RefreshNftsAsync(ethAccount.Address, ct);
            }
            // NOTE: deliberately no "Sync" activity entry here. This runs every 60s on a timer, and
            // logging it flooded the Activity feed with identical "Sync · OK" rows. The live status
            // line below already shows the last-updated time; the Activity feed is for real events.
            StatusMessage = string.Format(Loc.Instance["status.live"], Holdings.Count, DateTime.Now.ToString("HH:mm:ss"));

            // Whatever nobody answered for is asked again by itself a few seconds on — and twice more —
            // instead of standing as "could not be read" until the next full refresh two minutes later.
            // Quietly: the refresh is over as far as the screen is concerned. Not when nothing can leave
            // the device at all (the kill-switch with no Tor yet): every ask would be refused on the spot,
            // and Tor coming up starts a refresh of its own.
            if (ReferenceEquals(_refreshCts, mine)) IsRefreshing = false;
            var canAsk = !PublicHttp.RefusesEverything;
            foreach (var wait in canAsk ? UnreadRetryDelays : [])
            {
                var unread = balanceTargets
                    .Where(t => IndexOfAccount(t) is var at and >= 0 && Accounts[at].Balance != BalanceRead.Live)
                    .ToList();
                var unreadUtxo = Accounts.Any(a =>
                    UtxoScanChains.Contains(a.Symbol, StringComparer.OrdinalIgnoreCase) &&
                    a.SupportStatus == "Ready" && a.Balance != BalanceRead.Live);
                if (unread.Count == 0 && !unreadUtxo && silentTokens.Count == 0) break;

                await Task.Delay(wait, ct);
                var again = unread.Select(ShowBalanceWhenRead).ToList();
                if (unreadUtxo) again.Add(RefreshUtxoWalletsAsync(prices, ct));
                var tokensAgain = silentTokens.ToList();
                silentTokens.Clear();
                again.AddRange(tokensAgain.Select(ReadTokens));
                await Task.WhenAll(again.Select(ShowWhenDone));
                ct.ThrowIfCancellationRequested();
                SaveBalanceCache();
            }
        }
        catch (OperationCanceledException)
        {
            /* ignored */
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Loc.Instance["status.refreshFailed"], ex.Message);
        }
        finally
        {
            // Only the latest refresh owns the flag: a cancelled one finishing late must not clear it while
            // the refresh that replaced it is still running.
            if (ReferenceEquals(_refreshCts, mine)) IsRefreshing = false;
        }
    }

    /// <summary>
    /// Adds/refreshes a Holdings row for every TRC-20 token at a TRON address (own or watch-only),
    /// so any token — reward tokens, other stablecoins, tokenised assets — shows up, not just USDT.
    /// Like the other token passes, false when nobody answered.
    /// </summary>
    private async Task<bool> AddTronTokenRowsAsync(
        string address, string status,
        IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices, CancellationToken ct, string? owner = null) =>
        ShowTokenRead(await _balances.GetTronTokensAsync(address, ct),
            address, status, prices, marker: "TRC20 on TRON", chain: "TRON", suffix: owner ?? "TRC20", ct: ct);

    private async Task<bool> AddEthTokenRowsAsync(
        string address, string status,
        IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices, CancellationToken ct, string? owner = null) =>
        ShowTokenRead(await _balances.GetEthTokensAsync(address, ct),
            address, status, prices, marker: "ERC20 on Ethereum", chain: "Ethereum", suffix: owner ?? "ERC20", ct: ct);

    /// <summary>Adds/refreshes a Holdings row for every Jetton at a TON address. Read-only: this build
    /// reads jetton balances but does not send them, which the row's status says plainly.</summary>
    private async Task<bool> AddTonJettonRowsAsync(
        string address, string status,
        IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices, CancellationToken ct) =>
        ShowTokenRead(await _balances.GetTonJettonsAsync(address, ct),
            address, status, prices, marker: "Jetton on TON", chain: "TON", suffix: "Jetton", ct: ct);

    /// <summary>Adds/refreshes a Holdings row for every SPL token at a Solana address.</summary>
    private async Task<bool> AddSolTokenRowsAsync(
        string address, string status,
        IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices, CancellationToken ct)
    {
        var tokens = await _balances.GetSolTokensAsync(address, ct);   // all of them, or null
        return ShowTokenRead(tokens is null ? null : new TokenRead(tokens),
            address, status, prices, marker: "SPL on Solana", chain: "Solana", suffix: "SPL", ct: ct);
    }

    /// <summary>
    /// One address's token reading onto its rows. No answer changes no amount: the rows stay, marked as
    /// last known — "could not read" must not look like "sold everything".
    /// </summary>
    private bool ShowTokenRead(
        TokenRead? read, string address, string status,
        IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices,
        string marker, string chain, string suffix, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();   // an answer for a wallet no longer open is not written
        if (read is null)
        {
            foreach (var row in TokenRowsAt(address, marker)) MarkLastKnown(row);
            return false;
        }

        AddTokenRows(read.Tokens, address, status, prices, marker, chain, suffix, ct, read.Settles);
        return true;
    }

    private List<WalletAccountViewModel> TokenRowsAt(string address, string marker) =>
        Accounts.Where(a => a.Derivation == marker &&
                            a.Address.Equals(address, StringComparison.OrdinalIgnoreCase))
            .ToList();

    /// <summary>A row nobody spoke for this time: its amount stands, but no longer as a current one (P0.6).</summary>
    private void MarkLastKnown(WalletAccountViewModel row)
    {
        if (row.Balance != BalanceRead.Live) return;
        var at = Accounts.IndexOf(row);
        if (at >= 0) Accounts[at] = row with { Balance = BalanceRead.Cached };
    }

    /// <summary>Refreshes the NFT list from the wallet's Ethereum address (names + counts only).</summary>
    private async Task RefreshNftsAsync(string address, CancellationToken ct)
    {
        var nfts = await _balances.GetEthNftsAsync(address, ct);
        ct.ThrowIfCancellationRequested();
        Nfts.Clear();
        foreach (var n in nfts) Nfts.Add(n);
        OnPropertyChanged(nameof(HasNfts));
    }

    /// <summary>Adds Holdings rows for BNB / MATIC / AVAX held at our Ethereum (0x) address.</summary>
    private async Task AddEvmSideRowsAsync(
        string address, IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices, CancellationToken ct)
    {
        var reads = await _balances.GetEvmSideReadsAsync(address, ct);
        ct.ThrowIfCancellationRequested();
        foreach (var (symbol, amount, network, canSend) in reads)
        {
            var previous = Accounts.FirstOrDefault(a => a.Derivation == EvmSideDerivation
                && a.Address.Equals(address, StringComparison.OrdinalIgnoreCase)
                && a.Chain.Equals(network, StringComparison.OrdinalIgnoreCase));
            _evmSideReadOk[network] = amount is not null;

            if (amount is null)
            {
                // The network did not answer. Dropping the row would make a holding vanish for a minute
                // and reappear; keeping it as a live reading would claim a check that never happened. It
                // stays, marked as the last known amount (P0.6).
                if (previous is { Balance: BalanceRead.Live })
                    Accounts[Accounts.IndexOf(previous)] = previous with { Balance = BalanceRead.Cached };
                continue;
            }

            if (previous is not null) Accounts.Remove(previous);
            if (amount <= 0m) continue;   // answered, and holds nothing: no row, and the picker says 0

            var (usd, change) = prices.GetValueOrDefault(symbol);
            // "Ready" is a claim that the coin can be moved. A network this build can read but not
            // broadcast on says "Receive only" instead, so the holdings list never promises a send the
            // Send screen will not offer.
            Accounts.Add(new WalletAccountViewModel(
                symbol, $"{symbol} · {network}", canSend ? "Ready" : "Receive only", address, EvmSideDerivation,
                (double)usd, (double)amount.Value, network, (double)change, Balance: BalanceRead.Live));
        }
    }

    /// <summary>
    /// USDT and USDC on BSC, Polygon, Arbitrum, Optimism, Base and Avalanche at the wallet's 0x address —
    /// sendable on their own network. A network that did not answer keeps its last row, marked as such.
    /// </summary>
    private async Task AddEvmStablecoinRowsAsync(
        string address, IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices, CancellationToken ct)
    {
        var reads = await _balances.GetEvmStablecoinsAsync(address, ct);
        ct.ThrowIfCancellationRequested();
        foreach (var (token, amount) in reads)
        {
            var marker = $"ERC20 on {token.Network}";
            var previous = Accounts.FirstOrDefault(a => a.Derivation == marker &&
                a.Contract.Equals(token.Contract, StringComparison.OrdinalIgnoreCase));
            if (amount is null)
            {
                if (previous is { Balance: BalanceRead.Live })
                    Accounts[Accounts.IndexOf(previous)] = previous with { Balance = BalanceRead.Cached };
                continue;
            }

            if (previous is not null) Accounts.Remove(previous);
            if (amount <= 0m) continue;

            var usd = prices.TryGetValue(token.Symbol, out var p) ? (double)p.Usd : 1.0;
            Accounts.Add(new WalletAccountViewModel(
                token.Symbol, $"{token.Name} · {token.Network}", "Ready", address, marker,
                usd, (double)amount.Value, token.Network, 0, Balance: BalanceRead.Live,
                Contract: token.Contract, TokenDecimals: token.Decimals));
        }
    }

    /// <summary>Reconciles the Holdings rows for a set of tokens at one address (TRC-20 or ERC-20).</summary>
    private void AddTokenRows(
        IReadOnlyList<TokenBalance> tokens, string address, string status,
        IReadOnlyDictionary<string, (decimal Usd, decimal Change24h)> prices,
        string marker, string chain, string suffix, CancellationToken ct = default,
        Func<string, bool>? settles = null)
    {
        ct.ThrowIfCancellationRequested();   // an answer for a wallet no longer open is not written
        // Drop previous token rows for this address+network so removed or zeroed tokens don't linger —
        // the ones this answer speaks for. The others are still there as far as anyone knows.
        foreach (var stale in TokenRowsAt(address, marker))
        {
            if (settles is null || settles(stale.Contract)) Accounts.Remove(stale);
            else MarkLastKnown(stale);
        }

        foreach (var tok in tokens)
        {
            // A ticker is a string anybody can set: a token copying "USDT" (or the network's own coin)
            // on any contract but the real one is worth nothing here and folds away — the fake-balance
            // scam priced a million worthless "USDT" at a million dollars and, being priced, was exempt
            // from the spam check.
            var identity = Umbrella.Wallet.Core.Safety.TokenIdentity.Judge(chain, tok.Symbol, tok.Contract);
            var impersonation = identity == Umbrella.Wallet.Core.Safety.TokenIdentityVerdict.Impersonation;

            // Price known tokens from the live feed; the real stablecoins sit at $1 when the feed has no
            // quote; an unknown token shows its real amount at $0 rather than an invented price.
            var usd = impersonation ? 0.0
                : prices.TryGetValue(tok.Symbol, out var pr) && pr.Usd > 0m ? (double)pr.Usd
                : identity == Umbrella.Wallet.Core.Safety.TokenIdentityVerdict.Genuine
                  && tok.Symbol is "USDT" or "USDC" or "DAI" ? 1.0
                : 0.0;

            // Unsolicited airdrop tokens arrive in every TRON/Ethereum account and their NAME is the
            // attack — a lure to a site that asks for a seed phrase. Flag them so Holdings can fold
            // them away; a priced token is never flagged, so this can't hide a real asset.
            var spam = Umbrella.Wallet.Core.Safety.SpamTokenInspector
                .Inspect(tok.Name, tok.Symbol, hasMarketPrice: usd > 0);
            // An SPL mint the wallet cannot identify, with no market price, folds away with the
            // suspected spam — it stays one tap from view, but not beside the real holdings.
            var suspected = spam.IsSuspected || impersonation || (tok.Unverified && usd <= 0);

            // A jetton this build can actually send says "Ready"; one with no jetton-wallet address
            // keeps the honest "Receive only", because the row would otherwise promise a send the
            // picker will not offer (roadmap N.3).
            var rowStatus = marker.StartsWith("Jetton", StringComparison.OrdinalIgnoreCase)
                ? (tok.TokenWallet.Length > 0 ? "Ready" : status)
                : marker.StartsWith("SPL", StringComparison.OrdinalIgnoreCase)
                    ? (tok.Sendable ? "Ready" : status)
                    : status;

            Accounts.Add(new WalletAccountViewModel(
                tok.Symbol, $"{tok.Name} · {suffix}", rowStatus,
                address, marker, usd, (double)tok.Amount, chain, 0,
                IsSuspectedSpam: suspected, Balance: BalanceRead.Live,
                // Carried so a send can route on the CONTRACT and scale by the decimals that
                // contract reports — a ticker identifies neither (roadmap N.1).
                Contract: tok.Contract, TokenDecimals: tok.Decimals, TokenWallet: tok.TokenWallet));
        }
    }

    /// <summary>
    /// Pulls balances from every connected exchange and folds them into Holdings, so exchange
    /// funds sit next to on-chain funds and count toward the same total.
    ///
    /// Assets the price feed doesn't cover are still listed with their real amount at $0 — the
    /// quantity is true, and inventing a price would be worse than showing none.
    /// </summary>
    private async Task RefreshExchangeBalancesAsync(CancellationToken ct)
    {
        // Rows of an exchange that is no longer connected go; the others wait for their own exchange to
        // answer. Removing every row before asking took an exchange's funds off the list, the total and
        // the saved figures whenever it did not answer.
        foreach (var gone in Accounts.Where(a => a.SupportStatus == "Exchange" &&
                                                 !Exchanges.Any(c => IsRowOf(a, c))).ToList())
        {
            Accounts.Remove(gone);
        }

        foreach (var credential in Exchanges.ToList())
        {
            var result = await ExchangeConnectors.FetchBalancesAsync(
                credential.Exchange, credential.ApiKey, credential.ApiSecret, credential.Passphrase, ct);
            ct.ThrowIfCancellationRequested();

            if (!result.Ok)
            {
                ExchangeError = result.Error ?? $"{credential.Exchange}: could not refresh.";
                foreach (var row in Accounts.Where(a => IsRowOf(a, credential)).ToList()) MarkLastKnown(row);
                continue;
            }

            // The shared, fixed price list: asking for exactly what sits on the exchange account would tell
            // the price source what that account holds.
            var prices = await PricesAsync();
            ct.ThrowIfCancellationRequested();

            foreach (var stale in Accounts.Where(a => IsRowOf(a, credential)).ToList()) Accounts.Remove(stale);
            foreach (var asset in result.Assets)
            {
                var (usd, change) = prices.GetValueOrDefault(asset.Symbol);
                Accounts.Add(new WalletAccountViewModel(
                    asset.Symbol,
                    $"{credential.Label} · {asset.Symbol}",
                    "Exchange",
                    credential.Label,
                    credential.Exchange,
                    (double)usd,
                    (double)asset.Amount,
                    credential.Exchange,
                    (double)change,
                    // The row only exists because the exchange answered.
                    Balance: BalanceRead.Live));
            }
        }
    }
}
