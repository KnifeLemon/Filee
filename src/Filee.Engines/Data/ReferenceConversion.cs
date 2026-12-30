// RIS ↔ BibTeX reference lists, read by RisReferences and BibReferences. Types and fields go where Zotero and JabRef look
// for them; docs/ENGINES.md has the tables and what is left out. A .bib file gets BibTeX's own field names, which BibLaTeX
// understands too.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Filee.Engines.Data;

/// <summary>Writes RIS references as BibTeX and BibTeX references as RIS.</summary>
internal static partial class ReferenceConversion
{
    private const string PhdThesis = "PhD thesis", MastersThesis = "Master's thesis";

    /// <summary>
    /// The .bib types written as each RIS type, and the RIS types that are only read. All of them become the first .bib
    /// type; types that aren't here are <c>GEN</c> and <c>misc</c>.
    /// </summary>
    private static readonly (string Ris, string[] Bib, string[] AlsoRead)[] Types =
    [
        ("JOUR", ["article"], ["EJOUR", "MGZN", "NEWS", "INPR", "ABST"]),
        ("BOOK", ["book", "manual", "collection", "reference"], ["EBOOK", "EDBOOK", "CLSWK", "SER"]),
        ("CHAP", ["incollection", "inbook", "inreference"], ["ECHAP", "ENCYC", "DICT"]),
        ("CONF", ["inproceedings", "conference", "proceedings"], ["CPAPER"]),
        ("THES", ["phdthesis", "mastersthesis", "thesis"], []),
        ("RPRT", ["techreport", "report"], ["GOVDOC", "STAND"]),
        ("PAMP", ["booklet"], []),
        ("UNPB", ["unpublished"], ["UNPD", "MANSCPT"]),
        ("ELEC", ["online", "electronic", "www"], ["WEB", "BLOG"]),
        ("PAT", ["patent"], []),
        ("COMP", ["software"], []),
    ];

    private static readonly Dictionary<string, string> BibTypes = Types
        .SelectMany(t => t.AlsoRead.Prepend(t.Ris), (t, ris) => (ris, t.Bib[0])).ToDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>Data sets go one way only: Zotero skips .bib entries of a type it doesn't know, and <c>dataset</c> is one.</summary>
    private static readonly Dictionary<string, string> RisTypes = Types
        .SelectMany(t => t.Bib, (t, bib) => (bib, t.Ris)).Append(("dataset", "DATA")).ToDictionary(StringComparer.Ordinal);

    /// <summary>The text of a .bib file with <paramref name="references"/>.</summary>
    public static string ToBib(IReadOnlyList<RisReferences.Reference> references)
    {
        var text = new StringBuilder();
        foreach (var (reference, key) in references.Zip(Keys(references)))
        {
            var type = BibType(reference);
            if (text.Length > 0)
                text.Append('\n');
            text.Append('@').Append(type).Append('{').Append(key).Append(",\n");
            foreach (var (name, value) in Fields(reference, type))
            {
                if (value.Length > 0)
                    text.Append("  ").Append(name).Append(" = ").Append(name == "month" ? value : $"{{{value}}}").Append(",\n");
            }
            text.Append("}\n");
        }
        return text.ToString();
    }

    /// <summary>The text of a RIS file with <paramref name="references"/>.</summary>
    public static string ToRis(IReadOnlyList<BibReferences.Reference> references)
    {
        var text = new StringBuilder();
        foreach (var reference in references)
        {
            foreach (var (tag, value) in Tags(reference))
            {
                if (value.Length > 0)
                    text.Append(tag).Append("  - ").Append(value).Append("\r\n");
            }
            text.Append("ER  - \r\n\r\n");
        }
        return text.ToString();
    }

    private static string BibType(RisReferences.Reference r) => BibTypes.GetValueOrDefault(r.First("TY"), "misc") switch
    {
        "inproceedings" when r.Each("AU", "A1").Count == 0 && Publication(r).Length == 0 => "proceedings",
        "phdthesis" when Masters().IsMatch(r.First("M3")) => "mastersthesis",
        var type => type,
    };

