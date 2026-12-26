// RIS reference lists (.ris), as Zotero, EndNote, Mendeley and most journal sites export them → rows of a CSV table.
// A reference runs from its TY line to ER; every line is a two-character tag, two spaces, a hyphen and the value.
// Programs disagree about which tag holds what (TI or T1, PY or Y1, T2 or JO), so each column takes the first tag
// that has a value. Tags without a column (accession numbers, attachments, custom fields) are left out.

using System.Text.RegularExpressions;

namespace Filee.Engines.Data;

/// <summary>Reads RIS references into the rows of a table, one per reference.</summary>
internal static partial class RisReferences
{
    internal static readonly string[] Columns =
        ["Type", "Title", "Authors", "Editors", "Year", "Date", "Publication", "Volume", "Issue", "Pages",
         "Publisher", "Place", "DOI", "ISSN / ISBN", "URL", "Language", "Keywords", "Abstract", "Notes"];

    /// <summary>One reference: the values of each tag, in the order of the file.</summary>
    internal sealed class Reference
    {
        private readonly Dictionary<string, List<string>> _values = new(StringComparer.Ordinal);

        internal List<string> ValuesOf(string tag)
        {
            if (!_values.TryGetValue(tag, out var values))
                _values[tag] = values = [];
            return values;
        }

        /// <summary>The first value of the first of <paramref name="tags"/> that has one, or an empty string.</summary>
        public string First(params ReadOnlySpan<string> tags)
        {
            foreach (var tag in tags)
                if (_values.TryGetValue(tag, out var values) && values.Find(v => v.Length > 0) is { } value)
                    return value;
            return "";
        }

        /// <summary>Every different value of all <paramref name="tags"/>, joined like the other tables of this engine.</summary>
        public string All(params string[] tags) =>
            string.Join("; ", tags.SelectMany(tag => _values.GetValueOrDefault(tag, [])).Where(v => v.Length > 0).Distinct());
    }

    /// <summary>The references of a RIS file; empty when it has none.</summary>
    public static List<Reference> Read(string text)
    {
        var references = new List<Reference>();
        Reference? current = null;
        List<string>? last = null;
        var more = new List<string>(); // the lines after the last tag's, joined once: a file can have very many
        foreach (var raw in text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n'))
        {
            var match = TagLine().Match(raw);
            if (!match.Success)
            {
                // A long abstract or note may go on over several lines without a tag.
                if (last is not null && raw.Trim() is { Length: > 0 } line)
                    more.Add(line);
                continue;
            }
            Join();
            var tag = match.Groups["tag"].Value;
            if (tag == "TY")
                references.Add(current = new Reference()); // also ends a reference whose ER line is missing
            else if (tag == "ER")
                current = null;
            last = current?.ValuesOf(tag);
            last?.Add(match.Groups["value"].Value.Trim());
        }
        Join();
        return references;

        void Join()
        {
            if (more.Count > 0 && last is not null)
                last[^1] = string.Join(' ', last[^1].Length == 0 ? more : more.Prepend(last[^1]));
            more.Clear();
        }
    }

    /// <summary>The table: <see cref="Columns"/>, then one row per reference.</summary>
    public static IEnumerable<string[]> ToRows(IEnumerable<Reference> references) => references.Select(Row).Prepend(Columns);

    private static string[] Row(Reference r)
    {
        var title = r.First("TI", "T1", "CT");
        var publication = r.First("JF", "T2", "JO", "BT", "JA", "J2");
        // BT is the book a chapter is in, but the title itself when the reference is the whole book.
        if (title.Length == 0 && (title = r.First("BT")) == publication)
            publication = "";
        return
        [
            r.First("TY"), title, r.All("AU", "A1"), r.All("A2", "ED"), Year(r.First("PY", "Y1", "DA")),
            Date(r), publication, r.First("VL"), r.First("IS"), Pages(r.First("SP"), r.First("EP")),
            r.First("PB"), r.First("CY", "PP"), r.First("DO"), r.All("SN"), r.All("UR"), r.First("LA"),
            r.All("KW"), r.First("AB", "N2"), r.All("N1"),
        ];
    }

    private static string Year(string date) => date.Split('/', '-')[0].Trim();

    /// <summary>The first date that says more than the year. RIS writes YYYY/MM/DD/other, with parts left empty.</summary>
    private static string Date(Reference r)
    {
        foreach (var tag in (string[])["DA", "PY", "Y1"])
        {
            var match = RisDate().Match(r.First(tag));
            if (!match.Success)
                continue;
            var month = $"{match.Groups["y"].Value}-{match.Groups["m"].Value.PadLeft(2, '0')}";
            return match.Groups["d"].Success ? $"{month}-{match.Groups["d"].Value.PadLeft(2, '0')}" : month;
        }
        return "";
    }

    /// <summary>An en dash between the pages: spreadsheets read "3-12" with a hyphen as a date.</summary>
    internal static string Pages(string first, string last) =>
        first.Length == 0 ? last
        : PageRange().Match(first) is { Success: true } range ? $"{range.Groups[1].Value}–{range.Groups[2].Value}"
        : last.Length == 0 || last == first ? first
        : $"{first}–{last}";

    // The space after the hyphen is often trimmed when there is no value ("ER  -").
    [GeneratedRegex(@"^(?<tag>[A-Z][A-Z0-9])  -(?:\s(?<value>.*))?$")]
    private static partial Regex TagLine();

    [GeneratedRegex(@"^(?<y>\d{4})[/-](?<m>\d{1,2})(?:[/-](?<d>\d{1,2}))?(?!\d)")]
    private static partial Regex RisDate();

    [GeneratedRegex(@"^(\w+)\s*-+\s*(\w+)$")]
    private static partial Regex PageRange();
}
