using Umbrella.Wallet.Core.Derivation;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// Taproot addresses, checked against BIP-86's own published test vectors.
///
/// Against the vectors, not against this code's own output. An address derivation that agrees with
/// itself is worth nothing: a wrong tweak produces a perfectly well-formed <c>bc1p…</c> address whose
/// key nobody holds, and the only way to find out is that the coins never come back. The BIP publishes
/// the mnemonic, the path, the internal key and the address for three positions, so there is a right
/// answer to compare with.
///
/// The internal key is asserted separately on purpose. A wrong internal key means the derivation is
/// wrong; a correct internal key with a wrong address means the BIP-341 tweak or the bech32m encoding
/// is. One assertion for both would not say which.
///
/// Source: https://github.com/bitcoin/bips/blob/master/bip-0086.mediawiki
/// </summary>
public sealed class TaprootDerivationTests
{
    /// <summary>The all-"abandon" mnemonic BIP-86 uses for its vectors.</summary>
    private const string Vector =
        "abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon about";

    [Theory]
    // m/86'/0'/0'/0/0 — first receiving
    [InlineData(0u, 0u,
        "cc8a4bc64d897bddc5fbc2f670f7a8ba0b386779106cf1223c6fc5d7cd6fc115",
        "bc1p5cyxnuxmeuwuvkwfem96lqzszd02n6xdcjrs20cac6yqjjwudpxqkedrcr")]
    // m/86'/0'/0'/0/1 — second receiving
    [InlineData(0u, 1u,
        "83dfe85a3151d2517290da461fe2815591ef69f2b18a2ce63f01697a8b313145",
        "bc1p4qhjn9zdvkux4e44uhx8tc55attvtyu358kutcqkudyccelu0was9fqzwh")]
    // m/86'/0'/0'/1/0 — first change
    [InlineData(1u, 0u,
        "399f1b2f4393f29a18c937859c5dd8a77350103157eb880f02e8c08214277cef",
        "bc1p3qkhfews2uk44qtvauqyr2ttdsw7svhkl9nkm9s9c3x4ax5h60wqwruhk7")]
    public void Every_published_vector_reproduces_exactly(
        uint change, uint index, string internalKey, string address)
    {
        Assert.Equal(internalKey, TaprootDerivation.InternalKeyAt(Vector, change, index));
        Assert.Equal(address, TaprootDerivation.AddressAt(Vector, change, index));
    }

    [Fact]
    public void The_path_is_bip86s_layout()
    {
        Assert.Equal("86'/0'/0'/0/0", TaprootDerivation.PathFor(0, 0).ToString());
        Assert.Equal("86'/0'/0'/1/7", TaprootDerivation.PathFor(1, 7).ToString());
    }

    [Fact]
    public void Taproot_addresses_never_collide_with_the_segwit_ones_already_in_use()
    {
        // A different BIP purpose means a different account tree. If these ever matched, moving a
        // wallet to Taproot would silently reuse keys across address types — which is both a privacy
        // leak and a route to a user believing they had two separate addresses when they had one.
        var taproot = TaprootDerivation.AddressAt(Vector, 0, 0);
        var segwit = new HdAddressDeriver()
            .DeriveBitcoinLikeAt(Vector, Umbrella.Wallet.Core.Chains.ChainId.Btc, 0, 0).Address;

        Assert.StartsWith("bc1p", taproot, StringComparison.Ordinal);
        Assert.StartsWith("bc1q", segwit, StringComparison.Ordinal);
        Assert.NotEqual(taproot, segwit);
    }

    [Fact]
    public void A_passphrase_changes_the_address()
    {
        // The hidden-wallet passphrase has to reach this derivation like every other, or a hidden
        // wallet would hand out the visible wallet's Taproot addresses.
        var plain = TaprootDerivation.AddressAt(Vector, 0, 0);
        var hidden = TaprootDerivation.AddressAt(Vector, 0, 0, passphrase: "second-wallet");

        Assert.NotEqual(plain, hidden);
        Assert.StartsWith("bc1p", hidden, StringComparison.Ordinal);
    }

    [Fact]
    public void Consecutive_indexes_give_different_addresses()
    {
        var seen = new HashSet<string>();
        for (uint i = 0; i < 20; i++) seen.Add(TaprootDerivation.AddressAt(Vector, 0, i));

        Assert.Equal(20, seen.Count);
    }

    [Fact]
    public void An_invalid_mnemonic_is_refused_rather_than_producing_an_address()
    {
        // Deriving from nonsense would produce a perfectly valid address nobody can spend from.
        Assert.ThrowsAny<Exception>(() => TaprootDerivation.AddressAt("not a mnemonic", 0, 0));
    }

    [Fact]
    public void It_is_not_reachable_from_the_send_or_receive_surface_yet()
    {
        // The cardinal rule, asserted rather than trusted to a comment: the wallet must not hand out
        // an address it cannot find and spend. Taproot has derivation but no scanner and no signer, so
        // BTC must still be a SegWit account everywhere the user can act.
        var (purpose, _, _, scriptType) = HdAddressDeriver.BitcoinLikeParams(
            Umbrella.Wallet.Core.Chains.ChainId.Btc);

        Assert.Equal(84, purpose);
        Assert.Equal(NBitcoin.ScriptPubKeyType.Segwit, scriptType);
    }
}
