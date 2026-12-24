// What the Grayscale preset does inside a PDF (#1930, PdfGrayscale): small PDFs written object by object, made gray and
// drawn by PDFium before and after. Every pixel must be gray, and as light as the pixel of the coloured page was
// (PdfGray); the rest of the file (text, links, fields, bookmarks, tags, masks) must be what it was.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Djvu;
using Filee.Engines.Pdf;
using Filee.Engines.Pdf.PostScript;
using ImageMagick;
using PDFtoImage;
using SkiaSharp;
using PigDocument = UglyToad.PdfPig.PdfDocument;

#pragma warning disable CA1416

namespace Filee.Engines.Tests;

public class PdfGrayContentTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>A PDF written object by object: 1 catalog, 2 page tree, 3 page (200 × 200), 4 content, then the others.</summary>
    private sealed class Raw(string content)
    {
        private readonly List<(string Dictionary, byte[]? Stream)> _objects = [];

        public string Resources { get; set; } = "";
        public string Page { get; set; } = "";
        public string Catalog { get; set; } = "";

        /// <summary>Adds an object; returns its reference ("5 0 R").</summary>
        public string Add(string value) => Add(value, (byte[]?)null);

        public string Add(string dictionary, string stream) => Add(dictionary, Encoding.Latin1.GetBytes(stream));

        /// <summary>Adds a stream; the dictionary is written without its brackets and length.</summary>
        public string Add(string dictionary, byte[]? stream)
        {
            _objects.Add((dictionary, stream));
            return $"{_objects.Count + 4} 0 R";
        }

        public byte[] Bytes()
        {
            var output = new MemoryStream();
            var offsets = new List<long>();
            void Write(string text) => output.Write(Encoding.Latin1.GetBytes(text));
            void Object(string value, byte[]? stream)
            {
                offsets.Add(output.Position);
                Write($"{offsets.Count} 0 obj\n");
                if (stream is null)
                {
                    Write(value);
                }
                else
                {
                    Write($"<<{value}/Length {stream.Length}>>\nstream\n");
                    output.Write(stream);
                    Write("\nendstream");
                }
                Write("\nendobj\n");
            }
            Write("%PDF-1.7\n");
            Object($"<</Type/Catalog/Pages 2 0 R{Catalog}>>", null);
            Object("<</Type/Pages/Kids[3 0 R]/Count 1>>", null);
            Object($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]{(Page.Contains("/Contents", StringComparison.Ordinal) ? "" : "/Contents 4 0 R")}/Resources<<{Resources}>>{Page}>>", null);
            Object("", Encoding.Latin1.GetBytes(content));
            foreach (var (dictionary, stream) in _objects)
                Object(dictionary, stream);
            var xref = output.Position;
            Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n{string.Concat(offsets.Select(o => $"{o:D10} 00000 n \n"))}");
            Write($"trailer\n<</Size {offsets.Count + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF\n");
            return output.ToArray();
        }
    }

    private const string Font = "/Font<</F1<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>>>";

    /// <summary>The PDF made gray by the preset; <paramref name="notice"/> is the file's.</summary>
    private async Task<(byte[] Before, byte[] After, string? Notice)> GrayAsync(Raw pdf, Action<Preset>? change = null)
    {
        var path = Path.Combine(fx.NewFolder(), "colour.pdf");
        var before = pdf.Bytes();
        await File.WriteAllBytesAsync(path, before, TestContext.Current.CancellationToken);
        var preset = new Preset { TargetFormat = "pdf", Image = { Grayscale = true }, Output = { FileNamePattern = "{name}_gray" } };
        change?.Invoke(preset);
        var job = await fx.ConvertAsync([path], preset);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return (before, await File.ReadAllBytesAsync(job.Outputs.Single(), TestContext.Current.CancellationToken), job.Files.Single().NoticeKey);
    }

    private static SKBitmap Draw(byte[] pdf) => Conversion.ToImage(pdf, 0, null, new RenderOptions(Dpi: 144, BackgroundColor: SKColors.White, WithAnnotations: true, WithFormFill: true));

    /// <summary>
    /// Every pixel is gray, and as light as the coloured page's (edges mix colours before or after they become gray, so
    /// a few pixels may differ). Returns the gray picture.
    /// </summary>
    private static void AssertGray(byte[] before, byte[] after, int tolerance = 5)
    {
        using var colour = Draw(before);
        using var gray = Draw(after);
        Assert.Equal((colour.Width, colour.Height), (gray.Width, gray.Height));
        Assert.Contains(colour.Pixels, p => Math.Abs(p.Red - p.Green) > 40 || Math.Abs(p.Green - p.Blue) > 40);
        var (a, b) = (colour.Pixels, gray.Pixels);
        var off = new List<string>();
        for (var i = 0; i < a.Length; i++)
        {
            Assert.True(b[i].Red == b[i].Green && b[i].Green == b[i].Blue, $"{b[i]} isn't gray at {i % gray.Width}, {i / gray.Width}");
            if (Math.Abs(b[i].Red - PdfGray.Of(a[i].Red, a[i].Green, a[i].Blue)) <= tolerance)
                continue;
            off.Add($"{a[i]} became {b[i]}");
        }
        Assert.True(off.Count < a.Length / 100, $"{off.Count} of {a.Length} pixels are lighter or darker than their colour, most of all: {off.GroupBy(o => o).MaxBy(g => g.Count())?.Key}");
    }

    /// <summary>The page's content, unpacked.</summary>
    private static string Contents(byte[] pdf)
    {
        using var document = PdfObjectNesting.Open(pdf, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Modify);
        var stream = Assert.IsAssignableFrom<PdfSharp.Pdf.PdfDictionary>(document.Pages[0].Contents.Elements.GetObject(0));
        return Encoding.Latin1.GetString(PdfStreams.Decode(stream, 1 << 20));
    }

    [Fact]
    public void The_gray_of_a_colour_is_as_light_as_the_colour()
    {
        Assert.Equal(0, PdfGray.Of(0, 0, 0));
        Assert.Equal(255, PdfGray.Of(255, 255, 255));
        Assert.Equal(100, PdfGray.Of(100, 100, 100));
        // L* 54.3, 87.8 and 29.6 (CIE Lab D50) of sRGB's primaries, as grays of that lightness.
        Assert.Equal(130, PdfGray.Of(255, 0, 0), 1.0);
        Assert.Equal(220, PdfGray.Of(0, 255, 0), 1.0);
        Assert.Equal(70, PdfGray.Of(0, 0, 255), 1.0);
        Assert.Equal(PdfGray.Of(200, 20, 20), PdfGray.Of(200 / 255.0, 20 / 255.0, 20 / 255.0) * 255, 0.6);
    }

    // ───────────────────────── Colours in content ─────────────────────────

    private const string Tint = "<</FunctionType 2/Domain[0 1]/C0[1 1 1]/C1[0.9 0.2 0.1]/N 1>>";

    [Fact]
    public async Task Every_kind_of_colour_in_the_content_becomes_gray()
    {
        var pdf = new Raw("""
            1 0 0 rg 0 0 40 40 re f 0 0.2 1 RG 6 w 50 10 30 20 re S
            0 0.7 0.7 0 k 90 0 40 40 re f 0.6 0 0.2 0 K 140 10 40 20 re S
            /Icc cs 0.1 0.7 0.3 scn 0 50 40 40 re f
            /Lab cs 60 70 -40 sc 50 50 40 40 re f
            /Idx cs 1 sc 100 50 40 40 re f
            /Spot cs 0.8 scn 150 50 40 40 re f
            /Two cs 0.5 1 scn 0 100 40 40 re f
            /Spot cs 0.2 scn 50 100 40 40 re f
            q /Pattern cs /P1 scn 100 100 40 40 re f Q
            /Unc cs 0.9 0.1 0.5 /P2 scn 150 100 40 40 re f
            /Fm1 Do /Fm2 Do
            0.5 g 0 190 10 10 re f
            BT /F1 20 Tf 1 0 1 rg 100 160 Td (Purple) Tj ET
            """)
        {
            Resources = Font,
        };
        var icc = pdf.Add("/N 3/Alternate/DeviceRGB", SrgbBytes());
        var p1 = pdf.Add("/Type/Pattern/PatternType 1/PaintType 1/TilingType 1/BBox[0 0 10 10]/XStep 10/YStep 10/Resources<<>>", "0 1 1 rg 0 0 5 10 re f 1 1 0 rg 5 0 5 10 re f");
        var p2 = pdf.Add("/Type/Pattern/PatternType 1/PaintType 2/TilingType 1/BBox[0 0 10 10]/XStep 10/YStep 10/Resources<<>>", "0 0 5 10 re f");
        var fm1 = pdf.Add("/Type/XObject/Subtype/Form/BBox[0 0 40 40]/Matrix[1 0 0 1 0 145]/Group<</S/Transparency/CS/DeviceRGB>>/Resources<<>>", "0 0.6 0 rg 0 0 40 40 re f");
        // A form without resources draws with the page's.
        var fm2 = pdf.Add("/Type/XObject/Subtype/Form/BBox[0 0 40 40]/Matrix[1 0 0 1 50 145]", "/Spot cs 1 scn 0 0 40 40 re f");
        var two = pdf.Add("/FunctionType 4/Domain[0 1 0 1]/Range[0 1 0 1 0 1]", "{ exch 1 exch sub exch 1 exch sub 1 }");
        pdf.Resources += $"/ColorSpace<</Icc[/ICCBased {icc}]/Lab[/Lab<</WhitePoint[0.9642 1 0.8249]/Range[-128 127 -128 127]>>]/Idx[/Indexed/DeviceRGB 1<0000FFFF8000>]"
            + $"/Spot[/Separation/Red/DeviceRGB{Tint}]/Two[/DeviceN[/A/B]/DeviceRGB {two}]/Unc[/Pattern/DeviceRGB]>>"
            + $"/Pattern<</P1 {p1}/P2 {p2}>>/XObject<</Fm1 {fm1}/Fm2 {fm2}>>";

        var (before, after, notice) = await GrayAsync(pdf);

        Assert.Null(notice);
        AssertGray(before, after, tolerance: 10); // PDFium's Lab and CMYK aren't quite Filee's
        var content = Contents(after);
        Assert.DoesNotMatch(@"\s(rg|RG|k|K)\s", content);
        Assert.DoesNotContain("/Icc", content);
        Assert.Contains("/P1 scn", content);
        // What isn't a colour is still there, and the text can be read.
        Assert.Contains("re", content);
        using var read = PigDocument.Open(after);
        Assert.Contains("Purple", read.GetPage(1).Text);
        Assert.Equal(100, read.GetPage(1).Letters[0].StartBaseLine.X, 0.01);
        Assert.DoesNotContain("DeviceRGB", Encoding.Latin1.GetString(after));
    }

    private static byte[] SrgbBytes() => SrgbProfile.Bytes;

    /// <summary>A colour space set without a colour draws in its first one: a spot colour in full (which PDFium forgets).</summary>
    [Fact]
    public async Task A_colour_space_brings_its_first_colour()
    {
        var (_, after, _) = await GrayAsync(new Raw("0 1 0 rg /Spot cs 0 0 50 50 re f /DeviceCMYK cs 60 0 50 50 re f") { Resources = $"/ColorSpace<</Spot[/Separation/Red/DeviceRGB{Tint}]>>" });
        using var gray = Draw(after);
        Assert.Equal(PdfGray.Of(230, 51, 26), gray.GetPixel(50, 350).Red, 1.0);
        Assert.Equal(0, gray.GetPixel(170, 350).Red);
    }

    /// <summary>Content in two streams that share a colour space, cut between an operator's values and the operator.</summary>
    [Fact]
    public async Task Content_in_several_streams_reads_as_one()
    {
        var pdf = new Raw("");
        var first = pdf.Add("", "/Spot cs 1 0 0 rg 0 0 50 50 re f /Spot cs 0.4");
        var second = pdf.Add("", "scn 60 0 50 50 re f 0 0 1");
        var third = pdf.Add("", "rg 120 0 50 50 re f");
        pdf.Page = $"/Contents[{first} {second} {third}]";
        pdf.Resources = $"/ColorSpace<</Spot[/Separation/Red/DeviceRGB{Tint}]>>";
        var (before, after, _) = await GrayAsync(pdf);
        AssertGray(before, after);

        var apart = new Raw("");
        apart.Page = $"/Contents[{apart.Add("", "/Spot cs q 1 0 0 rg")} {apart.Add("", "0 0 50 50 re f Q 0.4 scn 60 0 50 50 re f")}]";
        apart.Resources = pdf.Resources;
        (before, after, _) = await GrayAsync(apart);
        AssertGray(before, after);
    }

    /// <summary>Inks are as light as they print (PDFium's own CMYK table is close to that); black ink keeps its value.</summary>
    [Fact]
    public async Task Cmyk_is_as_light_as_the_inks()
    {
        double[] steps = [0, 0.5, 1];
        var mixes = (from y in steps from m in steps from c in steps select (C: c, M: m, Y: y)).ToList();
        var content = string.Concat(mixes.Select((mix, i) => string.Create(CultureInfo.InvariantCulture, $"{mix.C} {mix.M} {mix.Y} 0 k {i % 9 * 20} {i / 9 * 20} 20 20 re f ")));
        var (before, after, _) = await GrayAsync(new Raw(content + "0 0 0 1 k 0 100 20 20 re f 0 0 0 0.5 k 20 100 20 20 re f"));
        AssertGray(before, after, tolerance: 45); // nowhere far off, black ink included
        using var colour = Draw(before);
        using var gray = Draw(after);
        for (var i = 0; i < mixes.Count; i++)
        {
            var (x, y) = (i % 9 * 40 + 20, 400 - (i / 9 * 40 + 20));
            var ink = colour.GetPixel(x, y);
            Assert.True(Math.Abs(gray.GetPixel(x, y).Red - PdfGray.Of(ink.Red, ink.Green, ink.Blue)) <= 10, $"{mixes[i]}: {ink} became {gray.GetPixel(x, y)}");
        }
        Assert.Equal(0, gray.GetPixel(20, 180).Red);
        Assert.Equal(128, gray.GetPixel(60, 180).Red, 1.0);
    }

    // ───────────────────────── ICC profiles with a table for each rendering intent ─────────────────────────

    /// <summary>L* of a full first channel under each intent (AToB0 perceptual, AToB1 colorimetric, AToB2 saturation), and of black.</summary>
    private static readonly double[] Lightness = [70, 50, 30];

    private const double Black = 10;

    /// <summary>
    /// A profile of three lut16 tables on a grid of 2: the first channel goes from white to its intent's lightness, a
    /// CMYK one's black ink to <see cref="Black"/>. An RGB one is black at 0 0 0 and that light at 1 0 0, else white.
    /// </summary>
    private static byte[] IntentProfile(bool cmyk, int tables = 3)
    {
        var channels = cmyk ? 4 : 3;
        var tags = new List<(string, byte[])>();
        for (var t = 0; t < tables; t++)
        {
            var lut = new List<byte>([.. "mft2"u8, 0, 0, 0, 0, (byte)channels, 3, 2, 0]);
            void Word(double value) => lut.AddRange([(byte)((int)value >> 8), (byte)(int)value]);
            for (var i = 0; i < 9; i++)
                lut.AddRange([0, (byte)(i % 4 == 0 ? 1 : 0), 0, 0]);
            Word(2);
            Word(2);
            for (var i = 0; i < channels; i++)
            {
                Word(0);
                Word(65535);
            }
            for (var corner = 0; corner < 1 << channels; corner++)
            {
                var l = cmyk ? (corner & 1) == 1 ? Black : (corner & 8) == 8 ? Lightness[t] : 100
                    : corner == 0 ? Black : corner == 4 ? Lightness[t] : 100;
                Word(Math.Round(l * 652.8));
                Word(0x8000);
                Word(0x8000);
            }
            for (var i = 0; i < 3; i++)
            {
                Word(0);
                Word(65535);
            }
            tags.Add(($"A2B{t}", [.. lut]));
        }
        return XpsTests.Icc(cmyk ? "prtr" : "scnr", cmyk ? "CMYK" : "RGB ", "Lab ", 2, [.. tags]);
    }

    /// <summary>The gray of a lightness after black point compensation.</summary>
    private static double GrayOf(double lightness)
    {
        static double Y(double l) => l > 8 ? Math.Pow((l + 16) / 116, 3) : l * 27 / 24389;
        return PdfGray.Encode((Y(lightness) - Y(Black)) / (1 - Y(Black)));
    }

    [Fact]
    public async Task Colours_of_a_profile_are_as_light_as_its_table_for_the_rendering_intent_says()
    {
        var (perceptual, colorimetric, saturation) = (GrayOf(70), GrayOf(50), GrayOf(30));
        (string Code, double Gray)[] colours =
        [
            ("/Icc cs 1 0 0 0 scn", colorimetric), // the default
            ("0.5 0 0 0 scn", GrayOf(75)),
            ("0 0 0 1 scn", 0), ("0 0 0 0 scn", 1), // black ink is black, paper white
            ("q /Perceptual ri 1 0 0 0 scn", perceptual), ("Q 1 0 0 0 scn", colorimetric), // Q brings the intent back
            ("/Sat gs 1 0 0 0 scn", saturation),
            ("/AbsoluteColorimetric ri 1 0 0 0 scn", colorimetric),
            ("/Unheard ri 1 0 0 0 scn", colorimetric),
            ("/Saturation ri /Spot cs 1 scn", saturation), // the tint's colour in the alternate space
            ("0.5 scn", GrayOf(65)),
            ("/Two cs 1 0 scn", saturation),
            ("/Idx cs 1 sc", saturation),
            ("/Perceptual ri /Scan cs 1 0 0 sc", perceptual),
            ("/Curves cs 1 0 0 sc", PdfGray.Of(1.0, 0, 0)), // no tables: as sRGB
        ];
        var pdf = new Raw(string.Concat(colours.Select((c, i) => $"{c.Code} {i * 13} 0 13 60 re f\n")) + "1 0 0 RG q 60 0 0 60 0 100 cm /Im Do Q q 60 0 0 60 100 100 cm 0 0 1 1 re W n /Sh sh Q");
        var icc = pdf.Add("/N 4/Alternate/DeviceCMYK", IntentProfile(cmyk: true));
        var scan = pdf.Add("/N 3", IntentProfile(cmyk: false));
        var srgb = pdf.Add("/N 3", SrgbBytes());
        var two = pdf.Add("/FunctionType 4/Domain[0 1 0 1]/Range[0 1 0 1 0 1 0 1]", "{ pop 0 0 0 }");
        var image = pdf.Add($"/Type/XObject/Subtype/Image/Width 2/Height 1/BitsPerComponent 8/ColorSpace[/ICCBased {icc}]/Intent/Perceptual", [255, 0, 0, 0, 0, 0, 0, 255]);
        const string ToCyan = "<</FunctionType 2/Domain[0 1]/C0[0 0 0 0]/C1[1 0 0 0]/N 1>>";
        pdf.Resources = $"/ExtGState<</Sat<</RI/Saturation>>>>/XObject<</Im {image}>>"
            + $"/ColorSpace<</Icc[/ICCBased {icc}]/Scan[/ICCBased {scan}]/Curves[/ICCBased {srgb}]/Spot[/Separation/Cyan[/ICCBased {icc}]{ToCyan}]"
            + $"/Two[/DeviceN[/A/B][/ICCBased {icc}]{two}]/Idx[/Indexed[/ICCBased {icc}]1<00000000FF000000>]>>"
            + $"/Shading<</Sh<</ShadingType 2/ColorSpace[/ICCBased {icc}]/Coords[0 0 1 0]/Function{ToCyan}>>>>";

        var (_, after, notice) = await GrayAsync(pdf);

        Assert.Null(notice);
        using var gray = Draw(after);
        double At(double x, double y) => gray.GetPixel((int)(x * gray.Width / 200), (int)((200 - y) * gray.Height / 200)).Red;
        for (var i = 0; i < colours.Length; i++)
            Assert.True(Math.Abs(At(i * 13 + 6, 30) - colours[i].Gray * 255) <= 1.5, $"{colours[i].Code}: {At(i * 13 + 6, 30)}, not {colours[i].Gray * 255:0.#}");
        Assert.Equal(perceptual * 255, At(5, 130), 1.5);
        Assert.Equal(0, At(55, 130), 1.5);
        Assert.Equal(255, At(101, 130), 4.0);
        Assert.Equal(colorimetric * 255, At(159, 130), 4.0);
    }

    [Fact]
    public void A_profile_that_cant_be_used_leaves_its_colours_to_the_device_space()
    {
        var profile = IntentProfile(cmyk: true);
        Assert.NotNull(PdfIccGray.Create(profile, 4, PdfIntent.Saturation));
        // One table for all intents.
        var one = PdfIccGray.Create(IntentProfile(cmyk: true, tables: 1), 4, PdfIntent.Saturation);
        Assert.Equal(GrayOf(70), one!.Gray([1, 0, 0, 0]), 0.001);
        Assert.Equal(1, one.Gray([double.NaN, -3]), 0.001);
        Assert.Equal(0, one.Gray([0, 0, 0, 7]), 0.001);

        Assert.Null(PdfIccGray.Create(profile, 3, default)); // of another colour space than the PDF says
        Assert.Null(PdfIccGray.Create(SrgbBytes(), 3, default)); // the device's colours
        // Curves and a matrix: as light as the profile's 0.2 0.6 0.4 is (Y = 0.2209), which isn't sRGB's.
        Assert.Equal(PdfGray.Encode(0.2209), PdfIccGray.Create(PdfPageDrawingTests.WideProfile(), 3, default)!.Gray([0.2, 0.6, 0.4]), 0.002);
        Assert.Null(PdfIccGray.Create([], 4, default));
        profile = IntentProfile(cmyk: false, tables: 1);
        for (var length = 0; length < profile.Length; length += 7)
            PdfIccGray.Create(profile[..length], 3, default);
        for (var i = 0; i < profile.Length; i++)
        {
            var damaged = (byte[])profile.Clone();
            damaged[i] ^= 0xFF;
            PdfIccGray.Create(damaged, 3, default);
        }
    }

    [Fact]
    public async Task Damage_in_the_content_is_stepped_over()
    {
        var (before, after, _) = await GrayAsync(new Raw("1 0 0 rg 0 0 50 50 re f >> ) 0 0 1 rg /Missing cs 60 0 50 50 re f 0 1 0 rg 120 0 50 50 re f"));
        using var gray = Draw(after);
        Assert.All(gray.Pixels, p => Assert.True(p.Red == p.Green && p.Green == p.Blue));
        Assert.DoesNotMatch(@"\srg\s", Contents(after));
        Assert.NotEqual(before.Length, after.Length);
    }

    // ───────────────────────── Shadings ─────────────────────────

    [Fact]
    public async Task Shadings_keep_their_shape_and_their_sharp_steps()
    {
        const string rgb = "/ColorSpace/DeviceRGB";
        // Red to yellow, then a sharp step to blue.
        const string stitched = "<</FunctionType 3/Domain[0 1]/Bounds[0.5]/Encode[0 1 0 1]/Functions[<</FunctionType 2/Domain[0 1]/C0[1 0 0]/C1[1 1 0]/N 1>><</FunctionType 2/Domain[0 1]/C0[0 0 1]/C1[0 1 1]/N 2>>]>>";
        var pdf = new Raw("""
            q 0 0 90 90 re W n /S1 sh Q q 100 0 90 90 re W n /S2 sh Q
            q 0 100 90 90 re W n /S3 sh Q
            """);
        var calculator = pdf.Add("/FunctionType 4/Domain[0 1 0 1]/Range[0 1 0 1 0 1]", "{ 0.3 }");
        pdf.Resources = $"/Shading<</S1<</ShadingType 2{rgb}/Coords[10 0 80 0]/Function {stitched}/Extend[true true]>>"
            + "/S2<</ShadingType 3/ColorSpace/DeviceRGB/Coords[145 45 0 145 45 40]/Function<</FunctionType 2/Domain[0 1]/C0[0 0.4 1]/C1[1 0.6 0]/N 1>>/Background[0.5 1 0.5]>>"
            + $"/S3<</ShadingType 1{rgb}/Matrix[90 0 0 90 0 100]/Function {calculator}>>>>";

        var (before, after, _) = await GrayAsync(pdf);

        AssertGray(before, after, tolerance: 6);
        // The step in the middle of the first gradient: yellow, then blue.
        using var gray = Draw(after);
        Assert.True(gray.GetPixel(88, 400 - 90).Red > 235, $"{gray.GetPixel(88, 310)}");
        Assert.True(gray.GetPixel(92, 400 - 90).Red < 90, $"{gray.GetPixel(92, 310)}");
    }

    /// <summary>
    /// The corners of triangles and patches are as light as their colours were; between them a viewer mixes grays now,
    /// not colours, which isn't quite the same.
    /// </summary>
    [Fact]
    public async Task Meshes_get_gray_corners()
    {
        static byte[] Vertex(int x, int y, params byte[] color) => [0, (byte)(x >> 8), (byte)x, (byte)(y >> 8), (byte)y, .. color];
        static byte[] Patch(params (int X, int Y)[] points) => [0, .. points.SelectMany(p => new[] { (byte)p.X, (byte)p.Y }), 255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 0];
        const string mesh = "/ColorSpace/DeviceRGB/BitsPerComponent 8/BitsPerFlag 8";
        var pdf = new Raw("/S4 sh /S6 sh");
        var triangle = pdf.Add($"/ShadingType 4{mesh}/BitsPerCoordinate 16/Decode[0 65535 0 65535 0 1 0 1 0 1]",
            [.. Vertex(0, 100, 255, 0, 0), .. Vertex(90, 100, 0, 255, 0), .. Vertex(0, 190, 0, 0, 255)]);
        var patch = pdf.Add($"/ShadingType 6{mesh}/BitsPerCoordinate 8/Decode[0 255 0 255 0 1 0 1 0 1]",
            Patch((100, 100), (100, 130), (100, 160), (100, 190), (130, 190), (160, 190), (190, 190), (190, 160), (190, 130), (190, 100), (160, 100), (130, 100)));
        pdf.Resources = $"/Shading<</S4 {triangle}/S6 {patch}>>";
        var (before, after, _) = await GrayAsync(pdf);
        using var colour = Draw(before);
        using var gray = Draw(after);
        foreach (var (x, y) in new[] { (3, 197), (170, 197), (3, 30), (205, 195), (205, 25), (375, 25), (375, 195) })
        {
            var (a, b) = (colour.GetPixel(x, y), gray.GetPixel(x, y));
            Assert.Equal(b.Red, b.Blue);
            Assert.True(Math.Abs(b.Red - PdfGray.Of(a.Red, a.Green, a.Blue)) <= 20, $"{a} became {b} at {x}, {y}");
        }
    }

    // ───────────────────────── Pictures ─────────────────────────

    private static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(data);
        return output.ToArray();
    }

    /// <summary>A smooth picture of <paramref name="components"/> channels, 32 × 32.</summary>
    private static byte[] Smooth(int components)
    {
        var data = new byte[32 * 32 * components];
        for (var i = 0; i < 32 * 32; i++)
        {
            for (var c = 0; c < components; c++)
                data[i * components + c] = (byte)(c switch { 0 => i % 32 * 8, 1 => i / 32 * 8, 2 => 255 - i % 32 * 8, _ => 0 });
        }
        return data;
    }

    private static byte[] Encoded(MagickFormat format, int components)
    {
        using var image = new MagickImage(Smooth(components), new MagickReadSettings { Width = 32, Height = 32, Depth = 8, Format = components == 4 ? MagickFormat.Cmyk : MagickFormat.Rgb });
        image.Quality = 95;
        return image.ToByteArray(format);
    }

    private const string Size = "/Type/XObject/Subtype/Image/Width 32/Height 32";

    /// <summary>A page that draws the pictures in rows of four, 45 points wide, on a green ground.</summary>
    private static Raw Pictures(params Func<Raw, string>[] pictures)
    {
        var content = new StringBuilder("0.6 0.9 0.6 rg 0 0 200 200 re f\n");
        for (var i = 0; i < pictures.Length; i++)
            content.Append(CultureInfo.InvariantCulture, $"q 45 0 0 45 {i % 4 * 50} {150 - i / 4 * 50} cm /Im{i} Do Q\n");
        var pdf = new Raw(content.ToString());
        pdf.Resources = $"/XObject<<{string.Concat(pictures.Select((p, i) => $"/Im{i} {p(pdf)}"))}>>";
        return pdf;
    }

    [Fact]
    public async Task Pictures_of_every_colour_space_and_filter_become_gray()
    {
        var sixteen = Smooth(3).SelectMany(b => new[] { b, b }).ToArray();
        var four = new byte[32 * 32 * 3 / 2];
        var smooth = Smooth(3);
        for (var i = 0; i < smooth.Length; i++)
            four[i / 2] |= (byte)(i % 2 == 0 ? smooth[i] & 0xF0 : smooth[i] >> 4);
        var bits = Enumerable.Range(0, 32 * 4).Select(i => (byte)(i / 4 % 8 < 4 ? 0xF0 : 0x3C)).ToArray();
        var mask = Enumerable.Range(0, 32 * 32).Select(i => (byte)(i % 32 * 8)).ToArray();
        var pdf = Pictures(
            p => p.Add($"{Size}/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter/FlateDecode", Deflate(Smooth(3))),
            p => p.Add($"{Size}/ColorSpace/DeviceRGB/BitsPerComponent 16", sixteen),
            p => p.Add($"{Size}/ColorSpace/DeviceRGB/BitsPerComponent 4", four),
            p => p.Add($"{Size}/ColorSpace/DeviceRGB/BitsPerComponent 8/Decode[1 0 1 0 1 0]", Smooth(3)),
            p => p.Add($"{Size}/ColorSpace/DeviceCMYK/BitsPerComponent 8", Smooth(4)),
            p => p.Add($"{Size}/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter/DCTDecode", Encoded(MagickFormat.Jpeg, 3)),
            // Adobe's CMYK JPEG: the inks stored the other way round, which the Decode array says.
            p => p.Add($"{Size}/ColorSpace/DeviceCMYK/BitsPerComponent 8/Filter/DCTDecode/Decode[1 0 1 0 1 0 1 0]", Encoded(MagickFormat.Jpeg, 4)),
            p => p.Add($"{Size}/ColorSpace[/Indexed/DeviceRGB 1<FF0000 0040FF>]/BitsPerComponent 1", bits),
            p => p.Add($"{Size}/ColorSpace[/Separation/Red/DeviceRGB{Tint}]/BitsPerComponent 8", mask),
            p => p.Add($"{Size}/ColorSpace[/Separation/Red/DeviceRGB{Tint}]/BitsPerComponent 1/Decode[1 0]", bits),
            // Red that fades out over the green ground.
            p => p.Add($"{Size}/ColorSpace/DeviceRGB/BitsPerComponent 8/SMask {p.Add($"{Size}/ColorSpace/DeviceGray/BitsPerComponent 8", mask)}", Smooth(3)),
            // The colour key hides the left quarter (red 0–63).
            p => p.Add($"{Size}/ColorSpace/DeviceRGB/BitsPerComponent 8/Mask[0 63 0 255 0 255]", Smooth(3)),
            p => p.Add($"{Size}/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter/JPXDecode", Encoded(MagickFormat.Jp2, 3)));

        var (before, after, notice) = await GrayAsync(pdf);

        Assert.Null(notice);
        AssertGray(before, after, tolerance: 12);
        using var read = PigDocument.Open(after);
        Assert.Equal(13, read.GetPage(1).GetImages().Count());
    }

    /// <summary>The colour key's colours are gone in gray: what they hid is hidden by a stencil, and nothing else is.</summary>
    [Fact]
    public async Task A_colour_key_becomes_a_stencil()
    {
        var pdf = Pictures(p => p.Add($"{Size}/ColorSpace/DeviceRGB/BitsPerComponent 8/Mask[0 63 0 255 0 255]", Smooth(3)));
        var (before, after, _) = await GrayAsync(pdf);
        using var colour = Draw(before);
        using var gray = Draw(after);
        var ground = PdfGray.Of(colour.GetPixel(10, 50).Red, colour.GetPixel(10, 50).Green, colour.GetPixel(10, 50).Blue);
        Assert.Equal(ground, gray.GetPixel(10, 50).Red, 2.0);
        Assert.NotEqual(ground, gray.GetPixel(60, 80).Red);
    }

    [Fact]
    public async Task Inline_pictures_become_gray()
    {
        var hex = Convert.ToHexString(Smooth(3));
        var pdf = new Raw($"q 90 0 0 90 0 0 cm BI /W 32 /H 32 /BPC 8 /CS /RGB /F /AHx ID {hex}> EI Q 1 0 0 rg 0 100 50 50 re f\n"
            + $"q 90 0 0 90 100 0 cm BI /W 4 /H 4 /BPC 2 /CS [/I /RGB 3 <FF000000FF000000FFFFFF00>] /F /AHx ID 1B1BE4E4> EI Q\n"
            + "q 50 0 0 50 100 100 cm BI /W 8 /H 8 /IM true /F /AHx ID F0F0F0F00F0F0F0F> EI Q");
        var (before, after, _) = await GrayAsync(pdf);
        AssertGray(before, after);
    }

    /// <summary>Gray, black-and-white and stencil pictures keep their very data; a two-colour fax page only gets a gray palette.</summary>
    [Fact]
    public async Task Pictures_without_colour_are_not_touched()
    {
        var block = new Jb2Shape(16, 16);
        System.Array.Fill(block.Bits, (byte)1);
        var jbig2 = Jbig2Encoder.Encode(32, 32, [block], [new Jb2Blit(0, 0, 0)], TestContext.Current.CancellationToken);
        var fax = CcittG4.Encode([.. Enumerable.Range(0, 128).Select(i => (byte)(i < 64 ? 0xF0 : 0x0F))], 32, 32, TestContext.Current.CancellationToken);
        var gray = Deflate(Smooth(1));
        var pdf = Pictures(
            p => p.Add($"{Size}/ColorSpace/DeviceGray/BitsPerComponent 1/Filter/JBIG2Decode", jbig2),
            p => p.Add($"{Size}/ColorSpace/DeviceGray/BitsPerComponent 8/Filter/FlateDecode", gray),
            p => p.Add($"{Size}/ImageMask true/BitsPerComponent 1/Filter/CCITTFaxDecode/DecodeParms<</K -1/Columns 32/Rows 32>>", fax),
            p => p.Add($"{Size}/ColorSpace[/Indexed/DeviceRGB 1<200040FFFFC0>]/BitsPerComponent 1/Filter/JBIG2Decode", jbig2));
        var (before, after, _) = await GrayAsync(pdf);
        AssertGray(before, after);
        foreach (var data in new[] { jbig2, gray, fax })
            Assert.True(after.AsSpan().IndexOf(data) > 0);
    }

    [Fact]
    public async Task A_picture_that_cant_be_read_is_named_in_the_result()
    {
        var pdf = Pictures(p => p.Add($"{Size}/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter/DCTDecode", [0xFF, 0xD8, 0xFF, 1, 2, 3]));
        var (_, _, notice) = await GrayAsync(pdf);
        Assert.Equal("notice.pdf_pictures_in_colour", notice);
    }

    // ───────────────────────── The rest of the file ─────────────────────────

    /// <summary>A soft mask made by a group's brightness: the mask stays, so what shows through it is as it was.</summary>
    [Fact]
    public async Task Soft_masks_of_graphics_states_stay()
    {
        var pdf = new Raw("/Gs gs 1 0 0 rg 0 0 200 200 re f");
        var group = pdf.Add("/Type/XObject/Subtype/Form/BBox[0 0 200 200]/Group<</S/Transparency/CS/DeviceRGB>>/Resources<<>>", "0 1 0 rg 0 0 100 200 re f 1 1 1 rg 100 0 100 100 re f");
        pdf.Resources = $"/ExtGState<</Gs<</SMask<</S/Luminosity/G {group}>>>>>>";
        var (before, after, _) = await GrayAsync(pdf);
        AssertGray(before, after, tolerance: 25); // pink of a red at some opacity isn't as light as gray at that opacity
        using var gray = Draw(after);
        Assert.Equal(255, gray.GetPixel(300, 100).Red); // outside the mask
        Assert.Equal(PdfGray.Of(255, 0, 0), gray.GetPixel(300, 300).Red, 2.0);
        Assert.Contains("0 1 0 rg", Encoding.Latin1.GetString(after));
    }

    private static Raw Form()
    {
        var pdf = new Raw("/Span<</ActualText(red)>>BDC BT /F1 12 Tf 1 0 0 rg 20 180 Td (Tagged) Tj ET EMC /OC /L1 BDC 0 1 0 rg 150 150 20 20 re f EMC") { Resources = Font };
        var on = pdf.Add("/Type/XObject/Subtype/Form/BBox[0 0 60 20]/Resources<<" + Font + ">>", "0.8 0.9 1 rg 0 0 60 20 re f BT 0 0 1 rg /F1 10 Tf 2 5 Td (Value) Tj ET");
        var field = pdf.Add($"<</Type/Annot/Subtype/Widget/FT/Tx/T(name)/V(Value)/Rect[20 100 80 120]/F 4/DA(0 0 1 rg /F1 10 Tf)/MK<</BG[0.8 0.9 1]/BC[1 0 0]>>/AP<</N {on}>>>>");
        var signature = pdf.Add($"<</Type/Annot/Subtype/Widget/FT/Sig/T(signed)/V<</Type/Sig/Filter/Adobe.PPKLite/Contents<00>/ByteRange[0 1 2 3]>>/Rect[100 100 160 120]/F 4/AP<</N {on}>>>>");
        var link = pdf.Add("<</Type/Annot/Subtype/Link/Rect[20 60 80 80]/C[1 0 0]/Border[0 0 0]/A<</S/URI/URI(https://example.com/)>>>>");
        var square = pdf.Add($"<</Type/Annot/Subtype/Square/Rect[100 60 160 80]/F 4/C[0 0.5 0 0]/IC[1 1 0]/Contents(note)/AP<</N {on}>>>>");
        var layer = pdf.Add("<</Type/OCG/Name(Layer)>>");
        pdf.Resources += $"/Properties<</L1 {layer}>>";
        var outline = pdf.Add("<</Type/Outlines/First 12 0 R/Last 12 0 R/Count 1>>");
        var bookmark = pdf.Add($"<</Title(Start)/Parent {outline}/Dest[3 0 R/Fit]/C[1 0 0]>>");
        Assert.Equal("12 0 R", bookmark);
        pdf.Page = $"/Annots[{field} {signature} {link} {square}]/CropBox[5 5 195 195]/Rotate 90";
        pdf.Catalog = $"/AcroForm<</Fields[{field} {signature}]/SigFlags 3/DA(1 0 0 rg /F1 0 Tf)/DR<<{Font}>>>>/OCProperties<</OCGs[{layer}]/D<</Order[{layer}]>>>>/MarkInfo<</Marked true>>/Lang(en)"
            + $"/Outlines {outline}";
        return pdf;
    }

    [Fact]
    public async Task Fields_links_bookmarks_tags_and_page_boxes_stay()
    {
        var (before, after, _) = await GrayAsync(Form());
        AssertGray(before, after);
        using var document = PdfObjectNesting.Open(after, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Modify, TestContext.Current.CancellationToken);
        var page = document.Pages[0];
        Assert.Equal(90, page.Rotate);
        Assert.Equal(190, page.CropBox.Width, 0.01);
        var annotations = Enumerable.Range(0, page.Annotations.Count).Select(i => page.Annotations[i]).ToList();
        Assert.Equal(["/Widget", "/Widget", "/Link", "/Square"], annotations.Select(a => a.Elements.GetName("/Subtype")));
        Assert.Equal("Value", annotations[0].Elements.GetString("/V"));
        Assert.Matches(@"^0\.\d+ g /F1 10 Tf$", annotations[0].Elements.GetString("/DA"));
        Assert.Single(annotations[0].Elements.GetDictionary("/MK")!.Elements.GetArray("/BG")!.Elements);
        // The signature would only show as broken: its look stays, its value goes.
        Assert.False(annotations[1].Elements.ContainsKey("/V"));
        Assert.True(annotations[1].Elements.ContainsKey("/AP"));
        Assert.Single(annotations[2].Elements.GetArray("/C")!.Elements);
        Assert.Single(annotations[3].Elements.GetArray("/C")!.Elements);
        Assert.Single(annotations[3].Elements.GetArray("/IC")!.Elements);
        Assert.Equal("note", annotations[3].Elements.GetString("/Contents"));
        var catalog = document.Internals.Catalog;
        Assert.True(catalog.Elements.ContainsKey("/OCProperties"));
        Assert.True(catalog.Elements.ContainsKey("/MarkInfo"));
        using var read = PigDocument.Open(after);
        Assert.Equal("https://example.com/", Assert.Single(read.GetPage(1).GetHyperlinks()).Uri);
        Assert.True(read.TryGetBookmarks(out var bookmarks));
        Assert.Equal("Start", Assert.Single(bookmarks.GetNodes()).Title);
        Assert.Contains("Tagged", read.GetPage(1).Text);
        Assert.Contains("/ActualText", Contents(after));
    }

    [Fact]
    public async Task Type_3_glyphs_and_their_colours_become_gray()
    {
        var pdf = new Raw("BT /T3 40 Tf 10 100 Td (a) Tj 60 0 Td (b) Tj ET 1 0 0 rg 0 0 50 50 re f BT 0 0 1 rg /T3 40 Tf 70 20 Td (b) Tj ET");
        var a = pdf.Add("", "1000 0 d0 1 0.5 0 rg 0 0 750 750 re f");
        var b = pdf.Add("", "1000 0 0 0 750 750 d1 0 0 750 750 re f");
        pdf.Resources = $"/Font<</T3<</Type/Font/Subtype/Type3/FontBBox[0 0 750 750]/FontMatrix[0.001 0 0 0.001 0 0]/FirstChar 97/LastChar 98/Widths[1000 1000]/Encoding<</Differences[97/a/b]>>/CharProcs<</a {a}/b {b}>>/Resources<<>>>>>>";
        var (before, after, _) = await GrayAsync(pdf);
        AssertGray(before, after);
    }

    /// <summary>The other PDF options work on the gray file: compression, page sheets, a password, PDF/A.</summary>
    [Theory]
    [InlineData("compress")]
    [InlineData("password")]
    [InlineData("pdfa")]
    [InlineData("flatten")]
    [InlineData("metadata")]
    public async Task Other_options_work_on_the_gray_file(string option)
    {
        var folder = fx.NewFolder();
        var builder = new PdfBuilder();
        builder.NewPage();
        builder.Line("Coloured", 14, builder.Font(), 72, 72, (200, 20, 20));
        builder.Picture(PdfBuilder.Photo(folder, "photo.jpg", MagickFormat.Jpeg), 72, 200, 200, 120);
        var path = builder.Save(Path.Combine(folder, "colour.pdf"));
        var preset = new Preset { TargetFormat = "pdf", Image = { Grayscale = true }, Output = { FileNamePattern = "{name}_gray" } };
        switch (option)
        {
            case "compress":
                preset.Pdf.Compression = PdfCompression.Screen;
                break;
            case "password":
                preset.Pdf.Password = "secret";
                break;
            case "pdfa":
                preset.Document.PdfA = true;
                break;
            case "flatten":
                preset.Pdf.Flatten = true;
                break;
            case "metadata":
                preset.Pdf.RemoveMetadata = true;
                break;
        }
        var job = await fx.ConvertAsync([path], preset);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        using var gray = Conversion.ToImage(File.ReadAllBytes(job.Outputs.Single()), 0, option == "password" ? "secret" : null, new RenderOptions(Dpi: 72, BackgroundColor: SKColors.White));
        Assert.All(gray.Pixels, p => Assert.True(Math.Abs(p.Red - p.Green) <= 2 && Math.Abs(p.Green - p.Blue) <= 2, $"{p}"));
        Assert.Contains(gray.Pixels, p => p.Red < 200);
    }

    [Fact]
    public async Task Cancelling_stops_the_gray_pass()
    {
        var path = Path.Combine(fx.NewFolder(), "colour.pdf");
        await File.WriteAllBytesAsync(path, Form().Bytes(), TestContext.Current.CancellationToken);
        using var document = PdfSharpConverter.OpenForChanges(path, TestContext.Current.CancellationToken);
        Assert.Throws<OperationCanceledException>(() => PdfGrayscale.Convert(document, null, new CancellationToken(canceled: true)));
    }

    /// <summary>Bytes changed at random: the file is made gray or refused, and never ends the process.</summary>
    [Fact]
    public void Damaged_files_are_made_gray_or_refused()
    {
        var random = new Random(1930);
        var folder = fx.NewFolder();
        foreach (var good in new[] { Form().Bytes(), Pictures(p => p.Add($"{Size}/ColorSpace/DeviceRGB/BitsPerComponent 8/Mask[0 63 0 255 0 255]", Smooth(3))).Bytes() })
        {
            for (var round = 0; round < 80; round++)
            {
                var bytes = (byte[])good.Clone();
                for (var i = 0; i < 1 + random.Next(6); i++)
                    bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
                var path = Path.Combine(folder, $"{round}.pdf");
                File.WriteAllBytes(path, bytes);
                PdfSharp.Pdf.PdfDocument document;
                try
                {
                    document = PdfSharpConverter.OpenForChanges(path, TestContext.Current.CancellationToken);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    continue; // refused when it is opened, as for every PDF option
                }
                using (document)
                {
                    try
                    {
                        PdfGrayscale.Convert(document, null, TestContext.Current.CancellationToken);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or ConversionRefusedException or InvalidOperationException)
                    {
                        // Refused, by Filee or by PDFsharp (a page without a size).
                    }
                }
            }
        }
    }
}
