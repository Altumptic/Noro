using System.Globalization;
using System.Net.Http.Json;
using System.Numerics;
using System.Text.Json;
using Nethereum.Signer;
using Umbrella.Wallet.Core.Chains;

namespace Umbrella.Wallet.Infrastructure.Network;

public sealed record EthSendQuote(
    string From,
    string To,
    decimal AmountEth,
    BigInteger AmountWei,
    BigInteger Nonce,
    BigInteger GasPriceWei,
    decimal MaxFeeEth,
    string Rpc,
    long ChainId = 1,
    string Symbol = "ETH",
    IReadOnlyList<string>? Rpcs = null,
    // Contract-call fields, set only for a THORChain router deposit (ETH-from swap). Data is the
    // encoded depositWithExpiry calldata; GasLimit covers the contract call, not a 21k transfer.
    string? Data = null,
    long GasLimit = 21_000);

/// <summary>
/// How an EVM broadcast ended. <paramref name="Unclear"/> means the transaction was signed and sent but
/// the network never said whether it took it: it may be in the mempool with this nonce, so it must not
/// be offered as a retry — a fresh send with the next nonce would pay twice.
/// </summary>
public sealed record EthSendResult(bool Ok, string? TxHash, string? Error, bool Unclear = false);

/// <summary>An EVM network the wallet can send native coin on, sharing the same 0x address as Ethereum.</summary>
public sealed record EvmChain(string Symbol, string Name, long ChainId, string ExplorerTx, IReadOnlyList<string> Rpcs);

/// <summary>
/// Real Ethereum mainnet send: nonce + gas price come from public RPCs, the transaction is
/// signed LOCALLY (EIP-155, chainId 1) with the key derived from the vault mnemonic, and only
/// the signed raw bytes are broadcast. The private key never leaves the process.
/// The signer is pinned to the official EIP-155 test vector in the test suite.
/// </summary>
public sealed class EthTransactionSender(HttpClient? http = null, TimeProvider? time = null)
{
    private const long ChainId = 1;
    private const long TransferGasLimit = 21_000;

    private static readonly string[] Rpcs =
    [
        // Checked October 2026: Cloudflare's gateway was answering "Internal error" to every balance
        // read and Ankr now requires an API key, which left Ethereum one server deep. Cloudflare stays
        // last in case it recovers.
        "https://ethereum-rpc.publicnode.com",
        "https://eth.drpc.org",
        "https://1rpc.io/eth",
        "https://cloudflare-eth.com",
    ];

