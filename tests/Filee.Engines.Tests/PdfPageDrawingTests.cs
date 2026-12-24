// What the page recorder (PdfSlideDrawing) draws beyond a page's own paths and text, looked at as pixels both ways it is
// used: PDF → SVG and PDF → PPTX, each made a picture again by Filee. The PDFs are raw objects in points, so every
// place looked at is where the content stream paints.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Pdf;
using Filee.Engines.Slides;
using SkiaSharp;

namespace Filee.Engines.Tests;

public class PdfPageDrawingTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const int Width = 400, Height = 300;

    private static readonly SKColor White = SKColors.White, Red = new(255, 0, 0), Blue = new(0, 0, 255);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A page of <paramref name="content"/> with Helvetica as /F1; <paramref name="more"/> are objects 6 and on.</summary>
    private string Page(string content, string resources = "", string entries = "", string catalog = "", params string[] more) =>
        RawPdf.Write(Path.Combine(fx.NewFolder(), "page.pdf"),
        [
            $"<</Type/Catalog/Pages 2 0 R{catalog}>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            $"<</Type/Page/Parent 2 0 R/MediaBox[0 0 {Width} {Height}]/Contents 5 0 R/Resources<</Font<</F1 4 0 R>>{resources}>>{entries}>>",
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>", RawPdf.Stream("", content), .. more,
        ]);

    private static string Form(string box, string content, string more = "") =>
        RawPdf.Stream($"/Type/XObject/Subtype/Form/BBox[{box}]/Resources<</Font<</F1 4 0 R>>>>{more}", content);

    private async Task<string> ConvertAsync(string path, string format)
    {
        var file = Assert.Single((await fx.ConvertAsync([path], new Preset { TargetFormat = format })).Files);
        Assert.Equal((FileState.Done, null), (file.State, file.ErrorKey));
        return Assert.Single(file.Outputs);
    }

    /// <summary>The PDF through <paramref name="format"/> as a picture.</summary>
    private async Task<SKBitmap> DrawnAsync(string pdf, string format)
    {
        var drawn = await ConvertAsync(pdf, format);
        if (format == "pptx")
            return SlideOutput.ToBitmaps(PptxSlideReader.Read(drawn, cancellationToken: Token), 144, cancellationToken: Token).Single();
        return SKBitmap.Decode(await ConvertAsync(drawn, "png"));
    }

    /// <summary>The colour at a place of the page (points, y up), on white.</summary>
    private static SKColor At(SKBitmap page, double x, double y)
    {
        var color = page.GetPixel((int)(x * page.Width / Width), (int)((Height - y) * page.Height / Height));
        byte Over(byte value) => (byte)(value * color.Alpha / 255 + 255 - color.Alpha);
        return new SKColor(Over(color.Red), Over(color.Green), Over(color.Blue));
    }

    private static void Shows(SKBitmap page, double x, double y, SKColor expected)
    {
        var actual = At(page, x, y);
        Assert.True(Math.Abs(actual.Red - expected.Red) < 40 && Math.Abs(actual.Green - expected.Green) < 40 && Math.Abs(actual.Blue - expected.Blue) < 40,
            $"{actual} at {x}, {y}, not {expected}");
    }

    /// <summary>Pixels in a box of the page (points, y up) close to <paramref name="color"/>.</summary>
    private static int Count(SKBitmap page, SKRect box, SKColor color)
    {
        var count = 0;
        for (var x = box.Left; x < box.Right; x += 0.5f)
        {
            for (var y = box.Top; y < box.Bottom; y += 0.5f)
            {
                var c = At(page, x, y);
                if (Math.Abs(c.Red - color.Red) < 60 && Math.Abs(c.Green - color.Green) < 60 && Math.Abs(c.Blue - color.Blue) < 60)
                    count++;
            }
        }
        return count;
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task An_annotation_that_doesnt_turn_with_the_page_stays_upright(int turn)
    {
        // Red on the left, blue on the right as shown on a page that isn't turned; its upper left corner is at (200, 150).
        var pdf = Page("0 1 0 rg 10 10 10 10 re f", "", $"/Rotate {turn}/Annots[<</Type/Annot/Subtype/Stamp/F 20/Rect[200 130 240 150]/AP<</N 6 0 R>>>>]", "",
            Form("0 0 40 20", "1 0 0 rg 0 0 20 20 re f 0 0 1 rg 20 0 20 20 re f"));

        using var page = SKBitmap.Decode(await ConvertAsync(await ConvertAsync(pdf, "svg"), "png"));

        // The corner on the turned page, from its upper left.
        var (width, height) = turn == 180 ? (Width, Height) : (Height, Width);
        var (x, y) = turn switch { 90 => (150, 200), 180 => (200, 150), _ => (150, 200) };
        var scale = page.Width / (double)width;
        Assert.Equal(height * scale, page.Height, 2.0);
        SKColor Shown(double right, double down) => page.GetPixel((int)((x + right) * scale), (int)((y + down) * scale));
        Assert.Equal(Red, Shown(10, 10));
        Assert.Equal(Blue, Shown(30, 10));
        Assert.NotEqual(Red, Shown(10, 25));
        Assert.NotEqual(Red, Shown(-5, 10));
    }

    // ───────── Form fields without an appearance ─────────

    /// <summary>A page of form fields (each the entries of a widget after its rectangle), objects 6 and on.</summary>
    private string Fields(string form, params (string Rect, string Entries)[] fields) =>
        Page("0 0 1 rg 270 10 20 20 re f", "", $"/Annots[{string.Join(' ', fields.Select((_, i) => $"{i + 6} 0 R"))}]",
            $"/AcroForm<</Fields[{string.Join(' ', fields.Select((_, i) => $"{i + 6} 0 R"))}]/DR<</Font<</F1 4 0 R>>>>{form}>>",
            [.. fields.Select(f => $"<</Type/Annot/Subtype/Widget/Rect[{f.Rect}]{f.Entries}>>")]);

    private const string RedText = "/DA(/F1 20 Tf 1 0 0 rg)";

    /// <summary>The columns (points) in which the box shows red.</summary>
    private static List<float> RedColumns(SKBitmap page, SKRect box) =>
        [.. Enumerable.Range(0, (int)(box.Width * 2)).Select(i => box.Left + i / 2f).Where(x => Count(page, new SKRect(x, box.Top, x + 0.5f, box.Bottom), Red) > 0)];

    [Theory]
    [InlineData("svg")]
    [InlineData("pptx")]
    public async Task Fields_that_have_only_a_value_are_drawn_from_it(string format)
    {
        var pdf = Fields("/DA(/F1 20 Tf 1 0 0 rg)",
            ("10 210 100 240", "/FT/Tx/T(left)/V(III)/MK<</BG[0 1 0]>>"),
            ("110 210 200 240", $"/FT/Tx/T(right)/V(III)/Q 2{RedText}"),
            ("10 170 90 200", $"/FT/Tx/T(comb)/Ff 16777216/MaxLen 4/V(II){RedText}"),
            ("110 150 150 200", $"/FT/Tx/T(lines)/Ff 4096/V(I I I I I I I I I I I I){RedText}"),
            ("10 110 30 130", "/FT/Btn/T(on)/AS/Yes/V/Yes/DA(/ZaDb 0 Tf 1 0 0 rg)/MK<</CA(n)>>"),
            ("40 110 60 130", "/FT/Btn/T(off)/AS/Off/V/Off/DA(/ZaDb 0 Tf 1 0 0 rg)/MK<</CA(n)>>"),
            ("70 110 90 130", "/FT/Btn/Ff 32768/T(radio)/AS/A/V/A/DA(/ZaDb 0 Tf 1 0 0 rg)/MK<</CA(l)>>"),
            ("110 110 200 140", $"/FT/Ch/Ff 131072/T(combo)/V(x)/Opt[[(x)(I)]]{RedText}"),
            ("10 60 90 100", $"/FT/Ch/T(list)/V(I)/Opt[(I)(I)]{RedText}"),
            ("110 60 130 100", $"/FT/Tx/T(turned)/V(I){RedText}/MK<</R 90>>"),
            ("150 60 200 100", $"/FT/Tx/T(hidden)/V(WWW)/F 2{RedText}"),
            ("210 60 290 100", $"/FT/Tx/T(other)/V<FEFFAC00B098B2E4>{RedText}"));

        using var page = await DrawnAsync(pdf, format);

        var left = RedColumns(page, new SKRect(10, 212, 100, 238));
        Assert.True(left is [>= 11 and < 17, .., < 32], $"left: {string.Join(' ', left)}");
        Shows(page, 60, 225, new SKColor(0, 255, 0));
        Assert.True(RedColumns(page, new SKRect(110, 212, 200, 238)) is [> 178, .., < 199]);
        // Cells of 20 points: a letter in the middle of the first two.
        var comb = RedColumns(page, new SKRect(10, 172, 90, 198));
        Assert.All(comb, x => Assert.True(Math.Abs(x - 20) < 3 || Math.Abs(x - 40) < 3, $"comb: {x}"));
        Assert.True(comb.Exists(x => x < 25) && comb.Exists(x => x > 35));
        // Two lines at least, wrapped inside the field.
        Assert.True(Count(page, new SKRect(110, 177, 150, 200), Red) > 20 && Count(page, new SKRect(110, 151, 150, 173), Red) > 20);
        Assert.Equal(0, Count(page, new SKRect(151, 150, 260, 200), Red));
        Shows(page, 20, 120, Red);
        Shows(page, 50, 120, White);
        Shows(page, 80, 120, Red);
        Assert.InRange(Count(page, new SKRect(110, 112, 200, 138), Red), 40, 400); // one "I", not an "x"
        Assert.True(Count(page, new SKRect(10, 80, 90, 98), Red) > 20 && Count(page, new SKRect(10, 60, 90, 76), Red) > 20);
        // An "I" lying on its side is wider than high.
        Assert.InRange(RedColumns(page, new SKRect(110, 60, 130, 100)).Count, 20, 34);
        Assert.Equal(0, Count(page, new SKRect(150, 60, 200, 100), Red));
        Assert.True(Count(page, new SKRect(210, 60, 290, 100), Red) > 60, "text the form's font doesn't have");
        Shows(page, 280, 20, Blue);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("/NeedAppearances true", true)]
    public async Task A_field_that_has_an_appearance_is_drawn_anew_only_when_the_form_asks_for_it(string form, bool anew)
    {
        var pdf = Page("", "", "/Annots[6 0 R 8 0 R]", $"/AcroForm<</Fields[6 0 R 8 0 R]/DR<</Font<</F1 4 0 R>>>>{form}>>",
            $"<</Type/Annot/Subtype/Widget/Rect[10 210 100 240]/FT/Tx/T(a)/V(III){RedText}/AP<</N 7 0 R>>>>",
            Form("0 0 90 30", "0 0 1 rg 0 0 90 30 re f"),
            "<</Type/Annot/Subtype/Widget/Rect[110 210 200 240]/FT/Tx/T(b)/AP<</N 7 0 R>>>>"); // no value: its look stays

        using var page = await DrawnAsync(pdf, "svg");

        Assert.Equal(anew, Count(page, new SKRect(10, 210, 100, 240), Red) > 40);
        Shows(page, 90, 225, anew ? White : Blue);
        Shows(page, 150, 225, Blue);
    }

    [Fact]
    public async Task Damaged_and_endless_fields_leave_the_page_as_it_is()
    {
        var pdf = Fields("/NeedAppearances true",
            ("10 210 100 240", "/FT/Tx/Parent 6 0 R/Kids[6 0 R 7 0 R]"),
            ("10 170 90 200", $"/Parent 6 0 R/Kids[6 0 R]/V({new string('W', 200_000)})/Ff 4096"),
            ("10 170 90 200", $"/FT/Tx/V({string.Concat(Enumerable.Repeat("a ", 60_000))})/Ff 4096/DA(/F1 0 Tf)"),
            ("10 170 90 200", "/FT/Tx/V(1)/Ff 16777216/MaxLen 2000000000/MK<</BC[1 0 0]/R 2000000000>>"),
            ("0 0 1e30 1e30", $"/FT/Tx/V(1){RedText}"), ("5 5 5 5", $"/FT/Tx/V(1){RedText}"),
            ("10 100 90 130", "/FT/Tx/V 9 0 R/DA((((/Q[1]/MK[]"), ("10 100 90 130", "/FT/Ch/V[[[]]]/Opt[[][[]]1]/TI -4"), ("10 100 90 130", "/FT/Btn/AS 3/MK<</CA<>/BC[1 2 3 4 5]>>"));

        using var page = await DrawnAsync(pdf, "svg").WaitAsync(TimeSpan.FromSeconds(120), Token);

        Shows(page, 280, 20, Blue);
    }

    // ───────── Colour profiles ─────────

    /// <summary>An RGB profile of a gamma of 2.2 and Adobe RGB's primaries (D50).</summary>
    internal static byte[] WideProfile()
    {
        static byte[] Xyz(params double[] values) =>
            [.. "XYZ "u8, 0, 0, 0, 0, .. values.SelectMany(v => { var i = (int)Math.Round(v * 65536); return new[] { (byte)(i >> 24), (byte)(i >> 16), (byte)(i >> 8), (byte)i }; })];
        byte[] gamma = [.. "curv"u8, 0, 0, 0, 0, 0, 0, 0, 1, 2, 51];
        return XpsTests.Icc("mntr", "RGB ", "XYZ ", 2, ("rXYZ", Xyz(0.60974, 0.31111, 0.01947)), ("gXYZ", Xyz(0.20528, 0.62567, 0.06087)),
            ("bXYZ", Xyz(0.14919, 0.06322, 0.74457)), ("rTRC", gamma), ("gTRC", gamma), ("bTRC", gamma));
    }

    /// <summary>What <see cref="WideProfile"/>'s 0.2 0.6 0.4 is in sRGB (0.2 0.6 0.4 itself there is 51, 153, 102).</summary>
    private static readonly SKColor Wide = new(0, 154, 99);

    private static void IsClose(SKBitmap page, double x, double y, SKColor expected)
    {
        var actual = At(page, x, y);
        Assert.True(Math.Abs(actual.Red - expected.Red) <= 4 && Math.Abs(actual.Green - expected.Green) <= 4 && Math.Abs(actual.Blue - expected.Blue) <= 4,
            $"{actual} at {x}, {y}, not {expected}");
    }

    [Theory]
    [InlineData("svg")]
    [InlineData("pptx")]
    public async Task Colours_in_a_wide_RGB_profile_are_turned_into_sRGB(string format)
    {
        var picture = string.Concat(Enumerable.Repeat("339966", 16)) + ">";
        using var photo = new SKBitmap(16, 16);
        photo.Erase(new SKColor(0x33, 0x99, 0x66));
        using var jpeg = photo.Encode(SKEncodedImageFormat.Jpeg, 100);
        var pdf = Page("/W cs 0.2 0.6 0.4 sc 10 210 40 40 re f 0.2 0.6 0.4 rg 60 210 40 40 re f /W CS 0.2 0.6 0.4 SC 20 w 110 230 m 150 230 l S "
                + "/Spot cs 0.5 scn 160 210 40 40 re f /Tile cs 0.2 0.6 0.4 /P scn 210 210 40 40 re f /W cs 0.2 0.6 0.4 sc BT /F1 100 Tf 10 120 Td (I) Tj ET "
                + "q 40 0 0 40 60 130 cm /Raw Do Q q 40 0 0 40 110 130 cm /Photo Do Q q 40 0 0 40 160 130 cm /Palette Do Q q 210 130 40 40 re W n /Sh sh Q "
                + "q 40 0 0 40 10 60 cm BI /W 1 /H 1 /BPC 8 /CS /W /F /AHx ID 339966> EI Q",
            "/ColorSpace<</W[/ICCBased 6 0 R]/Spot[/Separation/Leaf 7 0 R<</FunctionType 2/Domain[0 1]/N 1/C0[1 1 1]/C1[0.2 0.6 0.4]>>]/Tile[/Pattern 7 0 R]>>"
                + "/Pattern<</P 8 0 R>>/XObject<</Raw 9 0 R/Photo 10 0 R/Palette 11 0 R>>"
                + "/Shading<</Sh<</ShadingType 2/ColorSpace/W/Coords[210 0 250 0]/Function<</FunctionType 2/Domain[0 1]/N 1/C0[0.2 0.6 0.4]/C1[0.2 0.6 0.4]>>>>>>",
            more:
            [
                RawPdf.Stream("/N 3", System.Text.Encoding.Latin1.GetString(WideProfile())), "[/ICCBased 6 0 R]",
                RawPdf.Stream("/Type/Pattern/PatternType 1/PaintType 2/TilingType 1/BBox[0 0 40 40]/XStep 40/YStep 40/Resources<<>>", "0 0 40 40 re f"),
                RawPdf.Stream("/Type/XObject/Subtype/Image/Width 4/Height 4/BitsPerComponent 8/ColorSpace 7 0 R/Filter/ASCIIHexDecode", picture),
                RawPdf.Stream("/Type/XObject/Subtype/Image/Width 16/Height 16/BitsPerComponent 8/ColorSpace[/ICCBased 6 0 R]/Filter/DCTDecode", System.Text.Encoding.Latin1.GetString(jpeg.ToArray())),
                RawPdf.Stream("/Type/XObject/Subtype/Image/Width 1/Height 1/BitsPerComponent 8/ColorSpace[/Indexed 7 0 R 1<000000339966>]/Filter/ASCIIHexDecode", "01>"),
            ]);

        using var page = await DrawnAsync(pdf, format);

        IsClose(page, 80, 230, new SKColor(51, 153, 102)); // device RGB beside it
        IsClose(page, 180, 230, new SKColor(127, 205, 179)); // half of the spot colour
        foreach (var (x, y) in new[] { (30, 230), (130, 230), (230, 230), (24, 155), (80, 150), (130, 150), (180, 150), (230, 150), (30, 80) })
            IsClose(page, x, y, Wide);
    }

    [Fact]
    public void An_RGB_profile_that_is_sRGB_or_damaged_leaves_its_colours_as_they_are()
    {
        Assert.Null(PdfIccRgb.Create(SrgbProfile.Bytes));
        var profile = WideProfile();
        Assert.Equal((1, 1, 1), PdfIccRgb.Create(profile)!.Convert(1, 1, 1) is var (r, g, b) ? (Math.Round(r, 1), Math.Round(g, 1), Math.Round(b, 1)) : default);
        PdfIccRgb.Create(profile)!.Convert(double.NaN, double.PositiveInfinity, -4);
        for (var length = 0; length < profile.Length; length++)
            PdfIccRgb.Create(profile[..length]);
        for (var i = 0; i < profile.Length; i++)
        {
            var damaged = (byte[])profile.Clone();
            damaged[i] ^= 0xFF;
            var (x, y, z) = PdfIccRgb.Create(damaged)?.Convert(0.2, 0.6, 0.4) ?? default;
            Assert.True(x is >= 0 and <= 1 && y is >= 0 and <= 1 && z is >= 0 and <= 1);
        }
    }

    [Theory]
    [InlineData("svg")]
    [InlineData("pptx")]
    public async Task Colour_spaces_that_name_each_other_and_damaged_profiles_end(string format)
    {
        var pdf = Page("/A cs 0 1 0 sc 10 210 40 40 re f /B cs 1 scn 60 210 40 40 re f /C cs 1 0 0 sc 110 210 40 40 re f 0 0 1 rg 160 210 40 40 re f",
            "/ColorSpace<</A 6 0 R/B[/Indexed/B 0<00>]/C[/ICCBased 7 0 R]>>",
            more: ["[/Indexed 6 0 R 0<00>]", RawPdf.Stream("/N 3/Filter/FlateDecode", "not deflated")]);

        using var page = await DrawnAsync(pdf, format);

        Shows(page, 180, 230, Blue);
    }

    // ───────── Annotations and form fields ─────────

    [Theory]
    [InlineData("svg")]
    [InlineData("pptx")]
    public async Task The_appearances_of_annotations_and_form_fields_are_drawn_as_a_viewer_shows_them(string format)
    {
        string[] annotations =
        [
            "/Subtype/Widget/FT/Tx/Rect[100 240 280 265]/F 4/AP<</N 7 0 R>>",
            // The state /AS picks; one without /AS is off.
            "/Subtype/Widget/FT/Btn/Rect[100 200 120 220]/AS/Yes/AP<</N<</Yes 8 0 R/Off 9 0 R>>>>",
            "/Subtype/Widget/FT/Btn/Rect[140 200 160 220]/AS/Off/AP<</N<</Yes 8 0 R/Off 9 0 R>>>>",
            "/Subtype/Widget/FT/Btn/Rect[180 200 200 220]/AP<</N<</Yes 8 0 R/Off 9 0 R>>>>",
            // Turned by its matrix and stretched onto its rectangle.
            "/Subtype/Stamp/Rect[300 200 340 280]/AP<</N 10 0 R>>",
            // Hidden, no-view, on a layer that is off, a popup, a broken one: none of them.
            "/Subtype/Stamp/Rect[20 20 60 60]/F 2/AP<</N 8 0 R>>",
            "/Subtype/Stamp/Rect[80 20 120 60]/F 32/AP<</N 8 0 R>>",
            "/Subtype/Stamp/Rect[140 20 180 60]/OC 11 0 R/AP<</N 8 0 R>>",
            "/Subtype/Popup/Rect[200 20 240 60]/AP<</N 8 0 R>>",
            "/Subtype/Stamp/Rect[260 20 300 60]/AP<</N 12 0 R>>",
            // Drawn although the page left a clip open and one before it is broken.
            "/Subtype/Stamp/Rect[320 20 360 60]/AP<</N 8 0 R>>",
        ];
        var pdf = Page("BT /F1 14 Tf 40 250 Td (Name:) Tj ET q 0 0 10 10 re W n", catalog: "/OCProperties<</OCGs[11 0 R]/D<</OFF[11 0 R]>>>>", entries: "/Annots 6 0 R",
            more:
            [
                $"[{string.Concat(annotations.Select(a => $"<</Type/Annot{a}>>"))}]",
                Form("0 0 180 25", "0.8 0.9 1 rg 0 0 180 25 re f q BT /F1 20 Tf 1 0 0 rg 4 6 Td (Jane) Tj ET Q"),
                Form("0 0 10 10", "1 0 0 rg 0 0 40 40 re f"),
                Form("0 0 10 10", "0 0 1 rg 0 0 40 40 re f"),
                Form("0 0 20 10", "1 0 0 rg 0 0 10 10 re f 0 0 1 rg 10 0 10 10 re f", "/Matrix[0 1 -1 0 0 0]"),
                "<</Type/OCG/Name(Off)>>",
                "<</Type/XObject/Subtype/Form/BBox[0 0 10]>>",
            ]);

        using var page = await DrawnAsync(pdf, format);

        Shows(page, 270, 252, new SKColor(204, 230, 255));
        Assert.InRange(Count(page, new SKRect(102, 242, 160, 264), Red), 60, 1500);
        foreach (var (x, y, color) in new[]
                 {
                     (110, 210, Red), (150, 210, Blue), (190, 210, Blue), (320, 220, Red), (320, 260, Blue), (320, 285, White), (345, 240, White),
                     (40, 40, White), (100, 40, White), (160, 40, White), (220, 40, White), (280, 40, White), (340, 40, Red), (365, 40, White),
                 })
            Shows(page, x, y, color);
    }

    [Theory]
    [InlineData("svg")]
    [InlineData("pptx")]
    public async Task A_form_is_cut_by_its_box_where_it_is_drawn(string format)
    {
        var pdf = Page("q 10 0 0 10 50 50 cm /X Do Q", "/XObject<</X 6 0 R>>", more: Form("0 0 10 10", "1 0 0 rg 0 0 20 20 re f"));

        using var page = await DrawnAsync(pdf, format);

        Shows(page, 100, 100, Red);
        Shows(page, 170, 100, White);
        Shows(page, 100, 170, White);
    }

    // ───────── Tiling patterns ─────────

    private const string Checks = "/Type/Pattern/PatternType 1/TilingType 1/BBox[0 0 20 20]/XStep 20/YStep 20/Resources<<>>";

    [Theory]
    [InlineData("svg")]
    [InlineData("pptx")]
    public async Task An_uncoloured_pattern_paints_in_the_colour_it_is_given(string format)
    {
        var content = "/Rgb cs 1 0 0 /Un scn 20 220 60 60 re f\n" +
                      "q 0 0 1 /Un scn 100 220 60 60 re f Q 180 220 60 60 re f\n" + // Q brings the red back
                      "/Gray cs 0.5 /Un scn 260 220 60 60 re f\n" +
                      "/Spot cs 1 /Un scn 20 120 60 60 re f\n" +
                      "/Rgb CS 0 0.6 0 /Un SCN 20 w 110 130 60 40 re S\n" +
                      "/Pattern cs /Own scn 200 120 60 60 re f\n" +
                      "/Rgb cs 0 0 1 /Stencil scn 280 120 60 60 re f\n" +
                      "/Rgb cs 1 0 0 /Un scn BT /F1 100 Tf 20 20 Td (I) Tj ET\n";
        var pdf = Page(content, "/Pattern<</Un 6 0 R/Own 7 0 R/Stencil 8 0 R>>/ColorSpace<</Rgb[/Pattern/DeviceRGB]/Gray[/Pattern/DeviceGray]" +
                                "/Spot[/Pattern[/Separation/Red/DeviceCMYK<</FunctionType 2/Domain[0 1]/N 1/C0[0 0 0 0]/C1[0 1 1 0]>>]]>>", more:
        [
            // Colours an uncoloured cell sets don't count.
            RawPdf.Stream(Checks + "/PaintType 2", "0 1 0 rg 0 0 10 10 re f 10 10 10 10 re f"),
            RawPdf.Stream(Checks + "/PaintType 1", "0 1 0 rg 0 0 10 10 re f 0 0 1 rg 10 10 10 10 re f"),
            RawPdf.Stream(Checks + "/PaintType 2", "q 20 0 0 20 0 0 cm BI /W 2 /H 2 /IM true /BPC 1 /F /AHx ID 8040>\nEI Q"),
        ]);

        using var page = await DrawnAsync(pdf, format);

        SKColor green = new(0, 153, 0), gray = new(128, 128, 128);
        foreach (var (x, y, color) in new[]
                 {
                     (45, 245, Red), (55, 255, Red), (45, 255, White), (125, 245, Blue), (125, 255, White), (205, 245, Red), (285, 245, gray),
                     (45, 145, Red), (55, 145, White), (105, 145, green), (115, 155, green), (105, 155, White), (145, 145, White),
                     (225, 145, new SKColor(0, 255, 0)), (235, 155, Blue), (225, 155, White),
                 })
            Shows(page, x, y, color);
        Assert.InRange(Count(page, new SKRect(280, 120, 340, 180), Blue), 5000, 9000); // half of the cells
        Assert.InRange(Count(page, new SKRect(20, 20, 60, 100), Red), 500, 2500);
        Assert.Equal(0, Count(page, new SKRect(20, 20, 60, 100), SKColors.Black));
    }

    [Theory]
    [InlineData("svg")]
    [InlineData("pptx")]
    public async Task Text_filled_with_a_gradient_lies_on_the_page_s_gradient(string format)
    {
        var pdf = Page("/Pattern cs /S scn BT /F1 200 Tf 100 60 Td (H) Tj ET", "/Pattern<</S<</PatternType 2/Shading<</ShadingType 2/ColorSpace/DeviceRGB" +
            "/Coords[170 0 171 0]/Function<</FunctionType 2/Domain[0 1]/N 1/C0[1 0 0]/C1[0 0 1]>>/Extend[true true]>>>>>>");

        using var page = await DrawnAsync(pdf, format);

        Shows(page, 126, 100, Red);
        Shows(page, 218, 100, Blue);
    }

    // ───────── Text in cells and masks, Type 3 glyphs ─────────

    /// <summary>
    /// A Type 3 font of 'a' (a square in the text's colour, d1) and 'b' (yellow and blue halves, d0), objects
    /// <paramref name="first"/> to first + 2; <paramref name="unicode"/> names the characters they stand for.
    /// </summary>
    private static string[] Type3(int first, string unicode = "/a/b") =>
    [
        $"<</Type/Font/Subtype/Type3/FontBBox[0 0 1000 1000]/FontMatrix[.001 0 0 .001 0 0]/CharProcs<<{string.Concat(unicode.Split('/').Skip(1).Select((n, i) => $"/{n} {first + 1 + i} 0 R"))}>>" +
        $"/Encoding<</Type/Encoding/Differences[97{unicode}]>>/FirstChar 97/LastChar 98/Widths[1000 1000]/Resources<<>>>>",
        RawPdf.Stream("", "1000 0 0 0 1000 1000 d1 0 1 0 rg 0 0 800 800 re f"),
        RawPdf.Stream("", "1000 0 d0 1 1 0 rg 0 0 400 800 re f 0 0 1 rg 400 0 400 800 re f"),
    ];

    private static string Group(string content, string fonts = "/F1 4 0 R") =>
        RawPdf.Stream($"/Type/XObject/Subtype/Form/BBox[0 0 {Width} {Height}]/Group<</S/Transparency/CS/DeviceGray>>/Resources<</Font<<{fonts}>>>>", content);

    [Theory]
    [InlineData("svg")]
    [InlineData("pptx")]
    public async Task Text_in_pattern_cells_and_soft_masks_is_drawn(string format)
    {
        const string Cell = "/Type/Pattern/PatternType 1/TilingType 1/BBox[0 0 100 100]/XStep 100/YStep 100/Resources<</Font<</F1 4 0 R/T3 10 0 R>>>>";
        // An "I" of 100 pt is 9 pt wide from 9 to 19, 72 high.
        var pdf = Page("/Pattern cs /Own scn 0 200 100 100 re f /Rgb cs 1 0 0 /Un scn 100 200 100 100 re f\n" +
                       "q /Lum gs 1 0 0 rg 0 100 100 100 re f Q q /Alpha gs 0 0 1 rg 100 100 100 100 re f Q\n",
            "/Pattern<</Own 6 0 R/Un 7 0 R>>/ColorSpace<</Rgb[/Pattern/DeviceRGB]>>/ExtGState<</Lum<</SMask<</S/Luminosity/G 8 0 R>>>>/Alpha<</SMask<</S/Alpha/G 9 0 R>>>>>>", more:
            [
                RawPdf.Stream(Cell + "/PaintType 1", "0 0 1 rg BT /F1 100 Tf 0 10 Td (I) Tj /T3 40 Tf 50 0 Td (b) Tj ET"),
                RawPdf.Stream(Cell + "/PaintType 2", "BT /F1 100 Tf 0 10 Td (I) Tj /T3 40 Tf 50 0 Td (a) Tj ET"),
                Group("1 g BT /F1 100 Tf 0 110 Td (I) Tj ET"),
                Group("BT /T3 80 Tf 110 110 Td (b) Tj ET", "/T3 10 0 R"),
                .. Type3(10),
            ]);

        using var page = await DrawnAsync(pdf, format);

        foreach (var (x, y, color) in new[]
                 {
                     (14, 240, Blue), (30, 240, White), (58, 220, new SKColor(255, 255, 0)), (74, 220, Blue), (90, 220, White),
                     (114, 240, Red), (130, 240, White), (166, 220, Red), (190, 220, White),
                     (14, 140, Red), (30, 140, White), (140, 140, Blue), (190, 140, White),
                 })
            Shows(page, x, y, color);
    }

    [Theory]
    [InlineData("svg")]
    [InlineData("pptx")]
    public async Task A_soft_mask_of_one_shape_shows_only_what_is_inside_it(string format)
    {
        var pdf = Page("q /M gs 1 0 0 rg 0 100 200 200 re f Q q /A gs 0 0 1 rg 200 100 200 200 re f BT /F1 20 Tf 210 110 Td (outside) Tj ET Q",
            "/ExtGState<</M<</SMask<</S/Luminosity/G 6 0 R>>>>/A<</SMask<</S/Alpha/G 7 0 R>>>>>>",
            more: [Group("1 g 100 280 m 180 120 l 20 120 l f"), Group("250 150 60 60 re f")]);

        using var page = await DrawnAsync(pdf, format);

        foreach (var (x, y, color) in new[] { (100, 200, Red), (30, 250, White), (170, 250, White), (280, 180, Blue), (240, 180, White), (330, 180, White), (215, 115, White) })
            Shows(page, x, y, color);
    }

    [Fact]
    public async Task Type_3_glyphs_in_colours_of_their_own_are_drawn_on_a_slide_and_the_text_around_them_keeps_its_place()
    {
        var pptx = await ConvertAsync(Page("BT 1 0 0 rg /T3 40 Tf 20 200 Td (ab) Tj /F1 20 Tf 0 g 90 0 Td (after) Tj ET", "/Font<</F1 4 0 R/T3 6 0 R>>", more: Type3(6)), "pptx");
        var deck = PptxSlideReader.Read(pptx, cancellationToken: Token);

        // The one-colour glyph stays text; the two-colour one is a picture between it and the text after it.
        var texts = deck.Slides[0].Elements.OfType<SlideShape>().Where(s => s.Text is not null)
            .ToDictionary(s => s.Bounds.Left, s => string.Concat(s.Text!.Paragraphs.SelectMany(p => p.Inlines).OfType<Hwp.Hwpx.HText>().Select(t => t.Text)).Trim());
        Assert.Equal(["a", "after"], texts.OrderBy(t => t.Key).Select(t => t.Value));
        Assert.Equal([20, 110], texts.Keys.Order().Select(x => (int)Math.Round(x / 10) * 10));
        using var page = SlideOutput.ToBitmaps(deck, 144, cancellationToken: Token).Single();
        Shows(page, 68, 215, new SKColor(255, 255, 0));
        Shows(page, 84, 215, Blue);
    }

    [Fact]
    public async Task A_coloured_Type_3_emoji_stays_text_on_a_slide()
    {
        var pptx = await ConvertAsync(Page("BT /T3 40 Tf 20 200 Td (ab) Tj ET", "/Font<</F1 4 0 R/T3 6 0 R>>", more: Type3(6, "/a/u1F600")), "pptx");

        var text = PptxSlideReader.Read(pptx, cancellationToken: Token).Slides[0].Elements.OfType<SlideShape>().Single(s => s.Text is not null).Text!;
        Assert.Equal("a\U0001F600", string.Concat(text.Paragraphs.SelectMany(p => p.Inlines).OfType<Hwp.Hwpx.HText>().Select(t => t.Text)).Trim());
    }

    [Theory]
    [InlineData("svg")]
    [InlineData("pptx")]
    public async Task Cells_and_glyphs_that_show_each_other_or_endless_text_end(string format)
    {
        // The cell is filled with itself through its text, the glyph shows itself and the cell; a mask shows 60,000 letters.
        const string Fonts = "/Font<</F1 4 0 R/T3 8 0 R>>/Pattern<</P 6 0 R>>";
        var pdf = Page("/Pattern cs /P scn BT /T3 100 Tf 0 200 Td (aaaa) Tj ET q /M gs 1 0 0 rg 0 0 400 100 re f Q 0 0 1 rg 300 200 50 50 re f",
            "/Font<</F1 4 0 R/T3 8 0 R>>/Pattern<</P 6 0 R>>/ExtGState<</M<</SMask<</S/Luminosity/G 7 0 R>>>>>>", more:
            [
                RawPdf.Stream($"/Type/Pattern/PatternType 1/PaintType 1/TilingType 1/BBox[0 0 50 50]/XStep 50/YStep 50/Resources<<{Fonts}>>",
                    "/Pattern cs /P scn BT /T3 50 Tf (aa) Tj /F1 50 Tf (II) Tj ET"),
                Group("1 g 0 0 200 100 re f BT /F1 5 Tf 5 TL " + string.Concat(Enumerable.Repeat("0 0 Td (" + new string('x', 1000) + ") Tj ", 60)) + "ET"),
                "<</Type/Font/Subtype/Type3/FontBBox[0 0 1000 1000]/FontMatrix[.001 0 0 .001 0 0]/CharProcs<</a 9 0 R>>/Encoding<</Type/Encoding/Differences[97/a]>>" +
                $"/FirstChar 97/LastChar 97/Widths[1000]/Resources<<{Fonts}>>>>",
                RawPdf.Stream("", "1000 0 d0 /Pattern cs /P scn 0 0 500 500 re f BT /T3 500 Tf 0 500 Td (aa) Tj ET"),
            ]);

        using var page = await DrawnAsync(pdf, format);

        Shows(page, 325, 225, Blue);
        Shows(page, 100, 50, Red);
        Shows(page, 390, 90, White);
    }

    // ───────── Text rendering modes ─────────

    /// <summary>What each mode that clips (4 to 7) paints of its own in the letter's upper half; below the red shows through it.</summary>
    [Theory]
    [InlineData("svg", 4)]
    [InlineData("svg", 5)]
    [InlineData("svg", 6)]
    [InlineData("svg", 7)]
    [InlineData("pptx", 4)]
    [InlineData("pptx", 5)]
    [InlineData("pptx", 6)]
    [InlineData("pptx", 7)]
    public async Task Text_that_clips_lets_what_follows_show_through_its_letters(string format, int mode)
    {
        // An "I" 28 pt wide from x = 128 to 156, y = 60 to 275; the red covers it up to y = 150.
        var pdf = Page($"q 0 0 1 rg 0 0.6 0 RG 4 w BT /F1 300 Tf {mode} Tr 100 60 Td (I) Tj ET 1 0 0 rg 0 0 400 150 re f Q 0 0 1 rg 300 100 50 50 re f");

        using var page = await DrawnAsync(pdf, format);

        Shows(page, 142, 100, Red);
        Shows(page, 142, 200, mode is 4 or 6 ? Blue : White);
        var outline = Count(page, new SKRect(120, 160, 135, 260), new SKColor(0, 153, 0));
        Assert.True(mode is 5 or 6 ? outline > 100 : outline == 0, $"{outline} pixels of outline");
        Shows(page, 100, 100, White);
        Shows(page, 200, 100, White);
        Shows(page, 325, 125, Blue); // Q ends the clip
    }

    [Theory]
    [InlineData("svg")]
    [InlineData("pptx")]
    public async Task Pictures_and_text_show_through_text_that_clips(string format)
    {
        // The "I" as above, a picture (red left of x = 142, blue right of it) through it up to y = 150, large letters above.
        var pdf = Page("q BT /F1 300 Tf 7 Tr 100 60 Td (I) Tj ET q 84 0 0 150 100 0 cm /Im Do Q 0 0 1 rg BT 0 Tr /F1 200 Tf 100 170 Td (HH) Tj ET Q",
            "/XObject<</Im 6 0 R>>", more: RawPdf.Stream("/Type/XObject/Subtype/Image/Width 84/Height 1/BitsPerComponent 8/ColorSpace/DeviceRGB/Filter/ASCIIHexDecode",
                string.Concat(Enumerable.Repeat("FF0000", 42)) + string.Concat(Enumerable.Repeat("0000FF", 42)) + ">"));

        using var page = await DrawnAsync(pdf, format);

        // The "H" has its left stem from x = 116 to 135 and its bar from y = 233 to 250 across the "I" (239 to 256 in DejaVu Sans).
        foreach (var (x, y, color) in new[] { (134, 100, Red), (150, 100, Blue), (110, 100, White), (170, 100, White), (142, 245, Blue), (142, 200, White), (120, 200, White) })
            Shows(page, x, y, color);
    }

    [Fact]
    public async Task Filled_and_stroked_text_keeps_its_outline_in_an_SVG()
    {
        using var page = await DrawnAsync(Page("1 0 0 rg 0 0 1 RG 8 w BT /F1 300 Tf 2 Tr 100 60 Td (I) Tj ET"), "svg");

        Shows(page, 142, 150, Red);
        Assert.InRange(Count(page, new SKRect(120, 80, 135, 250), Blue), 5000, 5900); // 8 pt of its 170 pt, 4 samples a square point
    }

    [Fact]
    public async Task Layers_that_are_off_are_not_in_an_SVG()
    {
        var pdf = Page("/OC /L BDC 1 0 0 rg 50 50 50 50 re f BT /F1 14 Tf 60 200 Td (Secret) Tj ET EMC 0 0 1 rg 150 50 50 50 re f", "/Properties<</L 6 0 R>>",
            catalog: "/OCProperties<</OCGs[6 0 R]/D<</OFF[6 0 R]>>>>", more: "<</Type/OCG/Name(Off)>>");

        using var page = await DrawnAsync(pdf, "svg");

        Shows(page, 75, 75, White);
        Shows(page, 175, 75, Blue);
        Assert.DoesNotContain("Secret", await File.ReadAllTextAsync(Directory.GetFiles(Path.GetDirectoryName(pdf)!, "*.svg").Single(), Token), StringComparison.Ordinal);
    }
}