    private static IEnumerable<(string Name, string Value)> Fields(RisReferences.Reference r, string type)
    {
        var isThesis = type is "phdthesis" or "mastersthesis";
        var isReport = type == "techreport";
        var isNumbered = isReport || type == "patent";
        var hasSeries = isReport || type == "book";

        var (authors, editors) = Creators(r, type);
        yield return ("author", Names(authors));
        yield return ("title", LatexText.FromTitle(RisReferences.Titles(r).Title));
        yield return ("editor", Names(editors));
        yield return type switch
        {
            "article" => ("journal", LatexText.FromPlain(Publication(r))),
            "incollection" or "inproceedings" => ("booktitle", LatexText.FromPlain(Publication(r))),
            _ when hasSeries => ("series", LatexText.FromPlain(r.First("T2", "T3"))),
            _ => ("howpublished", LatexText.FromPlain(Publication(r))),
        };
        if (!hasSeries)
            yield return ("series", LatexText.FromPlain(r.First("T3")));
        if (isThesis && r.First("M3") is var kind && !IsEither(kind, PhdThesis, MastersThesis))
            yield return ("type", LatexText.FromTitle(kind));
        yield return ("volume", LatexText.FromPlain(r.First("VL")));

        var serials = r.Each("SN");
        var number = isNumbered ? serials.Find(s => !Isbn13().IsMatch(s)) : null;
        serials.Remove(number ?? "");
        var issns = serials.ToLookup(s => Issn().IsMatch(s) || (type == "article" && !Isbn().IsMatch(s)));
        yield return ("number", LatexText.FromPlain(number ?? r.First("IS")));
        yield return ("edition", LatexText.FromPlain(r.First("ET")));

        var pages = RisReferences.Pages(r.First("SP"), r.First("EP"));
        var isTotal = (isThesis || isReport || type == "book") && r.First("EP").Length == 0 && !pages.Contains('–');
        yield return (isTotal ? "pagetotal" : "pages", LatexText.FromPlain(pages).Replace("–", "--"));
        yield return (isThesis ? "school" : isReport ? "institution" : "publisher", LatexText.FromPlain(r.First("PB")));
        yield return ("address", LatexText.FromPlain(r.First("CY", "PP")));

        var year = RisReferences.Year(r);
        yield return ("year", LatexText.FromPlain(year));
        if (RisReferences.Date(r).Split('-') is [var y, var m, .. var day] && y == year
            && int.Parse(m, CultureInfo.InvariantCulture) is >= 1 and <= 12 and var month)
        {
            yield return ("month", BibReferences.Months[month - 1][..3]);
            yield return ("day", string.Concat(day).TrimStart('0'));
        }

        yield return ("isbn", LatexText.FromPlain(string.Join(", ", issns[false])));
        yield return ("issn", LatexText.FromPlain(string.Join(", ", issns[true])));
        yield return ("doi", Verbatim(Doi([r.First("DO"), .. r.Each("M3", "UR")])));
        yield return ("url", Verbatim(r.First("UR")));
        var visited = r.First("Y2");
        yield return ("urldate", RisReferences.IsoDate(visited) is { Length: > 0 } date ? date : LatexText.FromPlain(visited.Trim('/')));
        yield return ("language", LatexText.FromPlain(r.First("LA")));
        yield return ("keywords", string.Join(", ", r.Each("KW")
            .SelectMany(k => k.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Select(k => k.Contains(',') ? InBraces(k) : LatexText.FromPlain(k))));
        yield return ("abstract", LatexText.FromPlain(r.First("AB", "N2")));
        yield return ("annote", LatexText.FromPlain(r.All("N1")));
    }

    /// <summary>The journal or book. Zotero and EndNote write the proceedings a paper is in to C3 and the conference to T2.</summary>
    private static string Publication(RisReferences.Reference r) =>
        IsEither(r.First("TY"), "CONF", "CPAPER") && r.First("C3") is { Length: > 0 } proceedings ? proceedings : RisReferences.Titles(r).Publication;

    /// <summary>The authors and editors. Zotero writes the editor of a book to A3; A2 is the editor of its series there.</summary>
    private static (List<string> Authors, List<string> Editors) Creators(RisReferences.Reference r, string type)
    {
        var authors = r.Each("AU", "A1");
        var editors = type == "book" ? r.Each("ED", "A3") : [];
        if (editors.Count == 0)
            editors = r.Each("A2", "ED");
        return editors.Count == 0 && IsEither(r.First("TY"), "EDBOOK") ? ([], authors) : (authors, editors);
    }

    private static string Names(List<string> names) => string.Join(" and ", names.Select(Name).Where(n => n.Length > 0));

    /// <summary>"Last, First, Jr." as BibTeX has it: "Last, Jr., First". A name without a comma is an organization.</summary>
    private static string Name(string name)
    {
        if (EtAl().IsMatch(name))
            return "others";
        var parts = name.Split(',', 3, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "",
            1 => InBraces(parts[0]),
            2 => $"{Part(parts[0])}, {Part(parts[1])}",
            _ => $"{Part(parts[0])}, {Part(parts[2])}, {Part(parts[1])}",
        };

        static string Part(string part) => NameSeparator().IsMatch(part) ? InBraces(part) : LatexText.FromPlain(part);
    }

    private static string InBraces(string plain) => $"{{{LatexText.FromPlain(plain)}}}";

    /// <summary>A link stays as it is: BibTeX styles hand it to commands that take these characters literally, but for braces.</summary>
    private static string Verbatim(string link) => link.Replace("\\", "%5C").Replace("{", "%7B").Replace("}", "%7D");

    /// <summary>The DOI without the address in front of it, also when only the link has it.</summary>
    private static string Doi(IReadOnlyList<string> values) =>
        values.Select(v => DoiName().Match(v)).FirstOrDefault(m => m.Success)?.Groups["doi"].Value ?? values[0];

    /// <summary>
    /// The citation keys: the ID of each reference or else its first author and year, with a letter after what is taken.
    /// An ID keeps its own key even if another reference before it would get the same one.
    /// </summary>
    private static IEnumerable<string> Keys(IReadOnlyList<RisReferences.Reference> references)
    {
        var ids = references.Select(r => CitationKey().IsMatch(r.First("ID")) ? r.First("ID") : "").ToList();
        HashSet<string> taken = new(ids, StringComparer.OrdinalIgnoreCase), seen = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);
        foreach (var (reference, id) in references.Zip(ids))
        {
            var name = id.Length > 0 ? id : NewKey(reference);
            var key = name;
            if (id.Length == 0 || !seen.Add(id))
                while (!taken.Add(key))
                    key = name + Letters(counts[name] = counts.GetValueOrDefault(name) + 1);
            yield return key;
        }

        static string Letters(int number) => number == 0 ? "" : Letters((number - 1) / 26) + (char)('a' + (number - 1) % 26);
    }

