// BibTeX and BibLaTeX references (.bib), as LaTeX users, Zotero, Mendeley, JabRef and publishers' sites write them → rows
// of the table RIS files become, with the citation key in front. Hand-made files are common, so a missing comma or brace
// costs at most the entry it is in. Fields without a column (file paths, time stamps, eprint numbers) are left out.

using System.Text;
using System.Text.RegularExpressions;

namespace Filee.Engines.Data;

/// <summary>Reads BibTeX references into the rows of a table, one per reference.</summary>
internal static partial class BibReferences
{
    internal static readonly string[] Columns = ["Key", .. RisReferences.Columns];

    /// <summary>More text than this doesn't come from abbreviations people use; stops a small file from growing without end.</summary>
    private const int MaxExpandedText = 32 * 1024 * 1024;

    internal static readonly string[] Months =
        ["january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december"];

    /// <summary>What a paper has in common with its book, alternatives together. A link or an abstract there is about the whole book.</summary>
    private static readonly string[][] Shared =
        [["author"], ["editor"], ["journal", "journaltitle"], ["publisher"], ["organization"], ["address", "location"],
         ["volume"], ["number", "issue"], ["year", "date"], ["month"], ["day"], ["isbn"], ["issn"], ["language", "langid"]];

    /// <summary>One entry: its type, its citation key and its fields, still in LaTeX.</summary>
    internal sealed record Reference(string Type, string Key)
    {
        public Dictionary<string, string> Fields { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The first of <paramref name="names"/> the entry has, or an empty string.</summary>
        public string First(params ReadOnlySpan<string> names)
        {
            foreach (var name in names)
                if (Fields.TryGetValue(name, out var value))
                    return value;
            return "";
        }

        /// <summary>Every different value of <paramref name="names"/> as text, joined like the other tables of this engine.</summary>
        public string All(params string[] names) =>
            string.Join("; ", names.Select(name => LatexText.ToPlain(First(name))).Where(v => v.Length > 0).Distinct());
    }

    /// <summary>The references of a .bib file; empty when it has none.</summary>
    /// <exception cref="InvalidDataException">The file's abbreviations expand to more text than a reference list holds.</exception>
    public static List<Reference> Read(string text)
    {
        var references = new Parser(text.ReplaceLineEndings("\n")).Read();
        Inherit(references);
        return references;
    }

    /// <summary>The table: <see cref="Columns"/>, then one row per reference.</summary>
    public static IEnumerable<string[]> ToRows(IEnumerable<Reference> references) => references.Select(Row).Prepend(Columns);

    /// <summary>A paper that names its proceedings or book in <c>crossref</c> takes what it lacks from there.</summary>
    private static void Inherit(List<Reference> references)
    {
        var byKey = new Dictionary<string, Reference>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in references)
            byKey.TryAdd(reference.Key, reference);
        foreach (var child in references)
        {
            if (!byKey.TryGetValue(child.First("crossref").Trim(), out var parent) || parent == child || parent.Key.Length == 0)
                continue;
            if (parent.First("booktitle", "title") is { Length: > 0 } book)
                child.Fields.TryAdd("booktitle", book);
            foreach (var name in Shared.Where(names => child.First(names).Length == 0).SelectMany(names => names))
                if (parent.Fields.TryGetValue(name, out var value))
                    child.Fields.TryAdd(name, value);
        }
    }

    private static string[] Row(Reference r)
    {
        var (title, publication) = Titles(r);
        return
        [
            r.Key, r.Type, title, string.Join("; ", Names(r.First("author"))), string.Join("; ", Names(r.First("editor"))), Year(r), Date(r),
            publication, r.All("volume"), LatexText.ToPlain(r.First("number", "issue")),
            Pages(r.First("pages")), LatexText.ToPlain(r.First("publisher", "institution", "school", "organization")),
            LatexText.ToPlain(r.First("address", "location")), LatexText.ToLink(r.First("doi")), r.All("issn", "isbn"), Url(r),
            LatexText.ToPlain(r.First("language", "langid")), LatexText.ToPlain(r.First("keywords", "keyword")), r.All("abstract"),
            r.All("note", "annote", "annotation"),
        ];
    }

