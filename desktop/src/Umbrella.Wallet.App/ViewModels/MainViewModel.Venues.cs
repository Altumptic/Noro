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

/// <summary>Places to buy and sell coins, opened in the browser.</summary>
public partial class MainViewModel
{
    /// <summary>Opens an external URL in the user's default browser. Used by the P2P/DEX directory and
    /// guide links — public destinations only, no wallet data ever travels in the URL.</summary>
    [RelayCommand]
    private void OpenUrl(string? url)
    {
        // Only a well-formed absolute https:// address goes to the shell — parsed, not prefix-matched, and
        // handed over in its normalised form, so nothing in the string can make the shell open a file or
        // run a program (links come from explorers and swap services as well as from the app).
        if (SafeHttpsUrl(url) is not { } safe) return;
        url = safe.AbsoluteUri;
        try
        {
            // A phone has no shell to hand a URL to: its launcher opens the browser.
            if (OperatingSystem.IsAndroid() && CurrentTopLevel() is { Launcher: { } launcher })
                _ = launcher.LaunchUriAsync(safe);
            else
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true,
                });
            StatusMessage = string.Format(Loc.Instance["status.openedInBrowser"], url);
            ShowToast(Loc.Instance["toast.opened"], isError: false);
        }
        catch (Exception ex)
        {
            Fail($"Could not open the link: {ex.Message}");
        }
    }

    /// <summary>Curated non-custodial venues for the P2P & DEX page. Every entry keeps custody with the
    /// user (on-chain DEX or P2P escrow) — no custodial order-book exchanges are listed, in keeping with
    /// the wallet's self-custody stance. These are external sites the user opens in their own browser.</summary>
    public ObservableCollection<P2pVenue> P2pVenues { get; } =
    [
        new("THORSwap", "DEX aggregator", "Non-custodial",
            "Cross-chain swaps (BTC ↔ ETH ↔ more) routed over THORChain — the same engine behind this wallet's own Swap tab.",
            "https://www.thorswap.finance", "TS", "#0A9E8E"),
        new("Uniswap", "DEX", "Non-custodial",
            "The largest Ethereum & L2 DEX. Connect a wallet and swap any ERC-20 on-chain; liquidity from pooled AMMs.",
            "https://app.uniswap.org", "UNI", "#FF007A"),
        new("Jupiter", "DEX aggregator", "Non-custodial",
            "Best-route Solana swaps across every Solana AMM in one transaction. Fast and cheap.",
            "https://jup.ag", "JUP", "#22C55E"),
        new("1inch", "DEX aggregator", "Non-custodial",
            "Splits an order across many DEXes for the best on-chain price across Ethereum and other EVM chains.",
            "https://app.1inch.io", "1IN", "#1B67F0"),
        new("PancakeSwap", "DEX", "Non-custodial",
            "The main BNB Chain DEX (also on Ethereum and more) — swap, provide liquidity, all on-chain.",
            "https://pancakeswap.finance", "CAKE", "#D1884F"),
        new("CoW Swap", "DEX · MEV-protected", "Non-custodial",
            "Settles Ethereum & L2 swaps through batch auctions that shield you from front-running/MEV, and only fills at your limit price. Privacy- and price-friendly.",
            "https://swap.cow.fi", "COW", "#0F4DC4"),
        new("Matcha", "DEX aggregator", "Non-custodial",
            "0x-powered aggregator that routes across dozens of DEXes on Ethereum, Base, Arbitrum and more for the best on-chain fill.",
            "https://matcha.xyz", "MAT", "#2E7DF7"),
        new("Curve", "DEX · stablecoins", "Non-custodial",
            "The deepest liquidity for stablecoin and pegged-asset swaps, with minimal slippage. All on-chain.",
            "https://curve.finance", "CRV", "#F5C542"),
        new("Osmosis", "DEX · Cosmos", "Non-custodial",
            "The main Cosmos-ecosystem DEX — cross-chain swaps over IBC, fast and low-fee, custody stays with you.",
            "https://app.osmosis.zone", "OSMO", "#7A5CFF"),
        new("SushiSwap", "DEX", "Non-custodial",
            "Long-running multi-chain DEX (Ethereum, Arbitrum, Base, Polygon and more) — swap and pool on-chain, no account.",
            "https://www.sushi.com/swap", "SUSHI", "#E5568F"),
        new("Raydium", "DEX · Solana", "Non-custodial",
            "A leading Solana AMM/DEX — fast, cheap on-chain swaps across the Solana ecosystem.",
            "https://raydium.io/swap", "RAY", "#3AB7E0"),
        new("Bisq", "P2P exchange", "Non-custodial · P2P",
            "Desktop, account-free Bitcoin ↔ fiat over a secured peer network with security deposits. Nothing is held by a company.",
            "https://bisq.network", "BSQ", "#25B135"),
        new("Hodl Hodl", "P2P escrow", "Non-custodial · escrow",
            "Global Bitcoin P2P with multisig escrow and no KYC — funds sit in escrow you co-sign, never in custody.",
            "https://hodlhodl.com", "HH", "#F59E0B"),
        new("RoboSats", "P2P · Lightning", "Non-custodial · P2P",
            "Private Bitcoin Lightning P2P using hold invoices. Nickname-only, no accounts, no data collection.",
            "https://robosats.com", "ROBO", "#8A5FD6"),
        new("Peach", "P2P", "Non-custodial · escrow",
            "Bitcoin ↔ fiat peer-to-peer with escrow, mobile-first, many local payment methods.",
            "https://peachbitcoin.com", "PCH", "#F97362"),
        new("Haveno", "P2P · Monero", "Non-custodial · P2P",
            "Decentralised Monero ↔ fiat/crypto exchange with multisig escrow and no accounts — the private-coin counterpart to Bisq.",
            "https://haveno.exchange", "HAV", "#F26822"),
        new("Vexl", "P2P · no-KYC", "Non-custodial · P2P",
            "Buy/sell Bitcoin peer-to-peer through your own social circle, phone-based, no accounts and no data harvesting — privacy first.",
            "https://vexl.it", "VEXL", "#EAB308"),
        new("LocalCoinSwap", "P2P escrow", "Non-custodial · escrow",
            "Global multi-coin P2P with non-custodial escrow and hundreds of payment methods; you hold the keys throughout.",
            "https://localcoinswap.com", "LCS", "#16A34A"),
    ];

    /// <summary>
    /// Redraws the Buy and P2P lists after a language switch: each row's text is computed when the row
    /// is drawn, so a row is replaced by an equal copy to have it drawn again.
    /// </summary>
    private void RelocalizeVenues()
    {
        foreach (var list in new[] { P2pVenues, OnRampVenues })
            for (var i = 0; i < list.Count; i++)
                list[i] = list[i] with { };
        for (var i = 0; i < News.Count; i++)
            News[i] = News[i] with { };
    }

    /// <summary>Card/bank fiat on-ramps for the Buy page. Every one delivers the crypto straight to a
    /// self-custody address you paste at checkout — Umbrella never holds funds or takes a cut. KYC and
    /// availability depend on the provider and your region; the aggregator is listed first for best rates.</summary>
    public ObservableCollection<P2pVenue> OnRampVenues { get; } =
    [
        new("Onramper", "Aggregator", "Delivers to your address",
            "Compares MoonPay, Ramp, Transak, Banxa and more in one place and routes you to the cheapest for your card and country.",
            "https://onramper.com", "ONR", "#3B82F6"),
        new("MoonPay", "On-ramp", "Delivers to your address",
            "Buy 100+ coins with card, Apple/Google Pay or bank transfer. Widely supported, quick verification.",
            "https://www.moonpay.com/buy", "MOON", "#7B61FF"),
        new("Ramp Network", "On-ramp", "Delivers to your address",
            "Card and open-banking purchases with competitive fees; strong European coverage.",
            "https://ramp.network", "RAMP", "#21BF73"),
        new("Transak", "On-ramp", "Delivers to your address",
            "160+ countries, many local payment rails; buy direct to your wallet address.",
            "https://transak.com", "TRSK", "#0052FF"),
        new("Banxa", "On-ramp", "Delivers to your address",
            "Regulated global on-ramp with bank transfer and card, plus lots of local methods.",
            "https://banxa.com", "BNXA", "#0E7C86"),
        new("Mercuryo", "On-ramp", "Delivers to your address",
            "Fast card purchases with a flat, transparent fee; good for smaller top-ups.",
            "https://mercuryo.io", "MERC", "#6E56CF"),
        new("Guardarian", "On-ramp", "Delivers to your address",
            "Buy and sell fiat ↔ crypto, no account required for many amounts; delivered to your address.",
            "https://guardarian.com", "GRD", "#12B886"),
    ];
}