    /// <summary>The EVM networks a native send is supported on (same 0x address, EIP-155 signing).</summary>
    public static readonly IReadOnlyDictionary<string, EvmChain> Chains =
        new Dictionary<string, EvmChain>(StringComparer.OrdinalIgnoreCase)
        {
            ["ETH"] = new("ETH", "Ethereum", 1, "etherscan.io/tx/", Rpcs),
            ["BNB"] = new("BNB", "BSC", 56, "bscscan.com/tx/",
                ["https://bsc-dataseed.binance.org", "https://bsc-dataseed1.defibit.io", "https://bsc-rpc.publicnode.com"]),
            ["MATIC"] = new("MATIC", "Polygon", 137, "polygonscan.com/tx/",
                ["https://polygon.drpc.org", "https://1rpc.io/matic", "https://polygon-bor-rpc.publicnode.com"]),
            ["AVAX"] = new("AVAX", "Avalanche", 43114, "snowtrace.io/tx/",
                ["https://api.avax.network/ext/bc/C/rpc", "https://avalanche-c-chain-rpc.publicnode.com"]),
            ["FTM"] = new("FTM", "Fantom", 250, "ftmscan.com/tx/",
                ["https://rpcapi.fantom.network", "https://fantom.drpc.org", "https://1rpc.io/ftm"]),
            ["CRO"] = new("CRO", "Cronos", 25, "cronoscan.com/tx/",
                ["https://evm.cronos.org", "https://cronos-evm-rpc.publicnode.com"]),
            // Ethereum L2 rollups. Their native coin IS ETH (not a separate token), and they share the
            // SAME 0x address and key as Ethereum — so the coin Symbol stays "ETH" and only the network,
            // chain id and explorer differ. Keyed by the network (ARB/BASE/OP), never by "ETH", so the
            // Ethereum-mainnet entry above is untouched. Signing is identical EIP-155 with the chain id.
            ["ARB"] = new("ETH", "Arbitrum One", 42161, "arbiscan.io/tx/",
                ["https://arb1.arbitrum.io/rpc", "https://arbitrum-one-rpc.publicnode.com"]),
            ["BASE"] = new("ETH", "Base", 8453, "basescan.org/tx/",
                ["https://mainnet.base.org", "https://base.publicnode.com"]),
            ["OP"] = new("ETH", "Optimism", 10, "optimistic.etherscan.io/tx/",
                ["https://mainnet.optimism.io", "https://optimism-rpc.publicnode.com"]),
            // Linea is EVM-equivalent: the same EIP-155 signing and the same 21,000 intrinsic gas for a
            // native transfer, so the signer pinned to the official EIP-155 vector covers it with only
            // the chain id changing. Newly enabled — verify with a small amount before trusting it.
            //
            ["LINEA"] = new("ETH", "Linea", 59144, "lineascan.build/tx/",
                ["https://rpc.linea.build", "https://linea.drpc.org"]),
            // zkSync Era charges what its own estimate says, not a flat 21,000 — which is why sending
            // here waited until the gas limit came from the chain (eth_estimateGas) instead of a
            // constant. Signing is the same EIP-155 with its chain id.
            ["ZKSYNC"] = new("ETH", "zkSync Era", 324, "explorer.zksync.io/tx/",
                ["https://mainnet.era.zksync.io", "https://zksync.drpc.org"]),
        };

    /// <summary>The explorer-tx base for a chain id (used at confirm time, when a quote carries only its
    /// chain id — the L2 rollups all report Symbol "ETH", so they can't be told apart by symbol).</summary>
    public static string ExplorerTxForChainId(long chainId) =>
        Chains.Values.FirstOrDefault(c => c.ChainId == chainId)?.ExplorerTx ?? "etherscan.io/tx/";

    private HttpClient Http => http ?? PublicHttp.For(PublicHttp.NetworkPurpose.Broadcast);

