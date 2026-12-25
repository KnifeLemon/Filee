// WordArt of slides without LibreOffice: text bent into the forty shapes of DrawingML (a:prstTxWarp) and between the
// edges of an ODF Fontwork shape, letters with a gradient, pattern or see-through colour, and outlined ones; read, drawn,
// kept as text in a PDF, and written to PPTX and ODP. Every deck is built in code; pictures are drawn at 72 dpi, so a
// pixel is a point.

using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Odf.Draw;
using Filee.Engines.Slides;
using SkiaSharp;
using static Filee.Engines.Tests.SlideDeckBuilder;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Filee.Engines.Tests;

public sealed class SlideWordArtTests : IDisposable
{
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    private static readonly XNamespace Svg = "urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0";
    private static readonly XNamespace Style = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";

    /// <summary>The box every text here is in; the layout has a band of its own at the foot.</summary>
    private static readonly SKRectI Area = new(100, 100, 500, 300);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"filee-wordart-{Guid.NewGuid():N}");

    public SlideWordArtTests() => Directory.CreateDirectory(_folder);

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

    public static TheoryData<string> Warps => [.. TextWarps.Names];

    private static string Run(string text, string look = "<a:solidFill><a:srgbClr val=\"000000\"/></a:solidFill>", int size = 24, string align = "ctr") =>
        Paragraph(text, $"<a:pPr algn=\"{align}\"/>", $"<a:rPr lang=\"en-US\" sz=\"{size * 100}\">{look}</a:rPr>");

    private static string Warp(string name, string adjust = "") => $"<a:prstTxWarp prst=\"{name}\"><a:avLst>{adjust}</a:avLst></a:prstTxWarp>";

    private static string Adjust(string name, long value) => $"<a:gd name=\"{name}\" fmla=\"val {value}\"/>";

    private string Save(string warp, string paragraphs, string shape = "<a:noFill/>") => new SlideDeckBuilder().Slide(
        $"<p:sp><p:nvSpPr><p:cNvPr id=\"20\" name=\"Art\"/><p:cNvSpPr txBox=\"1\"/><p:nvPr/></p:nvSpPr><p:spPr>{Xfrm(Area.Left, Area.Top, Area.Width, Area.Height)}" +
        $"<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom>{shape}</p:spPr><p:txBody><a:bodyPr wrap=\"none\" lIns=\"0\" tIns=\"0\" rIns=\"0\" bIns=\"0\">{warp}</a:bodyPr><a:lstStyle/>{paragraphs}</p:txBody></p:sp>")
        .Save(Path.Combine(_folder, $"{Guid.NewGuid():N}.pptx"));

    private SlideDeck Read(string warp, string paragraphs, string shape = "<a:noFill/>")
    {
        var path = Save(warp, paragraphs, shape);
        Assert.Null(SlideCapabilities.FirstUnsupported(path, Token));
        return PptxSlideReader.Read(path, cancellationToken: Token);
    }

    private static List<SlideShape> Shapes(IEnumerable<SlideElement> elements) =>
        elements.SelectMany(e => e switch { SlideGroup group => Shapes(group.Children), SlideShape shape => [shape], _ => new List<SlideShape>() }).ToList();

    private static SlideTextFrame Text(SlideDeck deck) => Shapes(deck.Slides[0].Elements).Select(s => s.Text).OfType<SlideTextFrame>().Last(t => !t.IsEmpty);

    private static SlideTextPaint? Paint(SlideDeck deck) => Text(deck).Paragraphs[0].Inlines.OfType<HText>().First().Format.Layout?.Paint;

    private static SKBitmap Picture(SlideDeck deck) => SlideOutput.ToBitmaps(deck, 72, [0], Token).Single();

    private static int Count(SKBitmap picture, SKRectI area, Func<SKColor, bool> test)
    {
        var n = 0;
        for (var y = Math.Max(0, area.Top); y < Math.Min(picture.Height, area.Bottom); y++)
            for (var x = Math.Max(0, area.Left); x < Math.Min(picture.Width, area.Right); x++)
                if (test(picture.GetPixel(x, y)))
                    n++;
        return n;
    }

    private static bool Dark(SKColor c) => c.Red + c.Green + c.Blue < 380;

    /// <summary>The box of the dark pixels above the layout's band.</summary>
    private static SKRectI Ink(SKBitmap picture, int left = 0, int right = int.MaxValue)
    {
        var (l, t, r, b) = (int.MaxValue, int.MaxValue, -1, -1);
        for (var y = 0; y < 500; y++)
        {
            for (var x = left; x < Math.Min(picture.Width, right); x++)
            {
                if (Dark(picture.GetPixel(x, y)))
                    (l, t, r, b) = (Math.Min(l, x), Math.Min(t, y), Math.Max(r, x + 1), Math.Max(b, y + 1));
            }
        }
        return new SKRectI(l, t, r, b);
    }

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

    private static IEnumerable<string> Kinds(IEnumerable<Core.Conversion.LeftOutPart> parts) => parts.Select(p => p.Key["notice.renderer_left_out.".Length..]);

    // ───────────────────────── Warps ─────────────────────────

    [Fact]
    public void Every_text_shape_of_the_standard_is_there()
    {
        Assert.Equal(40, TextWarps.Names.Count);
        foreach (var name in TextWarps.Names)
        {
            var frame = new SlideTextFrame { Warp = new SlidePreset(name) };
            var edges = TextWarps.EdgesOf(frame, new SKSize(400, 200))!;
            Assert.Equal(edges.Follows, edges.Paths.Count % 2 == 1);
            Assert.All(edges.Paths, p => Assert.True(SKRect.Inflate(p.TightBounds, -1, -1) is var b && b is { Left: > -210, Top: > -110, Right: < 610, Bottom: < 310 }, name));
        }
    }

    [Theory]
    [MemberData(nameof(Warps))]
    public void Text_is_drawn_in_the_shape_and_stays_text_in_a_pdf(string warp)
    {
        var deck = Read(Warp(warp), Run("Some art"));
        Assert.Equal(warp, Text(deck).Warp?.Name);
        using var picture = Picture(deck);
        // (Letters along a line stand on it, over the box.)
        Assert.True(Count(picture, SKRectI.Inflate(Area, 30, 30), Dark) > 100, warp);
        // Nothing is far from the box.
        Assert.Equal(Count(picture, SKRectI.Inflate(Area, 30, 30), Dark), Count(picture, new SKRectI(0, 0, picture.Width, 500), Dark));

        using var pdf = PigDocument.Open(SlideOutput.ToPdf(deck, cancellationToken: Token));
        Assert.Equal("Someart", string.Concat(pdf.GetPage(1).Letters.Select(l => l.Value)).Replace(" ", "", StringComparison.Ordinal));
    }

    [Fact]
    public void A_plain_warp_fills_the_box_and_a_triangle_rises_to_its_middle()
    {
        using var plain = Picture(Read(Warp("textPlain"), Run("HHHHH")));
        var ink = Ink(plain);
        Assert.InRange(ink.Left, 98, 102);
        Assert.InRange(ink.Top, 98, 102);
        Assert.InRange(ink.Right, 498, 502);
        Assert.InRange(ink.Bottom, 298, 302);

        using var triangle = Picture(Read(Warp("textTriangle"), Run("HHHHH")));
        Assert.True(Ink(triangle, 240, 360).Top < Ink(triangle, 100, 140).Top - 50);
        Assert.InRange(Ink(triangle, 100, 140).Bottom, 295, 302);
    }

    [Fact]
    public void Adjust_values_shape_the_warp()
    {
        using var low = Picture(Read(Warp("textChevron", Adjust("adj", 5000)), Run("HHHHH")));
        using var high = Picture(Read(Warp("textChevron", Adjust("adj", 45000)), Run("HHHHH")));
        Assert.InRange(Ink(low, 100, 130).Top, 100, 115);
        Assert.InRange(Ink(high, 100, 130).Top, 170, 195);
    }

    [Fact]
    public void Lines_fill_the_band_together_and_are_dealt_out_to_several()
    {
        // One line is as high as the box; of two, each has its half.
        using var two = Picture(Read(Warp("textPlain"), Run("HHHHH", "<a:solidFill><a:srgbClr val=\"C00000\"/></a:solidFill>") + Run("HHHHH", "<a:solidFill><a:srgbClr val=\"0000C0\"/></a:solidFill>")));
        Assert.True(Count(two, new SKRectI(100, 100, 500, 200), c => c.Red > 150 && c.Blue < 60) > 5000);
        Assert.Equal(0, Count(two, new SKRectI(100, 215, 500, 300), c => c.Red > 150 && c.Blue < 60));

        // textDeflateInflate has two bands: the second line's top edge bulges towards the first.
        using var bands = Picture(Read(Warp("textDeflateInflate"), Run("HHHHH", "<a:solidFill><a:srgbClr val=\"C00000\"/></a:solidFill>") + Run("HHHHH", "<a:solidFill><a:srgbClr val=\"0000C0\"/></a:solidFill>")));
        Assert.True(Count(bands, Area, c => c.Red > 150 && c.Blue < 60) > 3000);
        Assert.True(Count(bands, Area, c => c.Blue > 150 && c.Red < 60) > 3000);
    }

    [Fact]
    public void Letters_along_an_arch_keep_their_size_and_turn_with_it()
    {
        // The upper half of the box's ellipse: the middle of the text at its top, the ends lower.
        using var picture = Picture(Read(Warp("textArchUp"), Run("HHHHHHHHHHHHHHHHHHHH")));
        var ink = Ink(picture);
        Assert.InRange(ink.MidX, 296, 304);
        Assert.InRange(Ink(picture, 290, 310).Bottom, 98, 104);
        Assert.InRange(Ink(picture, 290, 310).Height, 14, 20);
        Assert.True(Ink(picture, ink.Left, ink.Left + 10).Bottom > 115);
    }

    [Fact]
    public void Bent_text_has_its_fills_outlines_effects_and_underlines()
    {
        const string Look = "<a:ln w=\"25400\"><a:solidFill><a:srgbClr val=\"00B000\"/></a:solidFill></a:ln><a:gradFill><a:gsLst><a:gs pos=\"0\"><a:srgbClr val=\"FF0000\"/></a:gs>" +
                            "<a:gs pos=\"100000\"><a:srgbClr val=\"0000FF\"/></a:gs></a:gsLst><a:lin ang=\"0\"/></a:gradFill><a:effectLst><a:outerShdw dist=\"127000\" dir=\"5400000\"><a:srgbClr val=\"808080\"/></a:outerShdw></a:effectLst>";
        using var picture = Picture(Read(Warp("textPlain"), Paragraph("HHHHH", "", $"<a:rPr lang=\"en-US\" sz=\"2400\" u=\"sng\">{Look}</a:rPr>")));
        Assert.True(Count(picture, new SKRectI(100, 100, 160, 300), c => c.Red > 180 && c.Blue < 90) > 300);
        Assert.True(Count(picture, new SKRectI(440, 100, 500, 300), c => c.Blue > 180 && c.Red < 90) > 300);
        Assert.True(Count(picture, Area, c => c.Green > 150 && c.Red < 60) > 500);
        // The shadow ten points under the underline, which is under the letters as wide as they are.
        Assert.True(Count(picture, new SKRectI(100, 301, 500, 340), c => c is { Red: 128, Green: 128, Blue: 128 }) > 1000);
    }

    [Fact]
    public void An_unknown_warp_is_named_and_none_is_none()
    {
        Assert.Equal("the text warp textSpiral", SlideCapabilities.FirstUnsupported(Save(Warp("textSpiral"), Run("x")), Token));
        Assert.Null(Text(Read(Warp("textNoShape"), Run("x"))).Warp);
        Assert.Null(Text(Read("", Run("x"))).Warp);
    }

    // ───────────────────────── Fills and outlines ─────────────────────────

    [Fact]
    public void Letters_are_outlined_hollow_in_a_gradient_a_pattern_or_see_through()
    {
        const string Line = "<a:ln w=\"25400\"><a:solidFill><a:srgbClr val=\"C00000\"/></a:solidFill><a:prstDash val=\"dash\"/></a:ln>";
        bool Red(SKColor c) => c.Red > 150 && c.Green < 60;

        var hollow = Read("", Run("HHH", Line + "<a:noFill/>", 80));
        Assert.True(Paint(hollow) is { Hollow: true, Fill: null, Line: { Width: 2, Dash: not null } });
        using var edges = Picture(hollow);
        Assert.True(Count(edges, Area, Red) > 300);
        Assert.Equal(0, Count(edges, Area, c => c.Red < 60));

        var both = Read("", Run("HHH", Line + "<a:solidFill><a:srgbClr val=\"0000C0\"/></a:solidFill>", 80));
        using var filled = Picture(both);
        Assert.True(Count(filled, Area, Red) > 300 && Count(filled, Area, c => c.Blue > 150 && c.Red < 60) > 300);

        var gradient = Read("", Run("HHH", "<a:gradFill><a:gsLst><a:gs pos=\"0\"><a:srgbClr val=\"FF0000\"/></a:gs><a:gs pos=\"100000\"><a:srgbClr val=\"0000FF\"/></a:gs></a:gsLst><a:lin ang=\"0\"/></a:gradFill>", 80));
        Assert.IsType<GradientFill>(Paint(gradient)?.Fill);
        using var shaded = Picture(gradient);
        Assert.True(Count(shaded, Area, c => c.Red > 200 && c.Blue < 60) > 50 && Count(shaded, Area, c => c.Blue > 200 && c.Red < 60) > 50);

        var pattern = Read("", Run("HHH", "<a:pattFill prst=\"dkHorz\"><a:fgClr><a:srgbClr val=\"FF0000\"/></a:fgClr><a:bgClr><a:srgbClr val=\"0000FF\"/></a:bgClr></a:pattFill>", 80));
        Assert.IsType<PatternFill>(Paint(pattern)?.Fill);
        using var striped = Picture(pattern);
        Assert.True(Count(striped, Area, c => c.Red > 200) > 100 && Count(striped, Area, c => c.Blue > 200 && c.Red < 60) > 100);

        var faint = Read("", Run("HHH", "<a:solidFill><a:srgbClr val=\"000000\"><a:alpha val=\"50000\"/></a:srgbClr></a:solidFill>", 80));
        using var grey = Picture(faint);
        Assert.True(Count(grey, Area, c => c.Red is > 120 and < 135) > 500);

        // A plain colour, and an outline of nothing, have no paint of their own.
        Assert.Null(Paint(Read("", Run("HHH", "<a:ln><a:noFill/></a:ln><a:solidFill><a:srgbClr val=\"000000\"/></a:solidFill>"))));
        foreach (var deck in new[] { hollow, both, gradient, pattern, faint })
        {
            using var pdf = PigDocument.Open(SlideOutput.ToPdf(deck, cancellationToken: Token));
            Assert.Equal("HHH", string.Concat(pdf.GetPage(1).Letters.Select(l => l.Value)));
        }
    }

    [Fact]
    public void One_gradient_spans_the_lines_that_share_it()
    {
        const string Look = "<a:gradFill><a:gsLst><a:gs pos=\"0\"><a:srgbClr val=\"FF0000\"/></a:gs><a:gs pos=\"100000\"><a:srgbClr val=\"0000FF\"/></a:gs></a:gsLst><a:lin ang=\"5400000\"/></a:gradFill>";
        var deck = Read("", Run("HHH", Look, 40) + Run("HHH", Look, 40));
        Assert.Same(Paint(deck), Text(deck).Paragraphs[1].Inlines.OfType<HText>().First().Format.Layout?.Paint);
        using var picture = Picture(deck);
        Assert.Equal(0, Count(picture, new SKRectI(100, 100, 500, 140), c => c.Blue > c.Red + 60));
        Assert.Equal(0, Count(picture, new SKRectI(100, 155, 500, 200), c => c.Red > c.Blue + 60));
    }

    [Fact]
    public void An_svg_has_the_letters_as_they_look_and_no_unseen_ones()
    {
        var svg = Encoding.UTF8.GetString(SlideOutput.ToSvg(Read(Warp("textInflate"), Run("HHH", "<a:ln w=\"12700\"><a:solidFill><a:srgbClr val=\"C00000\"/></a:solidFill></a:ln><a:noFill/>")), cancellationToken: Token).First());
        Assert.Contains("stroke=\"#C00000\"", svg);
        Assert.DoesNotContain("opacity=\"0.003", svg);
    }

    // ───────────────────────── Written ─────────────────────────

    [Fact]
    public void Warps_and_paints_come_back_from_a_written_pptx()
    {
        const string Look = "<a:ln w=\"12700\"><a:solidFill><a:srgbClr val=\"C00000\"/></a:solidFill><a:prstDash val=\"sysDot\"/></a:ln><a:gradFill><a:gsLst><a:gs pos=\"0\"><a:srgbClr val=\"FF0000\"/></a:gs>" +
                            "<a:gs pos=\"100000\"><a:srgbClr val=\"0000FF\"><a:alpha val=\"40000\"/></a:srgbClr></a:gs></a:gsLst><a:lin ang=\"2700000\"/></a:gradFill>";
        var deck = Read(Warp("textWave1", Adjust("adj1", 20000) + Adjust("adj2", -3000)), Run("Wave", Look));
        var again = AsPptx(deck, out var slide);
        var warp = Text(again).Warp!;
        Assert.Equal(("textWave1", 20000, -3000), (warp.Name, warp.Adjust!["adj1"], warp.Adjust["adj2"]));
        var (own, back) = (Paint(deck)!, Paint(again)!);
        Assert.Equal(((GradientFill)own.Fill!).Stops, ((GradientFill)back.Fill!).Stops);
        Assert.Equal((own.Line!.Fill, own.Line.Width), (back.Line!.Fill, back.Line.Width));
        Assert.Equal(own.Line.Dash, back.Line.Dash);
        // The schema's order: the outline before the fill, the warp first in the body's properties.
        var run = slide.Descendants(A + "rPr").First(r => r.Element(A + "gradFill") is not null);
        Assert.Equal(["ln", "gradFill"], run.Elements().Select(e => e.Name.LocalName).Take(2));
        Assert.Equal("prstTxWarp", slide.Descendants(A + "bodyPr").Single(b => b.HasElements).Elements().First().Name.LocalName);
        Assert.Empty(PptxDeckWriter.LeftOut(again));
    }

    [Fact]
    public void Wordart_that_looks_the_same_throughout_becomes_fontwork_and_comes_back_as_its_warp()
    {
        var deck = Read(Warp("textWave1"), Run("Wave", "<a:ln w=\"12700\"><a:solidFill><a:srgbClr val=\"C00000\"/></a:solidFill></a:ln><a:solidFill><a:srgbClr val=\"FFC000\"/></a:solidFill>"));
        Assert.Empty(OdpWriter.LeftOut(deck));
        var odp = AsOdp(deck, out var content);
        var geometry = content.Descendants(Draw + "enhanced-geometry").Single(g => g.Attribute(Draw + "text-path") is not null);
        Assert.Equal("shape", (string?)geometry.Attribute(Draw + "text-path-mode"));
        Assert.Equal("Wave", geometry.Parent!.Value);
        Assert.True(Text(odp) is { Warp: null, Edges: { Follows: false, Paths.Count: 2 } });

        using var before = Picture(deck);
        using var after = Picture(odp);
        Assert.InRange(Count(after, Area, c => c.Red > 200 && c.Blue < 100) / (double)Count(before, Area, c => c.Red > 200 && c.Blue < 100), 0.97, 1.03);
        Assert.Equal("textWave1", Text(AsPptx(odp, out _)).Warp?.Name);
        Assert.Empty(PptxDeckWriter.LeftOut(odp));

        // The effects of its letters are the shape's there.
        const string Glow = "<a:solidFill><a:srgbClr val=\"C00000\"/></a:solidFill><a:effectLst><a:glow rad=\"63500\"><a:srgbClr val=\"00B050\"/></a:glow></a:effectLst>";
        var glowing = Read(Warp("textWave1"), Run("Glow", Glow));
        Assert.Empty(OdpWriter.LeftOut(glowing));
        AsOdp(glowing, out content);
        Assert.Contains(content.Descendants(Draw + "enhanced-geometry"), g => g.Attribute(Draw + "text-path") is not null && g.Parent!.Value == "Glow");

        // Along a line.
        AsOdp(Read(Warp("textArchUp"), Run("Arch")), out content);
        Assert.Contains(content.Descendants(Draw + "enhanced-geometry"), g => (string?)g.Attribute(Draw + "text-path-mode") == "normal");
    }

    [Theory]
    [MemberData(nameof(Warps))]
    public void The_warp_with_the_edges_of_a_fontwork_is_found(string warp)
    {
        var edges = TextWarps.EdgesOf(new SlideTextFrame { Warp = new SlidePreset(warp) }, new SKSize(400, 200))!;
        var match = TextWarps.Match(edges);
        Assert.NotNull(match);
        // (Two rings are drawn alike.)
        var found = TextWarps.EdgesOf(new SlideTextFrame { Warp = match.Value.Warp, Area = match.Value.Room, InsetLeft = 0, InsetTop = 0, InsetRight = 0, InsetBottom = 0 }, default)!;
        Assert.All(edges.Paths.Zip(found.Paths), p => Assert.True(PresetMatch.Same(p.First, p.Second, 400), $"{warp} {match.Value.Warp.Name}"));
    }

    [Fact]
    public void Wordart_of_several_looks_becomes_a_picture_with_its_words_and_the_note_says_so()
    {
        var deck = Read(Warp("textInflate"), Run("One ", "<a:solidFill><a:srgbClr val=\"C00000\"/></a:solidFill>") + Run("Two", "<a:solidFill><a:srgbClr val=\"0000C0\"/></a:solidFill>"), "<a:solidFill><a:srgbClr val=\"FFFF00\"/></a:solidFill>");
        Assert.Equal(["wordart_pictured"], Kinds(OdpWriter.LeftOut(deck)));
        var odp = AsOdp(deck, out var content);
        Assert.Contains(content.Descendants(Svg + "desc"), d => d.Value.Replace("\n", "|", StringComparison.Ordinal) == "One |Two");
        using var picture = Picture(odp);
        Assert.True(Count(picture, Area, c => c is { Red: > 150, Green: < 60, Blue: < 60 }) > 2000);
        Assert.True(Count(picture, Area, c => c is { Blue: > 150, Red: < 60 }) > 2000);
        Assert.True(Count(picture, Area, c => c is { Red: > 240, Green: > 240, Blue: < 30 }) > 5000);
    }

    [Fact]
    public void Hollow_letters_are_odfs_outline_and_other_paints_are_named_as_lost()
    {
        var hollow = Read("", Run("HHH", "<a:ln w=\"12700\"><a:solidFill><a:srgbClr val=\"C00000\"/></a:solidFill></a:ln><a:noFill/>", 60));
        Assert.Empty(OdpWriter.LeftOut(hollow));
        var odp = AsOdp(hollow, out var content);
        Assert.Contains(content.Descendants(Style + "text-properties"), p => (string?)p.Attribute(Style + "text-outline") == "true");
        Assert.True(Paint(odp) is { Hollow: true, Line.Fill: SolidFill { Color: { Red: 0xC0, Green: 0 } } });

        Assert.Equal(["effects"], Kinds(OdpWriter.LeftOut(Read("", Run("HHH", "<a:pattFill prst=\"pct50\"><a:fgClr><a:srgbClr val=\"FF0000\"/></a:fgClr></a:pattFill>")))));
    }

    [Fact]
    public void Fontwork_is_drawn_in_the_shapes_fill_and_one_no_warp_is_like_is_named_when_written_to_pptx()
    {
        OdpBuilder Odp(string path, string mode) => new()
        {
            ContentStyles = OdpBuilder.GraphicStyle("g", "draw:fill=\"solid\" draw:fill-color=\"#c00000\" draw:stroke=\"none\""),
            Pages = OdpBuilder.Page("<draw:custom-shape draw:style-name=\"g\" svg:x=\"100pt\" svg:y=\"100pt\" svg:width=\"400pt\" svg:height=\"200pt\"><text:p>HHHHH</text:p>" +
                $"<draw:enhanced-geometry svg:viewBox=\"0 0 400 200\" draw:type=\"non-primitive\" draw:text-path=\"true\"{mode} draw:enhanced-path=\"{path}\"/></draw:custom-shape>"),
        };
        SlideDeck Load(OdpBuilder builder)
        {
            var path = builder.Save(Path.Combine(_folder, $"{Guid.NewGuid():N}.odp"));
            Assert.Null(OdfDrawReader.FirstUnsupported(path, Token));
            return OdfDrawReader.Read(path, cancellationToken: Token);
        }
        bool Red(SKColor c) => c is { Red: > 150, Green: < 60 };

        var zigzag = Load(Odp("M 0 0 L 100 80 200 0 300 80 400 0 N M 0 200 L 400 200 N", " draw:text-path-mode=\"shape\""));
        using var picture = Picture(zigzag);
        Assert.True(Count(picture, Area, Red) > 8000);
        Assert.Equal(0, Count(picture, new SKRectI(180, 100, 220, 150), Red));
        Assert.Equal(["wordart"], Kinds(PptxDeckWriter.LeftOut(zigzag)));
        Assert.Null(Text(AsPptx(zigzag, out _)).Warp);

        // One line: the text runs along it.
        using var along = Picture(Load(Odp("M 0 200 L 400 0 N", "")));
        Assert.True(Count(along, Area, Red) > 10);
        Assert.Equal(0, Count(along, new SKRectI(100, 100, 200, 200), Red));
    }

    // ───────────────────────── Hostile input ─────────────────────────

    [Theory]
    [InlineData(long.MaxValue)]
    [InlineData(-2147483648)]
    [InlineData(1)]
    public void Absurd_adjust_values_and_boxes_are_drawn_in_bounds(long value)
    {
        var clock = Stopwatch.StartNew();
        var shapes = new StringBuilder();
        foreach (var (name, i) in TextWarps.Names.Select((n, i) => (n, i)))
        {
            var (w, h) = (i % 4) switch { 0 => (0.0, 0.0), 1 => (900.0, 0.0001), 2 => (1e5, 1e5), _ => (100.0, 50.0) };
            shapes.Append($"<p:sp><p:nvSpPr><p:cNvPr id=\"{100 + i}\" name=\"w\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr>{Xfrm(0, 0, w, h)}<a:prstGeom prst=\"rect\"/></p:spPr><p:txBody><a:bodyPr>" +
                          Warp(name, string.Concat(new[] { "adj", "adj1", "adj2", "adj3" }.Select(a => Adjust(a, value)))) + $"</a:bodyPr>{Run("Text", "<a:ln w=\"999999999\"><a:solidFill><a:srgbClr val=\"FF0000\"/></a:solidFill></a:ln><a:noFill/>", 4000)}</p:txBody></p:sp>");
        }
        var path = new SlideDeckBuilder().Slide(shapes.ToString()).Save(Path.Combine(_folder, "absurd.pptx"));
        var deck = PptxSlideReader.Read(path, cancellationToken: Token);
        using var picture = Picture(deck);
        SlideOutput.ToPdf(deck, cancellationToken: Token);
        AsPptx(deck, out _);
        AsOdp(deck, out _);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), clock.Elapsed.ToString());
    }

    [Fact]
    public void Very_long_bent_text_is_drawn_within_the_decks_points()
    {
        var clock = Stopwatch.StartNew();
        // As many letters as a text is bent with in a hundred shapes: far more outlines than a deck keeps, then plain text. One
        // has more letters.
        var text = string.Concat(Enumerable.Repeat("abcdefghij", 95));
        var shapes = string.Concat(Enumerable.Range(0, 100).Select(i => $"<p:sp><p:nvSpPr><p:cNvPr id=\"{100 + i}\" name=\"w\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr>{Xfrm(0, 0, 900, 400)}<a:prstGeom prst=\"rect\"/></p:spPr>" +
            $"<p:txBody><a:bodyPr>{Warp(i % 2 == 0 ? "textWave1" : "textArchUp")}</a:bodyPr>{Run(i == 0 ? text + text : text)}</p:txBody></p:sp>"));
        var path = new SlideDeckBuilder().Slide(shapes).Save(Path.Combine(_folder, "long.pptx"));
        using var picture = Picture(PptxSlideReader.Read(path, cancellationToken: Token));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(90), clock.Elapsed.ToString());
    }

    [Fact]
    public void Fontwork_with_thousands_of_edges_takes_the_first_ones()
    {
        var clock = Stopwatch.StartNew();
        var path = string.Concat(Enumerable.Range(0, 20_000).Select(i => $"M 0 {i} L 400 {i} "));
        var file = new OdpBuilder
        {
            ContentStyles = OdpBuilder.GraphicStyle("g", "draw:fill=\"solid\" draw:fill-color=\"#c00000\""),
            Pages = OdpBuilder.Page("<draw:custom-shape draw:style-name=\"g\" svg:x=\"100pt\" svg:y=\"100pt\" svg:width=\"400pt\" svg:height=\"200pt\"><text:p>HHHHH</text:p>" +
                $"<draw:enhanced-geometry svg:viewBox=\"0 0 400 200\" draw:text-path=\"true\" draw:enhanced-path=\"{path}\"/></draw:custom-shape>"),
        }.Save(Path.Combine(_folder, "edges.odp"));
        var deck = OdfDrawReader.Read(file, cancellationToken: Token);
        using var picture = Picture(deck);
        AsPptx(deck, out _);
        AsOdp(deck, out _);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), clock.Elapsed.ToString());
    }
}
