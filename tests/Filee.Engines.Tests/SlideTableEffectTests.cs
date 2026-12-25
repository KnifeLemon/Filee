// Effects of tables, slide backgrounds and equations, bevelled table cells and the fill behind a table's cells: read,
// drawn, kept by the PPTX writer and made pictures by the ODP writer. Every deck is built in code; pictures are drawn at
// 72 dpi, so a pixel is a point.

using System.Diagnostics;
using System.IO.Compression;
using System.Xml.Linq;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Odf.Draw;
using Filee.Engines.Slides;
using SkiaSharp;
using static Filee.Engines.Tests.SlideDeckBuilder;

namespace Filee.Engines.Tests;

public sealed class SlideTableEffectTests : IDisposable
{
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";

    private const string HardShadow = "<a:effectLst><a:outerShdw dist=\"254000\" dir=\"0\"><a:srgbClr val=\"FF0000\"/></a:outerShdw></a:effectLst>";
    private const string Blue = "<a:solidFill><a:srgbClr val=\"4472C4\"/></a:solidFill>";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"filee-table-effects-{Guid.NewGuid():N}");

    public SlideTableEffectTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Save(string shapes, string? background = null) =>
        new SlideDeckBuilder().Slide(shapes, background: background).Save(Path.Combine(_folder, $"{Guid.NewGuid():N}.pptx"));

    /// <summary>A deck the check has nothing against and whose note is empty.</summary>
    private SlideDeck Read(string shapes, string? background = null)
    {
        var path = Save(shapes, background);
        Assert.Null(SlideCapabilities.FirstUnsupported(path, Token));
        var deck = PptxSlideReader.Read(path, cancellationToken: Token, leftOut: true);
        Assert.Empty(deck.LeftOut);
        return deck;
    }

    private static SlideTable TableOf(SlideDeck deck) => deck.Slides[0].Elements.OfType<SlideTable>().Single();

    /// <summary>Two rows of two 100 × 50 cells at 100, 100, filled as told.</summary>
    private static string Grid(string tblPr, string tcPr = $"<a:tcPr>{Blue}</a:tcPr>") =>
        new SlideDeckBuilder().Table(100, 100, [100, 100], 50, [Cell("a", tcPr) + Cell("b", tcPr), Cell("c", tcPr) + Cell("d", tcPr)], tblPr);

    private static SKBitmap Picture(SlideDeck deck) => SlideOutput.ToBitmaps(deck, 72, [0], Token).Single();

    private SlideDeck AsPptx(SlideDeck deck, out XElement slide)
    {
        var path = Path.Combine(_folder, $"{Guid.NewGuid():N}.pptx");
        PptxDeckWriter.Write(deck, path, cancellationToken: Token);
        slide = Part(path, "ppt/slides/slide1.xml");
        return PptxSlideReader.Read(path, cancellationToken: Token);
    }

    private SlideDeck AsOdp(SlideDeck deck, out XElement content)
    {
        var path = Path.Combine(_folder, $"{Guid.NewGuid():N}.odp");
        OdpWriter.Write(deck, path, cancellationToken: Token);
        Assert.Null(OdfDrawReader.FirstUnsupported(path, Token));
        content = Part(path, "content.xml");
        return OdfDrawReader.Read(path, cancellationToken: Token);
    }

    private static XElement Part(string package, string name)
    {
        using var zip = ZipFile.OpenRead(package);
        using var stream = zip.GetEntry(name)!.Open();
        return XDocument.Load(stream).Root!;
    }

    private static bool Red(SKColor c) => c is { Red: > 200, Green: < 90, Blue: < 90 };

    // ───────────────────────── Tables ─────────────────────────

    [Fact]
    public void A_table_casts_a_shadow_as_a_whole_in_every_format()
    {
        var deck = Read(Grid($"<a:tblPr>{HardShadow}</a:tblPr>"));
        Assert.NotNull(TableOf(deck).Effects?.Shadow);
        void Shaded(SlideDeck drawn)
        {
            using var picture = Picture(drawn);
            // 20 pt to the right of the table, and nowhere else.
            Assert.True(Red(picture.GetPixel(310, 150)));
            Assert.False(Red(picture.GetPixel(325, 150)));
            Assert.False(Red(picture.GetPixel(200, 205)));
            Assert.Equal(new SKColor(0x44, 0x72, 0xC4), picture.GetPixel(180, 140));
        }
        Shaded(deck);
        Shaded(AsPptx(deck, out var slide));
        Assert.Equal("effectLst", slide.Descendants(A + "tblPr").Single().Elements().First().Name.LocalName);
        Shaded(AsOdp(deck, out var content));
        Assert.Single(content.Descendants(Table + "table"));
        Assert.False(OdpWriter.LosesEffects(deck));
    }

    [Fact]
    public void A_reflection_hangs_below_the_table_as_tall_as_its_rows_grew()
    {
        const string Mirror = "<a:tblPr><a:effectLst><a:reflection stA=\"100000\" endA=\"100000\" endPos=\"100000\" dir=\"5400000\" sy=\"-100000\" algn=\"bl\"/></a:effectLst></a:tblPr>";
        // One row asks for 10 pt and gets the room its text needs.
        var deck = Read(new SlideDeckBuilder().Table(100, 100, [200], 10, [Cell("text", $"<a:tcPr>{Blue}</a:tcPr>")], Mirror));
        using var picture = Picture(deck);
        var tall = Enumerable.Range(101, 200).TakeWhile(y => picture.GetPixel(290, y) != SKColors.White).Count();
        // A line of 18 pt text with its insets is near 29 pt, twice with the reflection.
        Assert.InRange(tall, 50, 70);
    }

    [Fact]
    public void Soft_edges_change_the_table_itself_and_are_named_for_an_odp()
    {
        var deck = Read(Grid("<a:tblPr><a:effectLst><a:softEdge rad=\"254000\"/></a:effectLst></a:tblPr>"));
        using var picture = Picture(deck);
        Assert.True(picture.GetPixel(103, 103).Red > 200);
        Assert.True(picture.GetPixel(180, 140).Red < 120);
        Assert.True(OdpWriter.LosesEffects(deck));
    }

    [Fact]
    public void A_table_has_a_fill_behind_all_cells()
    {
        var deck = Read(Grid($"<a:tblPr><a:solidFill><a:srgbClr val=\"70AD47\"/></a:solidFill>{HardShadow}</a:tblPr>", "<a:tcPr><a:noFill/></a:tcPr>"));
        Assert.Equal(new SolidFill(new SKColor(0x70, 0xAD, 0x47)), TableOf(deck).Fill);
        foreach (var drawn in new[] { deck, AsPptx(deck, out _), AsOdp(deck, out _) })
        {
            using var picture = Picture(drawn);
            Assert.Equal(new SKColor(0x70, 0xAD, 0x47), picture.GetPixel(180, 140));
            Assert.True(Red(picture.GetPixel(310, 150)));
        }
    }

    [Theory]
    [InlineData("circle")]
    [InlineData("divot")]
    [InlineData("artDeco")]
    public void A_bevelled_cell_is_lit_at_its_edge(string preset)
    {
        var deck = Read(Grid("<a:tblPr/>", $"<a:tcPr><a:cell3D prstMaterial=\"matte\"><a:bevel w=\"127000\" h=\"127000\" prst=\"{preset}\"/><a:lightRig rig=\"threePt\" dir=\"t\"/></a:cell3D>{Blue}</a:tcPr>"));
        var solid = TableOf(deck).Rows[0].Cells[0].ThreeD;
        Assert.NotNull(solid);
        Assert.Equal("matte", solid.Material);
        static int Shades(SlideDeck drawn)
        {
            using var picture = Picture(drawn);
            return Enumerable.Range(102, 10).Select(y => picture.GetPixel(180, y)).Distinct().Count();
        }
        Assert.InRange(Shades(deck), 3, 10);
        var again = AsPptx(deck, out var slide);
        Assert.Equal(4, slide.Descendants(A + "cell3D").Count());
        Assert.Equal(solid, TableOf(again).Rows[0].Cells[0].ThreeD);
        // An ODP has the lit fill as a picture.
        Assert.InRange(Shades(AsOdp(deck, out _)), 3, 10);
        Assert.False(OdpWriter.LosesEffects(deck));
    }

    [Fact]
    public void A_cell_without_a_fill_has_no_bevel()
    {
        const string Bare = "<a:lnL><a:noFill/></a:lnL><a:lnR><a:noFill/></a:lnR><a:lnT><a:noFill/></a:lnT><a:lnB><a:noFill/></a:lnB>";
        var deck = Read(Grid("<a:tblPr/>", $"<a:tcPr>{Bare}<a:cell3D><a:bevel/></a:cell3D><a:noFill/></a:tcPr>"));
        using var picture = Picture(deck);
        Assert.Equal(SKColors.White, picture.GetPixel(102, 102));
    }

    [Fact]
    public void An_odp_tables_shadow_is_read()
    {
        var path = new OdpBuilder
        {
            Pages = OdpBuilder.Page("<draw:frame draw:style-name=\"shaded\" svg:x=\"100pt\" svg:y=\"100pt\" svg:width=\"200pt\" svg:height=\"50pt\"><table:table><table:table-column/><table:table-row>" +
                                    "<table:table-cell table:style-name=\"blue\"><text:p>a</text:p></table:table-cell></table:table-row></table:table></draw:frame>"),
            ContentStyles = OdpBuilder.GraphicStyle("shaded", "draw:shadow=\"visible\" draw:shadow-offset-x=\"20pt\" draw:shadow-offset-y=\"0pt\" draw:shadow-color=\"#ff0000\"") +
                            OdpBuilder.GraphicStyle("blue", "draw:fill=\"solid\" draw:fill-color=\"#4472c4\"", family: "table-cell"),
        }.Save(Path.Combine(_folder, "table.odp"));
        using var picture = Picture(OdfDrawReader.Read(path, cancellationToken: Token));
        Assert.True(Red(picture.GetPixel(310, 125)));
        Assert.False(Red(picture.GetPixel(290, 125)));
    }

    // ───────────────────────── Backgrounds ─────────────────────────

    [Fact]
    public void A_background_has_effects()
    {
        var deck = Read("", $"<p:bgPr>{Blue}<a:effectLst><a:softEdge rad=\"635000\"/></a:effectLst></p:bgPr>");
        Assert.Equal(50, deck.Slides[0].BackgroundEffects?.SoftEdge);
        foreach (var drawn in new[] { deck, AsPptx(deck, out _), AsOdp(deck, out _) })
        {
            using var picture = Picture(drawn);
            Assert.True(picture.GetPixel(3, 250).Red > 220);
            Assert.InRange(picture.GetPixel(480, 250).Red, 0x42, 0x46);
        }
        Assert.False(OdpWriter.LosesEffects(deck));
    }

    // ───────────────────────── Equations ─────────────────────────

    /// <summary>A fraction, whose bar is a drawing and not a letter.</summary>
    private static string Equation(string look) => new SlideDeckBuilder().TextBox(100, 100, 400, 100,
        "<a:p><a14:m xmlns:a14=\"http://schemas.microsoft.com/office/drawing/2010/main\"><m:oMathPara xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\"><m:oMath>" +
        $"<m:f><m:num><m:r><a:rPr lang=\"en-US\" sz=\"4000\">{look}</a:rPr><m:t>abcdef</m:t></m:r></m:num><m:den><m:r><a:rPr lang=\"en-US\" sz=\"4000\">{look}</a:rPr><m:t>2</m:t></m:r></m:den></m:f></m:oMath></m:oMathPara></a14:m></a:p>");

    private static int Count(SKBitmap picture, int top, int bottom, Func<SKColor, bool> test) =>
        Enumerable.Range(top, bottom - top).Sum(y => Enumerable.Range(80, 440).Count(x => test(picture.GetPixel(x, y))));

    [Fact]
    public void An_equation_casts_the_shadow_of_its_text_and_its_lines()
    {
        var deck = Read(Equation(Blue + "<a:effectLst><a:outerShdw dist=\"1270000\" dir=\"5400000\"><a:srgbClr val=\"FF0000\"/></a:outerShdw></a:effectLst>"));
        using var picture = Picture(deck);
        var red = Enumerable.Range(0, 400).Select(y => Count(picture, y, y + 1, Red)).ToList();
        // The fraction's bar is the longest row of red; the shadow lies 100 pt below.
        Assert.True(red.Max() > 60);
        Assert.InRange(red.FindIndex(n => n > 0), 185, 235);
        Assert.Contains("abcdef", string.Concat(AsOdp(deck, out var content).Slides[0].Elements.OfType<SlideShape>().SelectMany(s => s.Text?.Paragraphs ?? [])
            .SelectMany(p => p.Inlines).OfType<HText>().Select(t => t.Text)), StringComparison.Ordinal);
    }

    [Fact]
    public void An_equation_is_outlined_or_filled_as_its_text_says()
    {
        using var hollow = Picture(Read(Equation("<a:ln w=\"12700\"><a:solidFill><a:srgbClr val=\"FF0000\"/></a:solidFill></a:ln><a:noFill/>")));
        Assert.True(Count(hollow, 0, 400, Red) > 100);
        Assert.Equal(0, Count(hollow, 0, 400, c => c is { Red: < 100, Green: < 100, Blue: < 100 }));

        using var filled = Picture(Read(Equation("<a:gradFill><a:gsLst><a:gs pos=\"0\"><a:srgbClr val=\"FF0000\"/></a:gs><a:gs pos=\"100000\"><a:srgbClr val=\"0000FF\"/></a:gs></a:gsLst><a:lin ang=\"0\"/></a:gradFill>")));
        Assert.True(Count(filled, 0, 400, Red) > 10);
        Assert.True(Count(filled, 0, 400, c => c is { Blue: > 180, Red: < 90, Green: < 90 }) > 10);
    }

    // ───────────────────────── Hostile input ─────────────────────────

    [Fact]
    public void Many_bevelled_cells_and_tables_in_groups_with_effects_take_bounded_time()
    {
        var watch = Stopwatch.StartNew();
        var builder = new SlideDeckBuilder();
        var cell = Cell("", $"<a:tcPr><a:cell3D><a:bevel w=\"2147483647\" h=\"2147483647\" prst=\"riblet\"/></a:cell3D>{Blue}</a:tcPr>");
        var shapes = builder.Table(0, 0, [.. Enumerable.Repeat(12.0, 60)], 8, Enumerable.Repeat(string.Concat(Enumerable.Repeat(cell, 60)), 60),
            "<a:tblPr><a:effectLst><a:outerShdw blurRad=\"2147483647\" dist=\"2147483647\"/><a:reflection/></a:effectLst></a:tblPr>");
        for (var i = 0; i < 6; i++)
            shapes = builder.Group(0, 0, 900, 500, 1, shapes).Replace("</a:xfrm></p:grpSpPr>", $"</a:xfrm>{HardShadow}</p:grpSpPr>", StringComparison.Ordinal);
        var path = Save(shapes);
        Assert.Null(SlideCapabilities.FirstUnsupported(path, Token));
        var deck = PptxSlideReader.Read(path, cancellationToken: Token, leftOut: true);
        // The table's own effects aren't drawn that deep, and the note says so.
        Assert.Contains(deck.LeftOut, p => p.Key == "notice.renderer_left_out.effects");
        using var picture = Picture(deck);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(90), watch.Elapsed.ToString());
    }
}
