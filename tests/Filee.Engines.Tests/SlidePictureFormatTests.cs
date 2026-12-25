// TIFF and JPEG XR pictures of presentations without LibreOffice: read by their headers, drawn, and written to PPTX and
// ODP. The pictures are made in code; decks are drawn at 72 dpi, so a pixel is a point.

using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using Filee.Engines.Documents;
using Filee.Engines.Odf.Draw;
using Filee.Engines.Slides;
using ImageMagick;
using SkiaSharp;

namespace Filee.Engines.Tests;

public sealed class SlidePictureFormatTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"filee-slide-pictures-{Guid.NewGuid():N}");

    public SlidePictureFormatTests() => Directory.CreateDirectory(_folder);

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

    /// <summary>A TIFF of one colour; with a second page in another when told.</summary>
    private static byte[] Tiff(string color, uint width = 60, uint height = 40, bool cmyk = false, string? next = null)
    {
        using var pages = new MagickImageCollection();
        foreach (var name in next is null ? new[] { color } : [color, next])
        {
            var page = new MagickImage(new MagickColor(name), width, height) { Format = MagickFormat.Tiff };
            page.Settings.Compression = CompressionMethod.LZW;
            if (cmyk)
                page.ColorSpace = ColorSpace.CMYK;
            pages.Add(page);
        }
        return pages.ToByteArray(MagickFormat.Tiff);
    }

    private string Deck(byte[] picture, string extension, int copies = 1)
    {
        var builder = new SlideDeckBuilder();
        var pictures = Enumerable.Range(0, copies).ToDictionary(i => $"rId{20 + i}", _ => builder.Media(picture, extension));
        return builder.Slide(string.Concat(pictures.Keys.Select(id => builder.Picture(id, 100, 100, 300, 200))), pictures: pictures)
            .Save(Path.Combine(_folder, $"{Guid.NewGuid():N}.pptx"));
    }

    private SKBitmap Picture(string path)
    {
        Assert.Null(SlideCapabilities.FirstUnsupported(path, Token));
        return SlideOutput.ToBitmaps(PptxSlideReader.Read(path, cancellationToken: Token), 72, [0], Token).Single();
    }

    private static List<(string Name, byte[] Bytes)> Media(string package)
    {
        using var zip = ZipFile.OpenRead(package);
        return zip.Entries.Where(e => e.FullName.StartsWith("ppt/media/", StringComparison.Ordinal) || e.FullName.StartsWith("Pictures/", StringComparison.Ordinal)).Select(e =>
        {
            using var stream = e.Open();
            var copy = new MemoryStream();
            stream.CopyTo(copy);
            return (e.FullName, copy.ToArray());
        }).ToList();
    }

    [Theory]
    [InlineData("tif", false)]
    [InlineData("tiff", true)]
    public void A_tiff_is_drawn_by_its_first_page(string extension, bool cmyk)
    {
        using var picture = Picture(Deck(Tiff("#C00000", cmyk: cmyk, next: "#0000C0"), extension));
        var color = picture.GetPixel(250, 200);
        Assert.True(color is { Red: > 150, Green: < 70, Blue: < 70 }, color.ToString());
        Assert.Equal(SKColors.White, picture.GetPixel(90, 200));
    }

    [Fact]
    public void A_jpeg_xr_is_drawn()
    {
        using var picture = Picture(Deck(JpegXrTestFile.DcOnlyGrey(), "wdp"));
        Assert.Equal(new SKColor(128, 128, 128), picture.GetPixel(250, 200));
    }

    [Fact]
    public void A_tiff_is_written_as_it_is_and_a_jpeg_xr_as_png()
    {
        var tiff = Tiff("#C00000");
        foreach (var (bytes, extension, kept) in new[] { (tiff, "tif", true), (JpegXrTestFile.DcOnlyGrey(), "jxr", false) })
        {
            var deck = PptxSlideReader.Read(Deck(bytes, extension), cancellationToken: Token);
            var (pptx, odp) = (Path.Combine(_folder, extension + ".pptx"), Path.Combine(_folder, extension + ".odp"));
            PptxDeckWriter.Write(deck, pptx, cancellationToken: Token);
            OdpWriter.Write(deck, odp, cancellationToken: Token);
            foreach (var file in new[] { pptx, odp })
            {
                var media = Assert.Single(Media(file));
                Assert.EndsWith(kept ? ".tif" : ".png", media.Name, StringComparison.Ordinal);
                Assert.Equal(kept, media.Bytes.AsSpan().SequenceEqual(bytes));
            }
            Assert.Null(OdfDrawReader.FirstUnsupported(odp, Token));
            using var again = SlideOutput.ToBitmaps(OdfDrawReader.Read(odp, cancellationToken: Token), 72, [0], Token).Single();
            Assert.Equal(kept ? (byte)0xC0 : (byte)128, again.GetPixel(250, 200).Red);
        }
    }

    [Fact]
    public void Pictures_that_are_damaged_or_claim_too_much_are_named_and_left_out()
    {
        var huge = Tiff("#C00000");
        // ImageWidth and ImageLength (tags 256 and 257) of the first directory.
        var little = huge[0] == (byte)'I';
        var at = (int)(little ? BinaryPrimitives.ReadUInt32LittleEndian(huge.AsSpan(4)) : BinaryPrimitives.ReadUInt32BigEndian(huge.AsSpan(4)));
        for (var entry = at + 2; entry < at + 2 + 12 * 2; entry += 12)
        {
            Assert.True(little);
            BinaryPrimitives.WriteUInt16LittleEndian(huge.AsSpan(entry + 2), 4);
            BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(entry + 8), 900_000);
        }
        var clock = Stopwatch.StartNew();
        foreach (var (bytes, extension, name) in new[]
                 {
                     (huge, "tif", "TIFF pictures"), ("II*\0broken picture"u8.ToArray(), "tif", "TIFF pictures"),
                     (JpegXrTestFile.DcOnlyGrey()[..40], "wdp", "JPEG XR pictures"), ("neither of the two"u8.ToArray(), "jxr", "JPEG XR pictures"),
                 })
        {
            var path = Deck(bytes, extension);
            Assert.Equal(name, SlideCapabilities.FirstUnsupported(path, Token));
            SlideOutput.ToPdf(PptxSlideReader.Read(path, cancellationToken: Token), cancellationToken: Token);
        }
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), clock.Elapsed.ToString());
    }

    [Fact]
    public void A_deck_decodes_so_many_pixels_and_leaves_out_the_rest()
    {
        // A few kilobytes that claim as many pixels as a picture may have, five times: the fifth is one too many.
        var bilevel = new MagickImage(MagickColors.Black, 4000, 4000) { Format = MagickFormat.Tiff, ColorType = ColorType.Bilevel };
        bilevel.Settings.Compression = CompressionMethod.Group4;
        var tiff = bilevel.ToByteArray();
        bilevel.Dispose();
        var pictures = new SlidePictures();
        var most = (int)(SlidePictures.MaxDeckPixels / (4000L * 4000));
        Assert.InRange(most, 60, 70);
        Assert.NotNull(pictures.Png(tiff, DocumentLimits.Default.MaxPicturePixels));
        Assert.Null(pictures.Png(tiff, 4000 * 3999));
        // What was decoded counts, by reflection not by waiting for it.
        typeof(SlidePictures).GetField("_pixels", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(pictures, SlidePictures.MaxDeckPixels - 1);
        Assert.Null(pictures.Png(tiff, DocumentLimits.Default.MaxPicturePixels));
    }

    [Fact]
    public void An_odp_with_a_tiff_needs_no_libreoffice()
    {
        var path = new OdpBuilder
        {
            Pages = OdpBuilder.Page("<draw:frame svg:x=\"100pt\" svg:y=\"100pt\" svg:width=\"300pt\" svg:height=\"200pt\"><draw:image xlink:href=\"Pictures/a.tif\" xlink:type=\"simple\"/></draw:frame>"),
            Parts = { ["Pictures/a.tif"] = Tiff("#C00000") },
        }.Save(Path.Combine(_folder, "tiff.odp"));
        Assert.Null(OdfDrawReader.FirstUnsupported(path, Token));
        using var picture = SlideOutput.ToBitmaps(OdfDrawReader.Read(path, cancellationToken: Token), 72, [0], Token).Single();
        Assert.Equal(new SKColor(0xC0, 0, 0), picture.GetPixel(250, 200));

        // The deck's text for a document has it as a PNG.
        var document = SlideDeckText.Build(OdfDrawReader.Read(path, cancellationToken: Token), _folder);
        var image = document.Sections[0].Blocks.OfType<Hwp.Hwpx.HParagraph>().SelectMany(p => p.Inlines).OfType<Hwp.Hwpx.HImage>().Single();
        Assert.Equal(".png", Path.GetExtension(image.Path));
        Assert.True(File.ReadAllBytes(image.Path) is [0x89, 0x50, ..]);
    }
}
