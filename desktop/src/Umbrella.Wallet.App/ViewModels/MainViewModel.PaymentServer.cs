using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>
/// Who will be handed the payment under review (roadmap Q.4). The name comes from the quote, or from the same
/// place its sender reads it, never from a list kept beside them. A sender may ask another server when the first
/// one fails, so the line says "first".
/// </summary>
public partial class MainViewModel
{
    /// <summary>Empty when no payment is under review.</summary>
    [ObservableProperty] private string _sendServerNote = string.Empty;

    private void RefreshSendServerNote() => SendServerNote = !HasSendQuote ? string.Empty
        : GoesToNetworkNode() ? string.Format(Loc.Instance["route.firstNode"], ServerHost(SendServer()))
        : ServerHost(SendServer()) is { Length: > 0 } host ? string.Format(Loc.Instance["route.firstServer"], host)
        : string.Empty;

    /// <summary>A private broadcast: one random node of the coin's network, then the server is asked about it.
    /// A PayJoin goes to the payee's server before anyone else.</summary>
    private bool GoesToNetworkNode() =>
        _btcQuote is { } quote && !_payjoinPlanned && BitcoinTransactionSender.RelaysThroughPeer(quote.Symbol);

    private string? SendServer()
    {
        if (_sendQuote is { } evm) return evm.Rpcs is { Count: > 0 } rpcs ? rpcs[0] : evm.Rpc;
        if (_btcQuote is { } btc)
            return _payjoinPlanned && PayjoinEndpointFor(btc.Symbol) is { } payee
                ? payee.AbsoluteUri
                : BitcoinTransactionSender.FirstServer(btc.Symbol);
        if (_solQuote is { } sol) return sol.Server;
        if (_splQuote is { } spl) return spl.Server;
        if (_tronQuote is not null) return TronTransactionSender.ApiBase;
        if (_tonQuote is not null) return TonTransactionSender.Base;
        if (_dotQuote is { } dot) return dot.Server;
        if (_adaQuote is not null) return CardanoTransactionSender.Koios;
        if (_xlmQuote is { } xlm) return xlm.Horizon;
        if (_nanoQuote is not null) return NanoSender.Root;
        if (_nearQuote is { } near) return near.Rpc;
        if (_xrpQuote is { } xrp) return xrp.Server;
        if (_atomQuote is { } atom) return atom.Server;
        if (_zecQuote is not null) return ZcashTransactionSender.Api;
        if (_dcrQuote is not null) return DecredTransactionSender.Roots[0];
        return _sendSymbol == "XMR" ? _monero.ActiveNode : null;
    }

    /// <summary>The host of an address; a Monero node is written as host:port, without a scheme.</summary>
    private static string ServerHost(string? server) =>
        server is null ? string.Empty
        : Uri.TryCreate(server.Contains("://", StringComparison.Ordinal) ? server : "http://" + server, UriKind.Absolute, out var uri)
            ? uri.Host : string.Empty;
}