    /// <summary>The title with its subtitle, and the journal or book it is in.</summary>
    internal static (string Title, string Publication) Titles(Reference r)
    {
        var title = r.First("title", "booktitle");
        var fullTitle = r.First("subtitle") is { Length: > 0 } subtitle ? $"{title}: {subtitle}" : title;
        var book = r.First("booktitle");
        var publication = r.First("journal", "journaltitle") is { Length: > 0 } journal ? journal : book == title ? "" : book;
        return (LatexText.ToPlain(fullTitle), LatexText.ToPlain(publication));
    }

    /// <summary>The link of the url field, or the first one written into another field.</summary>
    internal static string Url(Reference r)
    {
        if (r.First("url") is { Length: > 0 } url)
            return LatexText.ToLink(url);
        foreach (var name in (string[])["howpublished", "note"])
            if (Link().Match(r.First(name)) is { Success: true } match)
                return LatexText.ToLink(match.Groups["link"].Value);
        return "";
    }

    internal static string Year(Reference r)
    {
        var year = LatexText.ToPlain(r.First("year", "date"));
        return r.First("year").Length == 0 && IsoYear().IsMatch(year) ? year[..4] : year;
    }

    /// <summary>The date as far as it says more than the year: ISO 8601 for a month or a day, else as it is written.</summary>
    internal static string Date(Reference r)
    {
        var date = LatexText.ToPlain(r.First("date"));
        if (date.Length > 0)
            return date.Length > 4 ? TimeOfDay().Replace(date, "") : "";
        var month = LatexText.ToPlain(r.First("month")).Trim('#', ' ');
        var year = LatexText.ToPlain(r.First("year"));
        if (MonthAndDay().Match(month) is not { Success: true } match || !(year.Length == 4 && year.All(char.IsAsciiDigit)))
            return month;
        var name = match.Groups["month"].Value;
        var number = int.TryParse(name, out var given) ? given
            : 1 + Array.FindIndex(Months, m => m.StartsWith(name, StringComparison.OrdinalIgnoreCase));
        if (number is < 1 or > 12)
            return month;
        var day = match.Groups["day"].Success ? match.Groups["day"].Value : LatexText.ToPlain(r.First("day"));
        return int.TryParse(day, out var d) && d is >= 1 and <= 31 ? $"{year}-{number:00}-{d:00}" : $"{year}-{number:00}";
    }

    internal static string Pages(string latex)
    {
        var pages = LatexText.ToPlain(latex);
        return pages.Contains('–') ? SpacedDash().Replace(pages, "–") : RisReferences.Pages(pages, "");
    }

    /// <summary>
    /// The names, last name first, as RIS files have them. BibTeX writes "First von Last", "von Last, First" or
    /// "von Last, Jr, First" with "and" in between; what stands in braces is one word, such as an organization.
    /// </summary>
    internal static IEnumerable<string> Names(string latex) => Split(latex, NameSeparator()).Select(Name).Where(n => n.Length > 0);

    private static string Name(string latex)
    {
        if (latex.Equals("others", StringComparison.OrdinalIgnoreCase))
            return "et al.";
        var parts = Split(latex, Comma());
        if (Part("family") is { Length: > 0 } family) // BibLaTeX: family=Gogh, given=Vincent, prefix=van
            parts = [$"{Part("prefix")} {family}", Part("given"), Part("suffix")];
        else if (parts.Count > 2)
            parts = [parts[0], string.Join(' ', parts.Skip(2)), parts[1]];
        else if (parts.Count == 1 && Split(latex, Space()) is { Count: > 1 } words)
        {
            var last = words.FindIndex(0, words.Count - 1, StartsLowercase);
            last = last < 0 ? words.Count - 1 : last;
            parts = [string.Join(' ', words.Skip(last)), string.Join(' ', words.Take(last))];
        }
        return string.Join(", ", parts.Select(LatexText.ToPlain).Where(p => p.Length > 0));

        string Part(string name) => parts.Find(p => p.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..] ?? "";
    }

