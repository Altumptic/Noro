using Umbrella.Wallet.Core.Psbt;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// Parts of a QR sequence are a new parser fed by a camera (docs/COLD_SIGNING_THREAT_MODEL.md, C-9): bounded,
/// one format, never a mix of two payments, and the whole checked before anything else reads it.
/// </summary>
public sealed class QrSequenceTests
{
    private static byte[] Bytes(int length, int seed = 7)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    private static QrSequence.Outcome AddAll(QrSequence.Collector collector, IEnumerable<string> parts)
    {
        var last = QrSequence.Outcome.NotAPart;
        foreach (var part in parts) last = collector.Add(part);
        return last;
    }

    [Theory]
    [InlineData(1, 300)]
    [InlineData(300, 300)]
    [InlineData(301, 300)]
    [InlineData(12_345, 300)]
    [InlineData(1_000_000, 2500)]
    [InlineData(17, 5)]
    public void What_is_split_comes_back_exactly_in_any_order_with_repeats(int length, int perPart)
    {
        var payload = Bytes(length);
        var parts = QrSequence.Split(payload, perPart);
        var collector = new QrSequence.Collector();
        var rng = new Random(length);
        var shuffled = parts.Concat(parts.Take(3)).OrderBy(_ => rng.Next()).ToList();

        var completed = false;
        foreach (var part in shuffled)
        {
            var outcome = collector.Add(part);
            Assert.True(outcome is QrSequence.Outcome.Accepted or QrSequence.Outcome.Repeated or QrSequence.Outcome.Complete, $"{outcome}");
            completed |= outcome == QrSequence.Outcome.Complete;
            if (completed) break;
        }

        Assert.True(completed);
        Assert.Equal(payload, collector.Payload);
    }

    [Fact]
    public void Every_part_is_made_of_QR_alphanumeric_characters_only()
    {
        const string alphanumeric = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";
        var parts = QrSequence.Split(Bytes(2000));

        Assert.All(parts, p =>
        {
            Assert.True(p.Length <= QrSequence.MaxPartLength);
            Assert.All(p, c => Assert.Contains(c, alphanumeric));
        });
    }

    [Fact]
    public void A_part_of_another_payment_is_refused_and_the_first_one_stays()
    {
        var ours = QrSequence.Split(Bytes(900, 1));
        var theirs = QrSequence.Split(Bytes(900, 2));
        var collector = new QrSequence.Collector();
        collector.Add(ours[0]);

        Assert.Equal(QrSequence.Outcome.AnotherPayment, collector.Add(theirs[1]));
        Assert.Equal(1, collector.Have);
        Assert.Equal(QrSequence.Outcome.Complete, AddAll(collector, ours.Skip(1)));
    }

    [Fact]
    public void A_part_changed_on_the_way_is_caught_before_the_whole_is_read()
    {
        var parts = QrSequence.Split(Bytes(900)).ToList();
        var data = parts[1].LastIndexOf(':') + 1;
        parts[1] = parts[1][..data] + (parts[1][data] == 'A' ? 'B' : 'A') + parts[1][(data + 1)..];
        var collector = new QrSequence.Collector();

        Assert.Equal(QrSequence.Outcome.Damaged, AddAll(collector, parts));
        Assert.Null(collector.Payload);
        Assert.Equal(0, collector.Have);   // start again from nothing
    }

    [Theory]
    [InlineData("https://example.org/pay")]
    [InlineData("abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon about")]
    [InlineData("xpub6CUGRUonZSQ4TWtTMmzXdrXDtypWKiKrhko4egpiMZbpiaQL2jkwSB1icqYh2cfDfVxdx4df189oLKnC5fSwqPfgyP3hooxujYzAu3fDVmz")]
    [InlineData("NOROPSBT:1:0123456789ABCDEF:1/1:")]
    [InlineData("NOROPSBT:1:0123456789ABCDEF:0/1:AA")]
    [InlineData("NOROPSBT:1:0123456789ABCDEF:2/1:AA")]
    [InlineData("NOROPSBT:1:0123456789ABCDEF:1/2001:AA")]
    [InlineData("NOROPSBT:1:0123456789ABCDEF:01/2:AA")]
    [InlineData("NOROPSBT:1:0123456789abcdef:1/2:AA")]
    [InlineData("NOROPSBT:1:0123456789ABCDEF:1/2:A")]
    [InlineData("NOROPSBT:1:0123456789ABCDEF:1/2:AB")]
    [InlineData("NOROPSBT:1:0123456789ABCDEF:1/2:AA:AA")]
    [InlineData("NOROPSBT:2:0123456789ABCDEF:1/2:AA")]
    public void Anything_else_on_the_screen_is_nothing(string text)
    {
        var collector = new QrSequence.Collector();

        Assert.Equal(QrSequence.Outcome.NotAPart, collector.Add(text));
        Assert.Equal(0, collector.Have);
    }

    [Fact]
    public void A_payload_past_the_limit_is_not_split()
    {
        Assert.Throws<ArgumentException>(() => QrSequence.Split(new byte[QrSequence.MaxBytes + 1]));
        Assert.Throws<ArgumentException>(() => QrSequence.Split(Bytes(20_000), 5));      // too many parts
        Assert.Throws<ArgumentOutOfRangeException>(() => QrSequence.Split(Bytes(20), 7));
    }

    [Fact]
    public void Random_and_mutated_parts_never_crash_and_never_yield_a_wrong_payload()
    {
        var rng = new Random(20261223);
        var payload = Bytes(1500);
        var parts = QrSequence.Split(payload, 200);
        const string pool = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:abc\u0000é";

        for (var run = 0; run < 2_000; run++)
        {
            var collector = new QrSequence.Collector();
            foreach (var part in parts.OrderBy(_ => rng.Next()))
            {
                var text = part.ToCharArray().ToList();
                for (var m = rng.Next(0, 3) == 0 ? rng.Next(1, 4) : 0; m > 0; m--)
                {
                    var at = rng.Next(text.Count);
                    switch (rng.Next(3))
                    {
                        case 0: text[at] = pool[rng.Next(pool.Length)]; break;
                        case 1: text.RemoveAt(at); break;
                        default: text.Insert(at, pool[rng.Next(pool.Length)]); break;
                    }
                }

                if (collector.Add(new string(text.ToArray())) == QrSequence.Outcome.Complete)
                    Assert.Equal(payload, collector.Payload);
            }
        }
    }
}
