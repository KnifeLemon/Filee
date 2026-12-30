// RIS references (.ris, #2386) → CSV with the built-in data engine, and on to XLSX and JSON: the tags different programs
// use for the same thing, repeated tags, values over several lines, dates, page ranges and files without references.

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Data;

namespace Filee.Engines.Tests;

public class RisReferencesTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Article = """
        TY  - JOUR
        AU  - Lovelace, Ada
        AU  - 王, 小明
        TI  - Notes, on "engines"
        T2  - Journal of Examples
        JA  - J. Ex.
        PY  - 2019
        DA  - 2019/05/01/
        VL  - 12
        IS  - 3
        SP  - 3
        EP  - 12
        SN  - 1234-5678
        DO  - 10.1000/example
        UR  - https://example.com/a
        KW  - engines
        KW  - notes
        AB  - First line
        second line.
        ER  - 
        """;

    /// <summary>The only reference of <paramref name="ris"/>, by column.</summary>
    private static Dictionary<string, string> Single(string ris)
    {
        var rows = RisReferences.ToRows(RisReferences.Read(ris)).ToList();
        Assert.Equal(2, rows.Count);
        return rows[0].Zip(rows[1]).ToDictionary(p => p.First, p => p.Second);
    }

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

        Assert.Equal("JOUR", row["Type"]);
        Assert.Equal("Notes, on \"engines\"", row["Title"]);
        Assert.Equal("Lovelace, Ada; 王, 小明", row["Authors"]);
        Assert.Equal("2019", row["Year"]);
        Assert.Equal("2019-05-01", row["Date"]);
        Assert.Equal("Journal of Examples", row["Publication"]);
        Assert.Equal("12", row["Volume"]);
        Assert.Equal("3", row["Issue"]);
        Assert.Equal("3–12", row["Pages"]);
        Assert.Equal("1234-5678", row["ISSN / ISBN"]);
        Assert.Equal("10.1000/example", row["DOI"]);
        Assert.Equal("https://example.com/a", row["URL"]);
        Assert.Equal("engines; notes", row["Keywords"]);
        Assert.Equal("First line second line.", row["Abstract"]);
    }

    [Fact]
    public void The_older_tags_of_other_programs_fill_the_same_columns()
    {
        var row = Single("TY  - JOUR\nT1  - Title\nA1  - Author, A.\nY1  - 2004/3//Spring\nJO  - Journal\nN2  - Summary\nER  -");

        Assert.Equal(("Title", "Author, A.", "2004", "2004-03", "Journal", "Summary"),
            (row["Title"], row["Authors"], row["Year"], row["Date"], row["Publication"], row["Abstract"]));
    }

    [Theory]
    [InlineData("TY  - BOOK\nBT  - The Book\nER  - ", "The Book", "")]
    [InlineData("TY  - CHAP\nTI  - A Chapter\nBT  - The Book\nER  - ", "A Chapter", "The Book")]
    public void BT_is_the_title_of_a_book_and_the_publication_of_a_chapter(string ris, string title, string publication)
    {
        var row = Single(ris);

        Assert.Equal((title, publication), (row["Title"], row["Publication"]));
    }

    [Theory]
    [InlineData("SP  - 3\nEP  - 12", "3–12")]
    [InlineData("SP  - 3-12", "3–12")]
    [InlineData("SP  - 3-12\nEP  - 12", "3–12")]
    [InlineData("SP  - 4-1\nEP  - 4-15", "4-1–4-15")]
    [InlineData("SP  - e1004\nEP  - ", "e1004")]
    [InlineData("SP  - 7\nEP  - 7", "7")]
    [InlineData("EP  - 12", "12")]
    public void Pages_are_one_range(string tags, string pages) =>
        Assert.Equal(pages, Single($"TY  - JOUR\n{tags}\nER  - ")["Pages"]);

    [Theory]
    [InlineData("PY  - 2019", "2019", "")]
    [InlineData("PY  - 2019///", "2019", "")]
    [InlineData("PY  - 2019/11/", "2019", "2019-11")]
    [InlineData("PY  - 2019\nDA  - 2019-11-05", "2019", "2019-11-05")]
    [InlineData("PY  - in press", "in press", "")]
    public void A_date_is_kept_as_far_as_it_is_given(string tags, string year, string date)
    {
        var row = Single($"TY  - JOUR\n{tags}\nER  - ");

        Assert.Equal((year, date), (row["Year"], row["Date"]));
    }

    [Fact]
    public void Lines_after_a_keyword_are_keywords_and_both_author_tags_are_one_list()
    {
        var row = Single("TY  - JOUR\nA1  - Z, First\nAU  - A, Second\nKW  - blood\ncell line\n\nrat\nAB  - One\ntext\nER  - ");

        Assert.Equal(("blood; cell line; rat", "One text", "Z, First; A, Second"), (row["Keywords"], row["Abstract"], row["Authors"]));
    }

    [Fact]
    public void Very_many_lines_without_a_tag_are_joined_quickly()
    {
        var lines = string.Concat(Enumerable.Repeat("another line of the abstract\n", 200_000));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var reference = Assert.Single(RisReferences.Read("TY  - JOUR\nAB  - First\n" + lines + "ER  - \n"));
        Assert.StartsWith("First another line of the abstract another", reference.First("AB"), StringComparison.Ordinal);
        Assert.Equal("First".Length + 200_000 * " another line of the abstract".Length, reference.First("AB").Length);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"took {watch.Elapsed}");
    }

    [Fact]
    public void References_are_told_apart_without_an_end_line_and_text_between_them_is_ignored()
    {
        var references = RisReferences.Read("Provider: Example\r\n\r\nTY  - JOUR\r\nTI  - One\r\nTY  - BOOK\r\nTI  - Two\r\nER  -\r\nstray\r\n\r\nTY  - RPRT\r\nTI  - Three");

        Assert.Equal(["One", "Two", "Three"], references.Select(r => r.First("TI")));
    }

    [Fact]
    public async Task A_file_becomes_a_csv_with_one_row_per_reference()
    {
        var input = Save("library.ris", [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Article + "\nTY  - BOOK\nTI  - Second\nER  - \n")]);

        var lines = (await File.ReadAllTextAsync(await ConvertAsync(input, "csv"), TestContext.Current.CancellationToken))
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(3, lines.Length);
        Assert.Equal(string.Join(',', RisReferences.Columns), lines[0].TrimStart('\uFEFF'));
        Assert.StartsWith("JOUR,\"Notes, on \"\"engines\"\"\",\"Lovelace, Ada; 王, 小明\",", lines[1]);
        Assert.StartsWith("BOOK,Second,", lines[2]);
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("json")]
    public async Task It_goes_on_to_spreadsheets_and_data_through_csv(string target)
    {
        var output = await ConvertAsync(Save("library.ris", Encoding.UTF8.GetBytes(Article)), target);

        Assert.True(new FileInfo(output).Length > 0);
        if (target == "json")
            Assert.Contains("10.1000/example", await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_file_without_references_fails_and_leaves_no_output()
    {
        var input = Save("notes.ris", Encoding.UTF8.GetBytes("just some text"));

        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "csv" });

        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
    }
}
