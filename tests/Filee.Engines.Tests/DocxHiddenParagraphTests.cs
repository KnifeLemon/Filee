// A numbered paragraph whose mark and text are hidden showed only its number, such as a blue "1." (#2481).

using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Docx;
using static Filee.Engines.Tests.DocxBuilder;

namespace Filee.Engines.Tests;

public class DocxHiddenParagraphTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Numbered = "<w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr>";
    private const string Hidden = "<w:vanish/>";

    private List<HParagraph> Read(params string[] paragraphs)
    {
        var docx = new DocxBuilder
        {
            Numbering = "<w:abstractNum w:abstractNumId=\"1\"><w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"decimal\"/>" +
                "<w:lvlText w:val=\"%1.\"/></w:lvl></w:abstractNum><w:num w:numId=\"1\"><w:abstractNumId w:val=\"1\"/></w:num>",
        };
        foreach (var paragraph in paragraphs)
            docx.Paragraph(paragraph);
        var dir = fx.NewFolder();
        var document = DocxReader.Read(docx.Save(Path.Combine(dir, "source.docx")), Path.Combine(dir, "media"));
        return document.Sections.SelectMany(s => s.Blocks).OfType<HParagraph>().ToList();
    }

    [Fact]
    public void A_numbered_paragraph_with_hidden_mark_and_text_is_left_out()
    {
        var paragraphs = Read(
            P(R("Body text.")),
            P(R("old item", Hidden), Numbered + $"<w:rPr>{Hidden}</w:rPr>"),
            P("", Numbered + $"<w:rPr>{Hidden}</w:rPr>"),
            P(R("3. Heading")));

        Assert.Equal(2, paragraphs.Count);
        Assert.All(paragraphs, p => Assert.Null(p.List));
    }

    [Fact]
    public void Paragraphs_that_Word_still_shows_stay()
    {
        var paragraphs = Read(
            P(R("old item", Hidden), Numbered), // the mark isn't hidden: Word shows the number
            P(R("visible"), Numbered + $"<w:rPr>{Hidden}</w:rPr>"));

        Assert.Equal(2, paragraphs.Count);
        Assert.All(paragraphs, p => Assert.NotNull(p.List));
    }

    [Fact]
    public void A_visible_page_break_in_a_paragraph_with_a_hidden_mark_still_breaks()
    {
        var hidden = $"<w:rPr>{Hidden}</w:rPr>";
        var paragraphs = Read(
            P(R("First page.")),
            P("<w:r><w:br w:type=\"page\"/></w:r>", hidden),
            P(R("Second page.")),
            P($"<w:r><w:rPr>{Hidden}</w:rPr><w:br w:type=\"page\"/></w:r>", hidden),
            P(R("Still the second page.")));

        // A paragraph that ends at its page break leaves nothing on the new page: the next one starts it.
        Assert.Equal(3, paragraphs.Count);
        Assert.Equal([false, true, false], paragraphs.Select(p => p.PageBreakBefore));
    }
}
