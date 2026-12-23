using System.Collections.Concurrent;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Umbrella.Wallet.App.Controls;

/// <summary>
/// A wallet's round picture, the same everywhere the wallet is named: the user's own photo, one of the built-in
/// designs, or — until either is chosen — the first letter of its name on its colour.
/// </summary>
public sealed class WalletAvatar : Control
{
    public static readonly StyledProperty<string?> AvatarProperty =
        AvaloniaProperty.Register<WalletAvatar, string?>(nameof(Avatar));

    public static readonly StyledProperty<string?> LabelProperty =
        AvaloniaProperty.Register<WalletAvatar, string?>(nameof(Label));

    /// <summary>The wallet's colour tag ("#E7CA83"): the letter's background, or a ring round a picture.</summary>
    public static readonly StyledProperty<string?> ColorProperty =
        AvaloniaProperty.Register<WalletAvatar, string?>(nameof(Color));

    private static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<WalletAvatar, IBrush?>("Fill");

    private static readonly StyledProperty<IBrush?> InkProperty =
        AvaloniaProperty.Register<WalletAvatar, IBrush?>("Ink");

    // Decoded once. A picture is small (160 px) and a device holds a handful of wallets.
    private static readonly ConcurrentDictionary<string, Bitmap?> Pictures = new(StringComparer.Ordinal);

    static WalletAvatar()
    {
        AffectsRender<WalletAvatar>(AvatarProperty, LabelProperty, ColorProperty, FillProperty, InkProperty);
        WidthProperty.OverrideDefaultValue<WalletAvatar>(32);
        HeightProperty.OverrideDefaultValue<WalletAvatar>(32);
    }

    public WalletAvatar()
    {
        Bind(FillProperty, this.GetResourceObservable("UmPrimaryFill"));
        Bind(InkProperty, this.GetResourceObservable("UmAccentText"));
    }

    public string? Avatar
    {
        get => GetValue(AvatarProperty);
        set => SetValue(AvatarProperty, value);
    }

    public string? Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string? Color
    {
        get => GetValue(ColorProperty);
        set => SetValue(ColorProperty, value);
    }

    /// <summary>What is drawn when there is no picture.</summary>
    public string Initial
    {
        get
        {
            var name = Label?.Trim();
            // The first whole character: a name may start with an emoji, which is two chars.
            return string.IsNullOrEmpty(name) ? "N" : StringInfo.GetNextTextElement(name).ToUpperInvariant();
        }
    }

    /// <summary>The decoded picture for an "img:…" value, or null when it is not one that opens.</summary>
    public static Bitmap? Picture(string? avatar)
    {
        if (avatar is null || !avatar.StartsWith(AvatarPicture.Prefix, StringComparison.Ordinal)) return null;
        return Pictures.GetOrAdd(avatar, static value =>
        {
            try
            {
                using var bytes = new MemoryStream(Convert.FromBase64String(value[AvatarPicture.Prefix.Length..]));
                return new Bitmap(bytes);
            }
            catch
            {
                return null;   // a damaged value: the letter is shown
            }
        });
    }

    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0) return;
        var box = new Rect((Bounds.Width - size) / 2, (Bounds.Height - size) / 2, size, size);
        var tag = Avalonia.Media.Color.TryParse(Color, out var parsed) ? parsed : (Avalonia.Media.Color?)null;

        var pictured = false;
        if (Picture(Avatar) is { } photo)
        {
            using (context.PushClip(new RoundedRect(box, size / 2)))
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                context.DrawImage(photo, box);
            pictured = true;
        }
        else if (Avatar is { } value && value.StartsWith("art:", StringComparison.Ordinal) && AvatarArt.Exists(value[4..]))
        {
            AvatarArt.Draw(context, value[4..], box);
            pictured = true;
        }

        if (pictured)
        {
            if (tag is { } ring)
            {
                var width = Math.Max(1.5, size * 0.06);
                context.DrawEllipse(null, new Pen(new SolidColorBrush(ring), width), box.Center,
                    size / 2 - width / 2, size / 2 - width / 2);
            }
            return;
        }

        var fill = tag is { } c ? new SolidColorBrush(c) : GetValue(FillProperty) ?? Brushes.SlateGray;
        context.DrawEllipse(fill, null, box.Center, size / 2, size / 2);

        // Dark on the pale tags, the theme's own ink on the accent.
        var ink = tag is { } t
            ? (t.R * 0.299 + t.G * 0.587 + t.B * 0.114 > 140 ? new SolidColorBrush(Avalonia.Media.Color.Parse("#14161C")) : Brushes.White)
            : GetValue(InkProperty) ?? Brushes.White;
        var text = new FormattedText(Initial, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(TextElement.GetFontFamily(this), FontStyle.Normal, FontWeight.Bold), size * 0.42, ink);
        context.DrawText(text, new Point(box.Center.X - text.Width / 2, box.Center.Y - text.Height / 2));
    }
}
