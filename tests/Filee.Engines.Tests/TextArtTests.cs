// 글맵시 (한글's text art) along its shape: which shapes there are and how HWP and HWPX name them, where the shapes take the
// text, and the outline, shadow and colours it is drawn with. The files are built here; what is drawn is looked at in a
// picture of the page, with the repository's fonts.

using System.IO.Compression;
using System.Text.RegularExpressions;
using Filee.Engines.Hwp.Binary;
using Filee.Engines.Hwp.Hwpx;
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
        Assert.Equal(43, TextArtShape.Numbered.Count);
        Assert.Equal((16, 42), (TextArtShape.Of("WAVE1")!.Number, TextArtShape.Of(TextArtShape.Plain)!.Number));
        foreach (var shape in TextArtShape.Numbered)
        {
            var section = RoundTrip(Art(shape.Name));
            Assert.Contains($"textShape=\"{shape.Name}\"", section, StringComparison.Ordinal);
            // The shape's own points aren't written out.
            Assert.DoesNotContain("hp:outline", section, StringComparison.Ordinal);
        }
        // One HWP has no number for that is known becomes the plain one.
        Assert.Contains("textShape=\"RECTANGLE\"", RoundTrip(Art("ARCH_UP")), StringComparison.Ordinal);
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
        Assert.Equal(new HTextWarp(HTextWarpKind.Taper, 0.6, FlipHorizontal: true), art.Warp);
        Assert.Equal(new HTextShadow("#999999", 4, -12), art.Shadow);
        Assert.Equal(("#CC0000", HBorderStyle.Solid, false), (art.Line.Color, art.Line.Style, art.Hollow));

        Assert.True(Read(Art("RECTANGLE", line: Line, fill: ""), overHwp).Hollow);
        const string Colours = "<hc:fillBrush><hc:gradation type=\"LINEAR\" angle=\"0\" centerX=\"0\" centerY=\"0\" step=\"255\" colorNum=\"2\" stepCenter=\"50\" alpha=\"0\"><hc:color value=\"#FF0000\"/><hc:color value=\"#0000FF\"/></hc:gradation></hc:fillBrush>";
        Assert.Equal(["#FF0000", "#0000FF"], Read(Art("RECTANGLE", fill: Colours), overHwp).Gradient!.Colors);
    }

    [Fact]
    public void Only_shapes_that_are_not_known_are_counted()
    {
        foreach (var name in TextArtShape.Numbered.Select(s => s.Name).Concat(["ARCH_UP", "ARCH_DOWN", "CIRCLE", "x"]))
        {
            var document = Document(Art(name));
            var known = name == TextArtShape.Plain || TextArtShape.Of(name)?.Kind is not null;
            Assert.Equal((name, known ? 0 : 1), (name, document.LeftOut[HLeftOutKind.TextArtShape]));
        }
        Assert.Equal(["PARALLELOGRAM", "INVERTED_PARALLELOGRAM", "LEFT_TILT_CYLINDER", "RIGHT_TILT_CYLINDER", "THIN_CURVE_UP1", "THIN_CURVE_UP2",
            "THIN_CURVE_DOWN1", "THIN_CURVE_DOWN2", "INVERSED_FINGERNAIL", "FINGERNAIL", "GINKO_LEAF1", "GINKO_LEAF2"],
            TextArtShape.Numbered.Where(s => s.Kind is null && s.Name != TextArtShape.Plain).Select(s => s.Name));
    }

    [Fact]
    public void Points_and_offsets_out_of_all_bounds_are_bounded()
    {
        var points = $"<hp:outline cnt=\"9\">{string.Concat(Enumerable.Repeat("<hc:pt x=\"2147483647\" y=\"-2147483648\"/>", 5000))}</hp:outline>";
        foreach (var shape in TextArtShape.Numbered)
        {
            var art = Read(Art(shape.Name, Shadow("DROP").Replace("offsetX=\"4\"", "offsetX=\"2147483647\"", StringComparison.Ordinal), points));
            Assert.InRange(art.Warp?.Amount ?? 0, 0, 0.95);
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
    [InlineData("REDUCE_RIGHT", 0, 1, 0.125, 0.875, 0.25, 0.75)]
    [InlineData("TOP_RIBBON_RECTANGLE", 0, 1, 0.383, 1, 0, 1)]
    [InlineData("BOTTOM_RIBBON_RECTANGLE", 0, 1, 0, 0.617, 0, 1)]
    [InlineData("CHEVRON", 0.248, 1, 0, 0.752, 0.248, 1)]
    [InlineData("CHEVRON_DOWN", 0, 0.752, 0.248, 1, 0, 0.752)]
    [InlineData("BOW_TIE", 0, 1, 0.383, 0.617, 0, 1)]
    [InlineData("HEXAGON", 0.248, 0.752, 0, 1, 0.248, 0.752)]
    [InlineData("WAVE1", 0.125, 0.875, 0.125, 0.875, 0.125, 0.875)]
    [InlineData("WAVE4", 0.25, 1, 0, 0.75, 0.25, 1)]
    [InlineData("DEFLATE_TOP", 0, 1, 0.58, 1, 0, 1)]
    [InlineData("DEFLATE_BOTTOM", 0, 1, 0, 0.421, 0, 1)]
    [InlineData("INFLATE", 0.197, 0.803, 0, 1, 0.197, 0.803)]
    public void A_shape_s_edges_are_where_its_point_puts_them(string name, double leftTop, double leftBottom, double top, double bottom, double rightTop, double rightBottom)
    {
        var warp = TextArtShape.Of(name)!.Drawn([])!;
        double[] at = [.. new[] { 0, 0.5, 1 }.SelectMany(u => new[] { TextWarp.Map(warp, u, 0).Y, TextWarp.Map(warp, u, 1).Y })];
        Assert.Equal([leftTop, leftBottom, top, bottom, rightTop, rightBottom], at.Select(y => Math.Round(y, 3)));
    }

    [Fact]
    public void Every_shape_stays_in_its_box_and_keeps_its_text_the_right_way_round()
    {
        foreach (var shape in TextArtShape.Numbered.Append(TextArtShape.Of("ARCH_UP")!).Append(TextArtShape.Of("ARCH_DOWN")!).Where(s => s.Kind is not null))
        {
            foreach (var points in new HPoint[][] { [], [new(0, 0)], [new(1000, 1000)], [new(500, 500)] })
            {
                var warp = shape.Drawn(points)!;
                for (var u = 0.0; u <= 1; u += 0.05)
                {
                    var ((x, top), (_, bottom)) = (TextWarp.Map(warp, u, 0), TextWarp.Map(warp, u, 1));
                    Assert.True(top <= bottom + 1e-9 || shape.Name.StartsWith("ARCH", StringComparison.Ordinal), $"{shape.Name} at {u}");
                    Assert.InRange(x, -1e-9, 1 + 1e-9);
                    Assert.InRange(top, -1e-9, 1 + 1e-9);
                    Assert.InRange(bottom, -1e-9, 1 + 1e-9);
                    Assert.True(u < 0.05 || x > TextWarp.Map(warp, u - 0.05, 0).X, $"{shape.Name} at {u}");
                }
            }
        }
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

        using var bent = TextWarp.Bend(path, new SKRect(0, 0, 100, 10), new HTextWarp(HTextWarpKind.Hill, 0.5), new SKRect(10, 20, 210, 60));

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
