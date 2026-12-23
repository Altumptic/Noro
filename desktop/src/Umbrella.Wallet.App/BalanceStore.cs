using System.IO;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.App;

/// <summary>
/// Caches the last-seen balances/prices of the open wallet on this device, so the portfolio total shows
/// instantly on unlock or wallet-switch instead of flashing $0 while the network catches up. It is a
/// display cache only (device-local, never a server); the authoritative amounts always come from the
/// live refresh, which overwrites this a moment later.
///
/// One sealed file per wallet and secret (<see cref="WalletDataKey"/>) — how much someone holds is the
/// first thing a thief wants to know. The old shared plain-text file (<c>balances.json</c>) is deleted
/// unread (<see cref="LegacyRecords"/>): it is only a cache, read again from the chains.
/// </summary>
public sealed class BalanceStore
{
    private const string Domain = "phobia-balances-v1";

    private readonly string _folder;
    private readonly string _legacyPath;

    public BalanceStore(string? folder = null, string? legacyPath = null)
    {
        _folder = folder ?? Path.Combine(AppPaths.DataRoot, "balances");
        _legacyPath = legacyPath ?? Path.Combine(AppPaths.DataRoot, "balances.json");
    }

    /// <summary>
    /// One cached holding, matched back to an account by symbol + address + network.
    ///
    /// The network is part of the identity, not decoration. Ethereum and its L2 rollups all report the
    /// symbol "ETH" at the SAME 0x address, so ETH on Arbitrum and ETH on Base are indistinguishable
    /// without it — four separate holdings collapsing onto one key. Every field after the change is
    /// defaulted so a cache written before it existed still loads.
    ///
    /// <paramref name="Derivation"/> is the row's own marker: a watched account is matched by it, because
    /// the address shown for it moves on to the next unused one. <paramref name="Contract"/> is a token's
    /// contract: anyone can name a token "ETH" or "TRX", and it must not be taken for the coin.
    ///
    /// The rest is what a token or side-network row needs to be rebuilt at the next unlock: those rows are
    /// not derived from the wallet's keys, so the cache is all that knows them until a source answers.
    /// </summary>
    public sealed record Entry(
        string Symbol, string Address, double Amount, double Price, double Change, string Network = "",
        string Derivation = "", string Contract = "", string Name = "", string Status = "", int Decimals = -1,
        string TokenWallet = "", bool Spam = false, DateTimeOffset? ReadAt = null);

    public IReadOnlyList<Entry> Load(WalletDataKey key)
    {
        try
        {
            var path = Path.Combine(_folder, key.FileName);
            if (File.Exists(path)) return key.Read<List<Entry>>(path, Domain) ?? [];

            LegacyRecords.DiscardFile(_legacyPath);   // a cache: read again from the chains
            return [];
        }
        catch
        {
            // corrupt/unreadable → no cache, harmless
        }

        return [];
    }

    public void Save(WalletDataKey key, IEnumerable<Entry> entries)
    {
        try
        {
            Directory.CreateDirectory(_folder);
            key.Write(Path.Combine(_folder, key.FileName), entries.ToList(), Domain);
        }
        catch
        {
            // non-fatal: the cache just won't persist this time
        }
    }

    public void Clear()
    {
        try { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }
        catch { /* non-fatal */ }
        try { if (File.Exists(_legacyPath)) File.Delete(_legacyPath); }
        catch { /* non-fatal */ }
    }
}
