// Ink of slides: InkML traces with their formats, brushes and contexts, drawn as strokes where a slide has no picture of
// them, and written to PPTX and ODP as shapes. Every ink part is built in code; pictures are drawn at 72 dpi, so a pixel
// is a point.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Engines.Odf.Draw;
using Filee.Engines.Slides;
using SkiaSharp;
using static Filee.Engines.Tests.SlideDeckBuilder;

namespace Filee.Engines.Tests;

public sealed class SlideInkTests : IDisposable
{
    private const string Effects = "notice.renderer_left_out.effects", InkLeft = "notice.renderer_left_out.ink";

    /// <summary>A channel in PowerPoint's unit: 1/1000 cm.</summary>
    private const string Source = "<inkml:context xml:id=\"ctx0\"><inkml:inkSource xml:id=\"inkSrc0\"><inkml:traceFormat><inkml:channel name=\"X\" type=\"integer\" units=\"cm\"/><inkml:channel name=\"Y\" type=\"integer\" units=\"cm\"/>" +
        "<inkml:channel name=\"F\" type=\"integer\" max=\"32767\" units=\"dev\"/></inkml:traceFormat><inkml:channelProperties><inkml:channelProperty channel=\"X\" name=\"resolution\" value=\"1000\" units=\"1/cm\"/>" +
        "<inkml:channelProperty channel=\"Y\" name=\"resolution\" value=\"1000\" units=\"1/cm\"/></inkml:channelProperties></inkml:inkSource></inkml:context>";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"filee-ink-{Guid.NewGuid():N}");

    public SlideInkTests() => Directory.CreateDirectory(_folder);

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

    private static string Ink(string content) => $"<inkml:ink xmlns:inkml=\"http://www.w3.org/2003/InkML\">{content}</inkml:ink>";

    private static string Brush(string id, params (string Name, string Value, string? Units)[] properties) =>
        $"<inkml:brush xml:id=\"{id}\">{string.Concat(properties.Select(p => $"<inkml:brushProperty name=\"{p.Name}\" value=\"{p.Value}\"{(p.Units is null ? "" : $" units=\"{p.Units}\"")}/>"))}</inkml:brush>";

    /// <summary>A pen of <paramref name="width"/> cm in PowerPoint's way.</summary>
    private static string Pen(string id, string color, string width, params (string Name, string Value, string? Units)[] more) =>
        Brush(id, [("width", width, "cm"), ("height", width, "cm"), ("color", color, null), .. more]);

    private static List<InkStroke> Strokes(string content, bool whole = true)
    {
        var ink = InkReader.Read(XElement.Parse(Ink(content)), Token);
        Assert.NotNull(ink);
        Assert.Equal(whole, ink.IsWhole);
        return [.. ink.Strokes];
    }

    private static string Content(string xfrm = "<a:off x=\"1270000\" y=\"1270000\"/><a:ext cx=\"2540000\" cy=\"1270000\"/>") =>
        "<p:contentPart xmlns:p14=\"http://schemas.microsoft.com/office/powerpoint/2010/main\" p14:bwMode=\"auto\" r:id=\"rId9\"><p14:nvContentPartPr><p14:cNvPr id=\"40\" name=\"Ink 39\"/><p14:cNvContentPartPr/><p14:nvPr/></p14:nvContentPartPr>" +
        $"<p14:xfrm>{xfrm}</p14:xfrm></p:contentPart>";

    private static string Alternate(string fallback, string? content = null) =>
        $"<mc:AlternateContent><mc:Choice xmlns:p14=\"http://schemas.microsoft.com/office/powerpoint/2010/main\" Requires=\"p14\">{content ?? Content()}</mc:Choice>{fallback}</mc:AlternateContent>";

    /// <summary>A slide with <paramref name="shapes"/> and an ink part.</summary>
    private string Save(string shapes, string ink, IReadOnlyDictionary<string, string>? pictures = null, SlideDeckBuilder? builder = null)
    {
        builder ??= new SlideDeckBuilder();
        builder.Part("ppt/ink/ink1.xml", ink, "application/inkml+xml");
        return builder.Slide(shapes, pictures: pictures, relationships: [("rId9", "customXml", "../ink/ink1.xml")]).Save(Path.Combine(_folder, $"{Guid.NewGuid():N}.pptx"));
    }

    private static SlideDeck Read(string path)
    {
        Assert.Null(SlideCapabilities.FirstUnsupported(path, Token));
        var deck = PptxSlideReader.Read(path, cancellationToken: Token, leftOut: true);
        Assert.Empty(deck.LeftOut);
        return deck;
    }

    private static SKBitmap Picture(SlideDeck deck) => SlideOutput.ToBitmaps(deck, 72, [0], Token).Single();

    private static bool Red(SKColor c) => c is { Red: > 200, Green: < 90, Blue: < 90 };

    // ───────────────────────── InkML ─────────────────────────

    [Fact]
    public void The_standards_trace_of_differences_is_read()
    {
        const string Format = "<inkml:context><inkml:traceFormat><inkml:channel name=\"X\" type=\"decimal\" units=\"pt\"/><inkml:channel name=\"Y\" type=\"decimal\" units=\"pt\"/><inkml:intermittentChannels>" +
            "<inkml:channel name=\"B1\" type=\"boolean\"/><inkml:channel name=\"B2\" type=\"boolean\"/></inkml:intermittentChannels></inkml:traceFormat></inkml:context>";
        var stroke = Assert.Single(Strokes(Format + "<inkml:trace> 1125 18432,'23'43,\"7\"-8,3-5,7 -3,6 2,6 8,3 6 T,2 4*T,3 6,3-6 F F </inkml:trace>"));
        // Section 3.2.1 of InkML spells the first of these out; the rest follow from its rules.
        Assert.Equal([(1125, 18432), (1148, 18475), (1178, 18510), (1211, 18540), (1251, 18567), (1297, 18596), (1349, 18633)],
            stroke.Points.Take(7).Select(p => ((int)p.X, (int)p.Y)));
        Assert.Equal(11, stroke.Points.Length);
        Assert.Null(stroke.Pressure);
    }

    [Theory]
    [InlineData("0.923.45", 0.923, 0.45)]
    [InlineData("1e2 -.5", 100, -0.5)]
    [InlineData("#1F -#a", 31, -10)]
    [InlineData("3-4,", 3, -4)]
    public void Numbers_end_where_the_grammar_says(string trace, double x, double y)
    {
        var points = Strokes("<inkml:context><inkml:traceFormat><inkml:channel name=\"X\" units=\"pt\"/><inkml:channel name=\"Y\" units=\"pt\"/></inkml:traceFormat></inkml:context>" +
                             $"<inkml:trace>{trace}</inkml:trace>").Single().Points;
        Assert.Equal((x, y), (Math.Round(points.Single().X, 4), Math.Round(points.Single().Y, 4)));
    }

    [Fact]
    public void A_star_goes_on_as_the_channel_did()
    {
        var points = Strokes("<inkml:context><inkml:traceFormat><inkml:channel name=\"X\" units=\"pt\"/><inkml:channel name=\"Y\" units=\"pt\"/></inkml:traceFormat></inkml:context>" +
                             "<inkml:trace>10 5,'2 *,* *,\"1 *,* *</inkml:trace>").Single().Points;
        Assert.Equal([10, 12, 14, 17, 21], points.Select(p => p.X));
        Assert.All(points, p => Assert.Equal(5, p.Y));
    }

    [Fact]
    public void Brushes_come_from_the_trace_its_context_and_its_groups()
    {
        var strokes = Strokes("<inkml:definitions>" + Pen("red", "#FF0000", "0.1") +
            "<inkml:brush xml:id=\"wide\" brushRef=\"#red\"><inkml:brushProperty name=\"width\" value=\"5\" units=\"mm\"/></inkml:brush>" +
            Pen("marker", "#FFFF00", "0.3", ("tip", "rectangle", null), ("rasterOp", "maskPen", null), ("transparency", "55", null), ("height", "9", "mm")) +
            "<inkml:context xml:id=\"c\" brushRef=\"#red\"/><inkml:context xml:id=\"d\" contextRef=\"#c\"/></inkml:definitions>" +
            "<inkml:trace>0 0</inkml:trace><inkml:trace contextRef=\"#d\">0 0</inkml:trace><inkml:trace contextRef=\"#d\" brushRef=\"#wide\">0 0</inkml:trace>" +
            "<inkml:traceGroup brushRef=\"#marker\"><inkml:trace>0 0</inkml:trace><inkml:traceGroup><inkml:trace brushRef=\"#red\">0 0</inkml:trace></inkml:traceGroup></inkml:traceGroup>" +
            "<inkml:trace type=\"penUp\">0 0</inkml:trace>").Select(s => s.Brush).ToList();
        Assert.Equal(5, strokes.Count);
        Assert.Equal(SKColors.Black, strokes[0].Color);
        Assert.Equal((SKColors.Red, 2.83), (strokes[1].Color, Math.Round(strokes[1].Width, 2)));
        Assert.Equal((SKColors.Red, 14.17), (strokes[2].Color, Math.Round(strokes[2].Width, 2)));
        Assert.Equal((new SKColor(255, 255, 0, 200), true, true), (strokes[3].Color, strokes[3].IsFlat, strokes[3].IsMarker));
        // The first property of a name counts.
        Assert.Equal(8.5, Math.Round(strokes[3].Height, 2));
        Assert.Equal(strokes[1], strokes[4]);
    }

    [Fact]
    public void Pressure_is_a_share_of_its_channels_range()
    {
        var stroke = Strokes("<inkml:definitions>" + Source + Pen("p", "#000000", "0.1") + "</inkml:definitions><inkml:trace contextRef=\"#ctx0\" brushRef=\"#p\">0 0 0,1000 0 16383,2000 0 32767</inkml:trace>").Single();
        Assert.Equal([0, 0.5, 1], stroke.Pressure!.Select(p => Math.Round(p, 2)));
        Assert.Equal(28.35, Math.Round(stroke.Points[1].X, 2));
        var even = Strokes("<inkml:definitions>" + Source + Pen("p", "#000000", "0.1", ("ignorePressure", "1", null)) + "</inkml:definitions><inkml:trace contextRef=\"#ctx0\" brushRef=\"#p\">0 0 0,1000 0 16383</inkml:trace>").Single();
        Assert.Null(even.Pressure);
    }

    [Theory]
    [InlineData("<inkml:trace>0 0,abc</inkml:trace>")]
    [InlineData("<inkml:trace>0 0,1</inkml:trace>")]
    [InlineData("<inkml:trace>0 0,1 2 3</inkml:trace>")]
    [InlineData("<inkml:trace>0 0,1e999 2</inkml:trace>")]
    [InlineData("<inkml:trace>0 0,'</inkml:trace>")]
    public void Damaged_traces_end_where_the_damage_is(string trace) => Assert.Single(Assert.Single(Strokes(trace, whole: false)).Points);

    // ───────────────────────── On a slide ─────────────────────────

    /// <summary>A red line across the box and one down its left side, 0.2 cm wide.</summary>
    private static readonly string Cross = Ink("<inkml:definitions>" + Source + Pen("br0", "#FF0000", "0.2", ("ignorePressure", "1", null)) + "</inkml:definitions>" +
        "<inkml:trace contextRef=\"#ctx0\" brushRef=\"#br0\">5000 5000 0,'7055'0'0</inkml:trace><inkml:trace contextRef=\"#ctx0\" brushRef=\"#br0\">5000 5000 0,5000 8527 0</inkml:trace>");

    [Theory]
    [InlineData("")]
    [InlineData("<mc:Fallback/>")]
    public void Ink_without_a_picture_is_drawn_in_its_box(string fallback)
    {
        var deck = Read(Save(Alternate(fallback), Cross));
        using var picture = Picture(deck);
        Assert.True(Red(picture.GetPixel(200, 100)));
        Assert.True(Red(picture.GetPixel(298, 100)));
        Assert.True(Red(picture.GetPixel(100, 180)));
        // 0.2 cm are 5.7 pt.
        Assert.Equal(6, Enumerable.Range(90, 20).Count(y => picture.GetPixel(200, y).Green < 200));
        Assert.Equal(SKColors.White, picture.GetPixel(200, 150));
    }

    [Fact]
    public void The_picture_of_ink_goes_before_its_strokes()
    {
        var builder = new SlideDeckBuilder();
        using var blue = new SKBitmap(8, 8);
        blue.Erase(SKColors.Blue);
        var media = builder.Media(blue.Encode(SKEncodedImageFormat.Png, 100).ToArray());
        var deck = Read(Save(Alternate($"<mc:Fallback>{builder.Picture("rId5", 100, 100, 200, 100)}</mc:Fallback>"), Cross, new Dictionary<string, string> { ["rId5"] = media }, builder));
        using var picture = Picture(deck);
        Assert.Equal(SKColors.Blue, picture.GetPixel(200, 150));
    }

    [Fact]
    public void A_highlighter_leaves_what_it_marks_as_it_is()
    {
        var marker = Ink("<inkml:definitions>" + Source + Brush("br0", ("width", "0.4", "cm"), ("height", "1.2", "cm"), ("color", "#FFFF00", null), ("tip", "rectangle", null), ("rasterOp", "maskPen", null)) +
                         "</inkml:definitions><inkml:trace contextRef=\"#ctx0\" brushRef=\"#br0\">0 0 0,3000 3 0,7055 0 0,3000 -3 0</inkml:trace>");
        const string Box = "<a:off x=\"1270000\" y=\"1905000\"/><a:ext cx=\"2540000\" cy=\"2160\"/>";
        var builder = new SlideDeckBuilder();
        var path = Save(builder.Shape("rect", 180, 100, 40, 100, fill: Solid("#0000FF")) + Content(Box), marker, builder: builder);
        using (var picture = Picture(Read(path)))
        {
            Assert.Equal(new SKColor(255, 255, 0), picture.GetPixel(150, 150));
            // Blue under yellow is black; the pen's flat tip is 34 pt high.
            Assert.Equal(new SKColor(0, 0, 0), picture.GetPixel(200, 150));
            Assert.InRange(Enumerable.Range(100, 100).Count(y => picture.GetPixel(150, y) == new SKColor(255, 255, 0)), 32, 36);
        }

        // An SVG's canvas can't multiply: half see-through there.
        var svg = Encoding.UTF8.GetString(SlideOutput.ToSvg(Read(path), null, Token).Single());
        Assert.Matches("fill-opacity=\"0\\.49", svg);

        // Written as shapes it lets half through, and the note says that something changed.
        var editable = PptxSlideReader.Read(path, cancellationToken: Token, leftOut: true, editable: true);
        Assert.Equal([Effects], editable.LeftOut.Select(p => p.Key));
        var written = Path.Combine(_folder, "marker.pptx");
        PptxDeckWriter.Write(editable, written, cancellationToken: Token);
        using var again = Picture(Read(written));
        Assert.InRange(again.GetPixel(200, 150).Blue, 100, 150);
        Assert.InRange(again.GetPixel(200, 150).Red, 100, 150);
    }

    [Fact]
    public void Ink_is_written_as_shapes()
    {
        var path = Save(Alternate(""), Cross);
        var deck = PptxSlideReader.Read(path, cancellationToken: Token, leftOut: true, editable: true);
        Assert.Empty(deck.LeftOut);
        Assert.Equal("Ink 39", Assert.Single(deck.Slides[0].Elements.OfType<SlideGroup>()).Name);
        var pptx = Path.Combine(_folder, "ink.pptx");
        PptxDeckWriter.Write(deck, pptx, cancellationToken: Token);
        var odp = Path.Combine(_folder, "ink.odp");
        OdpWriter.Write(deck, odp, cancellationToken: Token);
        foreach (var written in new[] { Read(pptx), OdfDrawReader.Read(odp, cancellationToken: Token) })
        {
            using var picture = Picture(written);
            Assert.True(Red(picture.GetPixel(200, 100)));
            Assert.True(Red(picture.GetPixel(100, 180)));
            Assert.Equal(SKColors.White, picture.GetPixel(200, 150));
        }
    }

    [Fact]
    public void A_dot_and_a_pressed_line_are_as_wide_as_they_should_be()
    {
        var ink = Ink("<inkml:definitions>" + Source + Pen("br0", "#FF0000", "1") + "</inkml:definitions><inkml:trace contextRef=\"#ctx0\" brushRef=\"#br0\">0 0 0,7055 0 32767</inkml:trace>");
        using (var picture = Picture(Read(Save(Content("<a:off x=\"1270000\" y=\"1905000\"/><a:ext cx=\"2540000\" cy=\"360\"/>"), ink))))
        {
            // Half the width at no pressure, one and a half times it at full pressure: 14 and 43 pt.
            int High(int x) => Enumerable.Range(100, 100).Count(y => Red(picture.GetPixel(x, y)));
            Assert.InRange(High(101), 13, 17);
            Assert.InRange(High(299), 40, 44);
        }
        var dot = Ink("<inkml:definitions>" + Source + Pen("br0", "#FF0000", "1", ("ignorePressure", "1", null)) + "</inkml:definitions><inkml:trace contextRef=\"#ctx0\" brushRef=\"#br0\">0 0 0,0 0 0,0 0 0</inkml:trace>");
        using var dotted = Picture(Read(Save(Content("<a:off x=\"1270000\" y=\"1905000\"/><a:ext cx=\"360\" cy=\"360\"/>"), dot)));
        Assert.InRange(Enumerable.Range(50, 100).Count(x => Red(dotted.GetPixel(x, 150))), 26, 30);
    }

    [Theory]
    [InlineData("<inkml:ink xmlns:inkml=\"http://www.w3.org/2003/InkML\"/>")]
    [InlineData("<other/>")]
    [InlineData("<inkml:ink xmlns:inkml=\"http://www.w3.org/2003/InkML\"><inkml:trace>")]
    [InlineData("<inkml:ink xmlns:inkml=\"http://www.w3.org/2003/InkML\"><inkml:trace>1 1,x</inkml:trace></inkml:ink>")]
    public void Ink_that_cant_be_read_is_named(string ink)
    {
        var path = Save(Content(), ink);
        Assert.Equal("ink", SlideCapabilities.FirstUnsupported(path, Token));
        Assert.Equal([InkLeft], PptxSlideReader.Read(path, cancellationToken: Token, leftOut: true).LeftOut.Select(p => p.Key));
    }

    // ───────────────────────── Hostile input ─────────────────────────

    [Fact]
    public void Loops_and_depth_of_references_end()
    {
        var loops = "<inkml:definitions><inkml:brush xml:id=\"a\" brushRef=\"#b\"/><inkml:brush xml:id=\"b\" brushRef=\"#a\"/><inkml:context xml:id=\"c\" contextRef=\"#d\"/><inkml:context xml:id=\"d\" contextRef=\"#c\"/></inkml:definitions>";
        Assert.Single(Strokes(loops + "<inkml:trace contextRef=\"#c\" brushRef=\"#a\">0 0,1 1</inkml:trace>"));
        var deep = string.Concat(Enumerable.Repeat("<inkml:traceGroup>", 200)) + "<inkml:trace>0 0</inkml:trace>" + string.Concat(Enumerable.Repeat("</inkml:traceGroup>", 200));
        Assert.Single(Strokes("<inkml:trace>0 0</inkml:trace>" + deep, whole: false));
    }

    [Fact]
    public void Traces_that_share_a_wide_context_are_read_quickly()
    {
        var watch = Stopwatch.StartNew();
        var wide = string.Concat(Enumerable.Repeat("<inkml:timestamp/>", 200_000));
        var ink = "<inkml:definitions><inkml:context xml:id=\"c\">" + wide + "</inkml:context><inkml:brush xml:id=\"b\">" + wide + "</inkml:brush></inkml:definitions>";
        Assert.Equal(20_000, Strokes(ink + string.Concat(Enumerable.Repeat("<inkml:trace contextRef=\"#c\" brushRef=\"#b\">0 0,1 1</inkml:trace>", 20_000))).Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }

    [Theory]
    [InlineData("1000")]
    [InlineData("999")]
    [InlineData("1999")]
    [InlineData("2001")]
    public void A_long_stroke_has_no_gap_and_ends_where_it_should(string count)
    {
        var last = int.Parse(count, CultureInfo.InvariantCulture) - 1;
        var trace = string.Join(',', Enumerable.Range(0, last + 1).Select(i => $"{i * 7} 0"));
        foreach (var clear in new[] { "0", "128" })
        {
            var ink = Ink("<inkml:definitions>" + Pen("p", "#FF0000", "0.2", ("transparency", clear, null)) + $"</inkml:definitions><inkml:trace brushRef=\"#p\">{trace}</inkml:trace>");
            using var picture = Picture(Read(Save(Content("<a:off x=\"1270000\" y=\"1905000\"/><a:ext cx=\"2540000\" cy=\"360\"/>"), ink)));
            Assert.Single(Enumerable.Range(99, 202).Select(x => picture.GetPixel(x, 150)).Distinct());
            Assert.Equal(SKColors.White, picture.GetPixel(305, 150));
        }
    }

    [Theory]
    [InlineData("rasterOp", "maskPen")]
    [InlineData("tip", "rectangle")]
    [InlineData("tip", "ellipse")]
    [InlineData("transparency", "9")]
    public void Points_and_strokes_are_bounded(string property, string value)
    {
        var watch = Stopwatch.StartNew();
        var many = new StringBuilder("<inkml:definitions>" + Pen("m", "#FFFF00", "2", (property, value, null)) + "</inkml:definitions><inkml:trace brushRef=\"#m\">");
        var random = new Random(56);
        for (var i = 0; i < InkReader.MaxPoints + 10; i++)
            many.Append(CultureInfo.InvariantCulture, $"{random.Next(10000)} {random.Next(10000)},");
        many.Append("</inkml:trace>");
        var path = Save(Content(), Ink(many.ToString()));
        Assert.Equal("ink", SlideCapabilities.FirstUnsupported(path, Token));
        using (Picture(PptxSlideReader.Read(path, cancellationToken: Token)))
        {
        }
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(120), watch.Elapsed.ToString());

        Assert.Equal(InkReader.MaxStrokes, Strokes(string.Concat(Enumerable.Repeat("<inkml:trace>0 0,1 1</inkml:trace>", InkReader.MaxStrokes + 5)), whole: false).Count);

        PptxSlideReader.Read(path, cancellationToken: Token, editable: true);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(180), watch.Elapsed.ToString());

        // One part shown over and over counts each time.
        var often = Save(string.Concat(Enumerable.Repeat(Content(), 6)), Ink(many.ToString()));
        Assert.Throws<ConversionRefusedException>(() => PptxSlideReader.Read(often, cancellationToken: Token));
    }
}
