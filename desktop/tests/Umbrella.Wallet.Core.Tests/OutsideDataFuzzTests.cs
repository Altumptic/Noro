using System.Diagnostics;
using NBitcoin;
using Umbrella.Wallet.Core.Cardano;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Payments;
using Umbrella.Wallet.Core.Polkadot;
using Umbrella.Wallet.Core.Psbt;
using Umbrella.Wallet.Core.Safety;
using Umbrella.Wallet.Core.Utxo;
using Umbrella.Wallet.Core.Watch;
using Xunit;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// The other things that arrive from somebody else: a payment link, a PSBT, the lines that describe a
/// watch-only wallet, any address, a server's transaction and a Polkadot node's metadata. Each parser reports a bad input in its result, so none of them may throw,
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

    /// <summary>Every address decoder the wallet has. Each answers yes or no; none may throw, or take long.</summary>
    private static readonly (string Name, string Valid, Func<string, bool> Reads)[] Addresses =
    [
        ("BTC", "bc1qar0srrr7xfkvy5l643lydnw9re59gtzzwf5mdq", a => AddressInspector.Inspect(a).Validity == AddressValidity.Valid),
        ("ZEC", "t1Hsc1LR8yKnbbe3twRp88p6vFfC5t7DLbs", ZcashAddress.IsValid),
        ("DCR", "DsUZxxoHJSty8DCfwfartwTYbuhmVct7tJu", DecredAddress.IsValid),
        ("XRP", "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh", XrpAddress.IsValid),
        ("XLM", "GAAZI4TCR3TY5OJHCTJC2A4QSY6CJWJH5IAJTGKIN2ER7LBNVKOCCWN7", StellarKeys.IsValidAccountId),
        ("SOL", "Vote111111111111111111111111111111111111111", a => SolanaKeys.TryDecode(a, out _)),
        ("XNO", "nano_3t6k35gi95xu6tergt6p69ck76ogmitsa8mnijtpxm9fkcm736xtoncuohr3", NanoAccounts.IsValid),
        ("DOT", "15oF4uVJwmo4TdGW7VfQxNLavjCXviqxT9S1MgbjMNHr6Sp5", a => Ss58.TryDecode(a, out _, out _)),
        ("XMR", "44AFFq5kSiGBoZ4NMDwYtN18obc8AemS33DBLWs3H7otXft3XjrpDtQGv7SqSsaBYBb98uNbr2VBBEt7f2wfn3RVGQBEP3A", a => MoneroKeys.TryDecodeAddress(a, out _, out _, out _)),
        ("ADA", "addr1vpu5vlrf4xkxv2qpwngf6cjhtw542ayty80v8dyr49rf5eg0yu80w", AdaTransfer.IsValidAddress),
        ("sp1", "sp1qqgste7k9hx0qftg6qmwlkqtwuy6cycyavzmzj85c6qdfhjdpdjtdgqjuexzk6murw56suy3e0rd2cgqvycxttddwsvgxe2usfpxumr70xc9pkqwv", a => SilentPaymentAddress.TryParse(a, out _)),
        ("Monero node", "node.example.org:18089", a => MoneroNode.TryParse(a, out _)),
    ];

    [Fact]
    public void Any_address_is_read_or_refused_never_a_crash()
    {
        var rng = new Random(77);
        foreach (var (name, valid, reads) in Addresses)
        {
            Assert.True(reads(valid), $"{name}: the valid example was refused");
            for (var it = 0; it < Iterations / 4; it++)
            {
                var input = Mutate(rng, valid);
                NeverThrows(() => { reads(input); AddressInspector.Inspect(input); }, () => $"{name}: {input}");
            }
        }
    }

    /// <summary>A whole document pasted into an address field must not freeze the window.</summary>
    [Fact]
    public void A_huge_paste_is_refused_quickly()
    {
        var slow = new List<string>();
        foreach (var (name, valid, reads) in Addresses)
        {
            foreach (var input in new[] { valid + new string('a', 200_000), new string('1', 200_000), string.Concat(Enumerable.Repeat(valid, 3000)) })
            {
                var clock = Stopwatch.StartNew();
                NeverThrows(() => { reads(input); AddressInspector.Inspect(input); }, () => $"{name}, {input.Length} characters");
                if (clock.Elapsed > TimeSpan.FromSeconds(1)) slow.Add($"{name}: {clock.Elapsed.TotalSeconds:0.0} s for {input.Length} characters");
            }
        }
        Assert.True(slow.Count == 0, string.Join("\n", slow));
    }

    /// <summary>What an Electrum server returns as a transaction.</summary>
    [Fact]
    public void A_damaged_transaction_is_refused_as_bad_format()
    {
        var tx = Network.Main.CreateTransaction();
        tx.Inputs.Add(new OutPoint(uint256.One, 0));
        tx.Outputs.Add(Money.Coins(0.1m), BitcoinAddress.Create("bc1qar0srrr7xfkvy5l643lydnw9re59gtzzwf5mdq", Network.Main));
        Damaged(tx.ToBytes(), 5150, Iterations, bytes => RawTransaction.Parse(bytes));
    }

    /// <summary>What a Polkadot node returns as the description of its own types. It is large, so the damage is
    /// put where the reader is: a length, a tag, an early end.</summary>
    [Fact]
    public void Damaged_runtime_metadata_is_refused_as_bad_format()
    {
        var valid = Convert.FromHexString(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "TestData", "polkadot-asset-hub-2003001-metadata.hex")).Trim());
        Damaged(valid, 2003, 400, bytes => RuntimeMetadata.Parse(bytes));

        // The lengths a random change rarely hits: just over a billion, and the largest a length may be.
        foreach (var length in new byte[][] { [0xFE, 0xFF, 0xFF, 0xFF], [0x03, 0xFF, 0xFF, 0xFF, 0x7F] })
        {
            byte[] start = [0x6D, 0x65, 0x74, 0x61, 14];
            Assert.Throws<FormatException>(() => RuntimeMetadata.Parse([.. start, .. length]));
            Assert.Throws<FormatException>(() => RuntimeMetadata.Parse([.. start, 0x04, 0x00, .. length, 0x00]));   // a path of that many names
            Assert.Throws<FormatException>(() => RuntimeMetadata.Parse([.. start, 0x04, 0x00, 0x04, .. length]));   // a name of that many letters
        }
    }

    /// <summary>A node could describe a type that holds itself, or a list of four billion things of no size.</summary>
    [Fact]
    public void A_type_without_an_end_is_refused_not_followed()
    {
        // One type: a tuple (tag 4) of itself. No pallets, extrinsic version 4, no extensions.
        var self = RuntimeMetadata.Parse([0x6D, 0x65, 0x74, 0x61, 14, 0x04, 0x00, 0x00, 0x00, 0x04, 0x04, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00]);
        Assert.Throws<FormatException>(() => self.Skip(new ScaleReader([]), 0));

        // The same with two of itself: twice as many at each level.
        var twice = RuntimeMetadata.Parse([0x6D, 0x65, 0x74, 0x61, 14, 0x04, 0x00, 0x00, 0x00, 0x04, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00]);
        Assert.Throws<FormatException>(() => twice.Skip(new ScaleReader([]), 0));

        // Type 0 is the empty tuple; type 1 is an array (tag 3) of 4,294,967,295 of them.
        var empty = RuntimeMetadata.Parse([0x6D, 0x65, 0x74, 0x61, 14, 0x08, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00,
            0x04, 0x00, 0x00, 0x03, 0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00]);
        var clock = Stopwatch.StartNew();
        Assert.Throws<FormatException>(() => empty.Skip(new ScaleReader([]), 1));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
    }

    private static void Damaged(byte[] valid, int seed, int times, Action<byte[]> parse)
    {
        parse(valid);
        var rng = new Random(seed);
        for (var it = 0; it < times; it++)
        {
            var bytes = (byte[])valid.Clone();
            for (var n = rng.Next(1, 6); n > 0; n--) bytes[rng.Next(bytes.Length)] = (byte)(rng.Next(3) == 0 ? 0xFF : rng.Next(256));
            if (rng.Next(3) == 0) bytes = bytes[..rng.Next(bytes.Length)];
            try { parse(bytes); }
            catch (FormatException) { }
            catch (Exception ex) { Assert.Fail($"{ex.GetType().Name}, seed {seed}, run {it}\n{ex}"); }
        }
    }
}
