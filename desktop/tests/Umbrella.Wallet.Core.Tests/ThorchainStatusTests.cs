using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// THORNode's <c>/thorchain/tx/status</c>, by the shape its OpenAPI file gives (TxStatusResponse,
/// TxStagesResponse; gitlab.com/thorchain/thornode, read on 2026-12-23).
/// </summary>
public sealed class ThorchainStatusTests
{
    private const string Seen = "\"inbound_observed\":{\"final_count\":80,\"completed\":true}";
    private const string Final = Seen + ",\"inbound_finalised\":{\"completed\":true}";

    private static string Answer(string stages, string outTxs = "") => $$"""{"stages":{{{stages}}},"out_txs":[{{outTxs}}]}""";

    private static string Out(string memo, string asset, string amount) =>
        $$"""{"id":"AA","chain":"ETH","memo":"{{memo}}","coins":[{"asset":"{{asset}}","amount":"{{amount}}"}],"gas":[]}""";

    [Fact]
    public void An_unseen_payment_says_nothing_yet() =>
        Assert.Null(ThorchainSwapClient.ParseTxStatus(Answer("\"inbound_observed\":{\"started\":false,\"final_count\":0,\"completed\":false}")));

    [Fact]
    public void A_seen_payment_is_confirming_and_a_final_one_is_swapping()
    {
        Assert.Equal("CONFIRMATION", ThorchainSwapClient.ParseTxStatus(Answer(Seen))!.Status);
        Assert.Equal("PROCESSING", ThorchainSwapClient.ParseTxStatus(Answer(Final + ",\"swap_status\":{\"pending\":true}"))!.Status);
    }

    /// <summary>Nothing is called done before the network has signed what it sends.</summary>
    [Fact]
    public void An_unsigned_outbound_is_not_the_end() =>
        Assert.Equal("PROCESSING", ThorchainSwapClient.ParseTxStatus(Answer(
            Final + ",\"swap_status\":{\"pending\":false},\"outbound_signed\":{\"completed\":false}",
            Out("OUT:AB", "ETH.ETH", "150000000")))!.Status);

    [Theory]
    [InlineData("OUT:AB", "SUCCESS", "1.5", null)]
    [InlineData("REFUND:AB", "REFUNDED", null, "1.5")]
    public void The_end_is_read_from_the_outgoing_transaction(string memo, string status, string? delivered, string? refunded)
    {
        var answer = ThorchainSwapClient.ParseTxStatus(Answer(
            Final + ",\"swap_status\":{\"pending\":false},\"outbound_signed\":{\"completed\":true}", Out(memo, "ETH.ETH", "150000000")))!;
        Assert.Equal((status, delivered, refunded), (answer.Status, answer.Delivered, answer.Refunded));
    }

    [Fact]
    public void A_swap_run_in_parts_reports_both_what_came_and_what_went_back()
    {
        var answer = ThorchainSwapClient.ParseTxStatus(Answer(Final,
            Out("OUT:AB", "ETH.ETH", "150000000") + "," + Out("REFUND:AB", "BTC.BTC", "1000000")))!;
        Assert.Equal(("SUCCESS", "1.5", "0.01"), (answer.Status, answer.Delivered, answer.Refunded));
    }
}
