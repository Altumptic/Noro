using System.Text.RegularExpressions;
using Xunit;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// A screen reader can only say what a control is called. A button with a text on it has a name already; a
/// switch, a drop-down or an icon beside a separate label does not, unless it is given one (WCAG 2.2, 4.1.2).
/// This reads the markup, so a control added without a name fails here instead of going unnoticed.
/// </summary>
public sealed class AccessibleNameTests
{
    private static readonly Regex Control = new(
        "<(?<tag>Button|ToggleButton|ToggleSwitch|CheckBox|TextBox|ComboBox|Slider|RadioButton|RepeatButton)(?=[\\s/>])"
        + "(?<attrs>(?:[^>\"]|\"[^\"]*\")*?)(?<closed>/?)>",
        RegexOptions.Compiled);

    private static string AppSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Umbrella.Wallet.App");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("src/Umbrella.Wallet.App not found above the test binaries.");
    }

    [Fact]
    public void Every_control_has_a_name_a_screen_reader_can_say()
    {
        var root = AppSource();
        var files = Directory.GetFiles(root, "*.axaml", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).StartsWith("obj", StringComparison.Ordinal))
            .ToList();
        var seen = 0;
        var unnamed = new List<string>();

        foreach (var file in files)
        {
            // Comments are blanked, keeping their line breaks, so line numbers stay right.
            var text = Regex.Replace(File.ReadAllText(file), "<!--.*?-->",
                m => new string('\n', m.Value.Count(c => c == '\n')), RegexOptions.Singleline);

            foreach (Match m in Control.Matches(text))
            {
                seen++;
                var tag = m.Groups["tag"].Value;
                var attrs = m.Groups["attrs"].Value;
                if (attrs.Contains("AutomationProperties.Name") || attrs.Contains("AutomationProperties.LabeledBy")) continue;
                if (Regex.IsMatch(attrs, "\\bContent=\"")) continue;
                if (tag == "TextBox" && attrs.Contains("Watermark=\"")) continue;

                if (m.Groups["closed"].Value.Length == 0)
                {
                    var from = m.Index + m.Length;
                    var to = text.IndexOf($"</{tag}>", from, StringComparison.Ordinal);
                    // Words inside the control name it. An icon's glyph does not.
                    if (to > from && Regex.IsMatch(text[from..to], "<TextBlock[^>]*Text=\"(?!\\{Binding (Icon|Glyph))")) continue;
                }

                var line = text.AsSpan(0, m.Index).Count('\n') + 1;
                unnamed.Add($"{Path.GetRelativePath(root, file)}:{line} {tag}");
            }
        }

        Assert.True(seen > 300, $"only {seen} controls found: the search is broken");
        Assert.True(unnamed.Count == 0, "Controls without a name:\n" + string.Join("\n", unnamed));
    }
}
