using System.Text;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// The string literals of a C# file, for tests that read the source: what is a sentence for a person and
/// what is code cannot be told apart by a line-by-line search, because comments and strings hold each
/// other's quotes and an interpolated string holds code of its own.
/// </summary>
internal static class CSharpSource
{
    /// <summary>A literal: where it stands, its text with each interpolation hole as "{}", and where the
    /// whole token starts and ends in the file.</summary>
    public sealed record Literal(int Start, int End, int Line, string Text);

    /// <param name="Code">The file with comments, and the text of strings, replaced by spaces. Every
    /// character keeps its place, so an index here is an index in the file.</param>
    public sealed record Parsed(string Code, IReadOnlyList<Literal> Literals);

    public static Parsed Parse(string source)
    {
        var code = new StringBuilder(source);
        var literals = new List<Literal>();
        Scan(source, 0, source.Length, code, literals);
        return new Parsed(code.ToString(), literals.OrderBy(l => l.Start).ToList());
    }

    /// <summary>The files of a source folder, from wherever the tests run in a checkout; empty outside one.</summary>
    public static IReadOnlyList<string> Files(string relativeFolder, string pattern)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var folder = Path.Combine(dir.FullName, "src", relativeFolder);
            if (!Directory.Exists(folder)) continue;
            return Directory.GetFiles(folder, pattern, SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                            && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                .OrderBy(f => f, StringComparer.Ordinal).ToList();
        }

        return [];
    }

    private static void Scan(string s, int from, int to, StringBuilder code, List<Literal> literals)
    {
        var i = from;
        while (i < to)
        {
            if (At(s, i, "//") || (s[i] == '#' && StartsLine(s, i)))
            {
                var end = s.IndexOf('\n', i);
                if (end < 0 || end > to) end = to;
                Blank(code, i, end);
                i = end;
            }
            else if (At(s, i, "/*"))
            {
                var end = Math.Min(to, s.IndexOf("*/", i, StringComparison.Ordinal) + 2);
                Blank(code, i, end);
                i = end;
            }
            else if (s[i] == '\'')
            {
                var end = i + 1;
                while (s[end] != '\'') end += s[end] == '\\' ? 2 : 1;
                Blank(code, i + 1, end);
                i = end + 1;
            }
            else if (IsString(s, i, out var dollars, out var verbatim, out var open))
            {
                i = ReadString(s, i, open, dollars, verbatim, code, literals);
            }
            else i++;
        }
    }

    /// <summary>Whether a string starts here: its $ and @ prefixes, and where its first quote is.</summary>
    private static bool IsString(string s, int i, out int dollars, out bool verbatim, out int open)
    {
        dollars = 0;
        verbatim = false;
        open = i;
        while (open < s.Length && s[open] is '$' or '@')
        {
            if (s[open] == '$') dollars++; else verbatim = true;
            open++;
        }

        return open < s.Length && s[open] == '"';
    }

    private static int ReadString(string s, int start, int open, int dollars, bool verbatim, StringBuilder code, List<Literal> literals)
    {
        var quotes = 0;
        while (open + quotes < s.Length && s[open + quotes] == '"') quotes++;
        var raw = quotes >= 3;
        var closing = new string('"', raw ? quotes : 1);
        var text = new StringBuilder();
        var j = open + closing.Length;
        var blankFrom = j;
        while (!At(s, j, closing))
        {
            if (verbatim && At(s, j, "\"\"")) { text.Append('"'); j += 2; continue; }
            if (!raw && !verbatim && s[j] == '\\') { text.Append(s[j + 1] == 'n' ? '\n' : s[j + 1]); j += 2; continue; }
            if (dollars > 0 && s[j] == '{')
            {
                var need = raw ? dollars : 1;
                var run = 0;
                while (s[j + run] == '{') run++;
                if (!raw && run >= 2) { text.Append('{'); j += 2; continue; }
                if (run >= need)
                {
                    var hole = j + need;
                    var end = HoleEnd(s, hole);
                    text.Append("{}");
                    Blank(code, blankFrom, hole);
                    Scan(s, hole, end, code, literals);
                    blankFrom = end;
                    j = end + need;
                    continue;
                }
            }

            if (dollars > 0 && !raw && At(s, j, "}}")) { text.Append('}'); j += 2; continue; }
            text.Append(s[j]);
            j++;
        }

        Blank(code, blankFrom, j);
        var finish = j + closing.Length;
        literals.Add(new Literal(start, finish, s.AsSpan(0, start).Count('\n') + 1, text.ToString()));
        return finish;
    }

    private static int HoleEnd(string s, int i)
    {
        for (var depth = 0; ; i++)
        {
            if (IsString(s, i, out var dollars, out var verbatim, out var open))
            {
                i = ReadString(s, i, open, dollars, verbatim, new StringBuilder(s), []) - 1;
                continue;
            }

            if (s[i] == '\'') { i++; while (s[i] != '\'') i += s[i] == '\\' ? 2 : 1; continue; }
            if (s[i] is '{' or '(' or '[') depth++;
            else if (s[i] is ')' or ']') depth--;
            else if (s[i] == '}' && depth-- == 0) return i;
        }
    }

    private static bool At(string s, int i, string what) =>
        i + what.Length <= s.Length && string.CompareOrdinal(s, i, what, 0, what.Length) == 0;

    private static bool StartsLine(string s, int i)
    {
        while (--i >= 0 && s[i] != '\n') if (!char.IsWhiteSpace(s[i])) return false;
        return true;
    }

    private static void Blank(StringBuilder code, int from, int to)
    {
        for (var k = from; k < to; k++) if (code[k] != '\n') code[k] = ' ';
    }
}
