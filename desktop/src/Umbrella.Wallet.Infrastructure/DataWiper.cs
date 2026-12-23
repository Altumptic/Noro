using System.Collections.Generic;
using System.IO;

namespace Umbrella.Wallet.Infrastructure;

/// <summary>
/// Completely removes every piece of wallet data this app keeps on the PC: the encrypted seed vault,
/// the UI settings, the profile images, the watch-address list, the encrypted exchange credentials,
/// every encrypted backup left aside, and the Monero wallet (keys + cache).
///
/// The bundled runtime binaries — Tor and monero-wallet-rpc — are deliberately left intact, so the
/// app still runs after a wipe and can create a fresh wallet. Each step is independent: a locked or
/// missing file is recorded and skipped rather than aborting the whole wipe.
/// </summary>
public static class DataWiper
{
    public sealed record WipeResult(int Removed, IReadOnlyList<string> Failed);

    public static WipeResult WipeAll() => WipeAll(AppPaths.DataRoot);

    /// <summary>Wipes wallet data under <paramref name="root"/>. Root is a parameter so the safety
    /// test can run against a temp folder instead of the user's real data directory.</summary>
    public static WipeResult WipeAll(string root)
    {
        var removed = 0;
        var failed = new List<string>();

        void DeleteFile(string path)
        {
            try
            {
                if (File.Exists(path)) { File.Delete(path); removed++; }
            }
            catch
            {
                failed.Add(path);
            }
        }

        void DeleteDir(string path)
        {
            try
            {
                if (Directory.Exists(path)) { Directory.Delete(path, recursive: true); removed++; }
            }
            catch
            {
                failed.Add(path);
            }
        }

        DeleteFile(Path.Combine(root, "vault.json"));           // the encrypted seed (Main wallet)
        DeleteFile(Path.Combine(root, "vault.json.watch"));     // a watch-only Main wallet's sealed description
        DeleteFile(Path.Combine(root, "wallets.json"));         // multi-wallet index
        DeleteDir(Path.Combine(root, "wallets"));               // every additional wallet's encrypted vault
        // Each wallet's own records, sealed per wallet and secret (WalletDataKey), and the plain-text files
        // earlier versions kept them in, in case one was never taken over.
        DeleteDir(Path.Combine(root, "watched"));               // the addresses each wallet watches
        DeleteFile(Path.Combine(root, "watch-addresses.json")); // ... as one plain list, before
        DeleteDir(Path.Combine(root, "found"));                 // addresses each wallet holds at other apps' paths
        DeleteDir(Path.Combine(root, "picked"));                // copies of files chosen in the phone's file dialog
        DeleteDir(Path.Combine(root, "activity"));              // each wallet's activity / transaction log
        DeleteFile(Path.Combine(root, "activity.json"));        // ... as one plain file, before
        DeleteDir(Path.Combine(root, "history"));               // each wallet's on-chain history as read so far
        DeleteDir(Path.Combine(root, "swaps"));                 // the swaps paid for from this device, and how they ended
        DeleteFile(Path.Combine(root, "swaps.json"));           // ... as one plain file, before
        DeleteDir(Path.Combine(root, "balances"));              // cached balances (device-only display cache)
        DeleteFile(Path.Combine(root, "balances.json"));        // ... as one plain file, before
        DeleteFile(Path.Combine(root, "exchanges.bin"));        // encrypted exchange API keys
        DeleteFile(Path.Combine(root, "ui-settings.json"));     // theme, language, profile paths
        DeleteDir(Path.Combine(root, "profile"));               // avatar / banner / background images
        DeleteDir(Path.Combine(root, "monero"));                // Monero wallet keys + cache (not the binary)

        // These four survived a "delete everything" until now, and two of them are the user's own
        // content. The address book is the list of people they transact with - written in PLAIN TEXT -
        // and the notes are what they wrote about their own transactions. For a wallet meant for
        // somebody under pressure, leaving those on disk after they asked for the wallet to be gone is
        // the most consequential thing this function could get wrong.
        DeleteFile(Path.Combine(root, "address-book.bin"));     // saved counterparty addresses (encrypted)
        DeleteFile(Path.Combine(root, "address-book.json"));    // the pre-4.7 plaintext book, if migration never ran
        DeleteDir(Path.Combine(root, "addresses"));             // how many addresses each wallet has issued
        DeleteFile(Path.Combine(root, "addr-indexes.json"));    // ... as one plain file, up to 4.10.0
        DeleteFile(Path.Combine(root, "market.json"));          // cached prices
        DeleteFile(Path.Combine(root, "fx-rates.json"));        // cached currency rates
        DeleteDir(Path.Combine(root, "updates"));               // a downloaded release waiting to be installed
        DeleteFile(Path.Combine(root, "unlock-guard.bin"));     // the panic password's check (rewritten as noise)

        // Private transaction notes are one encrypted file PER WALLET (tx-notes-<id>.bin), so they
        // cannot be named individually here.
        try
        {
            if (Directory.Exists(root))
            {
                foreach (var notes in Directory.EnumerateFiles(root, "tx-notes-*.bin"))
                    DeleteFile(notes);
                // The user's own explorer keys, one per wallet (roadmap N.15).
                foreach (var key in Directory.EnumerateFiles(root, "explorer-key-*.bin"))
                    DeleteFile(key);
            }
        }
        catch
        {
            // enumeration failure is non-fatal
        }

        // Every encrypted backup that a restore left beside the vault (vault.json.replaced-*).
        try
        {
            if (Directory.Exists(root))
            {
                foreach (var backup in Directory.EnumerateFiles(root, "vault.json.replaced-*"))
                    DeleteFile(backup);
                foreach (var backup in Directory.EnumerateFiles(root, "vault.json.watch.replaced-*"))
                    DeleteFile(backup);
            }
        }
        catch
        {
            // enumeration failure is non-fatal
        }

        return new WipeResult(removed, failed);
    }
}
