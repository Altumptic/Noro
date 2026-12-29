using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Umbrella.Wallet.App;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// The wallet is called Noro. It was Umbrella Wallet until 4.9 and Phobia until 4.10.0-beta.10, and after
/// each rename the old name stayed somewhere a person reads it: the last time on the phone's home screen,
/// in the guide and in the file dialogs. So the old names may appear only where they are listed here, each
/// with the reason it cannot change.
/// </summary>
public sealed class BrandNameTests
{
    private static readonly Regex OldName = new("phobia|umbrella", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Notes written about an earlier version: they describe what was called that then.</summary>
    private static readonly string[] HistoricalNotes =
        ["news.v410beta.title", "news.v410beta.body", "news.v410rename.title", "news.v410rename.body", "news.v4100.body"];

    /// <summary>Literals in the code that are not text for a person. Changing any of these would lock
    /// existing data, break the updater, or lose a stake account.</summary>
    private static readonly (string Pattern, string Why)[] Identifiers =
    [
        (@"^(phobia|umbrella)(-[a-z]+)+-v\d$", "labels keys are derived under: another label is another key"),
        (@"^phobia watch-only description v1$", "the same, for watch-only wallets"),
        (@"^phobia\.local\.v1$|^phobia:$|^phobia:\{\}$", "names of the device's own sealing key"),
        (@"^UmbrellaWalletVault:v\{\}$|^PHOBIA-KEY-FILE-1$", "written inside vaults and key files"),
        (@"^umbrella-monero-file:$|^umbrella-$|^\.umbrella-scan-from$|^umbrella-verify-\{\}\.json$", "names of files on disk"),
        (@"^UmbrellaWallet$|^Phobia$|^UMBRELLA_DATA_DIR$", "the data folders of installed copies"),
        (@"github\.com/(repos/)?(Altumptic|thefear078)/(Phobia-Wallet|UmbrellaWallet)/", "addresses copies in use already ask for updates"),
        (@"^PhobiaWallet$|^UmbrellaWallet$|^phobia-wallet$", "release file names the updater looks for"),
        (@"^UmbrellaWallet/1\.0 |^umbrella$|^umbrella-wallet$|^phobia-relay-$|^phobia-\{\}$", "sent to servers, never shown"),
        (@"^phobia-stake-\{\}$", "the seed a Solana stake account's address comes from"),
        (@"^phobiakey$|^phobiasync$|^noro\.phobia(key|sync)$", "file extensions of files people already have"),
        (@"^phobia-mark\.png$|^@style/PhobiaTheme\.NoActionBar$", "resource names inside the program"),
        (@"^PHOBIA-SELFTEST$|^phobia-selftest$", "the log tag the emulator check reads"),
        (@"^umbrella$", "the id of a theme in settings from before the first rename"),
        (@"^Phobia is now Noro\.|^Phobia beta — the wallet|^Umbrella is now Phobia$|Downloads are named PhobiaWallet-", "notes about earlier versions"),
    ];

    [Fact]
    public void No_translated_text_uses_an_old_name()
    {
        var tables = (Dictionary<string, Dictionary<string, string>>)typeof(Loc)
            .GetField("Strings", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var wrong = from table in tables
                    from entry in table.Value
                    where OldName.IsMatch(entry.Value) && !HistoricalNotes.Contains(entry.Key)
                    select $"{table.Key}:{entry.Key}: {entry.Value}";
        Assert.Empty(wrong);
    }

    [Fact]
    public void The_guide_uses_no_old_name()
    {
        var wrong = from language in Loc.Languages
                    from section in GuideContent.For(language.Code)
                    where OldName.IsMatch(section.Title + section.Body)
                    select $"{language.Code}: {section.Title}";
        Assert.Empty(wrong);
    }

    [Fact]
    public void An_old_name_in_the_code_is_an_identifier_and_never_a_sentence()
    {
        var files = CSharpSource.Files("", "*.cs");
        if (files.Count == 0) return;   // not run from a source checkout

        var wrong = new List<string>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files.Where(f => Path.GetFileName(f) is not "Localization.cs"))
        {
            foreach (var literal in CSharpSource.Parse(File.ReadAllText(file)).Literals)
            {
                // The namespaces and the addresses of resources carry the first name; nobody sees them.
                var text = Regex.Replace(literal.Text, @"Umbrella\.Wallet(\.\w+)*", string.Empty);
                if (!OldName.IsMatch(text)) continue;
                var known = Identifiers.Where(i => Regex.IsMatch(text, i.Pattern)).ToList();
                if (known.Count == 0) wrong.Add($"{Path.GetFileName(file)}:{literal.Line}: {text}");
                foreach (var k in known) used.Add(k.Pattern);
            }
        }

        Assert.Empty(wrong);
        // A reason that no longer matches anything would quietly excuse the next mistake.
        Assert.Empty(Identifiers.Select(i => i.Pattern).Where(p => !used.Contains(p)));
    }

    [Fact]
    public void The_screens_use_no_old_name()
    {
        var wrong = new List<string>();
        foreach (var file in CSharpSource.Files("", "*.axaml"))
        {
            foreach (var element in XDocument.Load(file).Descendants())
            {
                var values = element.Attributes()
                    .Where(a => !a.IsNamespaceDeclaration && a.Name.LocalName is not ("Class" or "DataType"))
                    .Select(a => a.Value)
                    .Concat(element.Nodes().OfType<XText>().Select(t => t.Value));
                wrong.AddRange(from value in values
                               let text = Regex.Replace(value, @"avares://\S+", string.Empty)
                               where OldName.IsMatch(text)
                               select $"{Path.GetFileName(file)}: {text.Trim()}");
            }
        }

        Assert.Empty(wrong);
    }

    /// <summary>What the phone writes under the icon. The package id stays: a new one would be another app,
    /// installed beside the first with none of its data.</summary>
    [Fact]
    public void The_phone_app_is_called_Noro_and_keeps_its_package()
    {
        var project = CSharpSource.Files("Umbrella.Wallet.Android", "*.csproj");
        if (project.Count == 0) return;   // not run from a source checkout

        var csproj = XDocument.Load(project.Single());
        Assert.Equal("Noro", csproj.Descendants("ApplicationTitle").Single().Value);
        Assert.Equal("com.thefear.phobia", csproj.Descendants("ApplicationId").Single().Value);

        XNamespace android = "http://schemas.android.com/apk/res/android";
        var manifest = XDocument.Load(CSharpSource.Files("Umbrella.Wallet.Android", "AndroidManifest.xml").Single());
        Assert.Equal("Noro", manifest.Descendants("application").Single().Attribute(android + "label")!.Value);

        var activity = File.ReadAllText(CSharpSource.Files("Umbrella.Wallet.Android", "MainActivity.cs").Single());
        Assert.Contains("Label = \"Noro\"", activity);
    }

    [Fact]
    public void Files_the_wallet_offers_to_save_carry_its_name()
    {
        Assert.StartsWith("noro-history-", HistoryCsv.SuggestedFileName());
        Assert.StartsWith("noro-backup-", Umbrella.Wallet.Infrastructure.VaultBackup.SuggestedFileName());
    }

    /// <summary>The reader these tests stand on: it must not take a comment, a quoted quote or the code
    /// inside an interpolated string for text.</summary>
    [Fact]
    public void The_source_reader_tells_text_from_code()
    {
        const string source = """"
            // "not this"
            var a = "one \"two\""; /* "nor this" */
            var b = $"three {x["key"]} {{four}} {(y ? "five" : 'q')}";
            var c = @"six ""seven""";
            """";
        var parsed = CSharpSource.Parse(source);

        Assert.Equal(["one \"two\"", "three {} {four} {}", "key", "five", "six \"seven\""], parsed.Literals.Select(l => l.Text));
        Assert.Equal(source.Length, parsed.Code.Length);
        Assert.DoesNotContain("not this", parsed.Code);
        Assert.Contains("(y ?", parsed.Code);
        Assert.Equal(3, parsed.Literals[1].Line);
    }
}