    /// <summary>Such as <c>Lovelace1843</c>, without accents.</summary>
    private static string NewKey(RisReferences.Reference r)
    {
        var name = r.First("AU", "A1", "ED", "A3", "A2", "TI", "T1", "CT", "BT");
        var last = name.Contains(',') ? name.Split(',')[0] : name.Split(' ')[0];
        var letters = string.Concat(last.Normalize(NormalizationForm.FormD).Where(char.IsLetterOrDigit)).Normalize(NormalizationForm.FormC);
        return (letters.Length > 0 ? letters : "reference") + FourDigits().Match(RisReferences.Year(r)).Value;
    }

    private static IEnumerable<(string Tag, string Value)> Tags(BibReferences.Reference r)
    {
        var type = RisTypes.GetValueOrDefault(r.Type, "GEN");
        yield return ("TY", type);
        yield return ("ID", r.Key);
        foreach (var author in BibReferences.Names(r.First("author")))
            yield return ("AU", author);
        // Zotero takes A2 for the editor of the series in the other types.
        foreach (var editor in BibReferences.Names(r.First("editor")))
            yield return (type is "JOUR" or "CHAP" or "CONF" or "GEN" ? "A2" : "ED", editor);

        var (title, publication) = BibReferences.Titles(r);
        var series = Text("series");
        var link = BibReferences.Url(r);
        if (type is "BOOK" or "RPRT")
            (publication, series) = series.Length > 0 ? (series, "") : (publication, "");
        else if (publication.Length == 0 && type is not ("JOUR" or "CHAP" or "CONF")
            && Text("howpublished") is var published && published != link && !published.Contains("://"))
            publication = published;
        yield return ("TI", title);
        yield return ("T2", publication);
        yield return ("T3", series);
        if (type == "THES")
            yield return ("M3", Text("type") switch
            {
                "" when r.Type == "phdthesis" => PhdThesis,
                "" when r.Type == "mastersthesis" => MastersThesis,
                "phdthesis" => PhdThesis,
                "mathesis" => MastersThesis,
                var kind => kind,
            });

        yield return ("VL", Text("volume"));
        yield return (type is "RPRT" or "PAT" ? "SN" : "IS", Text("number", "issue"));
        yield return ("ET", Text("edition"));
        var pages = BibReferences.Pages(r.First("pages"));
        if (PageRange().Match(pages) is { Success: true } range)
        {
            yield return ("SP", range.Groups["first"].Value);
            yield return ("EP", range.Groups["last"].Value);
        }
        else
            yield return ("SP", pages.Length == 0 && type is "BOOK" or "THES" or "RPRT" ? Text("pagetotal") : pages.Replace('–', '-'));
        yield return ("PB", Text("publisher", "institution", "school", "organization"));
        yield return ("CY", Text("address", "location"));
        yield return ("PY", BibReferences.Year(r));
        yield return ("DA", Date(BibReferences.Date(r)));
        yield return ("SN", Text("isbn"));
        yield return ("SN", Text("issn"));
        yield return ("DO", Doi([LatexText.ToLink(r.First("doi")), link]));
        yield return ("UR", link.Length > 0 ? link : ArXivLink(r));
        yield return ("Y2", Date(Text("urldate")) is { Length: > 0 } visited ? visited : Text("urldate"));
        yield return ("LA", Text("language", "langid"));
        foreach (var keyword in Keywords(r.First("keywords", "keyword")))
            yield return ("KW", LatexText.ToPlain(keyword));
        yield return ("AB", Text("abstract"));
        foreach (var note in (string[])["note", "annote", "annotation"])
            yield return ("N1", Text(note));

        string Text(params ReadOnlySpan<string> names) => LatexText.ToPlain(r.First(names));
    }

