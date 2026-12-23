using System.Text;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// The Linux device key against a real GNOME Keyring (PSB exception E-1). Category <c>Keyring</c>: needs a
/// keyring of its own, so <c>scripts/test-linux-keyring.sh</c> starts one and runs these in order. CI does.
/// </summary>
[Trait("Category", "Keyring")]
public sealed class KeyringTests
{
#pragma warning disable CA1416 // these run on Linux only
    private static string Blob => Environment.GetEnvironmentVariable("NORO_KEYRING_BLOB")
                                  ?? throw new InvalidOperationException("Run scripts/test-linux-keyring.sh");

    [Fact]
    public void An_open_keyring_keeps_the_key()
    {
        var seal = SecretServiceSeal.Connect();
        Assert.NotNull(seal);
        var blob = seal.Seal("wallet name"u8.ToArray(), "a");
        Assert.DoesNotContain("wallet name", Encoding.Latin1.GetString(blob));
        Assert.Null(seal.Open(blob, "b"));   // one field's blob does not open as another's
        File.WriteAllBytes(Blob, blob);
    }

    [Fact]
    public void The_same_key_is_there_at_the_next_start() =>
        Assert.Equal("wallet name", Encoding.UTF8.GetString(SecretServiceSeal.Connect()!.Open(File.ReadAllBytes(Blob), "a")!));

    [Fact]
    public void A_locked_or_missing_keyring_gives_no_seal_and_no_new_key() => Assert.Null(SecretServiceSeal.Connect());
}