    /// <summary>
    /// Prepares a send: validates inputs, fetches balance / nonce / gas price, and returns a
    /// quote for explicit user confirmation. Nothing is signed here.
    /// </summary>
    public async Task<(EthSendQuote? Quote, string? Error)> PrepareAsync(
        string fromAddress,
        string toAddress,
        decimal amountEth,
        EvmChain? chain = null,
        CancellationToken ct = default)
    {
        chain ??= Chains["ETH"];
        if (!IsHexAddress(toAddress))
        {
            return (null, "Destination must be a 0x… (EVM) address of 42 characters.");
        }

        if (amountEth <= 0)
        {
            return (null, "Amount must be positive.");
        }

        var amountWei = new BigInteger(amountEth * 1_000_000_000_000_000_000m);

        foreach (var rpc in chain.Rpcs)
        {
            try
            {
                var balanceHex = await CallAsync(rpc, "eth_getBalance", new object[] { fromAddress, "latest" }, ct);
                var nonceHex = await CallAsync(rpc, "eth_getTransactionCount", new object[] { fromAddress, "pending" }, ct);
                var gasHex = await CallAsync(rpc, "eth_gasPrice", Array.Empty<object>(), ct);
                if (balanceHex is null || nonceHex is null || gasHex is null) continue;

                // The gas a transfer costs is the chain's answer, not a constant: it is 21,000 on
                // Ethereum and its EVM-equivalent chains, and more on zkSync Era, where a wallet that
                // assumed 21,000 would sign a transaction that can never execute.
                var estimateHex = await CallAsync(rpc, "eth_estimateGas", new object[]
                {
                    new { from = fromAddress, to = toAddress, value = "0x" + amountWei.ToString("x").TrimStart('0') },
                }, ct);
                if (estimateHex is null) continue;
                var estimated = FromHex(estimateHex);
                // A fifth more than the estimate, and never below the intrinsic cost of a transfer.
                var gasLimit = BigInteger.Max(estimated * 120 / 100, TransferGasLimit);

                var balance = FromHex(balanceHex);
                var nonce = FromHex(nonceHex);
                var gasPrice = FromHex(gasHex);
                // 5% headroom: enough that a small gas-price move between quote and broadcast
                // doesn't strand the transaction, without overpaying the way a 20% pad did.
                var paddedGasPrice = gasPrice * 105 / 100;
                var maxFeeWei = paddedGasPrice * gasLimit;

                if (balance < amountWei + maxFeeWei)
                {
                    var have = (decimal)balance / 1_000_000_000_000_000_000m;
                    return (null,
                        $"Insufficient funds: balance {have:0.######} {chain.Symbol}, " +
                        $"need {amountEth:0.######} {chain.Symbol} + ~{(decimal)maxFeeWei / 1_000_000_000_000_000_000m:0.######} {chain.Symbol} fee.");
                }

                return (new EthSendQuote(
                    fromAddress, toAddress, amountEth, amountWei, nonce, paddedGasPrice,
                    (decimal)maxFeeWei / 1_000_000_000_000_000_000m, rpc,
                    chain.ChainId, chain.Symbol, chain.Rpcs, GasLimit: (long)gasLimit), null);
            }
            catch
            {
                // try next RPC
            }
        }

        return (null, $"All public {chain.Name} RPCs are unreachable — check your connection (or Tor).");
    }

    /// <summary>Signs the quoted transfer with the given private key and broadcasts it.</summary>
    public async Task<EthSendResult> SignAndBroadcastAsync(
        EthSendQuote quote,
        byte[] privateKey,
        CancellationToken ct = default)
    {
        string signedHex;
        try
        {
            signedHex = SignTransfer(
                privateKey, quote.ChainId, quote.To, quote.AmountWei, quote.Nonce, quote.GasPriceWei, quote.GasLimit);
        }
        catch (Exception ex)
        {
            return new EthSendResult(false, null, $"Signing failed: {ex.Message}");
        }

        return await BroadcastAsync(signedHex, quote.Rpcs ?? Rpcs, ct);
    }

    /// <summary>
    /// EIP-155 legacy transfer signature (chainId 1). Public so the test suite can pin it to the
    /// official EIP-155 example transaction byte-for-byte.
    /// </summary>
    public static string SignTransfer(
        byte[] privateKey,
        string to,
        BigInteger amountWei,
        BigInteger nonce,
        BigInteger gasPriceWei,
        BigInteger gasLimit) =>
        SignTransfer(privateKey, ChainId, to, amountWei, nonce, gasPriceWei, gasLimit);

    /// <summary>EIP-155 legacy transfer signature for any EVM chain id (same signing across chains).</summary>
    public static string SignTransfer(
        byte[] privateKey,
        long chainId,
        string to,
        BigInteger amountWei,
        BigInteger nonce,
        BigInteger gasPriceWei,
        BigInteger gasLimit)
    {
        var signer = new LegacyTransactionSigner();
        return signer.SignTransaction(privateKey, chainId, to, amountWei, nonce, gasPriceWei, gasLimit);
    }

    /// <summary>THORChain deposits touch a contract, so they need more gas than a 21k transfer.</summary>
    private const long SwapGasLimit = 120_000;
    private const string EthZeroAsset = "0x0000000000000000000000000000000000000000";