    private static List<string> Keywords(string latex) =>
        BibReferences.Split(latex, Semicolon()) is { Count: > 1 } keywords ? keywords : BibReferences.Split(latex, Comma());

    /// <summary>A date with a month as RIS has it, else an empty string.</summary>
    private static string Date(string date) => RisReferences.IsoDate(date).Split('-') is [var year, var month, .. var day]
        ? $"{year}/{month}/{string.Concat(day)}/" : "";

    private static string ArXivLink(BibReferences.Reference r) =>
        IsEither(r.First("eprinttype", "archiveprefix"), "", "arXiv") && ArXivNumber().Match(LatexText.ToLink(r.First("eprint"))) is { Success: true } match
            ? "https://arxiv.org/abs/" + match.Groups["number"].Value : "";

    private static bool IsEither(string value, params ReadOnlySpan<string> others)
    {
        foreach (var other in others)
            if (value.Trim().Equals(other, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    [GeneratedRegex(@"\bmaster|^mathesis$|^m\.? ?(?:a|sc?|phil|eng|res|ed)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Masters();

    [GeneratedRegex(@"^(?:ISSN:? ?)?\d{4}[-–]?\d{3}[\dX](?![-–\dX])", RegexOptions.IgnoreCase)]
    private static partial Regex Issn();

    [GeneratedRegex(@"^(?:ISBN:? ?)?(?:97[89][- ]?)?(?:\d[- ]?){9}[\dX](?![\dX])", RegexOptions.IgnoreCase)]
    private static partial Regex Isbn();

    [GeneratedRegex(@"^(?:ISBN:? ?)?97[89][- ]?(?:\d[- ]?){9}\d(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex Isbn13();

    [GeneratedRegex(@"^(?:https?://(?:dx\.|www\.)?doi\.org/|doi: ?)?(?<doi>10\.\d{4,}(?:\.\d+)*/\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex DoiName();

    [GeneratedRegex(@"^(?:arXiv:)?(?<number>\d{4}\.\d{4,5}(?:v\d+)?|[a-z-]+(?:\.[a-z]{2})?/\d{7}(?:v\d+)?)(?![\w.])", RegexOptions.IgnoreCase)]
    private static partial Regex ArXivNumber();

    [GeneratedRegex(@"^[^\s""#%'(),={}\\~]+$")]
    private static partial Regex CitationKey();

    [GeneratedRegex(@"^(?:et al\.?|others)$", RegexOptions.IgnoreCase)]
    private static partial Regex EtAl();

    [GeneratedRegex(@",|(?<!\S)and(?!\S)", RegexOptions.IgnoreCase)]
    private static partial Regex NameSeparator();

    [GeneratedRegex(@"^(?<first>[^–,;]+)–(?<last>[^–,;]+)$")]
    private static partial Regex PageRange();

    [GeneratedRegex(@"\d{4}")]
    private static partial Regex FourDigits();

    [GeneratedRegex(",")]
    private static partial Regex Comma();

    [GeneratedRegex(";")]
    private static partial Regex Semicolon();
}
