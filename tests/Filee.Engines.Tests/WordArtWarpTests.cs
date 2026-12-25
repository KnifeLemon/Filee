// Word's WordArt bent into its shape: DrawingML text warps (wps:bodyPr/a:prstTxWarp) with their adjust values, and the
// built-in VML WordArt shapes (o:spt 137 to 175). DOCX built in code, read by DocxReader and composed as the renderer
// does. The curves themselves are tested with the slides' (SlideWordArtTests).

using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Docx;
using Filee.Engines.Rendering;
using Filee.Engines.Tests.RenderQuality;
using Filee.Engines.Typesetting;
using SkiaSharp;
using static Filee.Engines.Tests.DocxBuilder;

namespace Filee.Engines.Tests;

public sealed class WordArtWarpTests : IDisposable
{
    private const string Office = "xmlns:o=\"urn:schemas-microsoft-com:office:office\"";

    private readonly RepositoryFonts _fonts = RepositoryFonts.Load();
    private readonly Shaper _shaper = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("filee-word-warps").FullName;

    public void Dispose()
    {
        _shaper.Dispose();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>WordArt 200 × 100 pt, 100 pt below its paragraph.</summary>
    private static DocxBuilder Drawing(string warp, string text = "HHHHHHHH", string bodyPr = "")
    {
        const long Cx = 2540000, Cy = 1270000;
        var shape = $"<wps:wsp><wps:cNvSpPr txBox=\"1\"/><wps:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{Cx}\" cy=\"{Cy}\"/></a:xfrm>" +
            "<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom><a:noFill/></wps:spPr><wps:txbx><w:txbxContent>" +
            string.Concat(text.Split('\n').Select(t => $"<w:p><w:pPr><w:spacing w:before=\"0\" w:after=\"0\"/><w:jc w:val=\"center\"/></w:pPr><w:r><w:rPr><w:color w:val=\"FF0000\"/><w:sz w:val=\"40\"/></w:rPr><w:t>{t}</w:t></w:r></w:p>")) +
            $"</w:txbxContent></wps:txbx><wps:bodyPr lIns=\"0\" tIns=\"0\" rIns=\"0\" bIns=\"0\"{bodyPr}>{warp}</wps:bodyPr></wps:wsp>";
        return new DocxBuilder().Paragraph(P(R("Body")) + P(Anchor(ShapeUri, shape, Cx, Cy,
            "<wp:positionH relativeFrom=\"page\"><wp:posOffset>1270000</wp:posOffset></wp:positionH>",
            "<wp:positionV relativeFrom=\"page\"><wp:posOffset>2540000</wp:posOffset></wp:positionV>", "<wp:wrapNone/>")));
    }

    /// <summary>The box of <see cref="Drawing"/> on the page.</summary>
    private static readonly SKRect Box = SKRect.Create(100, 200, 200, 100);

    private static string Warp(string name, string adjust = "") => $"<a:prstTxWarp prst=\"{name}\"><a:avLst>{adjust}</a:avLst></a:prstTxWarp>";

    /// <summary>VML WordArt 200 × 100 pt of a built-in type, floating at the place of <see cref="Box"/> or in the line.</summary>
    private static DocxBuilder Vml(int type, string typeAdjust, string shapeAdjust = "", bool inline = false, string path = "fitshape=\"t\"", string size = "36pt")
    {
        var place = inline ? "" : "position:absolute;margin-left:100pt;margin-top:200pt;mso-position-horizontal-relative:page;mso-position-vertical-relative:page;z-index:5;";
        return new DocxBuilder().Paragraph(P(R("Body")) + $"<w:p><w:r><w:pict {Office}><v:shapetype id=\"_x0000_t{type}\" coordsize=\"21600,21600\" o:spt=\"{type}\" adj=\"{typeAdjust}\">" +
            $"<v:path textpathok=\"t\"/><v:textpath on=\"t\" {path}/></v:shapetype><v:shape id=\"a\" type=\"#_x0000_t{type}\"{(shapeAdjust.Length > 0 ? $" adj=\"{shapeAdjust}\"" : "")} " +
            $"style=\"{place}width:200pt;height:100pt\" fillcolor=\"red\" stroked=\"f\"><v:textpath style=\"font-family:&quot;Noto Sans&quot;;font-size:{size}\" string=\"HHHHHHHH\"/></v:shape></w:pict></w:r></w:p>");
    }

    private HDocument Read(DocxBuilder docx) => DocxReader.Read(docx.Save(Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".docx")), Path.Combine(_folder, "media"));

    private PageContent Compose(DocxBuilder docx)
    {
        Assert.SkipUnless(_fonts.Has(RepositoryFonts.Latin), "Noto Sans is not in src/Filee.App/Assets/Fonts (build/fetch-fonts.ps1)");
        return new PageComposer(new FontResolver(_fonts), _shaper, styles: StyleResolver.FromTemplate()).Compose(Read(docx), TestContext.Current.CancellationToken).Pages[0];
    }

    private static HTextArt? Art(HDocument document) =>
        document.Sections[0].Blocks.OfType<HParagraph>().SelectMany(p => p.Inlines).Select(i => i is HWordArt art ? art.Box : i).OfType<HTextBox>().Single().TextArt;

    /// <summary>The highest and lowest red of the page in a column a share of the box across; null when there is none.</summary>
    private static (float Top, float Bottom)? Column(SKBitmap page, double share, SKRect? box = null)
    {
        var area = box ?? Box;
        var (top, bottom) = (int.MaxValue, int.MinValue);
        for (var x = (int)(area.Left + area.Width * share) - 8; x < (int)(area.Left + area.Width * share) + 8; x++)
        {
            for (var y = 0; y < page.Height; y++)
            {
                if (page.GetPixel(x, y) is { Red: > 200, Green: < 90 })
                    (top, bottom) = (Math.Min(top, y), Math.Max(bottom, y + 1));
            }
        }
        return top < bottom ? ((top - area.Top) / area.Height, (bottom - area.Top) / area.Height) : null;
    }

    // ───────────────────────── DrawingML ─────────────────────────

    [Fact]
    public void Warps_and_their_adjust_values_are_read()
    {
        var art = Art(Read(Drawing(Warp("textChevron", "<a:gd name=\"adj\" fmla=\"val 60000\"/>"))))!;
        Assert.Equal(("textChevron", 60000), (art.Warp!.Name, art.Warp.Adjust!["adj"]));

        // Plain text, and what isn't a warp, stay as they were.
        foreach (var plain in new[] { "textPlain", "textNoShape", "textSpiral" })
            Assert.Equal(new HTextArt(Fit: plain != "textNoShape"), Art(Read(Drawing(Warp(plain)))));
        Assert.Equal(new HTextArt(Fit: true), Art(Read(Drawing(Warp("textPlain", "<a:gd name=\"adj\" fmla=\"val 50000\"/>")))));
        Assert.Equal("textPlain", Art(Read(Drawing(Warp("textPlain", "<a:gd name=\"adj\" fmla=\"val 30000\"/>"))))!.Warp!.Name);
        Assert.Null(Art(Read(Drawing(""))));
    }

    [Fact]
    public void Wordart_is_drawn_between_the_edges_of_its_warp()
    {
        using var page = Compose(Drawing(Warp("textChevron", "<a:gd name=\"adj\" fmla=\"val 60000\"/>"))).Render(72);

        // Both edges rise by 60 % of the height to the middle.
        var (left, middle, right) = (Column(page, 0.05)!.Value, Column(page, 0.5)!.Value, Column(page, 0.95)!.Value);
        Assert.InRange(left.Top, 0.38, 0.6);
        Assert.InRange(left.Bottom, 0.9, 1.01);
        Assert.InRange(middle.Top, -0.01, 0.05);
        Assert.InRange(middle.Bottom, 0.38, 0.56);
        Assert.InRange(right.Top, 0.38, 0.6);
    }

    [Fact]
    public void Letters_along_an_arch_keep_their_size_and_their_text()
    {
        var page = Compose(Drawing(Warp("textArchUp"), "Hoch\nTief"));

        var letters = page.Items.OfType<GlyphItem>().Select(g => g.Run).Where(r => r.Transform is not null).ToList();
        Assert.Equal("HochTief", string.Concat(letters.Select(r => r.Text)));
        foreach (var letter in letters)
            Assert.Equal(1, letter.Transform!.Value.MapVector(1, 0).Length, 2);
        // The first line stands on the arch, centred, the second below it.
        static SKPoint At(GlyphRun letter) => letter.Transform!.Value.MapPoint(letter.Positions[0]);
        Assert.InRange((At(letters[1]).X + At(letters[2]).X) / 2, Box.MidX - 14, Box.MidX + 8);
        Assert.InRange(At(letters[1]).Y, Box.Top - 2, Box.Top + 6);
        Assert.True(At(letters[5]).Y > At(letters[1]).Y + 15);
    }

    [Fact]
    public void The_lines_are_dealt_out_to_the_bands_of_a_warp()
    {
        var letters = Compose(Drawing(Warp("textButtonPour"), "HHHHH\nIIIII\nLLLLL")).Items.OfType<GlyphItem>().Select(g => g.Run).Where(r => r.Transform is not null).ToList();

        // The upper ring, the bar across the middle and the lower ring.
        Assert.Equal("HHHHHIIIIILLLLL", string.Concat(letters.Select(r => r.Text)));
        float[] y = [.. new[] { 2, 7, 12 }.Select(i => (letters[i].Transform!.Value.MapPoint(TextWarp.Middle(letters[i] with { Transform = null })).Y - Box.Top) / Box.Height)];
        Assert.True(y[0] is > 0 and < 0.3f && y[1] is > 0.4f and < 0.6f && y[2] is > 0.7f and < 1, string.Join(" ", y));
    }

    [Fact]
    public void Text_of_thousands_of_letters_is_fitted_and_not_bent()
    {
        var page = Compose(Drawing(Warp("textWave1"), new string('H', 1500)));
        Assert.Contains(page.Items.OfType<GlyphItem>(), g => g.Run.Text.Length > 500);
    }

    // ───────────────────────── VML ─────────────────────────

    [Theory]
    [InlineData(137, "textStop")]
    [InlineData(144, "textArchUp")]
    [InlineData(156, "textWave1")]
    [InlineData(158, "textDoubleWave1")]
    [InlineData(172, "textSlantUp")]
    [InlineData(175, "textCanDown")]
    [InlineData(136, null)]
    [InlineData(24, null)]
    [InlineData(1, null)]
    public void Built_in_shapes_are_the_warps_their_numbers_name(int type, string? warp)
    {
        var art = Art(Read(Vml(type, "")))!;
        Assert.Equal((warp, warp is not null, true), (art.Warp?.Name, art.Ink, art.Fit));
    }

    [Fact]
    public void Adjust_values_are_taken_over_where_the_file_shows_what_they_count()
    {
        // Chevron: 5400 of 21600 is DrawingML's 25 %.
        Assert.Equal(50000, Art(Read(Vml(140, "5400", "10800")))!.Warp!.Adjust!["adj"], 6);
        // Arch: 180° in 1/65536 of a degree is DrawingML's 180° in 1/60000.
        Assert.Equal(12600000, Art(Read(Vml(144, "11796480", "-9830400")))!.Warp!.Adjust!["adj"], 6);
        // Another default, no default, no number: DrawingML's stays.
        Assert.Null(Art(Read(Vml(140, "7000", "10800")))!.Warp!.Adjust);
        Assert.Null(Art(Read(Vml(140, "", "10800")))!.Warp!.Adjust);
        Assert.Null(Art(Read(Vml(140, "5400", "x,1")))!.Warp!.Adjust);
    }

    [Fact]
    public void Vml_wordart_is_bent_and_spread_along_a_curve()
    {
        using var slant = Compose(Vml(172, "12000")).Render(72);
        Assert.True(Column(slant, 0.05)!.Value.Top > 0.35 && Column(slant, 0.95)!.Value.Top < 0.05);

        // fitpath: from one end of the arch to the other, as high as the font size.
        var arch = Compose(Vml(144, "11796480", path: "fitpath=\"t\"", size: "12pt"));
        var letters = arch.Items.OfType<GlyphItem>().Select(g => g.Run).Where(r => r.Transform is not null).ToList();
        Assert.Equal(8, letters.Count);
        Assert.True(letters[0].Transform!.Value.MapPoint(letters[0].Positions[0]).Y > Box.Top + 30);
        Assert.All(letters, l => Assert.Equal(12, l.Transform!.Value.MapVector(0, 1).Length * l.Size, 1));
    }

    [Fact]
    public void Bent_wordart_in_the_line_takes_its_place_there()
    {
        var document = Read(Vml(172, "12000", inline: true));
        // Text for the writers.
        var art = Assert.Single(document.Sections[0].Blocks.OfType<HParagraph>().SelectMany(p => p.Inlines).OfType<HWordArt>());
        Assert.Equal("HHHHHHHH", art.Text);

        using var page = Compose(Vml(172, "12000", inline: true)).Render(72);
        // One inch from the edges, below the body's line.
        var box = SKRect.Create(72, 80, 200, 100);
        Assert.True(Column(page, 0.05, box)!.Value.Top > Column(page, 0.95, box)!.Value.Top + 0.3);

        // Plain WordArt stays text.
        Assert.DoesNotContain(Read(Vml(136, "10800", inline: true)).Sections[0].Blocks.OfType<HParagraph>().SelectMany(p => p.Inlines), i => i is HWordArt or HTextBox);
    }
}
