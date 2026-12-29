// BibTeX references (.bib, #2560) → the table RIS files become, with the built-in data engine: the syntax of real files,
// abbreviations, inherited fields, LaTeX accents and commands, names, dates and page ranges.

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Data;

namespace Filee.Engines.Tests;

public class BibReferencesTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Article = """
        @article{lovelace2019,
          author    = {Lovelace, Ada and 王, 小明},
          title     = {Notes, on "engines"},
          journal   = {Journal of Examples},
          year      = 2019,
          month     = may,
          volume    = {12},
          number    = {3},
          pages     = {3--12},
          issn      = {1234-5678},
          doi       = {10.1000/example},
          url       = {https://example.com/~ada/a_b},
          keywords  = {engines, notes},
          abstract  = {First line
                       second line.},
          file      = {:C\:\\papers\\ada.pdf:PDF}
        }
        """;

    private static List<Dictionary<string, string>> Rows(string bib)
    {
        var rows = BibReferences.ToRows(BibReferences.Read(bib)).ToList();
        return rows.Skip(1).Select(row => rows[0].Zip(row).ToDictionary(p => p.First, p => p.Second)).ToList();
    }

    private static Dictionary<string, string> Single(string bib) => Assert.Single(Rows(bib));

    private static string Field(string field, string column) => Single($"@misc{{key, {field}}}")[column];

    private string Save(string name, byte[] bytes)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private async Task<string> ConvertAsync(string input, string target)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return Assert.Single(job.Outputs);
    }

    [Fact]
    public void An_article_fills_its_columns()
    {
        var row = Single(Article);

        Assert.Equal("lovelace2019", row["Key"]);
        Assert.Equal("article", row["Type"]);
        Assert.Equal("Notes, on \"engines\"", row["Title"]);
        Assert.Equal("Lovelace, Ada; 王, 小明", row["Authors"]);
        Assert.Equal("2019", row["Year"]);
        Assert.Equal("2019-05", row["Date"]);
        Assert.Equal("Journal of Examples", row["Publication"]);
        Assert.Equal("12", row["Volume"]);
        Assert.Equal("3", row["Issue"]);
        Assert.Equal("3–12", row["Pages"]);
        Assert.Equal("1234-5678", row["ISSN / ISBN"]);
        Assert.Equal("10.1000/example", row["DOI"]);
        Assert.Equal("https://example.com/~ada/a_b", row["URL"]);
        Assert.Equal("engines, notes", row["Keywords"]);
        Assert.Equal("First line second line.", row["Abstract"]);
    }

    [Fact]
    public void The_columns_are_those_of_ris_files_after_the_citation_key() =>
        Assert.Equal(RisReferences.Columns.Prepend("Key"), BibReferences.ToRows([]).Single());

    [Fact]
    public void Entries_are_read_however_they_are_written()
    {
        var rows = Rows("""
            Exported by hand, mail me@example.com
            @Comment{jabref-meta: databaseType:bibtex;}
            @PREAMBLE{"\newcommand{\x}{y}"}
            % @misc{switched-off, title = {Not this one}}
            @BOOK ( paren, Title = "A (small) book", YEAR = 1999 )
            @misc{no-comma, title = {One} year = {2001}}
            @misc{last-comma, title = "Quotes in {"}braces{"}", } @misc{same-line, title={Two}}
            @misc{empty}
            """);

        Assert.Equal(["paren", "no-comma", "last-comma", "same-line", "empty"], rows.Select(r => r["Key"]));
        Assert.Equal(["A (small) book", "One", "Quotes in \"braces\"", "Two", ""], rows.Select(r => r["Title"]));
        Assert.Equal(["1999", "2001", "", "", ""], rows.Select(r => r["Year"]));
    }

    [Fact]
    public void A_missing_brace_costs_one_entry_and_not_the_rest()
    {
        var rows = Rows("@misc{broken, title = {Never closed\n@misc{next, title = {Fine}}\n@misc{cut, title = {At the end");

        Assert.Equal(["broken", "next", "cut"], rows.Select(r => r["Key"]));
        Assert.Equal("Fine", rows[1]["Title"]);
    }

    [Fact]
    public void Old_mac_line_ends_and_an_open_comment_hide_nothing()
    {
        var rows = Rows("% hidden\r@comment{open\r@misc{a, % note\r title = {A}, title = {B}}\r@misc{title = {C}}");

        Assert.Equal([("a", "A"), ("", "C")], rows.Select(r => (r["Key"], r["Title"])));
    }

    [Fact]
    public void Abbreviations_are_written_out()
    {
        var row = Single("""
            @string{jex = "Journal of Examples"}
            @string(series = "Second " # jex)
            @article{a, journal = SERIES # {, Part B}, title = unknown}
            """);

        Assert.Equal("Second Journal of Examples, Part B", row["Publication"]);
        Assert.Equal("unknown", row["Title"]);
    }

    [Fact]
    public void A_paper_takes_what_it_lacks_from_the_proceedings_it_names()
    {
        var rows = Rows("""
            @inproceedings{paper, title = {A Paper}, crossref = {Conf}, date = {2020-05}}
            @proceedings{conf, title = {The Conference}, year = 2019, editor = {Hopper, Grace}, pages = {1--500}, url = {http://example.com}}
            """);

        Assert.Equal(("A Paper", "The Conference", "2020", "Hopper, Grace", "", ""),
            (rows[0]["Title"], rows[0]["Publication"], rows[0]["Year"], rows[0]["Editors"], rows[0]["Pages"], rows[0]["URL"]));
        Assert.Equal(("The Conference", ""), (rows[1]["Title"], rows[1]["Publication"]));
    }

    [Theory]
    [InlineData("""{\"O}sterreich, Universit{\'e}, \c{c}a, Dvo{\v r}{\'a}k""", "Österreich, Université, ça, Dvořák")]
    [InlineData("""Stra{\ss}e, \O{}rsted, {\L}{\'o}d{\'z}, na{\"\i}ve""", "Straße, Ørsted, Łódź, naïve")]
    [InlineData("""{The {DNA} of {\TeX}}""", "The DNA of TeX")]
    [InlineData("""R\&D costs 5\% more, a\_b \#1 \$9""", "R&D costs 5% more, a_b #1 $9")]
    [InlineData("""\emph{Very} \textbf{bold {\it move}}""", "Very bold move")]
    [InlineData("""``Quoted'' 1990--2000 --- on~time""", "“Quoted” 1990–2000 — on time")]
    [InlineData("""{\textquotedblleft}x{\textquotedblright}{\textendash}y\ldots""", "“x”–y…")]
    [InlineData("""On $\alpha_{1}$ -- and $5""", """On $\alpha_{1}$ – and $5""")]
    [InlineData("""An \enquote{open {question}}, A$\{$USENIX$\}$""", "An “open question”, A{USENIX}")]
    [InlineData("""{\.I}no{\ifmmode \breve{g}\else \u{g}\fi{}}lu""", "İnoğlu")]
    [InlineData("""Nguy{\~{\^e}}n, Ph\a'uc, Bra{\textcommabelow s}ov, Arnol{\cprime}d""", "Nguyễn, Phúc, Brașov, Arnolʹd")]
    [InlineData("""Fig\-ures\, at \url{http://a.b/~c}, \href{http://a.b}{here}""", "Figures at http://a.b/~c, here")]
    [InlineData("""An \unknown{command} stays""", """An \unknown{command} stays""")]
    public void LaTeX_becomes_plain_text(string latex, string text) => Assert.Equal(text, Field($"title = {{{latex}}}", "Title"));

    [Theory]
    [InlineData("Ada Lovelace", "Lovelace, Ada")]
    [InlineData("Ludwig van Beethoven and Ada King Lovelace", "van Beethoven, Ludwig; Lovelace, Ada King")]
    [InlineData("de la Cruz, Juana", "de la Cruz, Juana")]
    [InlineData("King, Jr., Martin Luther", "King, Martin Luther, Jr.")]
    [InlineData("{R Core Team} and {Simon and Sons}", "R Core Team; Simon and Sons")]
    [InlineData("""{\'E}mile Zola AND K{\"o}nig, {\O}ystein""", "Zola, Émile; König, Øystein")]
    [InlineData("Hopper, Grace\n  and others", "Hopper, Grace; et al.")]
    [InlineData("Gerard 't Hooft", "'t Hooft, Gerard")]
    [InlineData("family=Gogh, given=Vincent, prefix=van, useprefix=true", "van Gogh, Vincent")]
    [InlineData("Plato", "Plato")]
    public void Names_are_last_name_first(string names, string column) => Assert.Equal(column, Field($"author = {{{names}}}", "Authors"));

    [Theory]
    [InlineData("year = 2019, month = {June}", "2019", "2019-06")]
    [InlineData("year = 2019, month = 6, day = 3", "2019", "2019-06-03")]
    [InlineData("""year = 2019, month = "29~" # mar""", "2019", "2019-03-29")]
    [InlineData("""year = 2019, month = jun # "~9" """, "2019", "2019-06-09")]
    [InlineData("""year = 2019, month = {\#jun\#}""", "2019", "2019-06")]
    [InlineData("""year = 2019, month = apr # "-" # may""", "2019", "Apr-May")]
    [InlineData("year = 2019, month = {May 12--17}", "2019", "May 12–17")]
    [InlineData("year = 2019, month = {ноябрь}", "2019", "ноябрь")]
    [InlineData("year = {in press}", "in press", "")]
    [InlineData("date = {2020-01-05}", "2020", "2020-01-05")]
    [InlineData("date = {2020-08-11T13:26:39}", "2020", "2020-08-11")]
    [InlineData("date = {1957/1990}", "1957", "1957/1990")]
    [InlineData("date = {2016}", "2016", "")]
    public void A_date_is_kept_as_far_as_it_is_given(string fields, string year, string date)
    {
        var row = Single($"@misc{{key, {fields}}}");

        Assert.Equal((year, date), (row["Year"], row["Date"]));
    }

    [Theory]
    [InlineData("3-12", "3–12")]
    [InlineData("1507 - 1518", "1507–1518")]
    [InlineData("""408{\textendash}413""", "408–413")]
    [InlineData("II-469--II-472", "II-469–II-472")]
    [InlineData("e1002165", "e1002165")]
    public void Pages_are_one_range(string pages, string column) => Assert.Equal(column, Field($"pages = {{{pages}}}", "Pages"));

    [Theory]
    [InlineData("""howpublished = {\url{https://example.com/~x/a--b}}""", "https://example.com/~x/a--b")]
    [InlineData("""url = {http://example.com/a\_b\%20c}""", "http://example.com/a_b%20c")]
    [InlineData("""note = {Slides, \URL{http://example.com/~y}}""", "http://example.com/~y")]
    [InlineData("""howpublished = {Blog, https://example.com/a\_b.}""", "https://example.com/a_b")]
    [InlineData("""note = {\href{http://example.com/\~{}y}{Slides}}""", "http://example.com/~y")]
    [InlineData("""url = {http://example.com/4:6{\textless}405}""", "http://example.com/4:6<405")]
    [InlineData("""howpublished = {Blog post}""", "")]
    public void Links_keep_their_characters(string field, string url) => Assert.Equal(url, Field(field, "URL"));

    [Fact]
    public void Biblatex_and_thesis_fields_fill_the_same_columns()
    {
        var row = Single("""
            @phdthesis{t, title = {T}, subtitle = {S}, school = {MIT}, location = {Boston}, journaltitle = {J}, isbn = {1}, issn = {2},
              langid = {german}, note = {Draft}, annotation = {Read}}
            """);

        Assert.Equal(("T: S", "MIT", "Boston", "J", "2; 1", "german", "Draft; Read"),
            (row["Title"], row["Publisher"], row["Place"], row["Publication"], row["ISSN / ISBN"], row["Language"], row["Notes"]));
    }

    [Theory]
    [InlineData("", "@misc{a, title = {")]
    [InlineData("", "@comment{")]
    [InlineData("@misc{a, note = {", "\\url{")]
    [InlineData("@misc{a, author = {", " and {")]
    public void Pieces_that_never_end_are_read_quickly(string start, string piece)
    {
        var text = start + string.Concat(Enumerable.Repeat(piece + new string('x', 2000) + "\n", 5000));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _ = BibReferences.ToRows(BibReferences.Read(text)).Count();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"took {watch.Elapsed}");
    }

    [Fact]
    public void Abbreviations_that_grow_without_end_are_refused() =>
        Assert.Contains("@string", Assert.Throws<InvalidDataException>(
            () => BibReferences.Read(string.Concat(Enumerable.Repeat("@string{a = a # a}", 1000)))).Message);

    [Fact]
    public async Task A_file_becomes_a_csv_with_one_row_per_reference()
    {
        var input = Save("library.bib", [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Article + "\n@book{b, title = {Second}}\n")]);

        var lines = (await File.ReadAllTextAsync(await ConvertAsync(input, "csv"), TestContext.Current.CancellationToken))
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(3, lines.Length);
        Assert.StartsWith("lovelace2019,article,\"Notes, on \"\"engines\"\"\",\"Lovelace, Ada; 王, 小明\",", lines[1]);
        Assert.StartsWith("b,book,Second,", lines[2]);
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("json")]
    public async Task It_goes_on_to_spreadsheets_and_data_through_csv(string target)
    {
        var output = await ConvertAsync(Save("library.bib", Encoding.UTF8.GetBytes(Article)), target);

        Assert.True(new FileInfo(output).Length > 0);
        if (target == "json")
            Assert.Contains("10.1000/example", await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_file_without_references_fails_and_leaves_no_output()
    {
        var input = Save("notes.bib", Encoding.UTF8.GetBytes("just some text, me@example.com"));

        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "csv" });

        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
    }
}
