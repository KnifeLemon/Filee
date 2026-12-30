// RIS ↔ BibTeX references (#2560) with the built-in data engine: which type and field becomes which, citation keys, names
// and LaTeX text, and that a list keeps what matters on the way there and back.

using System.Text;
using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Data;

namespace Filee.Engines.Tests;

public class ReferenceConversionTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Article = """
        TY  - JOUR
        ID  - ada
        TI  - Notes on the Analytical Engine & DNA
        AU  - Lovelace, Ada
        AU  - van Gogh, Vincent
        AU  - 王, 小明
        AU  - Müller, Jörg, Jr.
        AU  - World Health Organization
        T2  - Journal of Examples
        PY  - 2019
        DA  - 2019/05/01/
        VL  - 12
        IS  - 3
        SP  - 3
        EP  - 12
        SN  - 1234-5678
        DO  - 10.1000/exa_mple
        UR  - https://example.com/a_b?c=50%25
        Y2  - 2020/01/02/
        LA  - en
        KW  - engines
        KW  - notes, long
        AB  - 100% of the cost
        N1  - Read twice
        ER  - 

        """;

    private static string ToBib(string ris) => ReferenceConversion.ToBib(RisReferences.Read(ris));

    private static string ToRis(string bib) => ReferenceConversion.ToRis(BibReferences.Read(bib));

    private static BibReferences.Reference BibOf(string tags) =>
        Assert.Single(BibReferences.Read(ToBib($"{(tags.StartsWith("TY") ? "" : "TY  - JOUR\n")}{tags}\nER  - ")));

    private static RisReferences.Reference RisOf(string entry) => Assert.Single(RisReferences.Read(ToRis(entry)));

    private string Save(string name, string text)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<string> ConvertAsync(string input, string target)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return Assert.Single(job.Outputs);
    }

    [Fact]
    public void An_article_becomes_a_bibtex_entry() => Assert.Equal("""
        @article{ada,
          author = {Lovelace, Ada and van Gogh, Vincent and 王, 小明 and Müller, Jr., Jörg and {World Health Organization}},
          title = {Notes on the {Analytical} {Engine} \& {DNA}},
          journal = {Journal of Examples},
          volume = {12},
          number = {3},
          pages = {3--12},
          year = {2019},
          month = may,
          day = {1},
          issn = {1234-5678},
          doi = {10.1000/exa_mple},
          url = {https://example.com/a_b?c=50%25},
          urldate = {2020-01-02},
          language = {en},
          keywords = {engines, {notes, long}},
          abstract = {100\% of the cost},
          annote = {Read twice},
        }

        """.ReplaceLineEndings("\n"), ToBib(Article));

    [Fact]
    public void And_the_same_ris_reference_again()
    {
        static string Sorted(string ris) => string.Join('\n', ris.ReplaceLineEndings("\n").Split('\n').Where(l => l.Length > 0).Order(StringComparer.Ordinal));

        Assert.Equal(Sorted(Article), Sorted(ToRis(ToBib(Article))));
    }

    [Theory]
    [InlineData("JOUR", "journal")]
    [InlineData("BOOK", "series")]
    [InlineData("CHAP", "booktitle")]
    [InlineData("CONF", "booktitle")]
    [InlineData("THES", "howpublished")]
    [InlineData("RPRT", "series")]
    [InlineData("PAMP", "howpublished")]
    [InlineData("UNPB", "howpublished")]
    [InlineData("ELEC", "howpublished")]
    [InlineData("PAT", "howpublished")]
    [InlineData("COMP", "howpublished")]
    [InlineData("GEN", "howpublished")]
    public async Task A_file_keeps_what_matters_on_the_way_to_bibtex_and_back(string type, string container)
    {
        string[] tags =
        [
            $"TY  - {type}", "TI  - The structure of DNA: 50% of {all} it", "AU  - Watson, James D.", "AU  - Crick, Francis",
            "AU  - Barnes and Noble", "T2  - Nature & Science", "PY  - 1953", "DO  - 10.1038/171737a0"
        ];

        var bib = await ConvertAsync(Save("library.ris", string.Join("\r\n", tags) + "\r\nER  - \r\n"), "bib");
        var ris = await File.ReadAllLinesAsync(await ConvertAsync(bib, "ris"), TestContext.Current.CancellationToken);

        Assert.Equal(@"Nature \& Science", Assert.Single(BibReferences.Read(await File.ReadAllTextAsync(bib, TestContext.Current.CancellationToken))).First(container));
        Assert.Equal(tags.Order(StringComparer.Ordinal), ris.Where(l => l.Length > 0 && l[..2] is not ("ID" or "M3" or "ER")).Order(StringComparer.Ordinal));
        Assert.Equal("ER  - ", ris[^2]);
    }

    [Theory]
    [InlineData("article", "JOUR")]
    [InlineData("book", "BOOK")]
    [InlineData("manual", "BOOK")]
    [InlineData("collection", "BOOK")]
    [InlineData("incollection", "CHAP")]
    [InlineData("inbook", "CHAP")]
    [InlineData("inproceedings", "CONF")]
    [InlineData("conference", "CONF")]
    [InlineData("proceedings", "CONF")]
    [InlineData("thesis", "THES")]
    [InlineData("TechReport", "RPRT")]
    [InlineData("report", "RPRT")]
    [InlineData("booklet", "PAMP")]
    [InlineData("unpublished", "UNPB")]
    [InlineData("online", "ELEC")]
    [InlineData("www", "ELEC")]
    [InlineData("patent", "PAT")]
    [InlineData("software", "COMP")]
    [InlineData("dataset", "DATA")]
    [InlineData("misc", "GEN")]
    [InlineData("artwork", "GEN")]
    public void Every_bib_type_has_a_ris_type(string bib, string ris) =>
        Assert.StartsWith($"TY  - {ris}\r\nID  - k\r\n", ToRis($"@{bib}{{k, title = {{T}}}}"));

    [Theory]
    [InlineData("EJOUR", "article")]
    [InlineData("MGZN", "article")]
    [InlineData("NEWS", "article")]
    [InlineData("EBOOK", "book")]
    [InlineData("ECHAP", "incollection")]
    [InlineData("ENCYC", "incollection")]
    [InlineData("CPAPER", "inproceedings")]
    [InlineData("GOVDOC", "techreport")]
    [InlineData("MANSCPT", "unpublished")]
    [InlineData("BLOG", "online")]
    [InlineData("DATA", "misc")]
    [InlineData("MUSIC", "misc")]
    [InlineData("jour", "article")]
    public void Ris_types_become_types_every_program_knows(string ris, string bib) =>
        Assert.Equal(bib, BibOf($"TY  - {ris}\nTI  - T\nAU  - A, B").Type);

    [Theory]
    [InlineData("AU  - A, B", "inproceedings")]
    [InlineData("T2  - Proceedings", "inproceedings")]
    [InlineData("C3  - Proceedings", "inproceedings")]
    [InlineData("A2  - Editor, An", "proceedings")]
    public void A_conference_without_authors_or_a_book_is_the_proceedings(string tag, string type) =>
        Assert.Equal(type, BibOf($"TY  - CONF\nTI  - T\n{tag}").Type);

    [Theory]
    [InlineData("", "phdthesis", "")]
    [InlineData("PhD thesis", "phdthesis", "")]
    [InlineData("Habilitation", "phdthesis", "Habilitation")]
    [InlineData("Master's thesis", "mastersthesis", "")]
    [InlineData("Masterarbeit", "mastersthesis", "Masterarbeit")]
    [InlineData("M.Sc. thesis", "mastersthesis", "{M.Sc}. thesis")]
    [InlineData("MA", "mastersthesis", "{MA}")]
    [InlineData("Mathematics thesis", "phdthesis", "Mathematics thesis")]
    public void The_kind_of_a_thesis_decides_its_type(string kind, string type, string typeField)
    {
        var bib = BibOf($"TY  - THES\nTI  - T\nPB  - MIT\nSP  - 210\nM3  - {kind}");

        Assert.Equal((type, typeField), (bib.Type, bib.First("type")));
        Assert.Equal(("MIT", "210"), (bib.First("school"), bib.First("pagetotal")));
    }

    [Theory]
    [InlineData("@phdthesis{k, title = {T}}", "PhD thesis")]
    [InlineData("@mastersthesis{k, title = {T}}", "Master's thesis")]
    [InlineData("@thesis{k, title = {T}, type = {mathesis}}", "Master's thesis")]
    [InlineData("@phdthesis{k, title = {T}, type = {{PhD} dissertation}}", "PhD dissertation")]
    [InlineData("@book{k, title = {T}, type = {mathesis}}", "")]
    public void The_kind_of_a_thesis_goes_to_m3(string entry, string kind) => Assert.Equal(kind, RisOf(entry).First("M3"));

    [Theory]
    [InlineData("TY  - BOOK\nAU  - A, B\nA2  - Series, Ed\nA3  - Book, Ed", "A, B", "Book, Ed")]
    [InlineData("TY  - BOOK\nED  - Book, Ed", "", "Book, Ed")]
    [InlineData("TY  - BOOK\nA2  - Book, Ed", "", "Book, Ed")]
    [InlineData("TY  - EDBOOK\nAU  - Book, Ed", "", "Book, Ed")]
    [InlineData("TY  - EDBOOK\nAU  - A, B\nED  - Book, Ed", "A, B", "Book, Ed")]
    [InlineData("TY  - CHAP\nAU  - A, B\nA2  - Book, Ed\nA3  - Series, Ed", "A, B", "Book, Ed")]
    [InlineData("TY  - JOUR\nA1  - Z, First\nAU  - A, B\nAU  - C, D", "Z, First and A, B and C, D", "")]
    [InlineData("TY  - JOUR\nA1  - A, B\nA1  - C, D\nAU  - A, B\nAU  - A, B", "A, B and C, D", "")]
    [InlineData("TY  - JOUR\nAU  - Wang, Y.\nAU  - Wang, Y.", "Wang, Y. and Wang, Y.", "")]
    public void Editors_and_authors_are_told_apart(string tags, string author, string editor)
    {
        var bib = BibOf(tags);

        Assert.Equal((author, editor), (bib.First("author"), bib.First("editor")));
    }

    [Theory]
    [InlineData("book", "ED")]
    [InlineData("techreport", "ED")]
    [InlineData("incollection", "A2")]
    [InlineData("inproceedings", "A2")]
    public void Editors_go_where_zotero_looks_for_them(string type, string tag) =>
        Assert.Equal(["Ed, An", "Ed, Two"], RisOf($"@{type}{{k, editor = {{An Ed and Two Ed}}}}").Each(tag));

    [Theory]
    [InlineData("Smith, John", "Smith, John")]
    [InlineData("Smith,J.", "Smith, J.")]
    [InlineData("Smith, John, Jr.", "Smith, Jr., John")]
    [InlineData("Smith, John, MD, PhD", "Smith, {MD, PhD}, John")]
    [InlineData("Barnes and Noble", "{Barnes and Noble}")]
    [InlineData("Barnes and Noble, Inc.", "{Barnes and Noble}, Inc.")]
    [InlineData("AT&T,", @"{AT\&T}")]
    [InlineData("et al.", "others")]
    public void Names_keep_their_parts(string ris, string bib) => Assert.Equal(bib, BibOf($"AU  - {ris}").First("author"));

    [Theory]
    [InlineData("SP  - 3-12", "3--12", "")]
    [InlineData("SP  - S12\nEP  - S18", "S12--S18", "")]
    [InlineData("SP  - 4-1\nEP  - 4-15", "4-1--4-15", "")]
    [InlineData("SP  - e1004", "e1004", "")]
    [InlineData("TY  - BOOK\nSP  - 210", "", "210")]
    [InlineData("TY  - RPRT\nSP  - 28", "", "28")]
    [InlineData("TY  - BOOK\nSP  - 12\nEP  - 30", "12--30", "")]
    public void Pages_are_a_range_or_the_length_of_a_book(string tags, string pages, string total)
    {
        var bib = BibOf(tags);

        Assert.Equal((pages, total), (bib.First("pages"), bib.First("pagetotal")));
    }

    [Theory]
    [InlineData("@article{k, pages = {3--12}}", "3", "12")]
    [InlineData("@article{k, pages = {3-12}}", "3", "12")]
    [InlineData("@incollection{k, pages = {4-1--4-15}}", "4-1", "4-15")]
    [InlineData("@article{k, pages = {1--3, 7--9}}", "1-3, 7-9", "")]
    [InlineData("@article{k, pages = {e1004}}", "e1004", "")]
    [InlineData("@book{k, pagetotal = {210}}", "210", "")]
    [InlineData("@techreport{k, pagetotal = {28}}", "28", "")]
    [InlineData("@book{k, pages = {12--30}, pagetotal = {210}}", "12", "30")]
    public void Pages_get_a_first_and_a_last_one(string entry, string first, string last)
    {
        var ris = RisOf(entry);

        Assert.Equal((first, last), (ris.First("SP"), ris.First("EP")));
    }

    [Theory]
    [InlineData("SN  - 0028-0836\nSN  - 1476-4687", "", "0028-0836, 1476-4687", "")]
    [InlineData("SN  - 978-3-16-148410-0", "978-3-16-148410-0", "", "")]
    [InlineData("TY  - BOOK\nSN  - 0-19-852663-6\nSN  - 0302-9743", "0-19-852663-6", "0302-9743", "")]
    [InlineData("TY  - BOOK\nSN  - 0198526636", "0198526636", "", "")]
    [InlineData("TY  - RPRT\nSN  - TR-2019-04\nSN  - 9783161484100", "9783161484100", "", "TR-2019-04")]
    [InlineData("TY  - RPRT\nSN  - 9783161484100\nIS  - 7", "9783161484100", "", "7")]
    [InlineData("TY  - PAT\nSN  - US 10123456", "", "", "US 10123456")]
    public void Serial_numbers_are_told_apart(string tags, string isbn, string issn, string number)
    {
        var bib = BibOf(tags);

        Assert.Equal((isbn, issn, number), (bib.First("isbn"), bib.First("issn"), bib.First("number")));
    }

    [Theory]
    [InlineData("DO  - 10.1000/a", "10.1000/a")]
    [InlineData("DO  - https://doi.org/10.1000/a", "10.1000/a")]
    [InlineData("DO  - doi:10.1000/a", "10.1000/a")]
    [InlineData("M3  - 10.1000/a", "10.1000/a")]
    [InlineData("UR  - http://dx.doi.org/10.1000/a", "10.1000/a")]
    [InlineData("UR  - https://example.com/10.1000/a", "")]
    [InlineData("DO  - unknown", "unknown")]
    public void The_doi_is_found_and_written_without_its_address(string tags, string doi)
    {
        Assert.Equal(doi, BibOf(tags).First("doi"));
        if (tags.StartsWith("DO"))
            Assert.Equal(doi, RisOf($"@article{{k, doi = {{{tags[6..]}}}}}").First("DO"));
    }

    [Theory]
    [InlineData("PY  - 2019", "2019", "", "")]
    [InlineData("PY  - 2019/11/05", "2019", "Nov", "5")]
    [InlineData("PY  - 2019\nDA  - 2019/11//", "2019", "Nov", "")]
    [InlineData("PY  - 2020\nDA  - 2019/11/05/", "2020", "", "")]
    [InlineData("PY  - 2019/13/", "2019", "", "")]
    [InlineData("PY  - in press", "in press", "", "")]
    public void A_date_becomes_year_month_and_day(string tags, string year, string month, string day)
    {
        var bib = BibOf(tags);

        Assert.Equal((year, month, day), (bib.First("year"), bib.First("month"), bib.First("day")));
    }

    [Theory]
    [InlineData("year = 2019, month = nov, day = 5", "2019", "2019/11/05/")]
    [InlineData("year = 2019, month = nov", "2019", "2019/11//")]
    [InlineData("date = {2019-11-05/2019-11-08}", "2019", "2019/11/05/")]
    [InlineData("date = {2019-11/2019-12}", "2019", "2019/11//")]
    [InlineData("date = {2019}", "2019", "")]
    [InlineData("year = 2019, month = {Spring}", "2019", "")]
    public void A_date_gets_the_slashes_ris_wants(string fields, string year, string date)
    {
        var ris = RisOf($"@article{{k, {fields}}}");

        Assert.Equal((year, date), (ris.First("PY"), ris.First("DA")));
    }

    [Theory]
    [InlineData("DNA sequencing", "{DNA} sequencing")]
    [InlineData("The iPhone's X-ray", "The {iPhone's} {X-ray}")]
    [InlineData("3D printing in the U.S.", "{3D} printing in the {U.S}.")]
    [InlineData("École normale", "École normale")]
    [InlineData("on Österreich", "on {Österreich}")]
    [InlineData(@"C# < C_1 \ 2^3 ~ {x | y} $5", @"C\# {\textless} {C}\_1 {\textbackslash} 2{\textasciicircum}3 {\textasciitilde} {\textbraceleft}x {\textbar} y{\textbraceright} \$5")]
    public void Titles_are_escaped_and_keep_their_capitals(string plain, string latex)
    {
        var bib = BibOf($"TI  - {plain}");

        Assert.Equal(latex, bib.First("title"));
        Assert.Equal(plain, LatexText.ToPlain(bib.First("title")));
    }

    [Fact]
    public void A_brace_in_a_link_or_an_abstract_does_not_open_a_field()
    {
        var references = BibReferences.Read(ToBib("TY  - JOUR\nUR  - https://example.com/{a\nAB  - f{x\nER  - \nTY  - JOUR\nTI  - Second\nER  - "));

        Assert.Equal(2, references.Count);
        Assert.Equal("https://example.com/%7Ba", references[0].First("url"));
        Assert.Equal("f{x", LatexText.ToPlain(references[0].First("abstract")));
    }

    [Fact]
    public void Citation_keys_are_the_ids_or_made_from_author_and_year()
    {
        string[] references =
        [
            "AU  - Lovelace, Ada\nPY  - 1843", "AU  - Lovelace, Ada\nPY  - 1843", "ID  - lovelace1843b\nTI  - Its own key",
            "AU  - Lovelace, Ada\nPY  - 1843", "ID  - two words\nAU  - van der Müller, A\nPY  - 2019/05/01", "ID  - 7", "ID  - 7",
            "ID  - Müller:2010", "AU  - World Health Organization\nPY  - 2020", "TI  - Untitled notes", "AB  - Nothing else",
        ];

        var keys = BibReferences.Read(ToBib(string.Concat(references.Select(r => $"TY  - JOUR\n{r}\nER  - \n")))).Select(r => r.Key);

        Assert.Equal(
            ["Lovelace1843", "Lovelace1843a", "lovelace1843b", "Lovelace1843c", "vanderMuller2019", "7", "7a", "Müller:2010", "World2020", "Untitled", "reference"],
            keys);
    }

    [Fact]
    public void Very_many_references_of_one_author_get_their_keys_quickly()
    {
        var ris = string.Concat(Enumerable.Repeat("TY  - JOUR\nAU  - Wang, Y.\nPY  - 2020\nER  - \n", 20_000));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var keys = Regex.Matches(ToBib(ris), "(?<={)Wang[^,]*(?=,\n)").Select(m => m.Value).ToList();

        Assert.Equal(20_000, keys.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal("Wang2020aa", keys[27]);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.Elapsed}");
    }

    [Theory]
    [InlineData("KW  - one\ntwo\nthree four", "one, two, three four")]
    [InlineData("KW  - one; two;\nKW  - three", "one, two, three")]
    [InlineData("KW  - Proteins, blood\nKW  - R&D", @"{Proteins, blood}, R\&D")]
    public void Keywords_are_one_list(string tags, string keywords) => Assert.Equal(keywords, BibOf(tags).First("keywords"));

    [Theory]
    [InlineData("one, {Proteins, blood}, two", "one|Proteins, blood|two")]
    [InlineData("one; two, three; four", "one|two, three|four")]
    public void Keywords_get_a_line_each(string keywords, string lines) =>
        Assert.Equal(lines.Split('|'), RisOf($"@article{{k, keywords = {{{keywords}}}}}").Each("KW"));

    [Theory]
    [InlineData("TY  - BOOK\nT2  - Series\nT3  - Other", "series", "Series")]
    [InlineData("TY  - BOOK\nT3  - Series", "series", "Series")]
    [InlineData("TY  - CHAP\nT2  - Book\nT3  - Series", "series", "Series")]
    [InlineData("TY  - CONF\nTI  - T\nT2  - The Conference\nC3  - Its Proceedings", "booktitle", "Its Proceedings")]
    [InlineData("TY  - JOUR\nJF  - Journal of Examples\nJO  - J. Ex.", "journal", "Journal of Examples")]
    [InlineData("TY  - RPRT\nPB  - NASA", "institution", "NASA")]
    [InlineData("TY  - JOUR\nN2  - Older tag", "abstract", "Older tag")]
    [InlineData("TY  - BOOK\nPP  - Paris", "address", "Paris")]
    [InlineData("TY  - BOOK\nET  - 2nd", "edition", "2nd")]
    [InlineData("Y2  - 12 May 2020", "urldate", "12 May 2020")]
    [InlineData("N1  - One\nN1  - Two", "annote", "One; Two")]
    public void Ris_tags_have_a_bibtex_field(string tags, string field, string value) =>
        Assert.Equal(value, BibOf(tags).First(field));

    [Theory]
    [InlineData("@book{k, title = {T}, series = {LNCS}}", "T2", "LNCS")]
    [InlineData("@inproceedings{k, title = {T}, booktitle = {Proc}, series = {LNCS}}", "T3", "LNCS")]
    [InlineData("@misc{k, title = {T}, howpublished = {Poster}}", "T2", "Poster")]
    [InlineData(@"@misc{k, title = {T}, howpublished = {\url{https://example.com}}}", "T2", "")]
    [InlineData(@"@misc{k, title = {T}, howpublished = {\url{https://example.com}}}", "UR", "https://example.com")]
    [InlineData("@techreport{k, title = {T}, number = {7}, institution = {NASA}}", "SN", "7")]
    [InlineData("@techreport{k, title = {T}, number = {7}, institution = {NASA}}", "PB", "NASA")]
    [InlineData("@article{k, title = {T}, note = {One}, annote = {Two}}", "N1", "One|Two")]
    [InlineData("@article{k, title = {A}, subtitle = {B}}", "TI", "A: B")]
    [InlineData("@article{k, title = {A}, eprint = {1706.03762}, archiveprefix = {arXiv}}", "UR", "https://arxiv.org/abs/1706.03762")]
    [InlineData("@article{k, title = {A}, eprint = {hep-th/9711200v3}}", "UR", "https://arxiv.org/abs/hep-th/9711200v3")]
    [InlineData("@article{k, title = {A}, eprint = {1706.03762}, url = {https://example.com}}", "UR", "https://example.com")]
    [InlineData("@article{k, title = {A}, eprint = {12345678}, eprinttype = {pubmed}}", "UR", "")]
    [InlineData("@article{k, title = {A}, archiveprefix = {arXiv}}", "UR", "")]
    [InlineData("@article{k, title = {A}, urldate = {2020-01-02}}", "Y2", "2020/01/02/")]
    [InlineData(@"@string{jex = ""J. Ex.""} @article{k, title = {A}, journal = jex}", "T2", "J. Ex.")]
    [InlineData(@"@article{k, title = {{\""O}sterreich and {DNA} \& $x^2$}}", "TI", "Österreich and DNA & $x^2$")]
    public void Bibtex_fields_have_a_ris_tag(string entry, string tag, string values) =>
        Assert.Equal(values.Split('|', StringSplitOptions.RemoveEmptyEntries), RisOf(entry).Each(tag));

    [Theory]
    [InlineData("ris", "bib")]
    [InlineData("bib", "ris")]
    public async Task A_file_without_references_fails_and_leaves_no_output(string source, string target)
    {
        var job = await fx.ConvertAsync([Save($"notes.{source}", "just some text")], new Preset { TargetFormat = target });

        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
    }

    [Fact]
    public async Task Files_are_utf8_without_a_byte_order_mark()
    {
        var bib = await File.ReadAllBytesAsync(await ConvertAsync(Save("library.ris", Article), "bib"), TestContext.Current.CancellationToken);
        var ris = await File.ReadAllBytesAsync(await ConvertAsync(Save("library.bib", ToBib(Article)), "ris"), TestContext.Current.CancellationToken);

        Assert.Equal((byte)'@', bib[0]);
        Assert.Equal((byte)'T', ris[0]);
        Assert.Contains("王, 小明", Encoding.UTF8.GetString(ris));
    }
}
