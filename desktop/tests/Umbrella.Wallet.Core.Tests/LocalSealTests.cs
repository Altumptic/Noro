using System.Security.Cryptography;
using System.Text;
using Umbrella.Wallet.App;
using Umbrella.Wallet.Infrastructure;
using Xunit;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// Wallet names and the private settings are sealed with the device's key (PSB exception E-1). The cases
/// that matter most are the ones where that key is gone: no wallet may disappear, and a proxy that can no
/// longer be read must not turn into a direct connection.
/// </summary>
[Collection(SharedAppStateCollection.Name)]
public sealed class LocalSealTests : IDisposable
{
    private readonly IDeviceSeal? _before = LocalSeal.Device;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "phobia-seal-" + Guid.NewGuid().ToString("N"));

    public LocalSealTests()
    {
        Directory.CreateDirectory(_dir);
        LocalSeal.Device = new TestDevice(1);
    }

    public void Dispose()
    {
        LocalSeal.Device = _before;
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    /// <summary>A device with its own key, so "another computer" is just another instance.</summary>
    private sealed class TestDevice(byte which) : IDeviceSeal
    {
        private readonly byte[] _key = Enumerable.Repeat(which, 32).ToArray();

        public byte[] Seal(byte[] data, string purpose)
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var cipher = new byte[data.Length];
            var tag = new byte[16];
            using var aes = new AesGcm(_key, 16);
            aes.Encrypt(nonce, data, cipher, tag, Encoding.UTF8.GetBytes(purpose));
            return [.. nonce, .. tag, .. cipher];
        }

        public byte[]? Open(byte[] blob, string purpose)
        {
            var plain = new byte[blob.Length - 28];
            using var aes = new AesGcm(_key, 16);
            try { aes.Decrypt(blob.AsSpan(0, 12), blob.AsSpan(28), blob.AsSpan(12, 16), plain, Encoding.UTF8.GetBytes(purpose)); }
            catch (CryptographicException) { return null; }
            return plain;
        }
    }

    private string Index => Path.Combine(_dir, "wallets.json");

    private WalletRegistry Registry() => new(
        Index, Path.Combine(_dir, "vault.json"), id => Path.Combine(_dir, "wallets", id + ".vault.json"));

    private string AddWallet(WalletRegistry registry, string name)
    {
        var entry = registry.Add(name);
        Directory.CreateDirectory(Path.Combine(_dir, "wallets"));
        File.WriteAllText(registry.VaultPathFor(entry), "a vault");
        return entry.Id;
    }

    [Fact]
    public void Wallet_names_are_not_readable_in_the_file_and_come_back()
    {
        var registry = Registry();
        var id = AddWallet(registry, "Savings for the house");
        registry.SetColor(id, "#123456");

        var onDisk = File.ReadAllText(Index);
        Assert.DoesNotContain("Savings", onDisk);
        Assert.DoesNotContain("#123456", onDisk);

        var again = Registry().Wallets.Single(w => w.Id == id);
        Assert.Equal("Savings for the house", again.Label);
        Assert.Equal("#123456", again.Color);
    }

    [Fact]
    public void A_list_from_an_older_version_is_sealed_when_first_read()
    {
        File.WriteAllText(Index,
            """{"active":"abc","wallets":[{"id":"abc","label":"Old plain name","legacy":false}]}""");

        Assert.Equal("Old plain name", Registry().Wallets.Single().Label);
        Assert.DoesNotContain("Old plain name", File.ReadAllText(Index));
        Assert.Equal("Old plain name", Registry().Wallets.Single().Label);
    }

    [Fact]
    public void On_another_computer_every_wallet_is_still_there_and_the_names_return_at_home()
    {
        var registry = Registry();
        var first = AddWallet(registry, "Savings");
        var second = AddWallet(registry, "Spending");

        LocalSeal.Device = new TestDevice(2);
        var elsewhere = Registry();
        Assert.Equal(new[] { first, second }, elsewhere.Wallets.Select(w => w.Id));
        Assert.All(elsewhere.Wallets, w => Assert.Equal("Wallet", w.Label));
        elsewhere.SetActive(second);   // writes the list again

        LocalSeal.Device = new TestDevice(1);
        Assert.Equal(new[] { "Savings", "Spending" }, Registry().Wallets.Select(w => w.Label));
    }

    [Fact]
    public void A_removed_wallet_keeps_its_name_hidden_and_gets_it_back()
    {
        var registry = Registry();
        AddWallet(registry, "Stays");
        var gone = AddWallet(registry, "Put away");
        registry.Remove(gone);

        Assert.DoesNotContain("Put away", File.ReadAllText(Path.Combine(_dir, "wallets", "removed", "removed.json")));
        var removed = Registry().Removed.Single();
        Assert.Equal("Put away", removed.Label);
        Assert.Equal("Put away", Registry().Restore(removed.Key)!.Label);
    }

    [Fact]
    public void Where_the_device_has_no_key_the_list_is_written_as_before()
    {
        LocalSeal.Device = null;
        AddWallet(Registry(), "Plain");
        Assert.Contains("Plain", File.ReadAllText(Index));
    }

    private static UiSettings Private() => new()
    {
        WalletName = "My private name",
        CustomProxyEnabled = true,
        CustomProxyUri = "socks5://10.1.2.3:9050",
        Watchlist = "XMR,ZEC",
        KeyFilePath = @"E:\stick\phobia.phobiakey",
        Theme = "graphite",
    };

    [Fact]
    public void Private_settings_are_not_readable_in_the_file_and_come_back()
    {
        var text = Private().ToFileText();

        Assert.DoesNotContain("My private name", text);
        Assert.DoesNotContain("10.1.2.3", text);
        Assert.DoesNotContain("XMR,ZEC", text);
        Assert.DoesNotContain("phobiakey", text);
        Assert.Contains("graphite", text);   // how it looks is no secret, and is needed without the key

        var back = UiSettings.FromFileText(text, out var rewrite);
        Assert.False(rewrite);
        Assert.Equal("My private name", back.WalletName);
        Assert.Equal("socks5://10.1.2.3:9050", back.CustomProxyUri);
        Assert.Equal("XMR,ZEC", back.Watchlist);
        Assert.False(back.TorOnlyMode);
    }

    [Fact]
    public void A_settings_file_from_an_older_version_asks_to_be_rewritten()
    {
        var back = UiSettings.FromFileText("""{"WalletName":"Old","Theme":"graphite"}""", out var rewrite);
        Assert.True(rewrite);
        Assert.Equal("Old", back.WalletName);
    }

    [Fact]
    public void A_proxy_that_can_no_longer_be_read_blocks_the_network_instead_of_going_direct()
    {
        var text = Private().ToFileText();

        LocalSeal.Device = new TestDevice(2);
        var elsewhere = UiSettings.FromFileText(text, out _);
        Assert.True(elsewhere.TorOnlyMode);
        Assert.Equal("graphite", elsewhere.Theme);
        Assert.Equal("", elsewhere.CustomProxyUri);

        // Saved there and carried home: nothing was destroyed.
        var carried = elsewhere.ToFileText();
        LocalSeal.Device = new TestDevice(1);
        Assert.Equal("My private name", UiSettings.FromFileText(carried, out _).WalletName);
    }

    [Fact]
    public void Windows_itself_seals_and_opens_and_keeps_purposes_apart()
    {
        if (!OperatingSystem.IsWindows()) return;
        var windows = new WindowsDataProtection();
        var blob = windows.Seal("hello"u8.ToArray(), "wallet-list");

        Assert.Equal("hello"u8.ToArray(), windows.Open(blob, "wallet-list"));
        Assert.Null(windows.Open(blob, "ui-settings"));
    }
}
