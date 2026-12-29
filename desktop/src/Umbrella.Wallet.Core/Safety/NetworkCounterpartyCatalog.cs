namespace Umbrella.Wallet.Core.Safety;

/// <summary>
/// Every server this wallet can talk to, declared.
///
/// The keys stay on your machine — that part is true and every wallet says it. What almost none of
/// them say is that a wallet still has to ASK somebody what is on the chain, and on a transparent
/// chain asking means handing over the very addresses you were trying to keep to yourself. Whoever
/// answers "what is the balance of bc1q…" learns that address belongs to a wallet, and can tie every
/// address asked about in one session to one person. Tor hides the IP. It does not un-send the
/// address.
///
/// So this is not a marketing page. It is the list, with what each party learns stated plainly, and
/// <c>NetworkCounterpartyTests</c> scans the Infrastructure sources and fails if a host appears in the
/// code without appearing here. A transparency page that can silently fall behind the code is worse
/// than none, because it reassures without being true.
/// </summary>
public static class NetworkCounterpartyCatalog
{
    private const CounterpartyLearns Chain =
        CounterpartyLearns.YourIpAddress
        | CounterpartyLearns.YourWalletAddresses
        | CounterpartyLearns.WhenYouAreOnline;

    private const CounterpartyLearns ChainAndBroadcast =
        Chain | CounterpartyLearns.WhereYourTransactionEntered;

