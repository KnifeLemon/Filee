// The LaTeX people write in BibTeX fields → plain text: accents, special characters, quotes and dashes, and formatting
// commands without their formatting. Formulas and commands it doesn't know stay as they are written. The other way only
// what LaTeX would take for a command is escaped; accents stay UTF-8.

using System.Text;
using System.Text.RegularExpressions;

namespace Filee.Engines.Data;

internal static partial class LatexText
{
    private static readonly Dictionary<string, char> Accents = new (string Command, char Text)[]
    {
        ("`", '\u0300'), ("'", '\u0301'), ("^", '\u0302'), ("~", '\u0303'), ("=", '\u0304'), ("u", '\u0306'),
        (".", '\u0307'), ("\"", '\u0308'), ("r", '\u030A'), ("H", '\u030B'), ("v", '\u030C'), ("d", '\u0323'),
        ("c", '\u0327'), ("k", '\u0328'), ("b", '\u0331'), ("textcommabelow", '\u0326')
    }.ToDictionary(s => s.Command, s => s.Text, StringComparer.Ordinal);

    private static readonly Dictionary<string, string> Symbols = new (string Command, string Text)[]
    {
        ("ss", "ß"), ("o", "ø"), ("O", "Ø"), ("l", "ł"), ("L", "Ł"), ("aa", "å"), ("AA", "Å"), ("ae", "æ"), ("AE", "Æ"),
        ("oe", "œ"), ("OE", "Œ"), ("i", "ı"), ("j", "ȷ"), ("dh", "ð"), ("DH", "Ð"), ("dj", "đ"), ("DJ", "Đ"), ("th", "þ"),
        ("TH", "Þ"), ("S", "§"), ("P", "¶"), ("copyright", "©"), ("pounds", "£"), ("dots", "…"), ("ldots", "…"),
        ("textellipsis", "…"), ("textendash", "–"), ("textemdash", "—"), ("textquoteleft", "‘"), ("textquoteright", "’"),
        ("textquotedblleft", "“"), ("textquotedblright", "”"), ("textquotesingle", "'"), ("textquotedbl", "\""),
        ("textbackslash", "\\"), ("textbraceleft", "{"), ("textbraceright", "}"),
        ("textasciitilde", "~"), ("textasciicircum", "^"), ("textless", "<"),
        ("textgreater", ">"), ("textbar", "|"), ("textunderscore", "_"), ("textdollar", "$"), ("textregistered", "®"),
        ("textcopyright", "©"), ("texttrademark", "™"), ("textdegree", "°"), ("textsection", "§"),
        ("textperiodcentered", "·"), ("textbullet", "•"), ("texteuro", "€"), ("texttimes", "×"), ("textmu", "µ"),
        ("LaTeX", "LaTeX"), ("TeX", "TeX"), ("BibTeX", "BibTeX"), ("quad", " "), ("qquad", " "), ("newline", " "),
        ("space", " "), ("cprime", "ʹ")
    }.ToDictionary(s => s.Command, s => s.Text, StringComparer.Ordinal);

    private static readonly HashSet<string> Formatting = new(StringComparer.Ordinal)
    {
        "emph", "textbf", "textit", "textsl", "textsc", "texttt", "textsf", "textrm", "textup", "textmd", "textnormal",
        "textsuperscript", "textsubscript", "underline", "uppercase", "lowercase", "mbox", "hbox", "em", "bf", "it", "sl",
        "sc", "tt", "sf", "rm", "bfseries", "itshape", "scshape", "ttfamily", "normalfont", "newblock", "relax", "protect",
        "ce", "ensuremath", "fi",
    };

    /// <summary>Limits the search for <c>\else</c>.</summary>
    private const int MaxFormula = 200;

    /// <summary>The text a reader of <paramref name="latex"/> would see, on one line.</summary>
    public static string ToPlain(string latex)
    {
        if (latex.Length == 0)
            return "";
        var sb = new StringBuilder(latex.Length);
        Stack<string> braces = []; // what each open brace is closed with
        for (var i = 0; i < latex.Length;)
        {
            var c = latex[i];
            switch (c)
            {
                case '\\':
                    i = Command(latex, i + 1, sb, braces);
                    break;
                case '{':
                    braces.Push("");
                    i++;
                    break;
                case '}':
                    if (braces.TryPop(out var closing))
                        sb.Append(closing);
                    i++;
                    break;
                case '$' when ClosingDollar(latex, i + 1) is > 0 and var end:
                    // Google Scholar writes {USENIX} as $\{$USENIX$\}$.
                    if (end - i == 3 && latex[i + 1] == '\\')
                        sb.Append(latex[i + 2]);
                    else
                        sb.Append(latex, i, end + 1 - i);
                    i = end + 1;
                    break;
                case '~':
                    sb.Append(' ');
                    i++;
                    break;
                case '-' or '`' or '\'':
                    var run = i + 1;
                    while (run < latex.Length && latex[run] == c)
                        run++;
                    sb.Append((c, run - i) switch
                    {
                        ('-', 2) => "–",
                        ('-', 3) => "—",
                        ('`', 2) => "“",
                        ('\'', 2) => "”",
                        _ => latex[i..run],
                    });
                    i = run;
                    break;
                default:
                    sb.Append(c);
                    i++;
                    break;
            }
        }
        return Spaces().Replace(sb.ToString(), " ").Trim();
    }

    /// <summary>
    /// <paramref name="plain"/> as LaTeX. A brace is written by its name, since BibTeX counts <c>\{</c> as one that has to
    /// be closed.
    /// </summary>
    public static string FromPlain(string plain) => SpecialCharacter().Replace(plain, match => match.Value switch
    {
        "\\" => @"{\textbackslash}",
        "{" => @"{\textbraceleft}",
        "}" => @"{\textbraceright}",
        "~" => @"{\textasciitilde}",
        "^" => @"{\textasciicircum}",
        "<" => @"{\textless}",
        ">" => @"{\textgreater}",
        "|" => @"{\textbar}",
        var character => "\\" + character,
    });

