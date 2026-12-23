using SkiaSharp;
using Umbrella.Wallet.App;
using Umbrella.Wallet.App.Controls;
using Umbrella.Wallet.Infrastructure;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// A wallet's picture: kept with the wallet list (sealed where the device can seal), carried through removal and
/// restore, and — for the user's own photo — redrawn small, so nothing else from the file is kept.
/// </summary>
public sealed class WalletPictureTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"noro-picture-tests-{Guid.NewGuid():N}");

    private string IndexPath => Path.Combine(_dir, "wallets.json");
    private string MainVault => Path.Combine(_dir, "vault.json");
    private string Vault(string id) => Path.Combine(_dir, "wallets", id + ".vault.json");

    private WalletRegistry Registry() => new(IndexPath, MainVault, Vault);

    public WalletPictureTests() => Directory.CreateDirectory(Path.Combine(_dir, "wallets"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private (WalletRegistry Registry, WalletEntry Main, WalletEntry Other) TwoWallets()
    {
        File.WriteAllText(MainVault, "{}");
        var registry = Registry();
        var main = registry.Active!;
        var other = registry.Add("Savings");
        File.WriteAllText(Vault(other.Id), "{}");
        return (registry, main, other);
    }

    // ---- the list --------------------------------------------------------------------------------------

    [Fact]
    public void A_picture_survives_a_reload_and_is_sealed_where_the_device_can_seal()
    {
        var (registry, main, _) = TwoWallets();

        registry.SetAvatar(main.Id, "art:leaf");

        Assert.Equal("art:leaf", Registry().Wallets.Single(w => w.Id == main.Id).Avatar);
        if (LocalSeal.Device is not null)
            Assert.DoesNotContain("art:leaf", File.ReadAllText(IndexPath), StringComparison.Ordinal);

        registry.SetAvatar(main.Id, null);
        Assert.Null(Registry().Wallets.Single(w => w.Id == main.Id).Avatar);
    }

    [Fact]
    public void A_picture_too_large_is_refused_and_the_old_one_stays()
    {
        var (registry, main, _) = TwoWallets();
        registry.SetAvatar(main.Id, "art:gem");

        Assert.Throws<ArgumentException>(() => registry.SetAvatar(main.Id, "img:" + new string('A', WalletRegistry.MaxAvatarLength)));

        Assert.Equal("art:gem", Registry().Wallets.Single(w => w.Id == main.Id).Avatar);
    }

    [Fact]
    public void A_removed_wallet_keeps_its_picture_and_comes_back_with_it()
    {
        var (registry, _, other) = TwoWallets();
        registry.SetAvatar(other.Id, "art:moon");

        registry.Remove(other.Id);

        var waiting = Assert.Single(Registry().Removed);
        Assert.Equal("art:moon", waiting.Avatar);
        Assert.Equal("art:moon", Registry().Restore(waiting.Key)!.Avatar);
    }

    // ---- the main wallet: removing it used to be undone at the next start -----------------------------

    [Fact]
    public void A_removed_main_wallet_stays_removed_and_can_be_restored()
    {
        var (registry, main, other) = TwoWallets();
        registry.Rename(main.Id, "Old savings");
        registry.SetAvatar(main.Id, "art:star");
        registry.SetActive(other.Id);

        registry.Remove(main.Id);

        var reloaded = Registry();
        Assert.DoesNotContain(reloaded.Wallets, w => w.IsLegacy);
        Assert.True(File.Exists(MainVault));                       // never deleted
        Assert.Contains(MainVault, reloaded.EveryVaultFile());     // and still counted by a password check
        var waiting = Assert.Single(reloaded.Removed);
        Assert.Equal("Old savings", waiting.Label);

        var back = reloaded.Restore(waiting.Key)!;

        Assert.True(back.IsLegacy);
        Assert.Equal("art:star", back.Avatar);
        Assert.Equal("Old savings", Registry().Wallets.Single(w => w.IsLegacy).Label);
        Assert.Empty(Registry().Removed);
    }

    [Theory]
    [InlineData(true, "Old savings", "art:star")]
    [InlineData(false, "Main wallet", null)]
    public void A_restored_backup_lists_the_main_wallet_again(bool sameVault, string label, string? avatar)
    {
        var (registry, main, other) = TwoWallets();
        registry.Rename(main.Id, "Old savings");
        registry.SetAvatar(main.Id, "art:star");
        registry.SetMoneroScanFrom(main.Id, 3_000_000);
        registry.SetActive(other.Id);
        registry.Remove(main.Id);

        registry.MainRestored(sameVault);

        var listed = Registry().Wallets.Single(w => w.IsLegacy);
        Assert.Equal(label, listed.Label);
        Assert.Equal(avatar, listed.Avatar);
        // Another wallet's scan height would skip this one's money.
        Assert.Equal(sameVault ? 3_000_000UL : null, listed.MoneroScanFrom);
        Assert.Empty(Registry().Removed);
    }

    [Fact]
    public void A_different_backup_over_a_listed_main_wallet_resets_what_belonged_to_the_old_one()
    {
        var (registry, main, _) = TwoWallets();
        registry.Rename(main.Id, "Old savings");
        registry.SetAvatar(main.Id, "art:star");
        registry.SetColor(main.Id, "#8FCB9B");

        registry.MainRestored(sameVault: false);

        var listed = Registry().Wallets.Single(w => w.IsLegacy);
        Assert.Equal(("Main wallet", (string?)null, (string?)null), (listed.Label, listed.Color, listed.Avatar));
    }

    // ---- the user's own photo --------------------------------------------------------------------------

    private string Save(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>A wide picture, red on the left and blue on the right.</summary>
    private static byte[] RedBlue(SKEncodedImageFormat format)
    {
        using var surface = SKSurface.Create(new SKImageInfo(400, 200));
        surface.Canvas.Clear(SKColors.Blue);
        using var red = new SKPaint { Color = SKColors.Red };
        surface.Canvas.DrawRect(SKRect.Create(0, 0, 200, 200), red);
        using var image = surface.Snapshot();
        using var data = image.Encode(format, 95);
        return data.ToArray();
    }

    /// <summary>The JPEG with an EXIF block that says how the camera was held.</summary>
    private static byte[] WithOrientation(byte[] jpeg, byte orientation)
    {
        byte[] exif =
        [
            0xFF, 0xE1, 0x00, 0x22,
            (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'M', (byte)'M', 0x00, 0x2A, 0x00, 0x00, 0x00, 0x08,
            0x00, 0x01,
            0x01, 0x12, 0x00, 0x03, 0x00, 0x00, 0x00, 0x01, 0x00, orientation, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
        ];
        return [.. jpeg[..2], .. exif, .. jpeg[2..]];
    }

    private static SKBitmap Kept(string avatar)
    {
        Assert.StartsWith(AvatarPicture.Prefix, avatar, StringComparison.Ordinal);
        var png = Convert.FromBase64String(avatar[AvatarPicture.Prefix.Length..]);
        Assert.Equal((byte)'P', png[1]);
        return SKBitmap.Decode(png);
    }

    [Fact]
    public void A_photo_is_cut_to_its_middle_square()
    {
        var (avatar, outcome) = AvatarPicture.FromFile(Save("wide.png", RedBlue(SKEncodedImageFormat.Png)));

        Assert.Equal(AvatarPicture.Outcome.Ok, outcome);
        Assert.True(avatar!.Length <= WalletRegistry.MaxAvatarLength);
        using var kept = Kept(avatar);
        Assert.Equal((AvatarPicture.Side, AvatarPicture.Side), (kept.Width, kept.Height));
        Assert.True(kept.GetPixel(10, 80).Red > 200);
        Assert.True(kept.GetPixel(150, 80).Blue > 200);
    }

    [Fact]
    public void The_way_the_camera_was_held_is_honoured_and_nothing_else_from_the_file_is_kept()
    {
        // Orientation 6: turned a quarter clockwise to stand upright, so the left side becomes the top.
        var photo = WithOrientation(RedBlue(SKEncodedImageFormat.Jpeg), 6);

        var (avatar, outcome) = AvatarPicture.FromFile(Save("portrait.jpg", photo));

        Assert.Equal(AvatarPicture.Outcome.Ok, outcome);
        using var kept = Kept(avatar!);
        Assert.True(kept.GetPixel(80, 10).Red > 200);
        Assert.True(kept.GetPixel(80, 150).Blue > 200);
        var bytes = System.Text.Encoding.Latin1.GetString(Convert.FromBase64String(avatar![AvatarPicture.Prefix.Length..]));
        Assert.DoesNotContain("Exif", bytes, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_that_is_not_a_picture_is_refused()
    {
        var (avatar, outcome) = AvatarPicture.FromFile(Save("notes.png", "not a picture at all"u8.ToArray()));

        Assert.Null(avatar);
        Assert.Equal(AvatarPicture.Outcome.NotAPicture, outcome);
    }

    [Fact]
    public void A_small_file_that_claims_an_enormous_picture_is_refused_before_it_is_opened()
    {
        var png = RedBlue(SKEncodedImageFormat.Png);
        // IHDR: width and height at bytes 16..23, its checksum at 29..32 over bytes 12..28.
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), 30_000);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), 30_000);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), Crc32(png.AsSpan(12, 17)));

        var (avatar, outcome) = AvatarPicture.FromFile(Save("bomb.png", png));

        Assert.Null(avatar);
        Assert.Equal(AvatarPicture.Outcome.TooLarge, outcome);
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
        }

        return ~crc;
    }

    [Theory]
    [InlineData("savings", "S")]
    [InlineData("  éclair", "É")]
    [InlineData("🦊 fox", "🦊")]
    [InlineData("", "N")]
    public void Without_a_picture_the_first_character_of_the_name_is_shown(string name, string initial)
    {
        Assert.Equal(initial, new WalletAvatar { Label = name }.Initial);
    }

    [Fact]
    public void Every_built_in_design_has_its_own_name()
    {
        Assert.Equal(AvatarArt.Ids.Count, AvatarArt.Ids.Distinct().Count());
        Assert.All(AvatarArt.Ids, id => Assert.True(AvatarArt.Exists(id)));
        Assert.False(AvatarArt.Exists("nothing"));
    }
}
