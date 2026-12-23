using SkiaSharp;

namespace Umbrella.Wallet.App;

/// <summary>
/// Turns a photo the user picked into the small square the wallet keeps: turned the right way up, cropped to
/// its middle and drawn again as a PNG. Drawing it again is what drops everything else the file carried — the
/// place it was taken, the camera, the date.
/// </summary>
public static class AvatarPicture
{
    /// <summary>The side of the kept square, in pixels: twice the largest place it is shown.</summary>
    public const int Side = 160;

    public const long MaxFileBytes = 20 * 1024 * 1024;

    /// <summary>Checked from the file's header, before anything is decoded: a small file can claim a picture
    /// that would take gigabytes to open.</summary>
    public const long MaxPixels = 40_000_000;

    public const string Prefix = "img:";

    public enum Outcome
    {
        Ok,
        NotAPicture,
        TooLarge,
    }

    public static (string? Avatar, Outcome Outcome) FromFile(string path)
    {
        try
        {
            if (new FileInfo(path).Length > MaxFileBytes) return (null, Outcome.TooLarge);

            using var codec = SKCodec.Create(path);
            if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0) return (null, Outcome.NotAPicture);
            if ((long)codec.Info.Width * codec.Info.Height > MaxPixels) return (null, Outcome.TooLarge);

            // A large JPEG is decoded at a fraction of its size; other formats come whole.
            var shortest = Math.Min(codec.Info.Width, codec.Info.Height);
            var size = codec.GetScaledDimensions(Math.Min(1f, Side * 2f / shortest));
            var info = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var source = new SKBitmap(info);
            if (codec.GetPixels(info, source.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
                return (null, Outcome.NotAPicture);

            using var surface = SKSurface.Create(new SKImageInfo(Side, Side, SKColorType.Rgba8888, SKAlphaType.Premul));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);

            // The middle square, turned as the camera held it. A square's middle stays its middle however
            // it is turned, so the turn is applied to the drawing, around the centre.
            canvas.Translate(Side / 2f, Side / 2f);
            Upright(canvas, codec.EncodedOrigin);
            canvas.Translate(-Side / 2f, -Side / 2f);

            var crop = Math.Min(source.Width, source.Height);
            var from = SKRect.Create((source.Width - crop) / 2f, (source.Height - crop) / 2f, crop, crop);
            using var image = SKImage.FromBitmap(source);
            using var paint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
            canvas.DrawImage(image, from, SKRect.Create(Side, Side), paint);

            using var drawn = surface.Snapshot();
            using var png = drawn.Encode(SKEncodedImageFormat.Png, 100);
            return (Prefix + Convert.ToBase64String(png.ToArray()), Outcome.Ok);
        }
        catch (Exception)
        {
            // Whatever a file chosen from disk does to the decoder (a picture too large to hold in memory
            // throws a plain Exception), it costs the picture and nothing else.
            return (null, Outcome.NotAPicture);
        }
    }

    /// <summary>The turn and mirroring a camera records instead of rotating the pixels (EXIF orientation).</summary>
    private static void Upright(SKCanvas canvas, SKEncodedOrigin origin)
    {
        switch (origin)
        {
            case SKEncodedOrigin.TopRight: canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.BottomRight: canvas.Scale(-1, -1); break;
            case SKEncodedOrigin.BottomLeft: canvas.Scale(1, -1); break;
            case SKEncodedOrigin.LeftTop: canvas.Scale(-1, 1); canvas.RotateDegrees(90); break;
            case SKEncodedOrigin.RightTop: canvas.RotateDegrees(90); break;
            case SKEncodedOrigin.RightBottom: canvas.Scale(1, -1); canvas.RotateDegrees(90); break;
            case SKEncodedOrigin.LeftBottom: canvas.RotateDegrees(270); break;
        }
    }
}