    public static IReadOnlyList<NetworkCounterparty> All { get; } =
    [
        // --- Balances, unspent coins and history. These are handed your addresses. ------------------
        new("mempool.space", "mempool.space", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "BTC"),
        // Offered in the endpoint picker, and used as fallbacks when the default is rate-limited —
        // which means they are contacted for real and belong on this list like everything else.
        new("mempool.ninja", "mempool.ninja", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "BTC"),
        new("blockstream.info", "Blockstream", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "BTC"),
        new("litecoinspace.org", "litecoinspace", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "LTC"),
        new("api.bitcore.io", "BitPay (Bitcore)", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "BTC, LTC, DOGE, BCH"),
        new("api.blockcypher.com", "BlockCypher", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "DOGE, LTC"),
        new("api.haskoin.com", "Haskoin", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "BCH"),
        new("sandbox-api.3xpl.com", "3xpl", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, Chain,
            "ZEC (when Blockchair refuses); ADA (when Koios does not answer); history of ETH on Base, Arbitrum and Linea, BNB and MATIC while the wallet holds them; ETH history when Blockscout does not answer"),
        new("api.blockchair.com", "Blockchair", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, Chain, "BCH, ZEC"),
        new("api.trongrid.io", "TronGrid (Tron Foundation)", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "TRX, USDT"),
        new("apilist.tronscanapi.com", "TronScan", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, Chain | CounterpartyLearns.WhichCoinsYouHold, "TRC-20 tokens"),
        new("api.mainnet-beta.solana.com", "Solana Foundation", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "SOL"),
        new("solana-rpc.publicnode.com", "PublicNode (Allnodes)", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, Chain, "SOL, when the Solana Foundation does not answer"),
        new("tonapi.io", "TonAPI (Ton Apps)", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, Chain, "TON, when toncenter does not answer"),
        new("toncenter.com", "toncenter", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast | CounterpartyLearns.WhichCoinsYouHold,
            "TON, Jettons"),
        new("api.koios.rest", "Koios", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "ADA"),
        new("cosmos-rest.publicnode.com", "PublicNode (Allnodes)", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "ATOM"),
        new("polkadot-asset-hub-rpc.polkadot.io", "Parity", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "DOT (Asset Hub)"),
        new("statemint.api.onfinality.io", "OnFinality", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "DOT (Asset Hub)"),
        new("rpc.polkadot.io", "Parity", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, Chain, "DOT (relay chain)"),
        new("polkadot-rpc.publicnode.com", "PublicNode (Allnodes)", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, Chain, "DOT (relay chain)"),
        new("polkadot.api.onfinality.io", "OnFinality", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, Chain, "DOT (relay chain)"),
        // Nano sends publish their blocks to the node the balance comes from.
        new("rpc.nano.to", "Nano.to", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "XNO"),
        new("nanoslo.0x.no", "NanoSLO", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "XNO"),
        new("node.somenano.com", "SomeNano", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "XNO"),
        new("api.nearblocks.io", "NearBlocks", CounterpartyPurpose.History,
            CounterpartyContact.Automatic, Chain, "NEAR"),
        new("rest.cosmoshub-main.ccvalidators.com", "CryptoCrew (Cosmos Hub archive node)", CounterpartyPurpose.History,
            CounterpartyContact.Automatic, Chain, "ATOM"),
        new("ahp-api.statescan.io", "Statescan by OpenSquare (Polkadot Asset Hub)", CounterpartyPurpose.History,
            CounterpartyContact.Automatic, Chain, "DOT"),
        new("polkadot-api.statescan.io", "Statescan by OpenSquare (Polkadot relay chain)", CounterpartyPurpose.History,
            CounterpartyContact.Automatic, Chain, "DOT"),
        new("dcrdata.decred.org", "Decred project (dcrdata)", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "DCR"),
        new("bisonexplorer.com", "Bison Explorer (community dcrdata)", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "DCR"),
        new("rpc.mainnet.near.org", "NEAR Foundation", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "NEAR"),
        new("free.rpc.fastnear.com", "FastNEAR", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "NEAR"),
        // Which staking pools an account has used: the RPC has no such question (roadmap N.16).
        new("api.fastnear.com", "FastNEAR (staking index)", CounterpartyPurpose.Balances,
            CounterpartyContact.OnDemand, Chain, "NEAR staking, when Staking is opened"),
        new("lcd-cosmoshub.keplr.app", "Keplr", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "ATOM"),
        new("horizon.stellar.org", "Stellar Development Foundation", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "XLM"),
        new("horizon.stellar.lobstr.co", "LOBSTR", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "XLM"),
        new("xrplcluster.com", "XRPL Labs", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "XRP"),
        // Offered in the endpoint picker: contacted for real once chosen.
        new("s1.ripple.com", "Ripple", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "XRP"),
        new("s2.ripple.com", "Ripple", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "XRP"),
        new("eth.blockscout.com", "Blockscout", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, Chain | CounterpartyLearns.WhichCoinsYouHold,
            "ERC-20 tokens, NFTs"),
        new("explorer.optimism.io", "Blockscout (Optimism)", CounterpartyPurpose.History,
            CounterpartyContact.Automatic, Chain, "ETH and tokens on Optimism, only when it holds some"),
        new("zksync.blockscout.com", "Blockscout (zkSync Era)", CounterpartyPurpose.History,
            CounterpartyContact.Automatic, Chain, "ETH on zkSync Era, only when it holds some"),
        new("api.routescan.io", "Routescan", CounterpartyPurpose.History,
            CounterpartyContact.Automatic, Chain | CounterpartyLearns.WhichCoinsYouHold,
            "AVAX history, only when it holds some; ERC-20 tokens when Blockscout does not answer"),

        // --- EVM JSON-RPC. Balance reads and broadcasts for Ethereum and everything shaped like it. --
        new("ethereum-rpc.publicnode.com", "PublicNode (Allnodes)", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "ETH and its main tokens"),
        new("eth.drpc.org", "dRPC", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "ETH and its main tokens"),
        new("1rpc.io", "1RPC (Automata)", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "ETH and its main tokens, Polygon, Fantom"),
        new("cloudflare-eth.com", "Cloudflare", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "ETH and its main tokens"),
        new("bsc-dataseed.binance.org", "Binance", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "BNB"),
        new("bsc-dataseed1.defibit.io", "defibit", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "BNB"),
        new("bsc-rpc.publicnode.com", "PublicNode", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "BNB"),
        new("polygon.drpc.org", "dRPC", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "MATIC"),
        new("polygon-bor-rpc.publicnode.com", "PublicNode", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "MATIC"),
        new("polygon.gateway.tenderly.co", "Tenderly", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, Chain, "MATIC, when the servers above do not answer"),
        new("api.avax.network", "Ava Labs", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "AVAX"),
        new("avalanche-c-chain-rpc.publicnode.com", "PublicNode", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "AVAX"),
        new("rpcapi.fantom.network", "Fantom Foundation", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "FTM"),
        new("fantom.drpc.org", "dRPC", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "FTM"),
        new("evm.cronos.org", "Cronos", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "CRO"),
        new("cronos-evm-rpc.publicnode.com", "PublicNode", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "CRO"),
        new("arb1.arbitrum.io", "Offchain Labs", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "ETH on Arbitrum"),
        new("arbitrum-one-rpc.publicnode.com", "PublicNode", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "ETH on Arbitrum"),
        new("mainnet.base.org", "Base", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "ETH on Base"),
        new("base.publicnode.com", "PublicNode", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "ETH on Base"),
        new("base.drpc.org", "dRPC", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, Chain, "ETH on Base, when the servers above do not answer"),
        new("mainnet.optimism.io", "Optimism", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "ETH on Optimism"),
        new("optimism-rpc.publicnode.com", "PublicNode", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "ETH on Optimism"),
        new("rpc.linea.build", "Linea (ConsenSys)", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "ETH on Linea"),
        new("linea.drpc.org", "dRPC", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, ChainAndBroadcast, "ETH on Linea"),
        new("mainnet.era.zksync.io", "Matter Labs", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, Chain, "ETH on zkSync Era"),
        new("zksync.drpc.org", "dRPC", CounterpartyPurpose.Balances,
            CounterpartyContact.Automatic, Chain, "ETH on zkSync Era"),

        // --- Prices. No addresses here. The price list and the balance chart's history are one fixed list,
        // the same for every wallet; a chart you open is asked for the coin it shows. ------------------
        new("api.coingecko.com", "CoinGecko", CounterpartyPurpose.Prices,
            CounterpartyContact.Automatic,
            CounterpartyLearns.YourIpAddress | CounterpartyLearns.WhenYouAreOnline
            | CounterpartyLearns.WhichCoinsYouHold),
        new("api.binance.com", "Binance", CounterpartyPurpose.Prices,
            CounterpartyContact.Automatic,
            CounterpartyLearns.YourIpAddress | CounterpartyLearns.WhenYouAreOnline
            | CounterpartyLearns.WhichCoinsYouHold),
        // Fallbacks when Binance refuses — it blocks many Tor exits (403), which left a Tor-only wallet
        // with two prices out of twenty-seven. Asked only for what is still missing - which for a chart
        // is the coin it shows.
        new("api.kucoin.com", "KuCoin", CounterpartyPurpose.Prices,
            CounterpartyContact.Automatic,
            CounterpartyLearns.YourIpAddress | CounterpartyLearns.WhenYouAreOnline
            | CounterpartyLearns.WhichCoinsYouHold),
        new("api.bybit.com", "Bybit", CounterpartyPurpose.Prices,
            CounterpartyContact.Automatic,
            CounterpartyLearns.YourIpAddress | CounterpartyLearns.WhenYouAreOnline
            | CounterpartyLearns.WhichCoinsYouHold),
        new("open.er-api.com", "exchangerate-api", CounterpartyPurpose.Prices,
            CounterpartyContact.Automatic,
            CounterpartyLearns.YourIpAddress | CounterpartyLearns.WhenYouAreOnline),

        // --- Swaps. Only when you ask for a quote. ---------------------------------------------------
        new("gateway.liquify.com", "Liquify (THORChain)", CounterpartyPurpose.Swaps,
            CounterpartyContact.OnDemand, Chain | CounterpartyLearns.WhichCoinsYouHold),
        new("thorchain-thornode-lb-1.thorwallet.org", "THORWallet (THORChain)", CounterpartyPurpose.Swaps,
            CounterpartyContact.OnDemand, Chain | CounterpartyLearns.WhichCoinsYouHold),
        new("rest.cosmos.directory", "cosmos.directory", CounterpartyPurpose.Swaps,
            CounterpartyContact.OnDemand, Chain),
        // NEAR Intents and Exolix are given both addresses of a swap: the one paying (as the refund
        // address) and the one receiving — they are told, in so many words, that both are yours.
        new("1click.chaindefuser.com", "NEAR Intents (1Click)", CounterpartyPurpose.Swaps,
            CounterpartyContact.OnDemand, Chain | CounterpartyLearns.WhichCoinsYouHold | CounterpartyLearns.YourWalletAddresses),
        new("exolix.com", "Exolix (exchange)", CounterpartyPurpose.Swaps,
            CounterpartyContact.OnDemand, Chain | CounterpartyLearns.WhichCoinsYouHold | CounterpartyLearns.YourWalletAddresses),

        // --- Your own exchange accounts. Nothing is sent unless you connect one. ----------------------
        new("api.binance.com/exchange", "Binance", CounterpartyPurpose.ExchangeAccount,
            CounterpartyContact.OptIn, CounterpartyLearns.YourIpAddress | CounterpartyLearns.YourAccountWithThem),
        new("api.bybit.com/exchange", "Bybit", CounterpartyPurpose.ExchangeAccount,
            CounterpartyContact.OptIn, CounterpartyLearns.YourIpAddress | CounterpartyLearns.YourAccountWithThem),
        new("api.kraken.com", "Kraken", CounterpartyPurpose.ExchangeAccount,
            CounterpartyContact.OptIn, CounterpartyLearns.YourIpAddress | CounterpartyLearns.YourAccountWithThem),
        new("api.kucoin.com/exchange", "KuCoin", CounterpartyPurpose.ExchangeAccount,
            CounterpartyContact.OptIn, CounterpartyLearns.YourIpAddress | CounterpartyLearns.YourAccountWithThem),
        new("api.gateio.ws", "Gate.io", CounterpartyPurpose.ExchangeAccount,
            CounterpartyContact.OptIn, CounterpartyLearns.YourIpAddress | CounterpartyLearns.YourAccountWithThem),
        new("api.mexc.com", "MEXC", CounterpartyPurpose.ExchangeAccount,
            CounterpartyContact.OptIn, CounterpartyLearns.YourIpAddress | CounterpartyLearns.YourAccountWithThem),
        new("api.bitget.com", "Bitget", CounterpartyPurpose.ExchangeAccount,
            CounterpartyContact.OptIn, CounterpartyLearns.YourIpAddress | CounterpartyLearns.YourAccountWithThem),
        new("www.okx.com", "OKX", CounterpartyPurpose.ExchangeAccount,
            CounterpartyContact.OptIn, CounterpartyLearns.YourIpAddress | CounterpartyLearns.YourAccountWithThem),
        new("pay.crypt.bot", "Crypto Bot (Telegram)", CounterpartyPurpose.ExchangeAccount,
            CounterpartyContact.OptIn, CounterpartyLearns.YourIpAddress | CounterpartyLearns.YourAccountWithThem),

        // --- Updates and the Tor check. -------------------------------------------------------------
        // Automatic while "check for updates automatically" is on (the default): shortly after start and
        // twice a day. The request names nothing about the wallet; GitHub learns that someone at this IP
        // (a Tor exit, when Tor is on) runs Umbrella. The file hosts are where GitHub's release downloads
        // redirect to; the wallet refuses a download that ends anywhere else.
        new("api.github.com", "GitHub", CounterpartyPurpose.Updates,
            CounterpartyContact.Automatic,
            CounterpartyLearns.YourIpAddress | CounterpartyLearns.WhenYouAreOnline),
        new("github.com", "GitHub", CounterpartyPurpose.Updates,
            CounterpartyContact.Automatic,
            CounterpartyLearns.YourIpAddress | CounterpartyLearns.WhenYouAreOnline),
        new("objects.githubusercontent.com", "GitHub", CounterpartyPurpose.Updates,
            CounterpartyContact.Automatic,
            CounterpartyLearns.YourIpAddress | CounterpartyLearns.WhenYouAreOnline),
        new("release-assets.githubusercontent.com", "GitHub", CounterpartyPurpose.Updates,
            CounterpartyContact.Automatic,
            CounterpartyLearns.YourIpAddress | CounterpartyLearns.WhenYouAreOnline),
        new("check.torproject.org", "Tor Project", CounterpartyPurpose.TorCheck,
            CounterpartyContact.OnDemand, CounterpartyLearns.YourIpAddress),

        // --- Explorers. Never contacted by the wallet; your browser goes there if you click. ----------
        new("etherscan.io", "Etherscan", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "ETH"),
        new("blockchair.com", "Blockchair", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "BCH"),
        new("solscan.io", "Solscan", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "SOL"),
        new("tronscan.org", "TronScan", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "TRX"),
        new("cardanoscan.io", "Cardanoscan", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "ADA"),
        new("tonviewer.com", "Tonviewer", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "TON"),
        new("stellar.expert", "StellarExpert", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "XLM"),
        new("nearblocks.io", "NearBlocks", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "NEAR"),
        new("livenet.xrpl.org", "XRPL Foundation", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "XRP"),
        new("www.mintscan.io", "Mintscan (Cosmostation)", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "ATOM"),
        new("live.blockcypher.com", "BlockCypher", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "DOGE, LTC"),
        new("xmrchain.net", "xmrchain", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "XMR"),
        new("assethub-polkadot.subscan.io", "Subscan", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "DOT"),
        new("polkadot.subscan.io", "Subscan (relay chain)", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "DOT"),
        new("optimistic.etherscan.io", "Etherscan (Optimism)", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "ETH on Optimism"),
        new("explorer.zksync.io", "zkSync Era explorer", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "ETH on zkSync Era"),
        new("snowtrace.io", "Snowtrace", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "AVAX"),
        new("basescan.org", "BaseScan", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "ETH on Base"),
        new("arbiscan.io", "Arbiscan", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "ETH on Arbitrum"),
        new("lineascan.build", "LineaScan", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "ETH on Linea"),
        new("bscscan.com", "BscScan", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "BNB"),
        new("polygonscan.com", "PolygonScan", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "MATIC"),
        new("api.etherscan.io", "Etherscan (your own key)", CounterpartyPurpose.History,
            CounterpartyContact.OptIn, Chain | CounterpartyLearns.YourAccountWithThem, "FTM, CRO, tokens on BSC — only with your key"),
        new("ftmscan.com", "FTMScan", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "FTM"),
        new("cronoscan.com", "Cronoscan", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "CRO"),
        new("thorchain.net", "THORChain Network Explorer", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "THORChain swaps"),
        new("nanolooker.com", "NanoLooker", CounterpartyPurpose.ExplorerLink,
            CounterpartyContact.LinkOnly, CounterpartyLearns.Nothing, "XNO"),
    ];

