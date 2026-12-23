using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Core.Seed;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>
/// "Every wallet's balance" (Settings → Wallets, off by default): the figure of each wallet that is not
/// open, kept current in the background.
/// </summary>
public partial class MainViewModel
{
    private CancellationTokenSource? _otherTotalsCts;
    private DateTimeOffset _otherTotalsAt = DateTimeOffset.MinValue;

    /// <summary>How long a read of the other wallets stays good before the next refresh repeats it.</summary>
    private static readonly TimeSpan OtherTotalsReuse = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Reads the balance of every wallet that is not open. The first read of a session opens each one's
    /// vault with the password in use, derives its addresses and drops the phrase again — the same work a
    /// switch does; later reads reuse those addresses. The figures stay in memory: on disk they would have
    /// to be sealed with secrets this session does not hold, and they are gone at lock. A wallet with a
    /// different password keeps no figure rather than a wrong one. Nothing is read while the option is off.
    /// </summary>
    private async Task RefreshOtherWalletTotalsAsync(bool force = false)
    {
        if (!ShowAllWalletTotals || !IsUnlocked) return;
        if (!force && DateTimeOffset.UtcNow - _otherTotalsAt < OtherTotalsReuse) return;
        _otherTotalsAt = DateTimeOffset.UtcNow;

        _otherTotalsCts?.Cancel();
        var cts = _otherTotalsCts = new CancellationTokenSource();
        var ct = cts.Token;
        var epoch = _lockEpoch;
        var password = _sessionPassword;
        var keys = SessionKeys();
        var activeId = _registry.Active?.Id;
        var prices = MarketPriceBook();

        foreach (var wallet in _registry.Wallets.Where(w => w.Id != activeId).ToList())
        {
            if (ct.IsCancellationRequested || epoch != _lockEpoch) return;
            try
            {
                var cached = _otherWalletBalances.TryGetValue(wallet.Id, out var known) ? known : [];
                var scanned = cached.Count > 0 && !_firstAddressOnly.Contains(wallet.Id);
                var entries = cached.Count > 0 ? cached : await AddressesOfAsync(wallet, password, keys, ct);
                if (entries.Count == 0) continue;

                var (fresh, answered) = await ReadEntriesAsync(entries, scanned, prices, ct);
                if (ct.IsCancellationRequested || epoch != _lockEpoch) return;
                if (cached.Count == 0)
                {
                    if (answered == 0) continue;   // nothing was read: a dash, never a zero
                    _firstAddressOnly.Add(wallet.Id);
                    _partialTotals.Add(wallet.Id);   // one address of each coin and no tokens: "at least"
                }

                _otherWalletBalances[wallet.Id] = fresh;
                RefreshWalletList();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                // one wallet unread: the others still count
            }
        }
    }

    /// <summary>Today's USD price of every coin the market knows, by symbol.</summary>
    private Dictionary<string, double> MarketPriceBook() =>
        Market.Where(m => m.HasPrice)
            .GroupBy(m => m.Symbol, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Price, StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a remembered row is what its ticker says: a chain's own coin, or a token on the contract
    /// that ticker stands for.</summary>
    private static bool IsVerifiedEntry(BalanceStore.Entry e) =>
        e.Contract.Length == 0 || TokenIdentity.IsGenuine(e.Network, e.Symbol, e.Contract);

    /// <summary>A remembered row's price today. A token that only calls itself by a coin's ticker has none.</summary>
    private static double PriceOf(BalanceStore.Entry e, Dictionary<string, double> prices) =>
        !IsVerifiedEntry(e) ? 0 : prices.TryGetValue(e.Symbol, out var p) ? p : e.Price;

    /// <summary>
    /// Each remembered holding at today's price, its amount read again where one address holds the
    /// whole balance. A Bitcoin-family figure from the wallet's own scan is the whole HD wallet, which one
    /// address cannot reproduce — it is kept as it was, like tokens and anything else without a reader.
    /// Also says how many amounts a server answered for.
    /// </summary>
    private async Task<(List<BalanceStore.Entry> Entries, int Answered)> ReadEntriesAsync(
        List<BalanceStore.Entry> entries, bool scanned, Dictionary<string, double> prices, CancellationToken ct)
    {
        var answered = 0;
        var reads = entries.Select(async e =>
        {
            var price = PriceOf(e, prices);
            var chain = ParseChain(e.Symbol);
            var info = chain is null ? null : ChainCatalog.All.FirstOrDefault(c => c.Id == chain);
            var isBase = info is not null && e.Contract.Length == 0 &&
                         (e.Network.Length == 0 || e.Network == info.Name);
            var keep = !isBase || !IsRealAddress(e.Address) ||
                       (scanned && UtxoScanChains.Contains(e.Symbol, StringComparer.OrdinalIgnoreCase));
            if (keep) return e with { Price = price };

            var read = await _balances.GetBalanceAsync(chain!.Value, e.Address, ct);
            if (read is null) return e with { Price = price };
            Interlocked.Increment(ref answered);
            return e with { Amount = (double)read.NativeAmount, Price = price };
        });
        var fresh = (await Task.WhenAll(reads)).ToList();
        return (fresh, answered);
    }

    /// <summary>The receive address of every coin a never-opened wallet holds, as empty holdings to read.
    /// The phrase lives only inside this method.</summary>
    private async Task<List<BalanceStore.Entry>> AddressesOfAsync(
        WalletEntry wallet, string? password, SessionVaultKeys? keys, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(password)) return [];
        var vault = new EncryptedFileSeedVault(_registry.VaultPathFor(wallet));
        if (!vault.Exists) return [];

        string mnemonic;
        try
        {
            mnemonic = keys is null
                ? await vault.UnlockAsync(password)
                : await vault.UnlockWithSessionKeysAsync(password, keys);
        }
        catch
        {
            return [];   // its own password: no figure, never a guess
        }

        return await Task.Run(() =>
        {
            var list = new List<BalanceStore.Entry>();
            // A watch-only wallet: the addresses it watches (its accounts need a scan, left to its own view).
            if (WatchWalletFile.IsWatchSecret(mnemonic))
            {
                try
                {
                    // No network name: the coin's own chain, so it is read.
                    foreach (var a in WatchWalletFile.Load(vault.VaultPath, mnemonic).Addresses)
                        list.Add(new BalanceStore.Entry(a.Symbol, a.Address, 0, 0, 0));
                }
                catch
                {
                    // its description does not open: no figure, never a guess
                }
                return list;
            }

            if (!_mnemonics.Validate(mnemonic).IsValid)
            {
                if (TonMnemonic.IsTonMnemonic(mnemonic))
                {
                    var (tonAddress, _) = TonMnemonic.DeriveWallet(mnemonic);
                    list.Add(new BalanceStore.Entry("TON", tonAddress, 0, 0, 0));
                }
                return list;   // a Monero seed: its balance needs the Monero service, not an address
            }

            var deriver = new HdAddressDeriver();
            foreach (var chain in ChainCatalog.All)
            {
                if (wallet.Coins is { Count: > 0 } coins && !coins.Contains(chain.Symbol, StringComparer.OrdinalIgnoreCase)) continue;
                if (!ChainCatalog.HasRealAddress(chain.Id) || chain.Id == ChainId.Xmr) continue;
                try
                {
                    list.Add(new BalanceStore.Entry(
                        chain.Symbol, deriver.DeriveReceiveAddress(mnemonic, chain.Id).Address, 0, 0, 0, chain.Name));
                }
                catch
                {
                    // a chain this phrase cannot derive: left out
                }
            }
            return list;
        }, ct);
    }
}
