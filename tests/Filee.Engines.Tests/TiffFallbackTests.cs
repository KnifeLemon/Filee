// TIFF strip decoding failures can use the Windows Imaging Component without changing normal TIFF conversions, and the
// fallback refuses a TIFF whose pages together are over the pixel budget before it decodes any.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using Filee.Engines.Wic;
using ImageMagick;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

public sealed class TiffFallbackTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    [Theory]
    [InlineData("Read error on strip 0; got 7111410 bytes, expected 129408906. `TIFFFillStrip' @ error/tiff.c/TIFFErrors/565", true)]
    [InlineData("TIFFReadEncodedStrip: Invalid strip byte count", true)]
    [InlineData("cache resources exhausted", false)]
    [InlineData("unable to open image", false)]
    public void Only_strip_read_errors_are_retried(string message, bool expected) =>
        Assert.Equal(expected, ImageReader.IsTiffStripReadError(message));

    [Fact]
    public void Windows_tiff_reader_keeps_all_pages_pixels_and_resolution()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows TIFF codec is required.");
            return;
        }

        var path = Path.Combine(fx.NewFolder(), "STASINÓW test.tif");
        using (var pages = new MagickImageCollection())
        {
            pages.Add(new MagickImage(MagickColors.Red, 128, 96) { Density = new Density(300, 300, DensityUnit.PixelsPerInch) });
            pages.Add(new MagickImage(MagickColors.Blue, 64, 48) { Density = new Density(150, 150, DensityUnit.PixelsPerInch) });
            pages.Write(path, MagickFormat.Tiff);
        }

        using var decoded = WicImageReader.ReadTiff(path, TestContext.Current.CancellationToken);
        Assert.Equal(2, decoded.Count);
        Assert.Equal((128u, 96u), (decoded[0].Width, decoded[0].Height));
        Assert.Equal((64u, 48u), (decoded[1].Width, decoded[1].Height));
        Assert.InRange(decoded[0].Density.X, 299, 301);
        Assert.InRange(decoded[1].Density.X, 149, 151);
        using var first = decoded[0].GetPixels();
        using var second = decoded[1].GetPixels();
        Assert.True(first.GetPixel(10, 10).ToColor()!.R > 240);
        Assert.True(second.GetPixel(10, 10).ToColor()!.B > 240);
    }

    [Fact]
    public async Task Normal_multi_page_tiff_still_converts_to_pdf_and_jpg()
    {
        var path = EngineFixture.MakeMultiPageTiff(fx.NewFolder(), 2);
        var pdf = await fx.ConvertAsync([path], new Preset { TargetFormat = "pdf" });
        Assert.Equal(JobState.Completed, pdf.State);
        using (var document = PdfReader.Open(Assert.Single(pdf.Outputs), PdfDocumentOpenMode.Import))
            Assert.Equal(2, document.PageCount);

        var jpg = await fx.ConvertAsync([path], new Preset { TargetFormat = "jpg" });
        Assert.Equal(JobState.Completed, jpg.State);
        Assert.Equal(2, jpg.Outputs.Count());
        foreach (var output in jpg.Outputs)
        {
            using var image = new MagickImage(output);
            Assert.Equal((120u, 80u), (image.Width, image.Height));
        }
    }

    [Fact]
    public void The_pages_count_together_against_the_pixel_budget()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows TIFF codec is required.");
            return;
        }

        Assert.Equal(256L * 1024 * 1024, WicImageReader.MaxPixels);
        Assert.True(WicImageReader.FitsBudget([(16384u, 16384u)])); // exactly the budget
        Assert.False(WicImageReader.FitsBudget([(16384u, 16384u), (1u, 1u)]));
        Assert.True(WicImageReader.FitsBudget(Enumerable.Repeat((4096u, 4096u), 16)));
        Assert.False(WicImageReader.FitsBudget(Enumerable.Repeat((4096u, 4096u), 17)));
        Assert.False(WicImageReader.FitsBudget([(uint.MaxValue, uint.MaxValue), (uint.MaxValue, uint.MaxValue)]));
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")] // skips elsewhere
    public void A_tiff_over_the_budget_is_refused_before_a_page_is_decoded()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows TIFF codec is required.");
            return;
        }

        // One bilevel page one row over the budget, PackBits-compressed to about 512 KB: decoded, it would take 1 GB.
        var path = Path.Combine(fx.NewFolder(), "huge.tif");
        File.WriteAllBytes(path, BilevelTiff(16384, 16385));

        var refused = Assert.Throws<InvalidDataException>(() => WicImageReader.ReadTiff(path, TestContext.Current.CancellationToken));
        Assert.Contains("too large", refused.Message);
    }

    /// <summary>A black bilevel TIFF, each row 128-byte PackBits runs, in one strip.</summary>
    private static byte[] BilevelTiff(int width, int height)
    {
        Assert.Equal(0, width % 1024); // whole runs of 128 bytes
        var runs = width / 8 / 128;
        var entries = new (ushort Tag, ushort Type, uint Value)[]
        {
            (256, 4, (uint)width), // ImageWidth
            (257, 4, (uint)height), // ImageLength
            (258, 3, 1), // BitsPerSample
            (259, 3, 32773), // Compression: PackBits
            (262, 3, 1), // PhotometricInterpretation: BlackIsZero
            (273, 4, 0), // StripOffsets, set below
            (277, 3, 1), // SamplesPerPixel
            (278, 4, (uint)height), // RowsPerStrip
            (279, 4, (uint)(height * runs * 2)), // StripByteCounts
        };
        var dataOffset = 8 + 2 + entries.Length * 12 + 4;
        entries[5].Value = (uint)dataOffset;

        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write("II"u8);
            writer.Write((ushort)42);
            writer.Write(8u);
            writer.Write((ushort)entries.Length);
            foreach (var (tag, type, value) in entries)
            {
                writer.Write(tag);
                writer.Write(type);
                writer.Write(1u);
                if (type == 3)
                {
                    writer.Write((ushort)value);
                    writer.Write((ushort)0);
                }
                else
                    writer.Write(value);
            }
            writer.Write(0u); // no next page
            for (var row = 0; row < height; row++)
                for (var run = 0; run < runs; run++)
                {
                    writer.Write(unchecked((byte)-127)); // the next byte 128 times
                    writer.Write((byte)0);
                }
        }
        return stream.ToArray();
    }
}