    /// <summary>Contacted by the wallet on its own, without being asked. The ones worth reading first.</summary>
    public static IEnumerable<NetworkCounterparty> Automatic =>
        All.Where(c => c.Contact == CounterpartyContact.Automatic);

    /// <summary>The parties handed your actual wallet addresses — the leak Tor does not fix.</summary>
    public static IEnumerable<NetworkCounterparty> SeeingAddresses =>
        All.Where(c => c.SeesAddresses);

    /// <summary>Hosts the wallet never contacts by itself, so nothing about you reaches them unless
    /// you click through.</summary>
    public static IEnumerable<NetworkCounterparty> LinksOnly =>
        All.Where(c => c.Contact == CounterpartyContact.LinkOnly);

    /// <summary>True when this host is declared here. Hosts are matched on the bare name, so an entry
    /// that carries a path suffix for disambiguation still answers to its host.</summary>
    public static bool IsDeclared(string host) =>
        All.Any(c => HostOf(c).Equals(host, StringComparison.OrdinalIgnoreCase));

    /// <summary>The bare hostname of an entry, without any disambiguating path.</summary>
    public static string HostOf(NetworkCounterparty counterparty)
    {
        var slash = counterparty.Host.IndexOf('/');
        return slash < 0 ? counterparty.Host : counterparty.Host[..slash];
    }
}