    /// <summary>
    /// A title as LaTeX, with braces around the words that have a capital letter, such as <c>{DNA}</c>: many styles write
    /// a title in lowercase, but for its first letter.
    /// </summary>
    public static string FromTitle(string plain)
    {
        var start = 1;
        return Word().Replace(FromPlain(plain), match =>
        {
            var protect = match.Value.Skip(start).Any(char.IsUpper);
            start = 0;
            return protect ? $"{{{match.Value}}}" : match.Value;
        });
    }

    /// <summary>A link as it is typed into a browser: in one, <c>~</c> and <c>--</c> are ordinary characters.</summary>
    public static string ToLink(string latex) =>
        Spaces().Replace(EscapedCharacter().Replace(
            latex.Replace("\\url", "", StringComparison.OrdinalIgnoreCase).Replace("\\textasciitilde", "~").Replace("\\~", "~")
                .Replace("\\textless", "<").Replace("\\textgreater", ">").Replace("$<$", "<").Replace("$>$", ">")
                .Replace("$\\sim$", "~"),
            "$1").Replace("{", "").Replace("}", ""), " ").Trim();

    /// <summary>Writes what the command at <paramref name="i"/> (after its backslash) stands for and returns where the text goes on.</summary>
    private static int Command(string latex, int i, StringBuilder sb, Stack<string> braces)
    {
        if (i >= latex.Length)
            return i;
        var end = NameEnd(latex, i);
        var name = latex[i..end];
        var isWord = char.IsAsciiLetter(name[0]);
        if (name == "a" && end < latex.Length && latex[end] is '\'' or '`' or '=')
            name = latex[end..++end]; // \a'e is another way to write \'e

        if (Accents.TryGetValue(name, out var accent))
            return Accented(latex, end, name, accent, sb, braces);
        if (!isWord)
        {
            sb.Append(name switch
            {
                "&" or "%" or "$" or "#" or "_" or "{" or "}" => name,
                "-" or "/" or "!" or "@" => "",
                "\\" or "," or ";" or ":" => " ",
                _ => string.IsNullOrWhiteSpace(name) ? " " : "\\" + name,
            });
            return end;
        }
        if (name is "url" or "URL" or "href" && Argument().Match(latex, end) is { Success: true } link)
        {
            if (name != "href")
                sb.Append(ToLink(link.Groups[1].Value));
            return end + link.Length;
        }
        if (name == "ifmmode" && latex.IndexOf("\\else", end, Math.Min(MaxFormula, latex.Length - end), StringComparison.Ordinal) is >= 0 and var text)
            end = text + "\\else".Length; // the APS journals write letters twice, for formulas and for text
        else if (name == "enquote" && end < latex.Length && latex[end] == '{')
        {
            braces.Push("”");
            sb.Append('“');
            return end + 1;
        }
        else if (Symbols.TryGetValue(name, out var symbol))
            sb.Append(symbol);
        else if (!Formatting.Contains(name))
        {
            sb.Append('\\').Append(name);
            if (end < latex.Length && latex[end] == '{')
            {
                braces.Push("}");
                sb.Append('{');
                end++;
            }
            return end;
        }
        while (end < latex.Length && latex[end] is ' ' or '\t')
            end++;
        return end;
    }

    /// <summary>The letter after an accent, with it. It may stand in braces, have a second accent and be a dotless i or j.</summary>
    private static int Accented(string latex, int i, string name, char accent, StringBuilder sb, Stack<string> braces)
    {
        var accents = $"{accent}";
        var open = 0;
        for (; i < latex.Length; i++)
        {
            if (latex[i] == '{')
                open++;
            else if (accents.Length == 1 && latex[i] == '\\' && NameEnd(latex, i + 1) is var end && Accents.TryGetValue(latex[(i + 1)..end], out var inner))
                (accents, i) = ($"{inner}{accent}", end - 1);
            else if (!char.IsWhiteSpace(latex[i]))
                break;
        }
        if (i + 1 < latex.Length && latex[i] == '\\' && latex[i + 1] is 'i' or 'j' && (i + 2 == latex.Length || !char.IsAsciiLetter(latex[i + 2])))
            i++;
        if (i < latex.Length && char.IsLetter(latex[i]))
            sb.Append($"{latex[i++]}{accents}".Normalize(NormalizationForm.FormC));
        else if (name is "~" or "^")
            sb.Append(name);
        for (; open > 0 && i < latex.Length && latex[i] == '}'; open--)
            i++;
        for (; open > 0; open--)
            braces.Push("");
        return i;
    }

    private static int NameEnd(string latex, int i)
    {
        var end = i;
        while (end < latex.Length && char.IsAsciiLetter(latex[end]))
            end++;
        return end > i ? end : Math.Min(i + 1, latex.Length);
    }

    private static int ClosingDollar(string latex, int i)
    {
        for (; i < latex.Length; i++)
        {
            if (latex[i] == '\\')
                i++;
            else if (latex[i] == '$')
                return i;
        }
        return -1;
    }

    [GeneratedRegex(@"\G *\{((?:[^{}]|\{[^{}]*\})*)\}")]
    private static partial Regex Argument();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[\\{}~^<>|&%$#_]")]
    private static partial Regex SpecialCharacter();

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}]+(?:['’.\-‐‑/]+[\p{L}\p{M}\p{N}]+)*")]
    private static partial Regex Word();

    [GeneratedRegex(@"\\([^A-Za-z\s])")]
    private static partial Regex EscapedCharacter();
}
