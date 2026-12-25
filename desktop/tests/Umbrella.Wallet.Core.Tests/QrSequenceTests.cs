using Umbrella.Wallet.Core.Psbt;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>A PSBT shown as a row of QR codes (requirement C-9 of docs/COLD_SIGNING_THREAT_MODEL.md).</summary>
public sealed class QrSequenceTests
{
    private static byte[] Data(int length, int seed = 1)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(200)]
    [InlineData(201)]
    [InlineData(2_345)]
    [InlineData(QrSequence.PartBytes * QrSequence.MaxParts)]
    public void Any_order_with_repeats_gives_the_same_bytes(int length)
    {
        var data = Data(length);
        var parts = QrSequence.Split(data, QrPayload.ToSign).ToArray();
        // Only characters of the alphanumeric QR mode.
        Assert.All(parts, p => Assert.Matches("^[0-9A-Z:]+$", p));

        new Random(7).Shuffle(parts);
        var reader = new QrSequence.Reader(QrPayload.ToSign);
        foreach (var part in parts)
        {
            Assert.Null(reader.Result);
            Assert.Equal(QrPart.Added, reader.Add(part));
            Assert.Equal(QrPart.Repeated, reader.Add(part));
        }

        Assert.Equal(data, reader.Result);
        Assert.Equal(parts.Length, reader.Received);
    }

    [Fact]
    public void A_payment_too_large_for_pictures_is_refused_on_both_sides()
    {
        Assert.Throws<ArgumentException>(() => QrSequence.Split(Data(QrSequence.PartBytes * QrSequence.MaxParts + 1), QrPayload.ToSign));
        Assert.Throws<ArgumentException>(() => QrSequence.Split([], QrPayload.ToSign));

        var reader = new QrSequence.Reader(QrPayload.ToSign);
        var part = QrSequence.Split(Data(500), QrPayload.ToSign)[0];
        Assert.Equal(QrPart.TooLarge, reader.Add(part.Replace(":1:3:", ":1:999:")));
        Assert.Equal(QrPart.TooLarge, reader.Add(part + new string('A', 5_000_000)));
        Assert.Equal(0, reader.Total);
    }

    [Fact]
    public void Parts_of_two_payments_do_not_mix()
    {
        var first = QrSequence.Split(Data(500, 1), QrPayload.ToSign);
        var second = QrSequence.Split(Data(500, 2), QrPayload.ToSign);
        var reader = new QrSequence.Reader(QrPayload.ToSign);

        Assert.Equal(QrPart.Added, reader.Add(first[0]));
        Assert.Equal(QrPart.OtherPayment, reader.Add(second[1]));
        Assert.Equal(QrPart.Added, reader.Add(first[1]));
        Assert.Equal(QrPart.Added, reader.Add(first[2]));
        Assert.Equal(Data(500, 1), reader.Result);
    }

    [Fact]
    public void A_part_with_other_bytes_under_the_same_name_never_gives_a_result()
    {
        var parts = QrSequence.Split(Data(500), QrPayload.ToSign);
        var reader = new QrSequence.Reader(QrPayload.ToSign);
        var forged = parts[1][..^1] + (parts[1][^1] == '0' ? '1' : '0');

        reader.Add(parts[0]);
        reader.Add(forged);
        Assert.Equal(QrPart.Damaged, reader.Add(parts[2]));
        Assert.Null(reader.Result);
        Assert.Equal(0, reader.Received);

        // It starts over, and the true parts still go through.
        foreach (var part in parts) Assert.Equal(QrPart.Added, reader.Add(part));
        Assert.Equal(Data(500), reader.Result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://example.com")]
    [InlineData("bitcoin:bc1qar0srrr7xfkvy5l643lydnw9re59gtzzwf5mdq")]
    [InlineData("abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon about")]
    public void Anything_else_a_camera_sees_is_not_taken(string? text) =>
        Assert.Equal(QrPart.NotOurs, new QrSequence.Reader(QrPayload.ToSign).Add(text));

    [Fact]
    public void A_signed_payment_is_not_taken_for_one_to_sign()
    {
        var signed = QrSequence.Split(Data(10), QrPayload.Signed)[0];
        Assert.Equal(QrPart.NotOurs, new QrSequence.Reader(QrPayload.ToSign).Add(signed));
        Assert.Equal(QrPart.Added, new QrSequence.Reader(QrPayload.Signed).Add(signed));
    }

    [Fact]
    public void Whatever_is_scanned_nothing_throws_and_only_the_true_bytes_come_out()
    {
        var rng = new Random(2301);
        const string alphabet = "0123456789ABCDEFabcdef:PSNORO1- \n\0٣é";
        var data = Data(900);
        var parts = QrSequence.Split(data, QrPayload.ToSign);
        var finished = 0;

        for (var round = 0; round < 2_000; round++)
        {
            var reader = new QrSequence.Reader(QrPayload.ToSign);
            for (var n = 0; n < 30 && reader.Result is null; n++)
            {
                var part = new System.Text.StringBuilder(parts[rng.Next(parts.Count)]);
                if (rng.Next(3) == 0)
                    for (var k = rng.Next(1, 4); k > 0; k--)
                    {
                        // Mostly the header: that is where the lengths and numbers are.
                        var at = rng.Next(rng.Next(2) == 0 ? 50 : part.Length);
                        if (rng.Next(3) == 0) part.Remove(at, 1);
                        else if (rng.Next(2) == 0) part.Insert(at, alphabet[rng.Next(alphabet.Length)]);
                        else part[at] = alphabet[rng.Next(alphabet.Length)];
                    }
                reader.Add(part.ToString());
                Assert.InRange(reader.Total, 0, QrSequence.MaxParts);
            }

            if (reader.Result is null) continue;
            Assert.Equal(data, reader.Result);
            finished++;
        }

        Assert.InRange(finished, 100, 2_000);
    }
}