    /// <summary>A lowercase word starts the last name ("van", "de la"). Braces around it say that it doesn't.</summary>
    private static bool StartsLowercase(string word) =>
        !(word.StartsWith('{') && !word.StartsWith("{\\", StringComparison.Ordinal))
        && LatexText.ToPlain(word) is { Length: > 0 } plain && char.IsLower(plain.FirstOrDefault(char.IsLetter));

    /// <summary>Splits at every match of <paramref name="separator"/> that isn't in braces.</summary>
    internal static List<string> Split(string latex, Regex separator)
    {
        List<string> parts = [];
        int start = 0, depth = 0, counted = 0;
        foreach (Match match in separator.Matches(latex))
        {
            for (; counted < match.Index; counted++)
                depth += latex[counted] switch { '{' => 1, '}' => -1, _ => 0 };
            if (depth > 0)
                continue;
            parts.Add(latex[start..match.Index].Trim());
            start = match.Index + match.Length;
        }
        parts.Add(latex[start..].Trim());
        return parts;
    }

    [GeneratedRegex(@"\s+and(?=\s)", RegexOptions.IgnoreCase)]
    private static partial Regex NameSeparator();

    [GeneratedRegex(",")]
    private static partial Regex Comma();

    [GeneratedRegex(@"[\s~]+")]
    private static partial Regex Space();

    [GeneratedRegex(@"\\(?:url|href)\s*\{(?<link>(?:[^{}]|\{[^{}]*\})*)\}|(?<link>https?://(?:[^\s{}]|\{[^{}]*\})+(?<![.,;|]))", RegexOptions.IgnoreCase)]
    private static partial Regex Link();

    [GeneratedRegex(@"^\d{4}(?!\d)")]
    private static partial Regex IsoYear();

    [GeneratedRegex(@"(?<=^\d{4}-\d\d-\d\d)T.*$")]
    private static partial Regex TimeOfDay();

    [GeneratedRegex(@"^(?:(?<day>\d{1,2})\.? )?(?<month>[A-Za-z]{3,}|\d{1,2})\.?(?: (?<day>\d{1,2}))?$")]
    private static partial Regex MonthAndDay();

    [GeneratedRegex(@"\s*–\s*")]
    private static partial Regex SpacedDash();

    private sealed partial class Parser(string text)
    {
        private readonly Dictionary<string, string> _abbreviations = Months.ToDictionary(
            m => m[..3], m => char.ToUpperInvariant(m[0]) + m[1..3], StringComparer.OrdinalIgnoreCase);

        private int _position;
        private long _expanded;
        private bool _openComment;

        public List<Reference> Read()
        {
            List<Reference> references = [];
            while (_position < text.Length)
            {
                var c = text[_position++];
                if (c == '%')
                    SkipLine();
                else if (c == '@' && EntryStart().Match(text, _position) is { Success: true } start)
                {
                    _position += start.Length;
                    var type = start.Groups["type"].Value.ToLowerInvariant();
                    var close = start.Groups["open"].Value == "{" ? '}' : ')';
                    if (type == "comment")
                        SkipComment(close);
                    else if (type == "preamble")
                        ReadValue();
                    else if (type == "string")
                        foreach (var (name, value) in ReadFields(close))
                            _abbreviations[name] = value;
                    else
                    {
                        var reference = new Reference(type, ReadKey(close));
                        foreach (var (name, value) in ReadFields(close))
                            if (!string.IsNullOrWhiteSpace(value))
                                reference.Fields.TryAdd(name, value);
                        references.Add(reference);
                    }
                }
            }
            return references;
        }

        private void SkipLine()
        {
            var end = text.IndexOf('\n', _position);
            _position = end < 0 ? text.Length : end + 1;
        }

