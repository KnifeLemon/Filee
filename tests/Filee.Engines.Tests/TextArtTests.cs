// 글맵시 (한글's text art) along its shape: which shapes there are and how HWP and HWPX name them, where the shapes take the
// text, and the outline, shadow and colours it is drawn with. The files are built here; what is drawn is looked at in a
// picture of the page, with the repository's fonts.

using System.IO.Compression;
using System.Text.RegularExpressions;
using Filee.Engines.Hwp.Binary;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Rendering;
using Filee.Engines.Tests.RenderQuality;
using Filee.Engines.Typesetting;
using SkiaSharp;
using UglyToad.PdfPig;

#pragma warning disable CA1416 // PDFtoImage runs on Windows, Linux and macOS, the platforms the tests run on

namespace Filee.Engines.Tests;

public sealed class TextArtTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private string File(string name) => Path.Combine(fx.NewFolder(), name);

    private static string Shadow(string type) => $"<hp:shadow type=\"{type}\" color=\"#999999\" offsetX=\"4\" offsetY=\"-12\" alpha=\"0\"/>";

    /// <summary>A text art with <paramref name="shadow"/>, the shape's <paramref name="points"/> and a line.</summary>
    private static string Art(string shape, string shadow = "", string points = "", string line = "", string? fill = null)
    {
        var art = HangulCharacterTests.Art("가나다", shape);
        art = art.Replace("align=\"CENTER\"/>", $"align=\"CENTER\">{shadow}</hp:textartPr>{points}", StringComparison.Ordinal)
            .Replace("<hc:fillBrush>", line + "<hc:fillBrush>", StringComparison.Ordinal);
        return fill is null ? art : Regex.Replace(art, "<hc:fillBrush>.*?</hc:fillBrush>", fill);
    }

    private HTextArt Read(string art, bool overHwp = false)
    {
        var document = Document(art, overHwp);
        return document.Sections[0].Blocks.OfType<HParagraph>().SelectMany(p => p.Inlines).OfType<HTextBox>().Single().TextArt!;
    }

    private HDocument Document(string art, bool overHwp = false)
    {
        var (hwpx, hwp) = (File("a.hwpx"), File("a.hwp"));
        HangulCharacterTests.Package(hwpx, art);
        if (!overHwp)
            return HwpxReader.ReadForLayout(hwpx, File("media"));
        HwpxToHwp.Write(hwpx, hwp);
        return HwpReader.ReadForLayout(hwp, File("media"));
    }

    /// <summary>The section of the HWPX → HWP → HWPX a text art went through.</summary>
    private string RoundTrip(string art)
    {
        var (hwpx, hwp, back) = (File("a.hwpx"), File("a.hwp"), File("b.hwpx"));
        HangulCharacterTests.Package(hwpx, art);
        HwpxToHwp.Write(hwpx, hwp);
        HwpReader.ToHwpx(hwp, back);
        using var zip = ZipFile.OpenRead(back);
        using var reader = new StreamReader(zip.GetEntry("Contents/section0.xml")!.Open());
        return reader.ReadToEnd();
    }

    // ───────────────────────── The shapes ─────────────────────────

    [Fact]
    public void Every_numbered_shape_stays_the_same_over_hwp()
    {
        Assert.Equal(55, TextArtShape.Numbered.Count);
        Assert.Equal((16, 42, 48, 54), (TextArtShape.Of("WAVE1")!.Number, TextArtShape.Of(TextArtShape.Plain)!.Number, TextArtShape.Of("ARCH_UP")!.Number, TextArtShape.Of("DOUBLE_LINE_CIRCLE")!.Number));
        foreach (var shape in TextArtShape.Numbered)
        {
            var section = RoundTrip(Art(shape.Name));
            Assert.Contains($"textShape=\"{shape.Name}\"", section, StringComparison.Ordinal);
            // The shape's own points aren't written out.
            Assert.DoesNotContain("hp:outline", section, StringComparison.Ordinal);
        }
        // One that isn't known becomes the plain one.
        Assert.Contains("textShape=\"RECTANGLE\"", RoundTrip(Art("SPIRAL")), StringComparison.Ordinal);
    }

    [Fact]
    public void Points_shadow_and_spacing_stay_over_hwp()
    {
        var section = RoundTrip(Art("WAVE1", Shadow("CONTINUOUS"), "<hp:outline cnt=\"2\"><hc:pt x=\"1000\" y=\"400\"/><hc:pt x=\"500\" y=\"1000\"/></hp:outline>")
            .Replace("lineSpacing=\"120\" charSpacing=\"100\"", "lineSpacing=\"150\" charSpacing=\"110\"", StringComparison.Ordinal));

        Assert.Matches("<hp:outline cnt=\"2\"><hc:pt x=\"1000\" y=\"400\" /><hc:pt x=\"500\" y=\"1000\" /></hp:outline>", section);
        Assert.Matches("lineSpacing=\"150\" charSpacing=\"110\" align=\"CENTER\"><hp:shadow type=\"CONTINUOUS\" color=\"#999999\" offsetX=\"4\" offsetY=\"-12\"", section);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_look_is_read_from_both_formats(bool overHwp)
    {
        const string Line = "<hp:lineShape color=\"#CC0000\" width=\"60\" style=\"SOLID\"/>";
        var plain = Read(Art("RECTANGLE"), overHwp);
        Assert.Equal((null, null, false, HBorderStyle.None, null), (plain.Warp, plain.Gradient, plain.Hollow, plain.Line.Style, plain.Shadow));

        var art = Read(Art("DOWNWARD_CASCADE", Shadow("DROP"), "<hp:outline cnt=\"1\"><hc:pt x=\"0\" y=\"600\"/></hp:outline>", Line), overHwp);
        Assert.Equal(("taper", 600, true, false), (art.Warp!.Name, art.Warp.Adjust!["a"], art.Warp.FlipHorizontal, art.Warp.FlipVertical));
        Assert.Equal(new HTextShadow("#999999", 4, -12), art.Shadow);
        Assert.Equal(("#CC0000", HBorderStyle.Solid, false), (art.Line.Color, art.Line.Style, art.Hollow));

        Assert.True(Read(Art("RECTANGLE", line: Line, fill: ""), overHwp).Hollow);
        const string Colours = "<hc:fillBrush><hc:gradation type=\"LINEAR\" angle=\"0\" centerX=\"0\" centerY=\"0\" step=\"255\" colorNum=\"2\" stepCenter=\"50\" alpha=\"0\"><hc:color value=\"#FF0000\"/><hc:color value=\"#0000FF\"/></hc:gradation></hc:fillBrush>";
        Assert.Equal(["#FF0000", "#0000FF"], Read(Art("RECTANGLE", fill: Colours), overHwp).Gradient!.Colors);
    }

    [Fact]
    public void Only_shapes_that_are_not_known_are_counted()
    {
        foreach (var name in TextArtShape.Numbered.Select(s => s.Name).Append("SPIRAL"))
        {
            var document = Document(Art(name));
            Assert.Equal((name, name == "SPIRAL" ? 1 : 0), (name, document.LeftOut[HLeftOutKind.TextArtShape]));
            Assert.True(name is TextArtShape.Plain or "SPIRAL" || TextArtShape.Of(name)!.Drawn([]) is { } warp && (TextArtBend.Map(warp) is not null || TextArtCircles.Knows(warp.Name)), name);
        }
    }

    [Fact]
    public void Points_and_offsets_out_of_all_bounds_are_bounded()
    {
        var points = $"<hp:outline cnt=\"9\">{string.Concat(Enumerable.Repeat("<hc:pt x=\"2147483647\" y=\"-2147483648\"/>", 5000))}</hp:outline>";
        foreach (var shape in TextArtShape.Numbered)
        {
            var art = Read(Art(shape.Name, Shadow("DROP").Replace("offsetX=\"4\"", "offsetX=\"2147483647\"", StringComparison.Ordinal), points));
            Assert.InRange(art.Warp?.Adjust?["a"] ?? 0, 0, 950);
            Assert.Equal(100, art.Shadow!.X);
        }
        Assert.Equal(TextArtShape.MaxPoints, Regex.Count(RoundTrip(Art("WAVE1", points: points)), "<hc:pt x="));
    }

    // ───────────────────────── Bending ─────────────────────────

    /// <summary>The top and bottom edge of a shape at the left end, in the middle and at the right end.</summary>
    [Theory]
    [InlineData("INVERTED_UPWARD_CASCADE", 0, 1, 0.354, 1, 0.708, 1)]
    [InlineData("UPWARD_CASCADE", 0, 1, 0, 0.646, 0, 0.292)]
    [InlineData("DOWNWARD_CASCADE", 0, 0.292, 0, 0.646, 0, 1)]
    [InlineData("REDUCE_RIGHT", 0, 1, 0.17, 0.83, 0.34, 0.66)]
    [InlineData("TOP_RIBBON_RECTANGLE", 0, 1, 0.383, 1, 0, 1)]
    [InlineData("BOTTOM_RIBBON_RECTANGLE", 0, 1, 0, 0.617, 0, 1)]
    [InlineData("CHEVRON", 0.248, 1, 0, 0.752, 0.248, 1)]
    [InlineData("CHEVRON_DOWN", 0, 0.752, 0.248, 1, 0, 0.752)]
    [InlineData("BOW_TIE", 0, 1, 0.383, 0.617, 0, 1)]
    [InlineData("HEXAGON", 0.248, 0.752, 0, 1, 0.248, 0.752)]
    [InlineData("WAVE1", 0.25, 0.75, 0.25, 0.75, 0.25, 0.75)]
    [InlineData("WAVE4", 0.25, 1, 0, 0.75, 0.25, 1)]
    [InlineData("DEFLATE_TOP", 0, 1, 0.58, 1, 0, 1)]
    [InlineData("DEFLATE_BOTTOM", 0, 1, 0, 0.421, 0, 1)]
    [InlineData("INFLATE", 0.197, 0.803, 0, 1, 0.197, 0.803)]
    public void A_shape_s_edges_are_where_its_point_puts_them(string name, double leftTop, double leftBottom, double top, double bottom, double rightTop, double rightBottom)
    {
        var map = TextArtBend.Map(TextArtShape.Of(name)!.Drawn([])!)!;
        double[] at = [.. new[] { 0, 0.5, 1 }.SelectMany(u => new[] { map(u, 0).Y, map(u, 1).Y })];
        Assert.Equal([leftTop, leftBottom, top, bottom, rightTop, rightBottom], at.Select(y => Math.Round(y, 3)));
    }

    [Fact]
    public void Every_shape_stays_in_its_box_and_keeps_its_text_the_right_way_round()
    {
        foreach (var shape in TextArtShape.Numbered.Where(s => s.Curve is not null))
        {
            foreach (var points in new HPoint[][] { [], [new(0, 0)], [new(1000, 1000)], [new(500, 500)] })
            {
                var map = TextArtBend.Map(shape.Drawn(points)!)!;
                for (var u = 0.0; u <= 1; u += 0.05)
                {
                    var ((left, top), (right, bottom)) = (map(u, 0), map(u, 1));
                    Assert.True(top <= bottom + 1e-6, $"{shape.Name} at {u}");
                    foreach (var at in new[] { left, top, right, bottom })
                        Assert.True(at is > -0.005 and < 1.005, $"{shape.Name} at {u}: {at}");
                    Assert.True(u < 0.05 || left >= map(u - 0.05, 0).X, $"{shape.Name} at {u}");
                }
            }
        }
    }

    /// <summary>Curved shapes against what 한글 2024 draws: points across and down the text, and where they are in the box.</summary>
    [Theory]
    [InlineData("LEFT_TILT_CYLINDER", 0.45, 0.5, 0.473, 0.354)]
    [InlineData("BOTTOM_WIDE_CYLINDER", 0.655, 0, 0.594, 0.147)]
    [InlineData("THIN_CURVE_UP1", 0.348, 0, 0.348, 0.455)]
    [InlineData("THIN_CURVE_DOWN1", 0.348, 0, 0.348, 0.438)]
    [InlineData("INVERSED_FINGERNAIL", 0.143, 1, 0.226, 0.769)]
    [InlineData("GINKO_LEAF1", 0.757, 1, 0.859, 0.668)]
    [InlineData("INFLATE_UP_CONVEX", 0.245, 1, 0.245, 0.888)]
    [InlineData("CIRCLE", 0.143, 0, 0.253, 0.08)]
    [InlineData("CURVE_DOWN", 0.552, 0, 0.552, 0.449)]
    [InlineData("LEFT_CYLINDER", 0.5, 0.5, 0.4, 0.5)]
    [InlineData("WAVE2", 0.757, 0, 0.757, 0.436)]
    public void Curves_are_those_of_hangul(string name, double u, double v, double x, double y)
    {
        var (left, top) = TextArtBend.Map(TextArtShape.Of(name)!.Drawn([])!)!(u, v);
        Assert.InRange(left, x - 0.012, x + 0.012);
        Assert.InRange(top, y - 0.012, y + 0.012);
    }

    /// <summary>
    /// Letters on circles: where the first and the last of eight blocks (and those of a second line) are in the box, and
    /// which way up they stand, as 한글 2024 has them.
    /// </summary>
    [Theory]
    [InlineData("ARCH_UP", 1, 0.087, 0.838, 0.914, 0.838, true)]
    [InlineData("ARCH_DOWN", 1, 0.048, 0.181, 0.953, 0.181, false)]
    [InlineData("SINGLE_LINE_CIRCLE1", 1, 0.157, 0.359, 0.156, 0.644, true)]
    [InlineData("SINGLE_LINE_CIRCLE2", 1, 0.097, 0.669, 0.097, 0.334, false)]
    [InlineData("DOUBLE_LINE_CIRCLE", 1, 0.087, 0.838, 0.914, 0.838, true)]
    [InlineData("DOUBLE_LINE_CIRCLE", 2, 0.115, 0.414, 0.941, 0.599, true)]
    [InlineData("TRIPLE_LINE_CIRCLE1", 3, 0.119, 0.347, 0.938, 0.665, true)]
    [InlineData("TRIPLE_LINE_CIRCLE2", 3, 0.119, 0.347, 0.119, 0.656, true)]
    public void Letters_stand_on_circles(string name, int lines, double firstX, double firstY, double lastX, double lastY, bool clockwise)
    {
        var bent = Stand(name, [.. Enumerable.Repeat(8, lines)]);

        Assert.Equal(8 * lines, bent.Letters.Count);
        var (first, second, last) = (Centre(bent.Letters[0]), Centre(bent.Letters[1]), Centre(bent.Letters[^1]));
        Assert.True(Math.Abs(first.X - firstX) < 0.05 && Math.Abs(first.Y - firstY) < 0.05, $"first {first}");
        Assert.True(Math.Abs(last.X - lastX) < 0.05 && Math.Abs(last.Y - lastY) < 0.05, $"last {last}");
        // Clockwise from the left is up.
        Assert.Equal(clockwise, second.Y < first.Y);
        foreach (var (path, _) in bent.Shapes)
            Assert.True(path.TightBounds is { Left: > -4, Top: > -4, Right: < 204, Bottom: < 204 }, $"{path.TightBounds}");
    }

    [Fact]
    public void Lines_on_circles_are_dealt_out_as_hangul_does()
    {
        // The upper half, the middle, the lower half: lines of one, two, three ... letters say where they went.
        int Middle(string name, int lines) => Stand(name, [.. Enumerable.Repeat(4, lines)]).Letters.Count(l => l.Transform!.Value is { SkewX: 0, SkewY: 0 }) / 4;
        Assert.Equal([0, 1, 1, 1, 2, 2], Enumerable.Range(2, 6).Select(n => Middle("TRIPLE_LINE_CIRCLE1", n)));
        Assert.Equal(0, Middle("DOUBLE_LINE_CIRCLE", 5));
        // Empty lines and hundreds of them are taken as they come.
        Assert.Equal(300, Stand("TRIPLE_LINE_CIRCLE2", [.. Enumerable.Repeat(1, 300)]).Letters.Count);
        Assert.Equal(2, Stand("TRIPLE_LINE_CIRCLE1", [0, 0, 2, 0]).Letters.Count);
        Assert.Empty(Stand("ARCH_UP", [0, 0]).Letters);
    }

    /// <summary>The middle of a letter in the 200 × 200 box, as shares of it.</summary>
    private static SKPoint Centre(GlyphRun letter)
    {
        using var outline = Filee.Engines.Metafiles.MetafileWriter.Outlines(letter);
        return new SKPoint(outline.TightBounds.MidX / 200, outline.TightBounds.MidY / 200);
    }

    /// <summary>Lines of so many full blocks on a circle in a 200 × 200 box.</summary>
    private static BentText Stand(string name, int[] lines)
    {
        Assert.SkipUnless(RepositoryFonts.Load().Has(RepositoryFonts.Korean), "Noto Sans KR is not in src/Filee.App/Assets/Fonts (build/fetch-fonts.ps1)");
        using var shaper = new Shaper();
        var layer = new PageContent(1000, 1000);
        var rows = new List<TextRow>();
        var layouter = new ParagraphLayouter(new FontResolver(RepositoryFonts.Load()), shaper);
        for (var i = 0; i < lines.Length; i++)
        {
            var paragraph = new HParagraph();
            paragraph.Inlines.Add(new HText(new string('■', lines[i]), new HCharFormat(Size: 1000, Font: RepositoryFonts.Korean, EastAsianFont: RepositoryFonts.Korean)));
            if (lines[i] > 0)
                layouter.Layout(paragraph, 10000).Lines[0].Draw(layer, 0, i * 12);
            rows.Add(new TextRow(layer.Items.Count, 0, 0, lines[i] * 10, lines[i] > 0 ? ((GlyphItem)layer.Items[^1]).Run.Positions[0].Y : 0));
        }
        return TextArtBend.Bend(layer, rows, new HTextWarp(name), new SKRect(0, 0, 200, 200)) ?? new BentText([], []);
    }

    [Fact]
    public void Straight_lines_bend_and_curves_stay_curves()
    {
        using var path = new SKPath();
        path.AddRect(new SKRect(0, 0, 100, 10));
        path.MoveTo(20, 5);
        path.CubicTo(20, 2, 80, 2, 80, 5);
        path.QuadTo(50, 8, 20, 5);
        path.Close();

        // Up by half the height in the middle.
        using var bent = TextWarp.Bend(path, new SKRect(0, 0, 100, 10), (u, v) => new SKPoint((float)(10 + 200 * u), (float)(20 + 20 * (Math.Pow(2 * u - 1, 2) + v))));

        // Both edges rise by half the height, so the text is half as high as its box.
        Assert.Equal(new SKRect(10, 20, 210, 60), Rounded(bent.TightBounds));
        Assert.True(bent.Contains(110, 38) && !bent.Contains(110, 45) && !bent.Contains(12, 35) && bent.Contains(12, 45));
        Assert.InRange(bent.PointCount, 100, 300);

        static SKRect Rounded(SKRect r) => new(MathF.Round(r.Left), MathF.Round(r.Top), MathF.Round(r.Right), MathF.Round(r.Bottom));
    }

    // ───────────────────────── Drawing ─────────────────────────

    /// <summary>What is drawn in a text art's box: how many of the picture's points in each part of it are of a colour.</summary>
    private static int Points(byte[] pdf, Func<SKColor, bool> which, Func<double, double, bool>? where = null)
    {
        using var page = PDFtoImage.Conversion.ToImage(pdf, 0, null, new PDFtoImage.RenderOptions(Dpi: 72, BackgroundColor: SKColors.White));
        var found = new List<(int X, int Y, SKColor Color)>();
        for (var y = 0; y < page.Height; y++)
        {
            for (var x = 0; x < page.Width; x++)
            {
                if (page.GetPixel(x, y) is { Red: < 245 } or { Green: < 245 } or { Blue: < 245 })
                    found.Add((x, y, page.GetPixel(x, y)));
            }
        }
        if (found.Count == 0)
            return 0;
        var (left, top, right, bottom) = (found.Min(p => p.X), found.Min(p => p.Y), found.Max(p => p.X), found.Max(p => p.Y));
        return found.Count(p => which(p.Color) && (where is null || where((p.X - left) / (double)(right - left), (p.Y - top) / (double)(bottom - top))));
    }

    private static bool Blue(SKColor c) => c.Blue > c.Red + 60;
    private static bool Red(SKColor c) => c.Red > c.Blue + 60;

    /// <summary>One text art of three full blocks alone on a page.</summary>
    private static byte[] Draw(HTextArt art, string text = "■■■")
    {
        Assert.SkipUnless(RepositoryFonts.Load().Has(RepositoryFonts.Korean), "Noto Sans KR is not in src/Filee.App/Assets/Fonts (build/fetch-fonts.ps1)");
        var format = new HCharFormat(Size: 2000, Font: RepositoryFonts.Korean, EastAsianFont: RepositoryFonts.Korean, Color: "#3366CC");
        var words = new HParagraph { MarkFormat = format };
        words.Inlines.Add(new HText(text, format));
        var box = new HTextBox { Width = 20000, Height = 10000, Line = HBorder.None, Padding = default, TextArt = art };
        box.Blocks.Add(words);
        var paragraph = new HParagraph();
        paragraph.Inlines.Add(box);
        var section = new HSection();
        section.Blocks.Add(paragraph);
        var document = new HDocument();
        document.Sections.Add(section);
        return FileeRenderer.ToPdf(document, TestContext.Current.CancellationToken);
    }

    private static readonly HTextArt Ink = new(Fit: true) { Ink = true };

    [Fact]
    public void Text_art_fills_its_box_and_a_slant_leaves_a_corner_of_it_empty()
    {
        static bool Corner(double x, double y) => x > 0.85 && y > 0.6;
        var plain = Draw(Ink);
        Assert.True(Points(plain, Blue, Corner) > 500);

        var slanted = Draw(Ink with { Warp = TextArtShape.Of("UPWARD_CASCADE")!.Drawn([]) });
        Assert.Equal(0, Points(slanted, _ => true, Corner));
        Assert.True(Points(slanted, Blue) > Points(plain, Blue) / 2);
    }

    [Fact]
    public void Outline_shadow_and_colours_are_drawn()
    {
        var line = new HBorder(HBorderStyle.Solid, 0.7, "#CC0000");
        var hollow = Draw(Ink with { Hollow = true, Line = line });
        Assert.True(Points(hollow, Red) > 200);
        Assert.Equal(0, Points(hollow, Blue));

        var lined = Draw(Ink with { Line = line });
        Assert.True(Points(lined, Red) > 200 && Points(lined, Blue) > 2000);

        static bool Grey(SKColor c) => Math.Abs(c.Red - c.Blue) < 12 && c.Red is > 130 and < 175;
        var shadow = Draw(Ink with { Shadow = new HTextShadow("#999999", 20, 20) });
        Assert.True(Points(shadow, Grey, (x, y) => x > 0.85 && y > 0.85) > 100);
        Assert.Equal(0, Points(shadow, Grey, (x, y) => x < 0.1 || y < 0.1));

        var colours = Draw(Ink with { Gradient = new HGradient(["#FF0000", "#0000FF"], 90) });
        Assert.True(Points(colours, Red) > 500 && Points(colours, Blue) > 500);
    }

    [Fact]
    public void The_pdf_has_the_text_of_bent_text_art_once()
    {
        var art = Ink with { Warp = TextArtShape.Of("WAVE1")!.Drawn([]), Shadow = new HTextShadow("#999999", 4, 12, Joined: true) };
        using var pdf = PdfDocument.Open(Draw(art, "가나다"));
        Assert.Equal("가나다", string.Concat(pdf.GetPage(1).Letters.Select(l => l.Value)).Trim());
    }

    [Fact]
    public void A_dash_is_not_blown_up_to_the_height_of_its_box()
    {
        Assert.InRange(Points(Draw(Ink, "―"), Blue), 1, 5000);
    }
}
