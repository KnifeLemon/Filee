// Chinese text on slides as PowerPoint and WPS set it (issue #2337): no space between Chinese text and Latin letters or
// digits, a justified line spread between its characters (not over the spaces it starts with), commas and full stops
// hanging past the line's end; and text effects of a layout's placeholder, which only count where a slide takes them.
// Laid out with the Noto fonts of build/fetch-fonts.ps1 (RepositoryFonts); without them the tests skip.

using System.IO.Compression;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Rendering;
using Filee.Engines.Slides;
using Filee.Engines.Typesetting;

namespace Filee.Engines.Tests;

public sealed class SlideEastAsianTextTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Fonts = "<a:rPr lang=\"zh-CN\" sz=\"2000\"><a:latin typeface=\"Noto Sans\"/><a:ea typeface=\"Noto Sans SC\"/></a:rPr>";
    private const string NoInsets = "<a:bodyPr wrap=\"square\" lIns=\"0\" tIns=\"0\" rIns=\"0\" bIns=\"0\"><a:noAutofit/></a:bodyPr>";
    private const float Tolerance = 0.1f;

    /// <summary>The characters of each line of a text box <paramref name="width"/> pt wide, with where they start.</summary>
    private List<List<(char Char, float X)>> Lines(string text, double width, string paragraph)
    {
        var fonts = RepositoryFonts.Load();
        Assert.SkipUnless(fonts.Has(RepositoryFonts.Latin) && fonts.Has(RepositoryFonts.Chinese),
            "Noto Sans and Noto Sans SC are not in src/Filee.App/Assets/Fonts (build/fetch-fonts.ps1)");
        var deck = new SlideDeckBuilder();
        deck.Slide(deck.TextBox(100, 100, width, 300, SlideDeckBuilder.Paragraph(text, paragraph, Fonts), NoInsets));
        var path = deck.Save(Path.Combine(fx.NewFolder(), "deck.pptx"));
        using var shaper = new Shaper();
        using var renderer = new SlideRenderer(new FontResolver(fonts), shaper);
        var page = renderer.Render(PptxSlideReader.Read(path, cancellationToken: TestContext.Current.CancellationToken))[0];
        return [.. page.Items.OfType<GlyphItem>().Select(i => i.Run)
            .SelectMany(r => r.Clusters.Select((c, g) => (Char: r.Text[c], r.Positions[g].X, r.Positions[g].Y)))
            .GroupBy(g => MathF.Round(g.Y)).OrderBy(g => g.Key).Select(l => l.OrderBy(g => g.X).Select(g => (g.Char, g.X)).ToList())];
    }

    private static string Text(IEnumerable<(char Char, float X)> line) => string.Concat(line.Select(g => g.Char));

    [Fact]
    public void Chinese_text_gets_no_space_beside_digits_and_letters()
    {
        var line = Assert.Single(Lines("襟3江ou越", 400, ""));

        Assert.Equal(20, line[1].X - line[0].X, Tolerance);
        Assert.Equal(20 * 0.572f, line[2].X - line[1].X, Tolerance);
        Assert.Equal(20, line[3].X - line[2].X, Tolerance);
    }

    [Fact]
    public void A_justified_line_keeps_the_spaces_it_starts_with()
    {
        // Two spaces (the paragraph's indent) and 12 characters leave a line of 13.4 characters 0.9 of one short: it goes
        // between all characters, not into the spaces, which made the indent twice as wide.
        var lines = Lines("  " + new string('遥', 30), 13.4 * 20, "<a:pPr algn=\"just\"/>");

        Assert.Equal("  " + new string('遥', 12), Text(lines[0]));
        var indent = 2 * 20 * 0.26f;
        Assert.InRange(lines[0][2].X - lines[0][0].X, indent, indent + 3.5f);
        Assert.Equal(lines[0][5].X - lines[0][4].X, lines[0][13].X - lines[0][12].X, Tolerance);
        Assert.Equal(13.4f * 20, lines[0][13].X + 20 - lines[0][0].X, 0.5f);
    }

    [Theory]
    [InlineData("just", "1", "遥襟甫畅逸兴遄飞。")]
    [InlineData("l", "1", "遥襟甫畅逸兴遄飞。")]
    [InlineData("l", "0", "遥襟甫畅逸兴遄")]
    public void Punctuation_hangs_past_the_line_where_the_paragraph_says_so(string align, string hanging, string first)
    {
        var lines = Lines("遥襟甫畅逸兴遄飞。爽籁发而清风生", 8.1 * 20, $"<a:pPr algn=\"{align}\" hangingPunct=\"{hanging}\"/>");

        Assert.Equal(first, Text(lines[0]));
    }

    [Fact]
    public void A_closing_bracket_hangs_too()
    {
        // A bracket here: Noto Sans' quotes are narrow.
        Assert.Equal("公元年《滕王阁》", Text(Assert.Single(Lines("公元年《滕王阁》", 7.3 * 20, "<a:pPr hangingPunct=\"1\"/>"))));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("<a:effectLst/>", false)]
    public void A_layouts_text_shadow_counts_only_where_a_slides_text_takes_it(string effects, bool counts)
    {
        // WPS's templates give their titles a shadow, and its slides' titles an empty effect list.
        var deck = new SlideDeckBuilder();
        deck.Slide(deck.Placeholder("ctrTitle", SlideDeckBuilder.Paragraph("Title", "", $"<a:rPr lang=\"en-US\">{effects}</a:rPr>")), SlideDeckBuilder.Layout.Title);
        var path = deck.Save(Path.Combine(fx.NewFolder(), "deck.pptx"));
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("ppt/slideLayouts/slideLayout", StringComparison.Ordinal)).ToList())
            {
                string xml;
                using (var reader = new StreamReader(entry.Open()))
                    xml = reader.ReadToEnd();
                var at = xml.IndexOf("type=\"ctrTitle\"", StringComparison.Ordinal);
                if (at < 0)
                    continue;
                const string Shadow = "<a:lstStyle><a:lvl1pPr><a:defRPr><a:effectLst><a:outerShdw blurRad=\"38100\" dist=\"38100\" dir=\"2700000\"><a:srgbClr val=\"000000\"/></a:outerShdw></a:effectLst></a:defRPr></a:lvl1pPr></a:lstStyle>";
                var style = xml.IndexOf("<a:lstStyle", at, StringComparison.Ordinal);
                var end = xml.IndexOf(xml[style..].StartsWith("<a:lstStyle/>", StringComparison.Ordinal) ? "/>" : "</a:lstStyle>", style, StringComparison.Ordinal);
                xml = xml[..style] + Shadow + xml[(end + (xml[end] == '/' ? 2 : "</a:lstStyle>".Length))..];
                var name = entry.FullName;
                entry.Delete();
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(xml);
            }
        }

        Assert.Null(SlideCapabilities.FirstUnsupported(path, TestContext.Current.CancellationToken));
        var title = PptxSlideReader.Read(path, cancellationToken: TestContext.Current.CancellationToken).Slides[0].Elements.OfType<SlideShape>().Single(s => s.Text is not null);
        var run = title.Text!.Paragraphs[0].Inlines.OfType<HText>().Single();
        Assert.Equal(counts, run.Format.Layout?.Effects?.Shadow is not null);
    }
}
