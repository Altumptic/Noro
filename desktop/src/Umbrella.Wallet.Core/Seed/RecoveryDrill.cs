using System.Security.Cryptography;
using NBitcoin;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Derivation;

namespace Umbrella.Wallet.Core.Seed;

public enum DrillOutcome
{
    /// <summary>The words gave back the same addresses.</summary>
    Restored,
    /// <summary>The words are not a recovery phrase: a wrong count, an unknown word or a failed checksum.</summary>
    NotAPhrase,
    /// <summary>A real phrase, but of another wallet.</summary>
    OtherWallet,
}

/// <summary>
/// A practice recovery (roadmap Q.5): a new wallet with nothing in it is made, its words are written down, the
/// wallet is thrown away, and the words on paper have to bring it back. It proves the person's habit of writing
/// a phrase down, without touching their real one.
///
/// Nothing is stored and nothing is asked of a server: a phrase gives its addresses by arithmetic alone. After
/// <see cref="Lose"/> only the addresses are left, so a success can only have come from what was typed.
/// </summary>
public sealed class RecoveryDrill
{
    private static readonly ChainId[] Shown = [ChainId.Btc, ChainId.Eth, ChainId.Sol];
    private readonly HdAddressDeriver _deriver = new();
    private string? _phrase;

    public RecoveryDrill()
    {
        var entropy = RandomNumberGenerator.GetBytes(16);
        try { _phrase = new Mnemonic(Wordlist.English, entropy).ToString(); }
        finally { CryptographicOperations.ZeroMemory(entropy); }
        Addresses = AddressesOf(_phrase);
    }

    /// <summary>The practice wallet's words, or null once it is lost.</summary>
    public string? Phrase => _phrase;

    /// <summary>What a recovery has to bring back.</summary>
    public IReadOnlyList<string> Addresses { get; }

    /// <summary>Forgets the words. From here on only the paper has them.</summary>
    public void Lose() => _phrase = null;

    public DrillOutcome Restore(string? typed)
    {
        var read = new Bip39MnemonicService().Validate(typed);
        if (!read.IsValid || read.NormalizedMnemonic is not { } phrase) return DrillOutcome.NotAPhrase;
        return AddressesOf(phrase).SequenceEqual(Addresses, StringComparer.Ordinal) ? DrillOutcome.Restored : DrillOutcome.OtherWallet;
    }

    private List<string> AddressesOf(string phrase) =>
        Shown.Select(chain => _deriver.DeriveReceiveAddress(phrase, chain).Address).ToList();
}
