using Avalonia;
using Avalonia.Media;

namespace Umbrella.Wallet.App.Controls;

/// <summary>
/// The built-in pictures a wallet can be shown with: a two-colour field and a white shape, drawn as vectors so
/// they are sharp at every size. Nothing to load, nothing to fetch, and none of them is another project's mark.
/// </summary>
public static class AvatarArt
{
    /// <summary>One shape on the 100 by 100 grid: filled, or stroked when <see cref="Stroke"/> is set.</summary>
    private sealed record Shape(string Path, double Opacity = 1, double Stroke = 0);

    private sealed record Design(string Id, string From, string To, Shape[] Shapes);

    private static string Disc(double x, double y, double r) =>
        FormattableString.Invariant($"M{x} {y - r} A{r} {r} 0 1 1 {x - 0.01} {y - r} Z");

    private static readonly Design[] Designs =
    [
        new("leaf", "#3B7BEB", "#1B3E8C",
            [new("M28 72 C28 40 48 26 76 24 C74 54 58 74 28 72 Z"), new("M34 66 L66 34", 0.45, 4)]),
        new("peaks", "#46B3AB", "#1F5E73",
            [new("M10 76 L38 34 L52 58 L63 43 L90 76 Z"), new(Disc(70, 27, 8), 0.8)]),
        new("wave", "#4C7DF0", "#6B3FD4",
            [new("M8 50 C22 36 36 36 50 50 C64 64 78 64 92 50 L92 62 C78 76 64 76 50 62 C36 48 22 48 8 62 Z"),
             new("M8 32 C22 20 36 20 50 32 C64 44 78 44 92 32", 0.45, 5)]),
        new("orbit", "#3A4080", "#4B2F86",
            [new(Disc(50, 50, 15)), new("M14 62 C8 50 34 30 62 24 C86 20 92 30 82 42 C68 60 30 78 16 68", 0.7, 4)]),
        new("sun", "#F2994A", "#C9463F",
            [new(Disc(50, 50, 17)),
             new("M50 16 L50 27 M50 73 L50 84 M16 50 L27 50 M73 50 L84 50 M26 26 L34 34 M66 66 L74 74 M74 26 L66 34 M34 66 L26 74", 0.85, 5)]),
        new("moon", "#2A355A", "#45628C",
            [new("M60 20 C42 22 28 36 28 52 C28 68 42 81 60 81 C47 73 40 63 40 50 C40 38 47 27 60 20 Z"),
             new(Disc(68, 36, 3.5), 0.9), new(Disc(76, 56, 2.5), 0.7)]),
        new("gem", "#16B3A2", "#0B5C52",
            [new("M36 26 L64 26 L80 42 L50 80 L20 42 Z"), new("M36 26 L44 42 L50 80 L56 42 L64 26 M20 42 L80 42", 0.55, 3)]),
        new("rings", "#D4537E", "#7A2E5D",
            [new(Disc(50, 50, 31), 0.45, 5), new(Disc(50, 50, 19), 0.75, 5), new(Disc(50, 50, 7))]),
        new("bolt", "#E2A416", "#B9570E", [new("M57 13 L29 55 L47 55 L42 87 L71 43 L52 43 Z")]),
        new("drop", "#3EA6FF", "#1763B6",
            [new("M50 16 C63 35 73 48 73 60 C73 73 63 83 50 83 C37 83 27 73 27 60 C27 48 37 35 50 16 Z"),
             new("M38 62 C39 69 44 73 50 74", 0.35, 5)]),
        new("star", "#7B61FF", "#2E2A78",
            [new("M50 18 L58 40 L82 41 L63 56 L70 79 L50 66 L30 79 L37 56 L18 41 L42 40 Z")]),
        new("tiles", "#35A876", "#155C40",
            [new("M24 24 H47 V47 H24 Z"), new("M53 24 H76 V47 H53 Z", 0.7), new("M24 53 H47 V76 H24 Z", 0.7),
             new("M53 53 H76 V76 H53 Z", 0.4)]),
    ];

    /// <summary>The ids, in the order the picker shows them.</summary>
    public static IReadOnlyList<string> Ids { get; } = [.. Designs.Select(d => d.Id)];

    public static bool Exists(string id) => Designs.Any(d => d.Id == id);

    // Parsed on first draw: a geometry needs the running platform, which a static list is read without.
    private static readonly Dictionary<string, Geometry> Parsed = new(StringComparer.Ordinal);

    public static void Draw(DrawingContext context, string id, Rect box)
    {
        if (Designs.FirstOrDefault(d => d.Id == id) is not { } design) return;
        var field = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse(design.From), 0), new GradientStop(Color.Parse(design.To), 1) },
        };
        context.DrawEllipse(field, null, box.Center, box.Width / 2, box.Height / 2);

        using (context.PushTransform(Matrix.CreateScale(box.Width / 100, box.Height / 100) *
                                     Matrix.CreateTranslation(box.X, box.Y)))
        {
            foreach (var shape in design.Shapes)
            {
                if (shape.Opacity <= 0) continue;
                if (!Parsed.TryGetValue(shape.Path, out var geometry))
                    Parsed[shape.Path] = geometry = Geometry.Parse(shape.Path);
                var white = new SolidColorBrush(Colors.White, shape.Opacity);
                if (shape.Stroke > 0)
                    context.DrawGeometry(null, new Pen(white, shape.Stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geometry);
                else
                    context.DrawGeometry(white, null, geometry);
            }
        }
    }
}
