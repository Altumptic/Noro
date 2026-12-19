using NBitcoin;
using Umbrella.Wallet.Core.Payments;
using Umbrella.Wallet.Core.Psbt;
using Umbrella.Wallet.Core.Watch;
using Xunit;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// The other three things that arrive from somebody else: a payment link, a PSBT and the lines that
/// describe a watch-only wallet. Each parser reports a bad input in its result, so none of them may throw,
/// whatever it is given. Seeds are fixed: a failure reproduces.
/// </summary>
public sealed class OutsideDataFuzzTests
{
    private const int Iterations = 20_000;

    private static void NeverThrows(Action parse, Func<string> input)
    {
        try { parse(); }
        catch (Exception ex) { Assert.Fail($"{ex.GetType().Name} on input: {input()}\n{ex}"); }
    }

    /// <summary>A few characters changed, cut out or doubled: the inputs that still look right.</summary>
    private static string Mutate(Random rng, string valid)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789:?&=%#/()[]'*,.;+- \n\t\0é";
        var s = new System.Text.StringBuilder(valid);
        for (var n = rng.Next(1, 8); n > 0 && s.Length > 0; n--)
        {
            var at = rng.Next(s.Length);
            switch (rng.Next(4))
            {
                case 0: s[at] = alphabet[rng.Next(alphabet.Length)]; break;
                case 1: s.Insert(at, alphabet[rng.Next(alphabet.Length)]); break;
                case 2: s.Remove(at, rng.Next(1, s.Length - at + 1)); break;
                default: s.Insert(at, s.ToString(at, rng.Next(1, s.Length - at + 1))); if (s.Length > 4000) s.Length = 4000; break;
            }
        }
        return s.ToString();
    }

    [Fact]
    public void A_payment_link_is_refused_with_a_reason_never_a_crash()
    {
        const string valid = "bitcoin:bc1qar0srrr7xfkvy5l643lydnw9re59gtzzwf5mdq?amount=0.5&label=A%20shop&pj=https://pay.example/pj&pjos=0";
        var rng = new Random(2101);

        for (var it = 0; it < Iterations; it++)
        {
            var input = Mutate(rng, valid);
            NeverThrows(() =>
            {
                var ok = Bip21Uri.TryParse(input, out var payment, out var error);
                if (ok) Assert.NotNull(payment);
                else Assert.False(string.IsNullOrEmpty(error));
            }, () => input);
        }

        Assert.True(Bip21Uri.TryParse(valid, out _, out _));
    }

    [Fact]
    public void A_damaged_psbt_is_refused_with_a_reason_never_a_crash()
    {
        var tx = Network.Main.CreateTransaction();
        tx.Inputs.Add(new OutPoint(uint256.One, 0));
        tx.Outputs.Add(Money.Coins(0.1m), BitcoinAddress.Create("bc1qar0srrr7xfkvy5l643lydnw9re59gtzzwf5mdq", Network.Main));
        var valid = PSBT.FromTransaction(tx, Network.Main).ToBytes();
        var rng = new Random(174);

        for (var it = 0; it < Iterations; it++)
        {
            var bytes = (byte[])valid.Clone();
            for (var n = rng.Next(1, 6); n > 0; n--) bytes[rng.Next(bytes.Length)] = (byte)rng.Next(256);
            if (rng.Next(3) == 0) bytes = bytes[..rng.Next(bytes.Length)];
            var text = it % 2 == 0 ? Convert.ToBase64String(bytes) : Convert.ToHexString(bytes);
            if (it % 5 == 0) text = Mutate(rng, text);

            NeverThrows(() =>
            {
                if (!PsbtCodec.TryRead(bytes, out _, out var fromFile)) Assert.False(string.IsNullOrEmpty(fromFile));
                if (!PsbtCodec.TryRead(text, out _, out var pasted)) Assert.False(string.IsNullOrEmpty(pasted));
            }, () => text);
        }

        Assert.True(PsbtCodec.TryRead(valid, out _, out _));
    }

    [Fact]
    public void Watch_only_lines_are_reported_one_by_one_never_a_crash()
    {
        var xpub = ExtKey.CreateFromSeed(new byte[32]).Neuter().ToString(Network.Main);
        var valid = new[]
        {
            xpub,
            $"BCH:{xpub}",
            $"wpkh([d34db33f/84'/0'/0']{xpub}/0/*)",
            $"sh(wpkh({xpub}/<0;1>/*))",
            "BTC:bc1qar0srrr7xfkvy5l643lydnw9re59gtzzwf5mdq",
        };
        var rng = new Random(380);

        for (var it = 0; it < Iterations; it++)
        {
            var input = Mutate(rng, valid[it % valid.Length]);
            NeverThrows(() => WatchSpecParser.Parse(input, _ => null), () => input);
        }
    }
}
