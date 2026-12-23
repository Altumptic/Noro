namespace Umbrella.Wallet.Core.Safety;

/// <summary>What the wallet can say about a token's identity from its network, ticker and contract.</summary>
public enum TokenIdentityVerdict
{
    /// <summary>The contract IS the real token of that ticker on that network.</summary>
    Genuine,
    /// <summary>The ticker belongs to a coin, or to money the wallet knows the real contract of — and this is
    /// another contract. A fake "USDT" airdropped to millions of addresses is the scam this exists for.</summary>
    Impersonation,
    /// <summary>A ticker the wallet keeps no contract for; nothing either way.</summary>
    Unknown,
}

/// <summary>
/// The real contracts of the tokens the wallet can price or draw a logo for.
///
/// A token's ticker is a string anybody can set. The wallet priced tokens by ticker, so a worthless
/// token calling itself "USDT" was valued at a dollar a unit, never flagged as spam (a priced token is
/// exempt), and a million of them appeared as a million dollars — the lure of the fake-balance scam. So
/// a token gets a price, a logo and a place in the coin's own row only on a contract listed here.
///
/// Three answers. On its listed contract a token is genuine. A ticker that belongs to a blockchain's own
/// coin (an ERC-20 "LTC", a jetton "ETH"), to a dollar coin, or to another token listed for the same
/// network is an impersonation on any other contract: worth nothing here and folded away. Everything else
/// is unknown: shown with its amount, without a price or a logo.
///
/// Add a contract only after checking it on the network's own explorer.
/// </summary>
public static class TokenIdentity
{
    private static readonly Dictionary<string, Dictionary<string, string[]>> Canonical =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["TRON"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["USDT"] = ["TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t"],
                ["USDC"] = ["TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8"],
            },
            ["Ethereum"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["USDT"] = ["0xdac17f958d2ee523a2206206994597c13d831ec7"],
                ["USDC"] = ["0xa0b86991c6218b36c1d19d4a2e9eb0ce3606eb48"],
                ["DAI"] = ["0x6b175474e89094c44da98b954eedeac495271d0f"],
                ["WETH"] = ["0xc02aaa39b223fe8d0a0e5c4f27ead9083c756cc2"],
                ["WBTC"] = ["0x2260fac5e5542a773aa44fbcfedf7c193bc2c599"],
                ["LINK"] = ["0x514910771af9ca656af840dff83e8264ecf986ca"],
                ["UNI"] = ["0x1f9840a85d5af5bf1d1762f925bdaddc4201f984"],
                // Coins of other networks that also exist as their makers' own token on Ethereum.
                ["BNB"] = ["0xb8c77482e45f1f44de1745f52c74426c631bdd52"],
                ["MATIC"] = ["0x7d1afa7b718fb893db30a3abc0cfc608aacfebb0"],
                ["POL"] = ["0x455e53cbb86018ac2b8092fdcd39d8444affc3f6"],
                ["CRO"] = ["0xa0b73e1ff0b80914ab6fe0444e65848c4c34450b"],
                ["FTM"] = ["0x4e15361fd6b4bb609fa63c81a2be19d873717870"],
                ["NEAR"] = ["0x85f17cf997934a597031b2e18a9ab6ebd4b9f6a4"],
            },
            // USDT and USDC on the other EVM networks: the contracts PublicChainBalanceClient reads.
            ["BSC"] = Dollars("0x55d398326f99059ff775485246999027b3197955", "0x8ac76a51cc950d9822d68b83fe1ad97b32cd580d"),
            ["Polygon"] = Dollars("0xc2132d05d31c914a87c6611c10748aeb04b58e8f", "0x3c499c542cef5e3811e1192ce70d8cc03d5c3359"),
            ["Arbitrum One"] = Dollars("0xfd086bc7cd5c481dcc9c85ebe478a1c0b69fcbb9", "0xaf88d065e77c8cc2239327c5edb3a432268e5831"),
            ["Optimism"] = Dollars("0x94b008aa00579c1307b0ef2c499ad98a8ce58e58", "0x0b2c639c533813f4aa9d7837caf62653d097ff85"),
            ["Avalanche"] = Dollars("0x9702230a8ea53601f5cd2dc00fdbc13d4df4a8c7", "0xb97ef9ef8734c71904d8002f8b6bc66dd9c48a6e"),
            ["Base"] = Dollars(null, "0x833589fcd6edb6e08f4c7c32d4f71b54bda02913"),
            ["TON"] = new(StringComparer.OrdinalIgnoreCase)
            {
                // The jetton master, workchain:hash. It arrives in that form or as EQ…/UQ…; Same() reads both.
                ["USDT"] = ["0:b113a994b5024a16719f69139328eb759596c38a25f59028b146fecdc3621dfe"],
            },
        };

    /// <summary>Tickers that mean a dollar wherever they appear: a contract we do not know that uses one is
    /// claiming to be money.</summary>
    private static readonly HashSet<string> Money = new(StringComparer.OrdinalIgnoreCase) { "USDT", "USDC" };

    /// <summary>Every blockchain's own coin, under each ticker it trades by. The real coin is never a token,
    /// except on the contracts listed above.</summary>
    private static readonly HashSet<string> Coins = new(
        Chains.ChainCatalog.All.Select(c => c.Symbol).Concat(["BNB", "MATIC", "POL", "AVAX", "FTM", "CRO", "GRAM"]),
        StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, string[]> Dollars(string? usdt, string usdc)
    {
        var known = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) { ["USDC"] = [usdc] };
        if (usdt is not null) known["USDT"] = [usdt];
        return known;
    }

    /// <summary>True for a token on a contract listed here: the only kind that is priced, drawn with a logo
    /// and added to the coin's own row.</summary>
    public static bool IsGenuine(string network, string symbol, string contract) =>
        Judge(network, symbol, contract) == TokenIdentityVerdict.Genuine;

    public static TokenIdentityVerdict Judge(string network, string symbol, string contract)
    {
        var ticker = (symbol ?? string.Empty).Trim();
        if (ticker.Length == 0) return TokenIdentityVerdict.Unknown;
        var address = (contract ?? string.Empty).Trim();

        // Solana's tokens are known by their mint, and take their ticker from this wallet's own list.
        if (string.Equals(network, "Solana", StringComparison.OrdinalIgnoreCase) &&
            Chains.SolanaTokens.KnownMints.TryGetValue(address, out var mint) &&
            string.Equals(mint.Symbol, ticker, StringComparison.OrdinalIgnoreCase))
            return TokenIdentityVerdict.Genuine;

        if (Canonical.TryGetValue(network ?? string.Empty, out var tickers) &&
            tickers.TryGetValue(ticker, out var real))
        {
            return real.Any(c => Same(c, address)) ? TokenIdentityVerdict.Genuine : TokenIdentityVerdict.Impersonation;
        }

        return Coins.Contains(ticker) || Money.Contains(ticker)
            ? TokenIdentityVerdict.Impersonation
            : TokenIdentityVerdict.Unknown;
    }

    /// <summary>Whether two spellings are one contract. Hex (0x…) compares without case: the case is only
    /// EIP-55's checksum. Base58 (TRON) compares exactly, since there case is part of the address. A TON
    /// address has a raw form and several printed ones, so it is compared by what it decodes to.</summary>
    private static bool Same(string known, string given)
    {
        if (known.StartsWith("0:", StringComparison.Ordinal))
            return string.Equals(known, TonRaw(given), StringComparison.OrdinalIgnoreCase);
        return string.Equals(known, given, known.StartsWith("0x", StringComparison.Ordinal)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal);
    }

    private static string TonRaw(string address)
    {
        if (address.Contains(':')) return address;
        try
        {
            var (workchain, hash, _) = Ton.TonTransfer.ParseFriendlyAddress(address);
            return $"{workchain}:{Convert.ToHexString(hash)}";
        }
        catch
        {
            return string.Empty;   // not an address at all: it equals nothing
        }
    }
}