        /// <summary>JabRef keeps its settings in comments, others whole entries; one without an end hides nothing.</summary>
        private void SkipComment(char close)
        {
            if (_openComment)
                return;
            var open = close == '}' ? '{' : '(';
            var depth = 1;
            for (var i = _position; i < text.Length; i++)
            {
                if (text[i] == open)
                    depth++;
                else if (text[i] == close && --depth == 0)
                {
                    _position = i + 1;
                    return;
                }
            }
            _openComment = true;
        }

        private void SkipSpace()
        {
            while (_position < text.Length)
            {
                if (text[_position] == '%')
                    SkipLine();
                else if (char.IsWhiteSpace(text[_position]))
                    _position++;
                else
                    break;
            }
        }

        private string ReadKey(char close)
        {
            SkipSpace();
            var end = _position;
            while (end < text.Length && text[end] is not (',' or '=' or '{' or '}' or '\n') && text[end] != close)
                end++;
            if (end < text.Length && text[end] is '=' or '{')
                return "";
            var key = text[_position..end].Trim();
            _position = end;
            return key;
        }

        private IEnumerable<(string Name, string Value)> ReadFields(char close)
        {
            while (true)
            {
                SkipSpace();
                if (_position >= text.Length || (text[_position] == '@' && EntryStart().IsMatch(text, _position + 1)))
                    yield break;
                var start = _position;
                while (_position < text.Length && !char.IsWhiteSpace(text[_position]) && text[_position] is not ('=' or ',' or '{' or '}' or '(' or ')' or '"' or '#' or '%' or '@'))
                    _position++;
                var name = text[start.._position];
                SkipSpace();
                if (name.Length > 0 && _position < text.Length && text[_position] == '=')
                {
                    _position++;
                    yield return (name, ReadValue());
                }
                else if (name.Length == 0 && text[_position++] == close)
                    yield break;
            }
        }

        /// <summary>A value: text in braces or quotes, numbers and abbreviations, joined with <c>#</c>.</summary>
        private string ReadValue()
        {
            var value = new StringBuilder();
            do
            {
                SkipSpace();
                if (_position >= text.Length)
                    break;
                if (text[_position] is '{' or '"')
                    value.Append(ReadDelimited());
                else
                    value.Append(Expand(ReadWord()));
                SkipSpace();
            }
            while (_position < text.Length && text[_position] == '#' && ++_position > 0);
            return value.ToString();
        }

        /// <summary>
        /// The text up to the closing brace or quote. Where that is missing it ends before the next entry, which starts a
        /// line, so the rest of the file isn't taken for one value.
        /// </summary>
        private string ReadDelimited()
        {
            var quoted = text[_position] == '"';
            var start = ++_position;
            var depth = 0;
            for (; _position < text.Length; _position++)
            {
                var c = text[_position];
                if (depth <= 0 && c == (quoted ? '"' : '}'))
                    return text[start.._position++];
                if (c == '{')
                    depth++;
                else if (c == '}')
                    depth--;
                else if (c == '\n' && NextEntry().IsMatch(text, _position + 1))
                    break;
            }
            return text[start.._position];
        }

        private string ReadWord()
        {
            var start = _position;
            while (_position < text.Length && !char.IsWhiteSpace(text[_position]) && text[_position] is not (',' or '#' or '{' or '}' or '(' or ')' or '"' or '='))
                _position++;
            return text[start.._position];
        }

        private string Expand(string word)
        {
            var value = _abbreviations.GetValueOrDefault(word, word);
            if ((_expanded += value.Length) > MaxExpandedText)
                throw new InvalidDataException("The abbreviations (@string) of this .bib file expand to more text than a reference list holds.");
            return value;
        }

        [GeneratedRegex(@"\G\s*(?<type>[A-Za-z]+)\s*(?<open>[{(])")]
        private static partial Regex EntryStart();

        [GeneratedRegex(@"\G[ \t]*@[ \t]*[A-Za-z]+[ \t]*[{(][^\s,={}()]*[ \t]*[,=]")]
        private static partial Regex NextEntry();
    }
}
