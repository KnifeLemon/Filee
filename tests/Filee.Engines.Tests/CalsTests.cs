// CALS Type 1 raster drawings (.cal, .cals, #2175): builds real CCITT Group 4 streams with Magick.NET (extracting the
// single strip from a Group 4 TIFF), prepends a hand-built 2048-byte MIL-PRF-28002 header, and tests direct CALS → TIFF
// wrapping, CALS → PNG via the route planner, direct CALS → PDF with /CCITTFaxDecode (rendered back with PDFium to
// verify polarity and orientation), header variations and refusals.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using ImageMagick;
using ImageMagick.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

public class CalsTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static void AssertDone(ConversionJob job) =>
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey}: {f.ErrorDetail}")));

    /// <summary>
    /// Creates an asymmetric black-and-white test drawing (white background, a solid black rectangle near the top-left
    /// and a horizontal black line near the bottom-right) and returns its CCITT Group 4 strip bytes produced by
    /// Magick.NET/libtiff.
    /// </summary>
    private static byte[] MakeGroup4Drawing(int width, int height)
    {
        using var image = new MagickImage(MagickColors.White, (uint)width, (uint)height);
        // Asymmetric marks so any 90/180/270° rotation or inversion is immediately detectable.
        image.Draw(new Drawables()
            .FillColor(MagickColors.Black)
            .Rectangle(8, 8, Math.Min(width - 1, 35), Math.Min(height - 1, 25))
            .Rectangle(width / 2, height - 16, width - 10, height - 10));
        image.ColorType = ColorType.Bilevel;
        image.Settings.Compression = CompressionMethod.Group4;
        image.Settings.SetDefine(MagickFormat.Tiff, "rows-per-strip", height.ToString(CultureInfo.InvariantCulture));
        image.Settings.SetDefine(MagickFormat.Tiff, "fill-order", "msb");
        image.Settings.SetDefine("quantum:polarity", "min-is-white");

        var tiff = image.ToByteArray(MagickFormat.Tiff);
        var info = ReadTiffInfo(tiff);
        Assert.Equal(4, info.Compression);
        Assert.Equal(0, info.Photometric);
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        return info.StripBytes;
    }

    /// <summary>Builds a 2048-byte MIL-PRF-28002 ASCII header from 128-byte space-padded records.</summary>
    private static byte[] BuildHeader(params string[] records)
    {
        Assert.True(records.Length <= Cals.RecordCount);
        var header = new byte[Cals.HeaderBytes];
        Array.Fill(header, (byte)' ');
        for (var i = 0; i < records.Length; i++)
        {
            var ascii = Encoding.ASCII.GetBytes(records[i]);
            Assert.True(ascii.Length <= Cals.RecordBytes);
            ascii.CopyTo(header, i * Cals.RecordBytes);
        }
        return header;
    }

    private string SaveCals(string name, byte[] header, byte[] payload)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        var bytes = new byte[header.Length + payload.Length];
        header.CopyTo(bytes, 0);
        payload.CopyTo(bytes, header.Length);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private string MakeStandardCals(int width, int height, out byte[] g4, int? dpi = 300, string? rorient = "000,270", string name = "drawing.cal")
    {
        g4 = MakeGroup4Drawing(width, height);
        var records = new List<string>
        {
            "srcdocid: NONE",
            "dstdocid: NONE",
            "txtfilid: NONE",
            "figid: SHEET1",
            "srcgph: NONE",
            "doccls: UNCLASSIFIED",
            "rtype: 1",
        };
        if (rorient is not null)
            records.Add($"rorient: {rorient}");
        records.Add(string.Create(CultureInfo.InvariantCulture, $"rpelcnt: {width:D6},{height:D6}"));
        if (dpi is not null)
            records.Add(string.Create(CultureInfo.InvariantCulture, $"rdensty: {dpi.Value:D4}"));
        records.Add("notes: TEST DRAWING");
        return SaveCals(name, BuildHeader([.. records]), g4);
    }

    private static (bool IsBlack, bool IsWhite) Sample(MagickImage image, double fx, double fy)
    {
        var x = Math.Clamp((int)Math.Round((image.Width - 1) * fx), 0, (int)image.Width - 1);
        var y = Math.Clamp((int)Math.Round((image.Height - 1) * fy), 0, (int)image.Height - 1);
        var c = image.GetPixels().GetPixel(x, y)!.ToColor()!;
        var isBlack = c.R < 20 && c.G < 20 && c.B < 20;
        var isWhite = c.R > 235 && c.G > 235 && c.B > 235;
        return (isBlack, isWhite);
    }

    private async Task<MagickImage> RenderPdfAsync(string pdfPath, int dpi = 200)
    {
        var job = await fx.ConvertAsync([pdfPath], new Preset
        {
            TargetFormat = "png",
            Pdf = { RenderDpi = dpi },
            Output = { FileNamePattern = "{name}_rendered" },
        });
        AssertDone(job);
        return new MagickImage(job.Outputs.Single());
    }

    private static PdfDictionary SingleImageXObject(PdfDocument document)
    {
        var xobjects = document.Pages[0].Resources.Elements.GetDictionary("/XObject")!;
        return (PdfDictionary)((PdfReference)xobjects.Elements.Values.Single()!).Value;
    }

    [Fact]
    public async Task Cals_to_tiff_preserves_pixels_size_dpi_and_g4_stream()
    {
        var source = MakeStandardCals(160, 100, out var g4, dpi: 300);

        var job = await fx.ConvertAsync([source], new Preset { TargetFormat = "tiff" });
        AssertDone(job);
        var tiffPath = job.Outputs.Single();

        var info = ReadTiffInfo(File.ReadAllBytes(tiffPath));
        Assert.Equal((160, 100, 4, 0, 1, 300, 300), (info.Width, info.Height, info.Compression, info.Photometric, info.Orientation, info.XDpi, info.YDpi));
        Assert.Equal(g4, info.StripBytes);

        using var decoded = new MagickImage(tiffPath);
        Assert.Equal((160u, 100u), (decoded.Width, decoded.Height));
        Assert.Equal(300, decoded.Density.X, 1);
        Assert.Equal(300, decoded.Density.Y, 1);
        Assert.True(Sample(decoded, 20.0 / 160, 16.0 / 100).IsBlack, "top-left black mark should be black");
        Assert.True(Sample(decoded, 120.0 / 160, 87.0 / 100).IsBlack, "bottom-right black bar should be black");
        Assert.True(Sample(decoded, 140.0 / 160, 16.0 / 100).IsWhite, "top-right paper should be white");
        Assert.True(Sample(decoded, 20.0 / 160, 80.0 / 100).IsWhite, "bottom-left paper should be white");
    }

    [Fact]
    public async Task Cals_to_png_works_end_to_end_through_planner()
    {
        var source = MakeStandardCals(160, 100, out _, dpi: 240);

        var job = await fx.ConvertAsync([source], new Preset { TargetFormat = "png" });
        AssertDone(job);
        var pngPath = job.Outputs.Single();

        using var image = new MagickImage(pngPath);
        Assert.Equal((160u, 100u), (image.Width, image.Height));
        Assert.True(Sample(image, 20.0 / 160, 16.0 / 100).IsBlack, "top-left mark should be black");
        Assert.True(Sample(image, 120.0 / 160, 87.0 / 100).IsBlack, "bottom-right bar should be black");
        Assert.True(Sample(image, 140.0 / 160, 16.0 / 100).IsWhite, "top-right paper should be white");
    }

    [Fact]
    public async Task Cals_to_pdf_embeds_g4_stream_with_exact_page_size_and_renders_non_inverted()
    {
        const int width = 200;
        const int height = 100;
        const int dpi = 200;
        var source = MakeStandardCals(width, height, out var g4, dpi: dpi);

        var job = await fx.ConvertAsync([source], new Preset { TargetFormat = "pdf" });
        AssertDone(job);
        var pdfPath = job.Outputs.Single();

        using (var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import))
        {
            Assert.Equal(1, document.PageCount);
            var page = document.Pages[0];
            Assert.Equal(width / (double)dpi * 72.0, page.Width.Point, 2);
            Assert.Equal(height / (double)dpi * 72.0, page.Height.Point, 2);

            var image = SingleImageXObject(document);
            Assert.Equal("/CCITTFaxDecode", image.Elements.GetName("/Filter"));
            Assert.Equal("/DeviceGray", image.Elements.GetName("/ColorSpace"));
            Assert.Equal(1, image.Elements.GetInteger("/BitsPerComponent"));
            Assert.Equal(width, image.Elements.GetInteger("/Width"));
            Assert.Equal(height, image.Elements.GetInteger("/Height"));

            var parms = image.Elements.GetDictionary("/DecodeParms");
            Assert.NotNull(parms);
            Assert.Equal(-1, parms.Elements.GetInteger("/K"));
            Assert.Equal(width, parms.Elements.GetInteger("/Columns"));
            Assert.Equal(height, parms.Elements.GetInteger("/Rows"));
            Assert.Equal(g4, image.Stream.Value);
        }

        using var rendered = await RenderPdfAsync(pdfPath, dpi);
        Assert.True(Sample(rendered, 20.0 / width, 16.0 / height).IsBlack, "top-left mark must render black, not inverted");
        Assert.True(Sample(rendered, 150.0 / width, 87.0 / height).IsBlack, "bottom-right bar must render black");
        Assert.True(Sample(rendered, 170.0 / width, 16.0 / height).IsWhite, "top-right background must render white");
        Assert.True(Sample(rendered, 20.0 / width, 80.0 / height).IsWhite, "bottom-left background must render white");
    }

    [Theory]
    [InlineData("090,270", 8, 100, 160, 0.16, 0.875, 0.84, 0.875)]
    [InlineData("180,270", 3, 160, 100, 0.875, 0.84, 0.125, 0.16)]
    [InlineData("270,270", 6, 100, 160, 0.84, 0.125, 0.125, 0.125)]
    [InlineData("000,090", 4, 160, 100, 0.125, 0.84, 0.875, 0.84)] // line progression 90: mirrored
    [InlineData("180,090", 2, 160, 100, 0.875, 0.16, 0.125, 0.16)]
    [InlineData("270,090", 5, 100, 160, 0.16, 0.125, 0.16, 0.875)]
    [InlineData("090,090", 7, 100, 160, 0.84, 0.875, 0.84, 0.125)]
    [InlineData("045,135", 1, 160, 100, 0.125, 0.16, 0.875, 0.16)] // unknown -> normal
    [InlineData("090,180", 1, 160, 100, 0.125, 0.16, 0.875, 0.16)] // the line progression is only ever 90 or 270
    public async Task Orientation_turns_and_mirrors_the_drawing_in_tiff_png_and_pdf(
        string rorient, int expectedTiffOrientation,
        int expectedWidth, int expectedHeight,
        double blackX, double blackY, double whiteX, double whiteY)
    {
        const int rawWidth = 160;
        const int rawHeight = 100;
        const int dpi = 200;
        var source = MakeStandardCals(rawWidth, rawHeight, out _, dpi: dpi, rorient: rorient);

        var parsed = Cals.Read(source, TestContext.Current.CancellationToken);
        Assert.Equal((ushort)expectedTiffOrientation, parsed.Header.TiffOrientation);

        // 1. TIFF carries the Orientation tag and AutoOrient produces the rotated dimensions and pixels.
        var tiffJob = await fx.ConvertAsync([source], new Preset { TargetFormat = "tiff" });
        AssertDone(tiffJob);
        var tiffPath = tiffJob.Outputs.Single();
        Assert.Equal(expectedTiffOrientation, ReadTiffInfo(File.ReadAllBytes(tiffPath)).Orientation);
        using (var tiffImg = new MagickImage(tiffPath))
        {
            tiffImg.AutoOrient();
            Assert.Equal(((uint)expectedWidth, (uint)expectedHeight), (tiffImg.Width, tiffImg.Height));
            Assert.True(Sample(tiffImg, blackX, blackY).IsBlack, $"TIFF({rorient}) black mark missing at ({blackX},{blackY})");
            Assert.True(Sample(tiffImg, whiteX, whiteY).IsWhite, $"TIFF({rorient}) paper not white at ({whiteX},{whiteY})");
        }

        // 2. PNG is already auto-oriented to the rotated dimensions.
        var pngJob = await fx.ConvertAsync([source], new Preset { TargetFormat = "png" });
        AssertDone(pngJob);
        using (var pngImg = new MagickImage(pngJob.Outputs.Single()))
        {
            Assert.Equal(((uint)expectedWidth, (uint)expectedHeight), (pngImg.Width, pngImg.Height));
            Assert.True(Sample(pngImg, blackX, blackY).IsBlack, $"PNG({rorient}) black mark missing at ({blackX},{blackY})");
            Assert.True(Sample(pngImg, whiteX, whiteY).IsWhite, $"PNG({rorient}) paper not white at ({whiteX},{whiteY})");
        }

        // 3. PDF page size swaps when the scan lies on its side and renders the mark at the exact rotated spot.
        var pdfJob = await fx.ConvertAsync([source], new Preset { TargetFormat = "pdf" });
        AssertDone(pdfJob);
        var pdfPath = pdfJob.Outputs.Single();
        using (var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import))
        {
            var page = document.Pages[0];
            Assert.Equal(expectedWidth / (double)dpi * 72.0, page.Width.Point, 2);
            Assert.Equal(expectedHeight / (double)dpi * 72.0, page.Height.Point, 2);
        }
        using var rendered = await RenderPdfAsync(pdfPath, dpi);
        Assert.True(Sample(rendered, blackX, blackY).IsBlack, $"PDF({rorient}) black mark missing at ({blackX},{blackY})");
        Assert.True(Sample(rendered, whiteX, whiteY).IsWhite, $"PDF({rorient}) paper not white at ({whiteX},{whiteY})");
    }

    [Fact]
    public async Task Header_variations_reordered_missing_density_uppercase_and_cals_extension()
    {
        var g4 = MakeGroup4Drawing(120, 80);
        // Records out of order, uppercase keywords, missing rdensty (must default to 200 dpi), .cals extension.
        var header = BuildHeader(
            "RPELCNT: 000120, 000080",
            "NOTES: reordered uppercase header",
            "RTYPE: 1");
        var source = SaveCals("plan.cals", header, g4);

        var parsed = Cals.Read(source, TestContext.Current.CancellationToken);
        Assert.Equal((120, 80, 200, (ushort)1), (parsed.Header.Width, parsed.Header.Height, parsed.Header.Dpi, parsed.Header.TiffOrientation));

        var pdfJob = await fx.ConvertAsync([source], new Preset { TargetFormat = "pdf" });
        AssertDone(pdfJob);
        using (var document = PdfReader.Open(pdfJob.Outputs.Single(), PdfDocumentOpenMode.Import))
        {
            var page = document.Pages[0];
            Assert.Equal(120.0 / 200.0 * 72.0, page.Width.Point, 2);
            Assert.Equal(80.0 / 200.0 * 72.0, page.Height.Point, 2);
        }

        var tiffJob = await fx.ConvertAsync([source], new Preset { TargetFormat = "tiff" });
        AssertDone(tiffJob);
        Assert.Equal(200, ReadTiffInfo(File.ReadAllBytes(tiffJob.Outputs.Single())).XDpi);
    }

    [Fact]
    public async Task Preset_edits_decode_and_apply_resize_for_tiff_and_pdf()
    {
        var source = MakeStandardCals(160, 100, out _, dpi: 200);

        var tiffJob = await fx.ConvertAsync([source], new Preset
        {
            TargetFormat = "tiff",
            Image = { Resize = ResizeMode.Percent, ResizePercent = 50 },
        });
        AssertDone(tiffJob);
        using (var img = new MagickImage(tiffJob.Outputs.Single()))
            Assert.Equal((80u, 50u), (img.Width, img.Height));

        var pdfJob = await fx.ConvertAsync([source], new Preset
        {
            TargetFormat = "pdf",
            Image = { Resize = ResizeMode.Percent, ResizePercent = 50 },
        });
        AssertDone(pdfJob);
        using var document = PdfReader.Open(pdfJob.Outputs.Single(), PdfDocumentOpenMode.Import);
        Assert.Equal(1, document.PageCount);
    }

    [Fact]
    public async Task Works_under_turkish_culture_for_header_parsing_and_pdf_formatting()
    {
        var source = MakeStandardCals(150, 90, out _, dpi: 200, rorient: "270,270");
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");

            var pdfJob = await fx.ConvertAsync([source], new Preset { TargetFormat = "pdf" });
            AssertDone(pdfJob);
            using var rendered = await RenderPdfAsync(pdfJob.Outputs.Single(), 200);
            Assert.True(Sample(rendered, 0.84, 0.125).IsBlack);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("error.cal_not_cals", "random")]
    [InlineData("error.cal_not_cals", "short")]
    [InlineData("error.cal_not_cals", "no-rpelcnt")]
    [InlineData("error.cal_not_cals", "no-rtype")]
    [InlineData("error.cal_not_cals", "zero-width")]
    [InlineData("error.cal_not_cals", "zero-height")]
    [InlineData("error.cal_not_cals", "negative")]
    [InlineData("error.cal_too_large", "huge-side")]
    [InlineData("error.cal_too_large", "huge-pixels")]
    [InlineData("error.cal_unsupported_type", "rtype-2")]
    [InlineData("error.cal_unsupported_type", "rtype-3")]
    [InlineData("error.cal_truncated", "header-only")]
    public async Task Refuses_invalid_cals_inputs_without_harming_existing_output(string expectedErrorKey, string kind)
    {
        var dir = fx.NewFolder();
        var source = Path.Combine(dir, "bad.cal");
        byte[] payload = [0x00, 0x01, 0x02, 0x03];

        byte[] content = kind switch
        {
            "random" => Enumerable.Range(0, 2200).Select(i => (byte)((i * 73 + 19) & 0xFF)).ToArray(),
            "short" => Encoding.ASCII.GetBytes("rtype: 1"),
            "no-rpelcnt" => [.. BuildHeader("rtype: 1", "rdensty: 0200"), .. payload],
            "no-rtype" => [.. BuildHeader("rpelcnt: 000100,000100", "rdensty: 0200"), .. payload],
            "zero-width" => [.. BuildHeader("rtype: 1", "rpelcnt: 000000,000100"), .. payload],
            "zero-height" => [.. BuildHeader("rtype: 1", "rpelcnt: 000100,000000"), .. payload],
            "negative" => [.. BuildHeader("rtype: 1", "rpelcnt: -10,100"), .. payload],
            "huge-side" => [.. BuildHeader("rtype: 1", "rpelcnt: 100001,000100"), .. payload],
            "huge-pixels" => [.. BuildHeader("rtype: 1", "rpelcnt: 030000,030000"), .. payload],
            "rtype-2" => [.. BuildHeader("rtype: 2", "rpelcnt: 000100,000100"), .. payload],
            "rtype-3" => [.. BuildHeader("rtype: 3", "rpelcnt: 000100,000100"), .. payload],
            "header-only" => BuildHeader("rtype: 1", "rpelcnt: 000100,000100"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        File.WriteAllBytes(source, content);

        // Pre-populate an existing output file and verify refusal leaves it untouched.
        var existingPdf = Path.Combine(dir, "bad.pdf");
        File.WriteAllText(existingPdf, "keep-me");

        foreach (var target in new[] { "pdf", "tiff", "png" })
        {
            var job = await fx.ConvertAsync([source], new Preset
            {
                TargetFormat = target,
                Output = { Conflict = ConflictPolicy.Overwrite },
            });
            Assert.Equal(JobState.Failed, job.State);
            Assert.Equal(expectedErrorKey, job.Files.Single().ErrorKey);
        }

        Assert.Equal("keep-me", File.ReadAllText(existingPdf));
    }

    private sealed record TiffInfo(int Width, int Height, int Compression, int Photometric, int Orientation, int XDpi, int YDpi, byte[] StripBytes);

    /// <summary>Minimal baseline TIFF IFD reader used by tests to inspect tags and extract the single G4 strip.</summary>
    private static TiffInfo ReadTiffInfo(byte[] tiff)
    {
        var littleEndian = tiff[0] == (byte)'I' && tiff[1] == (byte)'I';
        ushort ReadU16(int o) => littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(o, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(tiff.AsSpan(o, 2));
        uint ReadU32(int o) => littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(o, 4))
            : BinaryPrimitives.ReadUInt32BigEndian(tiff.AsSpan(o, 4));

        Assert.Equal(42, ReadU16(2));
        var ifd = (int)ReadU32(4);
        var count = ReadU16(ifd);
        int width = 0, height = 0, compression = 0, photometric = -1, orientation = 1, xDpi = 0, yDpi = 0;
        uint stripOffset = 0, stripBytes = 0;

        for (var i = 0; i < count; i++)
        {
            var entry = ifd + 2 + i * 12;
            var tag = ReadU16(entry);
            var type = ReadU16(entry + 2);
            var valCount = ReadU32(entry + 4);
            uint Scalar() => type == 3 ? ReadU16(entry + 8) : ReadU32(entry + 8);
            int RationalInt()
            {
                var off = (int)ReadU32(entry + 8);
                var num = ReadU32(off);
                var den = ReadU32(off + 4);
                return den == 0 ? 0 : (int)Math.Round((double)num / den);
            }

            switch (tag)
            {
                case 256: width = (int)Scalar(); break;
                case 257: height = (int)Scalar(); break;
                case 259: compression = (int)Scalar(); break;
                case 262: photometric = (int)Scalar(); break;
                case 273:
                    Assert.Equal(1u, valCount);
                    stripOffset = Scalar();
                    break;
                case 274: orientation = (int)Scalar(); break;
                case 279:
                    Assert.Equal(1u, valCount);
                    stripBytes = Scalar();
                    break;
                case 282: xDpi = RationalInt(); break;
                case 283: yDpi = RationalInt(); break;
            }
        }

        return new TiffInfo(width, height, compression, photometric, orientation, xDpi, yDpi,
            tiff.AsSpan((int)stripOffset, (int)stripBytes).ToArray());
    }
}
