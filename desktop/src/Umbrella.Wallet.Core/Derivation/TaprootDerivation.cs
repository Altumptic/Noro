using NBitcoin;
using Umbrella.Wallet.Core.Seed;

namespace Umbrella.Wallet.Core.Derivation;

/// <summary>
/// Taproot (BIP-341) addresses under BIP-86, derived from the same seed the wallet already holds.
///
/// Two reasons to want them. Fees: a key-path spend is smaller than the P2WPKH this wallet uses
/// today, so it costs less. Privacy: on-chain, a Taproot key-path spend of a single key is
/// indistinguishable from a multisig or a script spend, because everything collapses into one
/// signature against one output key — so the chain no longer publishes what kind of wallet made the
/// payment.
///
/// <para>
/// NOT WIRED TO THE UI, DELIBERATELY. The cardinal rule of this wallet is that it must never hand out
/// an address it cannot then find and spend. Showing a <c>bc1p…</c> address needs three things, and
/// this file is only the first:
/// </para>
/// <list type="number">
/// <item>derivation and encoding — here, and pinned to BIP-86's own published vectors;</item>
/// <item>the balance scanner walking the <c>m/86'</c> account, so funds arriving there are found;</item>
/// <item>a key-path spend the signer can produce, proven before <c>CanSend</c> is flipped.</item>
/// </list>
/// <para>
/// Shipping (1) alone would mean a user receiving Bitcoin to an address the wallet cannot see. So it
/// sits here, correct and tested, until (2) and (3) exist. The hard-to-get-right half is done and can
/// be reviewed on its own, which is the same shape as <c>Erc20Transfer</c> and <c>XrpAddress</c>.
/// </para>
/// </summary>
public static class TaprootDerivation
{
    /// <summary>BIP-86's purpose. A different purpose than BIP-84 means a different account tree, so
    /// Taproot addresses never collide with the SegWit ones the wallet already uses.</summary>
    public const int Purpose = 86;

    /// <summary>Bitcoin's BIP-44 coin type.</summary>
    public const int BitcoinCoinType = 0;

    /// <summary>The derivation path for one Taproot address, in BIP-86's layout.</summary>
    public static KeyPath PathFor(uint change, uint index) =>
        new($"{Purpose}'/{BitcoinCoinType}'/0'/{change}/{index}");

    /// <summary>
    /// The Taproot address at a path, for Bitcoin mainnet.
    ///
    /// BIP-86 tweaks the internal key with its own x-only serialisation and no script tree, which is
    /// what <see cref="ScriptPubKeyType.TaprootBIP86"/> does — using the plain public key here would
    /// produce a valid-looking address whose key nobody holds.
    /// </summary>
    public static string AddressAt(string mnemonic, uint change, uint index, string passphrase = "")
    {
        var parsed = Bip39MnemonicService.ParseValidated(mnemonic);
        var key = parsed.DeriveExtKey(passphrase).Derive(PathFor(change, index)).PrivateKey;

        return key.PubKey.GetAddress(ScriptPubKeyType.TaprootBIP86, Network.Main).ToString();
    }

    /// <summary>
    /// The x-only internal key at a path, as lower-case hex.
    ///
    /// Exposed because BIP-86 publishes it alongside each test vector, and checking it separately
    /// tells a failure apart: a wrong internal key means the derivation is wrong, while a right
    /// internal key with a wrong address means the tweak or the encoding is.
    /// </summary>
    public static string InternalKeyAt(string mnemonic, uint change, uint index, string passphrase = "")
    {
        var parsed = Bip39MnemonicService.ParseValidated(mnemonic);
        var key = parsed.DeriveExtKey(passphrase).Derive(PathFor(change, index)).PrivateKey;

        return Convert.ToHexString(key.PubKey.TaprootInternalKey.ToBytes()).ToLowerInvariant();
    }
}
