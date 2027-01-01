// HWPX text extraction with Unhwp: a table nested in a cell, a floating picture with text after its caption (issue
// #2081), and text next to a page header, a note or a text box. The input of the first two is the Hangul-style package
// HwpxReaderTests builds, which carries both shapes.

using System.IO.Compression;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Hwp;

namespace Filee.Engines.Tests;

public class UnhwpHwpxTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private async Task<string> ConvertAsync(string hwpx, string target)
    {
        var job = await fx.ConvertAsync([hwpx], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return (await File.ReadAllTextAsync(job.Outputs.Single(), TestContext.Current.CancellationToken)).ReplaceLineEndings("\n");
    }

    private void SkipUnlessUnhwp()
    {
        var status = fx.Catalog.StatusOf(fx.Converters.Single(c => c.Id == "unhwp"));
        Assert.SkipUnless(status.IsAvailable, $"unhwp not available ({status.ReasonKey})");
    }

    [Theory]
    [InlineData("txt")]
    [InlineData("md")]
    [InlineData("html")]
    public async Task Nested_table_keeps_the_cells_of_the_inner_table(string target)
    {
        SkipUnlessUnhwp();

        var output = await ConvertAsync(HwpxReaderTests.HangulStylePackage(fx.NewFolder()), target);

        Assert.Contains("안쪽", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_captioned_pictures_keep_their_order(bool oneRun)
    {
        SkipUnlessUnhwp();

        var output = await ConvertAsync(HwpxReaderTests.HangulStylePackage(fx.NewFolder(), twoCaptions: true, oneRun), "txt");

        var first = output.IndexOf("그림 설명", StringComparison.Ordinal);
        var second = output.IndexOf("둘째 그림 설명", StringComparison.Ordinal);
        Assert.True(first >= 0 && second > first, $"captions are missing or reversed:{Environment.NewLine}{output}");
    }

    [Theory]
    [InlineData("txt", false)]
    [InlineData("md", false)]
    [InlineData("html", false)]
    [InlineData("txt", true)] // the text after the picture is in the picture's own run
    [InlineData("md", true)]
    [InlineData("html", true)]
    public async Task Floating_picture_caption_follows_the_complete_anchor_sentence(string target, bool oneRun)
    {
        SkipUnlessUnhwp();

        var output = await ConvertAsync(HwpxReaderTests.HangulStylePackage(fx.NewFolder(), oneRun: oneRun), target);

        foreach (var expected in new[] { "그림 앞", "그림 뒤", "그림 설명", "설명 둘째 줄" })
            Assert.Contains(expected, output, StringComparison.Ordinal);
        Assert.True(output.IndexOf("그림 뒤", StringComparison.Ordinal) < output.IndexOf("그림 설명", StringComparison.Ordinal),
            $"the caption should follow the anchor paragraph:{Environment.NewLine}{output}");
    }

    /// <summary>
    /// A page header or footer sits in the first paragraph of its section, a note or a text box in the middle of one:
    /// Unhwp ended the paragraph there, so a Word file with a footer lost its title.
    /// </summary>
    [Theory]
    [InlineData("txt")]
    [InlineData("md")]
    [InlineData("html")]
    public async Task Text_after_a_page_header_a_note_or_a_text_box_is_kept(string target)
    {
        SkipUnlessUnhwp();
        static string Note(int id) => $"<w:r><w:footnoteReference w:id=\"{id}\"/></w:r>";
        const string Column = "<wp:positionH relativeFrom=\"column\"><wp:posOffset>0</wp:posOffset></wp:positionH>";
        const string Paragraph = "<wp:positionV relativeFrom=\"paragraph\"><wp:posOffset>0</wp:posOffset></wp:positionV>";
        var box = "<wps:wsp><wps:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"1828800\" cy=\"914400\"/></a:xfrm><a:prstGeom prst=\"rect\"/></wps:spPr><wps:txbx><w:txbxContent>"
            + DocxBuilder.P(DocxBuilder.R("Box text")) + "</w:txbxContent></wps:txbx><wps:bodyPr/></wps:wsp>";
        var docx = new DocxBuilder();
        docx.Footnotes(string.Concat(Enumerable.Range(1, 3).Select(id => $"<w:footnote w:id=\"{id}\">" + DocxBuilder.P(DocxBuilder.R($"Note {id}")) + "</w:footnote>")));
        docx.Paragraph(DocxBuilder.P(DocxBuilder.R("Annual report")))
            .Paragraph(DocxBuilder.P(DocxBuilder.R("Before the notes") + Note(1) + DocxBuilder.R(", between them") + Note(2) + DocxBuilder.R(", after them.")))
            .Paragraph(DocxBuilder.P(DocxBuilder.R("Before the box") + DocxBuilder.Anchor(DocxBuilder.ShapeUri, box, 1828800, 914400, Column, Paragraph) + DocxBuilder.R(", after the box.")))
            .Paragraph("<w:tbl><w:tblPr/><w:tblGrid><w:gridCol w:w=\"4000\"/><w:gridCol w:w=\"4000\"/></w:tblGrid><w:tr><w:tc>"
                + DocxBuilder.P(DocxBuilder.R("Cell") + Note(3) + DocxBuilder.R(" end")) + "</w:tc><w:tc>" + DocxBuilder.P(DocxBuilder.R("Next cell")) + "</w:tc></w:tr></w:tbl>")
            .Paragraph(DocxBuilder.P(""));
        docx.SectionProperties = $"<w:headerReference w:type=\"default\" r:id=\"{docx.Header(DocxBuilder.P(DocxBuilder.R("Page header")))}\"/>"
            + $"<w:footerReference w:type=\"default\" r:id=\"{docx.Footer(DocxBuilder.P(DocxBuilder.R("Page footer")))}\"/>";
        var hwpx = (await fx.ConvertAsync([docx.Save(Path.Combine(fx.NewFolder(), "report.docx"))], new Preset { TargetFormat = "hwpx" })).Outputs.Single();

        var output = (await ConvertAsync(hwpx, target)).Replace(@"\[", "[", StringComparison.Ordinal).Replace(@"\]", "]", StringComparison.Ordinal); // Markdown

        var from = 0;
        foreach (var expected in new[] { "Annual report", "Before the notes[1], between them[2], after them.", "[1] Note 1", "[2] Note 2", "Before the box, after the box.", "Box text", "Cell[3] end", "[3] Note 3", "Next cell" })
        {
            var at = output.IndexOf(expected, from, StringComparison.Ordinal);
            Assert.True(at >= 0, $"\"{expected}\" is missing or not in its place:{Environment.NewLine}{output}");
            from = at + expected.Length;
        }
        Assert.DoesNotContain("Page header", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Page footer", output, StringComparison.Ordinal);
    }

    /// <summary>
    /// What Unhwp gets to read: [1] and [2] stand for captioned pictures, and the expected paragraphs are separated by "|".
    /// </summary>
    [Theory]
    [InlineData("<hp:run><hp:t>before </hp:t>[1]</hp:run><hp:run><hp:t>after</hp:t></hp:run>", "before after|caption 1")]
    [InlineData("<hp:run><hp:t>before </hp:t>[1]<hp:t>after</hp:t></hp:run>", "before after|caption 1")]
    [InlineData("<hp:run>[1]<hp:t>middle</hp:t>[2]</hp:run>", "middle|caption 1|caption 2")] // the second keeps its place behind the first
    [InlineData("<hp:run><hp:t>before</hp:t>[1]</hp:run>", null)] // nothing follows: Unhwp keeps both as they are
    [InlineData("<hp:run><hp:t>before</hp:t>[1]<hp:t> </hp:t></hp:run>", null)]
    public void Captions_move_behind_the_paragraph_when_text_follows_the_picture(string runs, string? expected)
    {
        static string Picture(int number) =>
            $"<hp:pic><hp:caption><hp:subList><hp:p><hp:run><hp:t>caption {number}</hp:t></hp:run></hp:p></hp:subList></hp:caption></hp:pic>";

        Assert.Equal(expected, MovedOut(runs.Replace("[1]", Picture(1), StringComparison.Ordinal).Replace("[2]", Picture(2), StringComparison.Ordinal)));
    }

    /// <summary>
    /// The same for the other paragraphs 한글 nests in one: {header}, {comment} and {memo} are left out, a {note}, a {box}
    /// (with a caption, and a note in it) or a {group} of text boxes follows the paragraph.
    /// </summary>
    [Theory]
    [InlineData("<hp:run>{header}</hp:run><hp:run><hp:t>title</hp:t></hp:run>", "title")]
    [InlineData("<hp:run><hp:t>a</hp:t>{comment}<hp:t>b</hp:t></hp:run>", "ab")]
    [InlineData("<hp:run><hp:t>a</hp:t>{memo}<hp:t>b</hp:t></hp:run>", "ab")]
    [InlineData("<hp:run><hp:t>a</hp:t>{note}<hp:t>b</hp:t></hp:run><hp:run>{note}</hp:run>", "a[1]b[2]|[1] note|[2] note")]
    [InlineData("<hp:run><hp:t>a</hp:t>{box}<hp:t>b</hp:t>{note}</hp:run>", "ab[2]|box[1]|[1] note|box caption|[2] note")]
    [InlineData("<hp:run><hp:t>a</hp:t>{group}<hp:t>b</hp:t></hp:run>", "ab|box 1|box 2")]
    [InlineData("<hp:run><hp:t>a</hp:t>{group}</hp:run>", "a|box 1|box 2")] // Unhwp would join "a" and "box 1" to one word
    [InlineData("<hp:run>{group}</hp:run>", null)] // nothing beside them: Unhwp reads them as they are
    public void Nested_paragraphs_leave_the_text_beside_them_whole(string runs, string? expected)
    {
        static string List(string runs) => $"<hp:subList><hp:p>{runs}</hp:p></hp:subList>";
        static string Text(string text) => $"<hp:run><hp:t>{text}</hp:t></hp:run>";
        static string Box(string runs, string caption = "") => $"<hp:rect><hp:drawText>{List(runs)}</hp:drawText>{caption}</hp:rect>";
        var note = "<hp:ctrl><hp:footNote>" + List("<hp:run><hp:ctrl><hp:autoNum numType=\"FOOTNOTE\"/></hp:ctrl><hp:t> note</hp:t></hp:run>") + "</hp:footNote></hp:ctrl>";

        Assert.Equal(expected, MovedOut(runs
            .Replace("{header}", $"<hp:ctrl><hp:header>{List(Text("header") + "<hp:run>{note}</hp:run>")}</hp:header></hp:ctrl>", StringComparison.Ordinal)
            .Replace("{comment}", $"<hp:ctrl><hp:hiddenComment>{List(Text("comment"))}</hp:hiddenComment></hp:ctrl>", StringComparison.Ordinal)
            .Replace("{memo}", $"<hp:ctrl><hp:fieldBegin type=\"MEMO\">{List(Text("memo"))}</hp:fieldBegin></hp:ctrl>", StringComparison.Ordinal)
            .Replace("{box}", Box("<hp:run><hp:t>box</hp:t>{note}</hp:run>", $"<hp:caption>{List(Text("box caption"))}</hp:caption>"), StringComparison.Ordinal)
            .Replace("{group}", $"<hp:container>{Box(Text("box 1"))}{Box(Text("box 2"))}</hp:container>", StringComparison.Ordinal)
            .Replace("{note}", note, StringComparison.Ordinal)));
    }

    /// <summary>The paragraphs of the copy Unhwp gets of a section with one paragraph, separated by "|"; null without a copy.</summary>
    private string? MovedOut(string runs)
    {
        var dir = fx.NewFolder();
        var hwpx = Path.Combine(dir, "captions.hwpx");
        using (var zip = ZipFile.Open(hwpx, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("Contents/section0.xml").Open()))
        {
            writer.Write("<hs:sec xmlns:hs=\"http://www.hancom.co.kr/hwpml/2011/section\" xmlns:hp=\"http://www.hancom.co.kr/hwpml/2011/paragraph\"><hp:p>"
                + runs + "</hp:p></hs:sec>");
        }

        if (UnhwpCaptions.MoveOut(hwpx, dir) is not { } copy)
            return null;
        using var read = ZipFile.OpenRead(copy);
        using var section = read.GetEntry("Contents/section0.xml")!.Open();
        return string.Join("|", XDocument.Load(section, LoadOptions.PreserveWhitespace).Root!.Elements()
            .Select(p => string.Concat(p.Descendants().Where(e => e.Name.LocalName == "t").Select(t => t.Value))));
    }
}
