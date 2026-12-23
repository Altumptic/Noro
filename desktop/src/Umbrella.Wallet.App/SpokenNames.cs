using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace Umbrella.Wallet.App;

/// <summary>
/// Gives a screen reader something to say (WCAG 4.1.2, roadmap M.2). A button drawn as a tile or a row has no
/// name of its own: the reader said the name of the panel inside it. Its name is now the text it shows, and it
/// follows that text when it changes (another language, a new price). A box or a picker is named by the hint it
/// shows, or by the label above it. A name written in the markup is never replaced.
/// </summary>
internal static class SpokenNames
{
    private static readonly AttachedProperty<bool> OursProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("Ours", typeof(SpokenNames));

    private static bool _registered;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        Control.LoadedEvent.AddClassHandler<Button>((button, _) => NameButton(button));
        Control.LoadedEvent.AddClassHandler<TextBox>((box, _) => NameBox(box, box.Watermark));
        Control.LoadedEvent.AddClassHandler<ComboBox>((combo, _) => NameBox(combo, null));
        Control.LoadedEvent.AddClassHandler<Slider>((slider, _) => NameBox(slider, null));
    }

    private static bool Named(Control control) =>
        control.TemplatedParent is not null || control.GetValue(OursProperty) || !string.IsNullOrEmpty(AutomationProperties.GetName(control));

    private static void NameButton(Button button)
    {
        if (button.Content is string || Named(button)) return;

        // What the markup put inside it; failing that, what its data template drew.
        var texts = button.GetLogicalDescendants().OfType<TextBlock>().ToList();
        if (texts.Count == 0) texts = button.GetVisualDescendants().OfType<TextBlock>().ToList();

        if (texts.Count == 0)
        {
            if (ToolTip.GetTip(button) is string) Follow(button, () => ToolTip.GetTip(button) as string, button);
            return;
        }

        var watched = new HashSet<Control>();
        foreach (var text in texts)
            foreach (var part in Chain(text, button))
                watched.Add(part);

        Follow(button, () => string.Join(", ", texts
            .Where(t => Chain(t, button).All(part => part.IsVisible))
            .Select(t => t.Text?.Trim())
            .Where(t => t is not null && t.Any(char.IsLetterOrDigit))), watched.ToArray());
    }

    private static void NameBox(Control box, string? hint)
    {
        if (Named(box)) return;

        // "0.0" says what to type, not what for: the label above does.
        if (box is TextBox field && hint?.Any(char.IsLetter) == true)
            Follow(box, () => field.Watermark, field);
        else if (LabelBefore(box) is { } label)
            Follow(box, () => label.Text, label);
    }

    /// <summary>The control and what holds it, up to (not including) <paramref name="root"/>.</summary>
    private static IEnumerable<Control> Chain(Control from, Control root)
    {
        for (Control? at = from; at is not null && !ReferenceEquals(at, root); at = (at.Parent ?? at.GetVisualParent()) as Control)
            yield return at;
    }

    /// <summary>The nearest section label written before this control.</summary>
    private static TextBlock? LabelBefore(Control control)
    {
        var at = control;
        for (var level = 0; level < 4 && at.Parent is Control parent; level++, at = parent)
        {
            if (parent is not Panel panel) continue;
            for (var i = panel.Children.IndexOf(at) - 1; i >= 0; i--)
            {
                var label = panel.Children[i].GetSelfAndLogicalDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Classes.Contains("eyebrow"));
                if (label is not null) return label;
            }
        }

        return null;
    }

    private static void Follow(Control control, Func<string?> name, params Control[] sources)
    {
        control.SetValue(OursProperty, true);
        Say();
        foreach (var source in sources)
            source.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBlock.TextProperty || e.Property == Visual.IsVisibleProperty ||
                    e.Property == TextBox.WatermarkProperty || e.Property == ToolTip.TipProperty) Say();
            };

        void Say() => AutomationProperties.SetName(control, name() ?? string.Empty);
    }
}
