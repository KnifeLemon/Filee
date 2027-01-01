// Blank lines between paragraphs in HWP / HWPX → TXT (#2384): an empty paragraph is a blank line, as many as there were,
// in HWP too (Unhwp skips them there), and the empty paragraphs at the edges of table cells add none between the rows.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Hwp;
using Filee.Engines.Hwp.Hwpx;

namespace Filee.Engines.Tests;

public class UnhwpBlankLineTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Expected = "First.\n\nSecond.\n\n\n\nThird.\n\nr1a\n\nr1b\nr2a\nr2b\nEnd.";

    private static HParagraph Paragraph(string text)
    {
        var paragraph = new HParagraph();
        if (text.Length > 0)
            paragraph.Inlines.Add(new HText(text, default));
        return paragraph;
    }

    /// <summary>1 and 3 empty paragraphs between text, and a table whose cells start or end with empty ones.</summary>
    private static string Hwpx(string folder)
    {
        var table = new HTable { ColumnCount = 1 };
        foreach (var texts in new[] { new[] { "", "r1a", "", "r1b", "" }, ["", "r2a", "r2b", "", ""] })
        {
            var cell = new HCell();
            cell.Blocks.AddRange(texts.Select(Paragraph));
            var row = new HRow();
            row.Cells.Add(cell);
            table.Rows.Add(row);
        }
        var section = new HSection();
        section.Blocks.AddRange([Paragraph("First."), Paragraph(""), Paragraph("Second."), Paragraph(""), Paragraph(""), Paragraph(""),
            Paragraph("Third."), table, Paragraph("End.")]);
        var document = new HDocument();
        document.Sections.Add(section);
        var path = Path.Combine(folder, "blank.hwpx");
        HwpxWriter.Write(document, path);
        return path;
    }

    private async Task<string> ConvertAsync(string input, string target)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return job.Outputs.Single();
    }

    private async Task<string> TextAsync(string input) =>
        (await File.ReadAllTextAsync(await ConvertAsync(input, "txt"), TestContext.Current.CancellationToken)).ReplaceLineEndings("\n").Trim();

    private void SkipUnless(string engine)
    {
        var status = fx.Catalog.StatusOf(fx.Converters.Single(c => c.Id == engine));
        Assert.SkipUnless(status.IsAvailable, $"{engine} not available ({status.ReasonKey})");
    }

    [Fact]
    public async Task Hwpx_text_keeps_each_blank_line_and_none_between_table_rows()
    {
        SkipUnless("unhwp");

        Assert.Equal(Expected, await TextAsync(Hwpx(fx.NewFolder())));
    }

    [Fact]
    public async Task Hwp_text_keeps_the_blank_lines_unhwp_skips()
    {
        SkipUnless("unhwp");
        SkipUnless("rhwp");
        var hwp = await ConvertAsync(Hwpx(fx.NewFolder()), "hwp");

        Assert.Equal(Expected, await TextAsync(hwp));
    }

    /// <summary>Unhwp writes the notes of an HWP without numbers, so those of rhwp's copy have none either.</summary>
    [Theory]
    [InlineData("First", "First\n Note\n\nSecond.")]
    [InlineData("First, and on.", "First, and on.\n Note\n\nSecond.")]
    public async Task Hwp_text_with_a_note_keeps_the_blank_lines(string paragraph, string expected)
    {
        SkipUnless("unhwp");
        SkipUnless("rhwp");
        var note = new HNote(endnote: false);
        note.Blocks.Add(Paragraph("Note"));
        var first = Paragraph("First");
        first.Inlines.Add(note);
        if (paragraph["First".Length..] is { Length: > 0 } after)
            first.Inlines.Add(new HText(after, default));
        var section = new HSection();
        section.Blocks.AddRange([first, Paragraph(""), Paragraph("Second.")]);
        var document = new HDocument();
        document.Sections.Add(section);
        var hwpx = Path.Combine(fx.NewFolder(), "note.hwpx");
        HwpxWriter.Write(document, hwpx);

        Assert.Equal(expected, await TextAsync(await ConvertAsync(hwpx, "hwp")));
    }

    [Theory]
    [InlineData("a b\nc", "ab\n\n\nc", true)]
    [InlineData("a\nb", "a\nb\nc", false)]
    [InlineData("a\nb", "a\nB", false)]
    public void Only_spaces_and_line_ends_may_differ(string own, string copy, bool same) =>
        Assert.Equal(same, UnhwpConverter.SameText(own, copy));
}