    /// <summary>
    /// ABI-encodes a THORChain router <c>depositWithExpiry(address vault, address asset, uint256 amount,
    /// string memo, uint256 expiry)</c> call. For native ETH the asset is the zero address and the ETH is
    /// carried as the tx value. Hand-rolled (no extra package) and pure, so the test suite pins the 4-byte
    /// selector (0x44bc937b) and the exact word layout — the one place a mistake would matter.
    /// </summary>
    public static string EncodeDepositWithExpiry(
        string vault, string asset, BigInteger amount, string memo, BigInteger expiry)
    {
        var hash = new Nethereum.Util.Sha3Keccack()
            .CalculateHash("depositWithExpiry(address,address,uint256,string,uint256)");
        if (hash.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hash = hash[2..];
        var selector = hash[..8];

        var memoBytes = System.Text.Encoding.UTF8.GetBytes(memo);
        var pad = (32 - (memoBytes.Length % 32)) % 32;

        var sb = new System.Text.StringBuilder();
        sb.Append(Word(AddressBytes(vault)));       // head[0] vault
        sb.Append(Word(AddressBytes(asset)));       // head[1] asset
        sb.Append(Word(UIntBytes(amount)));         // head[2] amount
        sb.Append(Word(UIntBytes(new BigInteger(160)))); // head[3] offset to memo = 5*32
        sb.Append(Word(UIntBytes(expiry)));         // head[4] expiry
        sb.Append(Word(UIntBytes(new BigInteger(memoBytes.Length)))); // tail: memo length
        sb.Append(Convert.ToHexString(memoBytes).ToLowerInvariant()); // tail: memo bytes
        sb.Append(new string('0', pad * 2));        // right-pad to a 32-byte boundary

        return "0x" + selector + sb;
    }

    private static byte[] AddressBytes(string addr)
    {
        var h = addr.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? addr[2..] : addr;
        return Convert.FromHexString(h.PadLeft(40, '0')); // 20 bytes
    }

    private static byte[] UIntBytes(BigInteger v) => v.ToByteArray(isUnsigned: true, isBigEndian: true);

    /// <summary>A 32-byte ABI word: the value right-aligned, left-padded with zeros, as 64 hex chars.</summary>
    private static string Word(byte[] value) =>
        Convert.ToHexString(value).ToLowerInvariant().PadLeft(64, '0');

    /// <summary>
    /// Prepares an ETH-from THORChain swap: a router.depositWithExpiry call carrying the ETH as value and
    /// the swap memo as calldata. Balance/nonce/gas come from the same public RPCs as a transfer; nothing
    /// is signed here. <paramref name="router"/> is the THORChain router, <paramref name="vault"/> the
    /// inbound asgard vault (both from the quote).
    /// </summary>
    public async Task<(EthSendQuote? Quote, string? Error)> PrepareSwapAsync(
        string fromAddress, string router, string vault, decimal amountEth, string memo, BigInteger expiry,
        CancellationToken ct = default)
    {
        if (!IsHexAddress(router) || !IsHexAddress(vault))
            return (null, "THORChain returned an invalid router/vault address for an ETH swap.");
        if (amountEth <= 0) return (null, "Amount must be positive.");

        var amountWei = new BigInteger(amountEth * 1_000_000_000_000_000_000m);
        string data;
        try { data = EncodeDepositWithExpiry(vault, EthZeroAsset, amountWei, memo, expiry); }
        catch (Exception ex) { return (null, $"Could not encode the swap call: {ex.Message}"); }

        var eth = Chains["ETH"];
        foreach (var rpc in eth.Rpcs)
        {
            try
            {
                var balanceHex = await CallAsync(rpc, "eth_getBalance", new object[] { fromAddress, "latest" }, ct);
                var nonceHex = await CallAsync(rpc, "eth_getTransactionCount", new object[] { fromAddress, "pending" }, ct);
                var gasHex = await CallAsync(rpc, "eth_gasPrice", Array.Empty<object>(), ct);
                if (balanceHex is null || nonceHex is null || gasHex is null) continue;

                var balance = FromHex(balanceHex);
                var nonce = FromHex(nonceHex);
                var paddedGasPrice = FromHex(gasHex) * 105 / 100;
                var maxFeeWei = paddedGasPrice * SwapGasLimit;

                if (balance < amountWei + maxFeeWei)
                {
                    var have = (decimal)balance / 1_000_000_000_000_000_000m;
                    return (null, $"Insufficient ETH: balance {have:0.######}, need {amountEth:0.######} + " +
                                  $"~{(decimal)maxFeeWei / 1_000_000_000_000_000_000m:0.######} fee.");
                }

                return (new EthSendQuote(
                    fromAddress, router, amountEth, amountWei, nonce, paddedGasPrice,
                    (decimal)maxFeeWei / 1_000_000_000_000_000_000m, rpc, 1, "ETH", eth.Rpcs, data, SwapGasLimit), null);
            }
            catch
            {
                // try next RPC
            }
        }
        return (null, "All public Ethereum RPCs are unreachable — check your connection (or Tor).");
    }

    /// <summary>
    /// Quotes an ERC-20 transfer (roadmap N.1): a transaction TO the token contract, carrying zero
    /// ether, with the real recipient and amount in the calldata.
    ///
    /// Two things here lose money if they are wrong, so neither is taken on trust:
    ///
    /// <list type="number">
    /// <item>The <b>decimals</b> come from the caller, and the amount is converted in exact integer
    /// arithmetic by <see cref="Erc20Transfer"/>, which REFUSES an amount finer than the token can
    /// represent rather than rounding it.</item>
    /// <item>The <b>token balance</b> is read from the contract itself with an <c>eth_call</c> to
    /// <c>balanceOf</c>, not from whatever the wallet last displayed. A cached row that is a minute
    /// old is not a reason to build a transaction that will revert and burn the fee.</item>
    /// </list>
    ///
    /// The fee is paid in the chain's native coin, so the ether balance has to cover it even though
    /// the transfer itself moves none.
    /// </summary>
    public async Task<(EthSendQuote? Quote, string? Error)> PrepareTokenAsync(
        string fromAddress,
        string contract,
        string toAddress,
        decimal amount,
        int decimals,
        EvmChain? chain = null,
        CancellationToken ct = default)
    {
        chain ??= Chains["ETH"];
        if (!IsHexAddress(contract)) return (null, "That token's contract address is not a 0x… address.");
        if (!IsHexAddress(toAddress)) return (null, "Destination must be a 0x… (EVM) address of 42 characters.");
        if (amount <= 0) return (null, "Amount must be positive.");
        if (decimals is < 0 or > 36)
        {
            // A token whose decimals the wallet could not read is a token whose amounts it cannot
            // compute. Refusing is the only safe answer: a guess here is wrong by powers of ten.
            return (null, "This token did not report how many decimals it uses, so the amount cannot be computed safely.");
        }

        BigInteger baseUnits;
        string data;
        try
        {
            baseUnits = Erc20Transfer.ToBaseUnits(amount, decimals);
            data = Erc20Transfer.EncodeCallData(toAddress, baseUnits);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }

        foreach (var rpc in chain.Rpcs)
        {
            try
            {
                var nonceHex = await CallAsync(rpc, "eth_getTransactionCount", new object[] { fromAddress, "pending" }, ct);
                var gasHex = await CallAsync(rpc, "eth_gasPrice", Array.Empty<object>(), ct);
                var feeBalanceHex = await CallAsync(rpc, "eth_getBalance", new object[] { fromAddress, "latest" }, ct);
                var tokenBalanceHex = await CallAsync(
                    rpc,
                    "eth_call",
                    new object[]
                    {
                        new Dictionary<string, string>
                        {
                            ["to"] = contract,
                            ["data"] = Erc20Transfer.EncodeBalanceOf(fromAddress),
                        },
                        "latest",
                    },
                    ct);

                if (nonceHex is null || gasHex is null || feeBalanceHex is null || tokenBalanceHex is null) continue;

                var nonce = FromHex(nonceHex);
                var paddedGasPrice = FromHex(gasHex) * 105 / 100;
                var maxFeeWei = paddedGasPrice * Erc20Transfer.DefaultGasLimit;
                var feeBalance = FromHex(feeBalanceHex);
                var tokenBalance = FromHex(tokenBalanceHex);

                if (tokenBalance < baseUnits)
                {
                    var have = Erc20Transfer.FromBaseUnits(tokenBalance, decimals);
                    return (null, $"Insufficient token balance: the contract reports {have:0.########}, you asked to send {amount:0.########}.");
                }

                if (feeBalance < maxFeeWei)
                {
                    var haveFee = (decimal)feeBalance / 1_000_000_000_000_000_000m;
                    return (null,
                        $"A token transfer is paid for in {chain.Symbol}: balance {haveFee:0.######} {chain.Symbol}, " +
                        $"need ~{(decimal)maxFeeWei / 1_000_000_000_000_000_000m:0.######} {chain.Symbol} for the fee.");
                }

                return (new EthSendQuote(
                    fromAddress, contract, 0m, BigInteger.Zero, nonce, paddedGasPrice,
                    (decimal)maxFeeWei / 1_000_000_000_000_000_000m, rpc,
                    chain.ChainId, chain.Symbol, chain.Rpcs, data, Erc20Transfer.DefaultGasLimit), null);
            }
            catch
            {
                // try next RPC
            }
        }

        return (null, $"All public {chain.Name} RPCs are unreachable — check your connection (or Tor).");
    }

    /// <summary>Signs and broadcasts a prepared router-call (swap) quote, using its data + gas-limit.</summary>
    public async Task<EthSendResult> SignAndBroadcastSwapAsync(
        EthSendQuote quote, byte[] privateKey, CancellationToken ct = default) =>
        await SignAndBroadcastContractAsync(quote, privateKey, ct);

    /// <summary>
    /// Signs and broadcasts any quote that carries calldata — a swap deposit or an ERC-20 transfer.
    /// One path, so a token send cannot drift away from the signing that was already proven.
    /// </summary>
    public async Task<EthSendResult> SignAndBroadcastContractAsync(
        EthSendQuote quote, byte[] privateKey, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(quote.Data))
            return new EthSendResult(false, null, "This quote carries no contract calldata.");

        string signedHex;
        try
        {
            signedHex = new LegacyTransactionSigner().SignTransaction(
                privateKey, quote.ChainId, quote.To, quote.AmountWei, quote.Nonce, quote.GasPriceWei,
                quote.GasLimit, quote.Data);
        }
        catch (Exception ex)
        {
            return new EthSendResult(false, null, $"Signing failed: {ex.Message}");
        }

        return await BroadcastAsync(signedHex, quote.Rpcs ?? Rpcs, ct);
    }

