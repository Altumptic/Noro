using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Umbrella.Wallet.App.ViewModels;

namespace Umbrella.Wallet.App.Controls;

/// <summary>
/// A coin's round mark: its logo, or its ticker on a coloured circle when there is none to show.
///
/// A logo is a claim about what the thing is, and a token's ticker is only text its maker chose. So the logo
/// is drawn only where <see cref="IsVerified"/> says so: a blockchain's own coin, or a token whose contract the
/// wallet recognised. It is false until set, so a list that forgets to say gets letters, not a borrowed logo.
///
/// One control that draws itself, instead of the border, panel, text and image each row used to carry.
/// </summary>
public sealed class CoinMark : Control
{
    public static readonly StyledProperty<string?> SymbolProperty =
        AvaloniaProperty.Register<CoinMark, string?>(nameof(Symbol));

    public static readonly StyledProperty<bool> IsVerifiedProperty =
        AvaloniaProperty.Register<CoinMark, bool>(nameof(IsVerified));

    static CoinMark()
    {
        AffectsRender<CoinMark>(SymbolProperty, IsVerifiedProperty);
        WidthProperty.OverrideDefaultValue<CoinMark>(40);
        HeightProperty.OverrideDefaultValue<CoinMark>(40);
    }

    /// <summary>The ticker.</summary>
    public string? Symbol
    {
        get => GetValue(SymbolProperty);
        set => SetValue(SymbolProperty, value);
    }

    /// <summary>False for a token the wallet could not match to a known contract: letters, never a logo.</summary>
    public bool IsVerified
    {
        get => GetValue(IsVerifiedProperty);
        set => SetValue(IsVerifiedProperty, value);
    }

    /// <summary>True when the logo is what is drawn.</summary>
    public bool ShowsLogo => IsVerified && CoinBadge.HasLogo(Symbol);

    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0 || string.IsNullOrWhiteSpace(Symbol)) return;
        var box = new Rect((Bounds.Width - size) / 2, (Bounds.Height - size) / 2, size, size);

        if (ShowsLogo && CoinBadge.Logo(Symbol) is { } logo)
        {
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                context.DrawImage(logo, box);
            return;
        }

        var (background, foreground) = TokenMonogram.For(Symbol);
        context.DrawEllipse(new SolidColorBrush(Color.Parse(background)), null, box.Center, size / 2, size / 2);

        var label = TokenMonogram.Label(Symbol);
        var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(TextElement.GetFontFamily(this), FontStyle.Normal, FontWeight.Bold),
            size * (label.Length > 3 ? 0.25 : 0.28), new SolidColorBrush(Color.Parse(foreground)));
        context.DrawText(text, new Point(box.Center.X - text.Width / 2, box.Center.Y - text.Height / 2));
    }
}