    /// <summary>
    /// Sends a signed transaction and says honestly how that ended.
    ///
    /// The hash is computed from the signed bytes BEFORE anything is sent, so the transaction can be
    /// looked for even when no answer comes back. A node that refuses on its own terms — the funds, the
    /// gas, the signature — means nothing was sent; "already known" means it is in the mempool, which is
    /// what was wanted. Anything else is unclear, and then the chain is asked about this exact hash
    /// rather than the user being told it failed.
    /// </summary>
    private async Task<EthSendResult> BroadcastAsync(
        string signedHex, IReadOnlyList<string> rpcs, CancellationToken ct)
    {
        var raw = signedHex.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? signedHex : "0x" + signedHex;
        var hash = EvmBroadcast.Hash(raw);
        string? refusal = null;
        // A node that may have taken it without saying so: a later "no" is then not the last word.
        var silent = false;

        foreach (var rpc in rpcs)
        {
            try
            {
                using var res = await Http.PostAsJsonAsync(rpc, new
                {
                    jsonrpc = "2.0",
                    id = 1,
                    method = "eth_sendRawTransaction",
                    @params = new object[] { raw },
                }, ct);
                if (!res.IsSuccessStatusCode)
                {
                    silent |= (int)res.StatusCode >= 500;
                    continue;   // no answer from this node; ask the next
                }

                using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                if (doc.RootElement.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.String)
                {
                    // The node echoes the hash; it must be the one that was signed here.
                    var echoed = result.GetString();
                    return string.Equals(echoed, hash, StringComparison.OrdinalIgnoreCase)
                        ? new EthSendResult(true, hash, null)
                        : new EthSendResult(false, hash, $"The node answered with a different transaction ({echoed}). Check {hash} on an explorer before sending again.", Unclear: true);
                }

                if (doc.RootElement.TryGetProperty("error", out var error))
                {
                    var message = error.TryGetProperty("message", out var m) ? m.GetString() : null;
                    switch (EvmBroadcast.Classify(message))
                    {
                        case EvmBroadcastAnswer.Accepted:
                            return new EthSendResult(true, hash, null);
                        case EvmBroadcastAnswer.Rejected when !silent:
                            return new EthSendResult(false, null, message ?? "The node refused the transaction.");
                        default:
                            refusal = message;   // unclear: keep it for the message, then ask the chain
                            silent = true;
                            break;
                    }
                }
                else
                {
                    silent = true;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // The request may have reached the node before the connection failed.
                silent = true;
            }
        }

        // Nobody said clearly. Ask the chain about this exact transaction before saying anything.
        if (await FoundOnChainAsync(hash, rpcs, ct)) return new EthSendResult(true, hash, null);

        var why = refusal is null ? "" : $" The last node said: {refusal}.";
        return new EthSendResult(false, hash,
            $"The network did not confirm whether it took the transaction.{why} It may still be in the mempool as {hash}; " +
            "check an explorer before sending again — a fresh send would use the next nonce and could pay twice.",
            Unclear: true);
    }

    /// <summary>Asks every node about this hash for a while: a transaction that was accepted shows up in
    /// the mempool within seconds.</summary>
    private async Task<bool> FoundOnChainAsync(string hash, IReadOnlyList<string> rpcs, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            foreach (var rpc in rpcs)
            {
                try
                {
                    using var res = await Http.PostAsJsonAsync(rpc, new
                    {
                        jsonrpc = "2.0", id = 1, method = "eth_getTransactionByHash", @params = new object[] { hash },
                    }, ct);
                    if (!res.IsSuccessStatusCode) continue;
                    using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                    // Only the transaction asked about counts: some other object in the answer shows nothing.
                    if (doc.RootElement.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object &&
                        result.TryGetProperty("hash", out var found) && found.ValueKind == JsonValueKind.String &&
                        string.Equals(found.GetString(), hash, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // try the next node
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(5), time ?? TimeProvider.System, ct);
        }

        return false;
    }

    private async Task<string?> CallAsync(string rpc, string method, object[] args, CancellationToken ct)
    {
        using var res = await Http.PostAsJsonAsync(rpc, new
        {
            jsonrpc = "2.0",
            id = 1,
            method,
            @params = args,
        }, ct);
        if (!res.IsSuccessStatusCode) return null;
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return doc.RootElement.TryGetProperty("result", out var result) ? result.GetString() : null;
    }

    private static BigInteger FromHex(string hex) =>
        BigInteger.Parse("0" + hex.TrimStart('0', 'x', 'X').PadLeft(1, '0'), NumberStyles.HexNumber);

    private static bool IsHexAddress(string value) =>
        value is { Length: 42 } &&
        value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
        value.Skip(2).All(Uri.IsHexDigit);
}
