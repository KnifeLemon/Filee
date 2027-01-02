// Deterministic synthetic tests for the four supported 2D symbologies, multiple codes, damage, rotation, inversion,
// payload encodings and cancellation. Real public sample images are verified separately outside the test suite.

using System.Text;
using Filee.Core.Platform;
using Filee.Engines.Magick;
using ImageMagick;
using ZXing;
using ZXing.Common;
using ZXing.Rendering;

namespace Filee.Engines.Tests;

public sealed class CodeReaderTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "filee-code-reader-" + Guid.NewGuid().ToString("N"));

    public CodeReaderTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
    }

    [Theory]
    [InlineData(BarcodeFormat.QR_CODE, "https://example.com/menu", CodeSymbology.Qr)]
    [InlineData(BarcodeFormat.AZTEC, "Hall B · Row 4 · Seat 12", CodeSymbology.Aztec)]
    [InlineData(BarcodeFormat.DATA_MATRIX, "Ticket 42", CodeSymbology.DataMatrix)]
    [InlineData(BarcodeFormat.PDF_417, "PDF417 payload 1234", CodeSymbology.Pdf417)]
    public void Reads_each_supported_symbology(BarcodeFormat format, string text, CodeSymbology symbology)
    {
        var path = Write(format, text, 400, 400);
        var codes = CodeReader.Read(path, TestContext.Current.CancellationToken);
        var code = Assert.Single(codes);
        Assert.Equal(text, code.Text);
        Assert.Equal(symbology, code.Symbology);
        Assert.False(code.IsBinary);
    }

    [Fact]
    public void Reads_several_codes_in_one_picture()
    {
        using var left = new MagickImage(Write(BarcodeFormat.QR_CODE, "https://example.com/tickets", 360, 360));
        using var right = new MagickImage(Write(BarcodeFormat.DATA_MATRIX, "Hall B · Row 4 · Seat 12", 360, 360));
        using var canvas = new MagickImage(MagickColors.White, 800, 420);
        canvas.Composite(left, 20, 30);
        canvas.Composite(right, 420, 30);
        var path = Path.Combine(_folder, "poster.png");
        canvas.Write(path);

        var codes = CodeReader.Read(path, TestContext.Current.CancellationToken);
        Assert.Contains(codes, c => c.Text == "https://example.com/tickets" && c.Symbology == CodeSymbology.Qr);
        Assert.Contains(codes, c => c.Text == "Hall B · Row 4 · Seat 12" && c.Symbology == CodeSymbology.DataMatrix);
    }

    [Fact]
    public void Returns_an_empty_list_when_there_is_no_code()
    {
        using var blank = new MagickImage(MagickColors.White, 400, 400);
        var path = Path.Combine(_folder, "receipt.png");
        blank.Write(path);
        Assert.Empty(CodeReader.Read(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Reads_rotated_and_inverted_codes()
    {
        var text = "https://example.com/rotated";
        using var normal = new MagickImage(Write(BarcodeFormat.QR_CODE, text, 360, 360));
        foreach (var degrees in new uint[] { 90, 180, 270 })
        {
            using var rotated = (MagickImage)normal.Clone();
            rotated.Rotate(degrees);
            var path = Path.Combine(_folder, $"rotate-{degrees}.png");
            rotated.Write(path);
            Assert.Contains(CodeReader.Read(path, TestContext.Current.CancellationToken), c => c.Text == text);
        }
        using var inverted = (MagickImage)normal.Clone();
        inverted.Negate();
        var invertedPath = Path.Combine(_folder, "inverted.png");
        inverted.Write(invertedPath);
        Assert.Contains(CodeReader.Read(invertedPath, TestContext.Current.CancellationToken), c => c.Text == text);
    }

    [Fact]
    public void Reads_low_contrast_and_blurred_codes()
    {
        var text = "https://example.com/faded";
        using var image = new MagickImage(Write(BarcodeFormat.QR_CODE, text, 420, 420));
        // Fade ink toward white (low contrast), then blur slightly.
        image.Evaluate(Channels.RGB, EvaluateOperator.Multiply, 0.65);
        image.Blur(0, 0.7);
        var path = Path.Combine(_folder, "faded.png");
        image.Write(path);
        Assert.Contains(CodeReader.Read(path, TestContext.Current.CancellationToken), c => c.Text == text);
    }

    [Fact]
    public void Reads_small_and_large_and_transparent_pictures()
    {
        var text = "https://example.com/small";
        var small = Write(BarcodeFormat.QR_CODE, text, 160, 160);
        Assert.Contains(CodeReader.Read(small, TestContext.Current.CancellationToken), c => c.Text == text);

        using var big = new MagickImage(MagickColors.White, 3400, 3400);
        using var code = new MagickImage(Write(BarcodeFormat.QR_CODE, text, 900, 900));
        big.Composite(code, 1200, 1200);
        var bigPath = Path.Combine(_folder, "big.png");
        big.Write(bigPath);
        Assert.Contains(CodeReader.Read(bigPath, TestContext.Current.CancellationToken), c => c.Text == text);

        using var alpha = new MagickImage(Write(BarcodeFormat.QR_CODE, text, 360, 360));
        alpha.ColorFuzz = new Percentage(5);
        alpha.Transparent(MagickColors.White);
        Assert.True(alpha.HasAlpha);
        var alphaPath = Path.Combine(_folder, "alpha.png");
        alpha.Write(alphaPath);
        Assert.Contains(CodeReader.Read(alphaPath, TestContext.Current.CancellationToken), c => c.Text == text);
    }

    [Fact]
    public void Reads_jpg_webp_tiff_and_png()
    {
        var text = "https://example.com/formats";
        var png = Write(BarcodeFormat.QR_CODE, text, 360, 360);
        foreach (var extension in new[] { "jpg", "webp", "tiff" })
        {
            using var image = new MagickImage(png);
            var path = Path.Combine(_folder, "picture." + extension);
            image.Write(path);
            Assert.Contains(CodeReader.Read(path, TestContext.Current.CancellationToken), c => c.Text == text);
        }
    }

    [Fact]
    public void Deduplicates_repeated_codes()
    {
        using var left = new MagickImage(Write(BarcodeFormat.QR_CODE, "same", 320, 320));
        using var right = (MagickImage)left.Clone();
        using var canvas = new MagickImage(MagickColors.White, 760, 380);
        canvas.Composite(left, 20, 30);
        canvas.Composite(right, 400, 30);
        var path = Path.Combine(_folder, "duplicate.png");
        canvas.Write(path);
        Assert.Single(CodeReader.Read(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Cancellation_stops_reading()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var path = Write(BarcodeFormat.QR_CODE, "https://example.com/cancel", 360, 360);
        Assert.Throws<OperationCanceledException>(() => CodeReader.Read(path, cts.Token));
    }

    [Fact]
    public void Payload_handles_utf8_latin1_eci_text_and_binary()
    {
        var utf8 = Encoding.UTF8.GetBytes("café 日本語");
        Assert.Equal(("café 日本語", false), CodePayload.Decode("café 日本語", utf8));
        Assert.Equal(("café", false), CodePayload.Decode(null, Encoding.Latin1.GetBytes("café")));
        // Latin-1 ECI decoded by ZXing comes back as proper text even when raw bytes aren't valid UTF-8.
        Assert.Equal(("Grüße", false), CodePayload.Decode("Grüße", [0x47, 0x72, 0xFC, 0x73, 0x65]));
        var binary = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x00, 0xFF };
        var (text, isBinary) = CodePayload.Decode(null, binary);
        Assert.True(isBinary);
        Assert.Equal("89504E4700FF", text);
    }

    private string Write(BarcodeFormat format, string text, int width, int height)
    {
        var writer = new BarcodeWriterPixelData
        {
            Format = format,
            Options = new EncodingOptions { Width = width, Height = height, Margin = 8, PureBarcode = true },
            Renderer = new PixelDataRenderer { Foreground = PixelDataRenderer.Color.Black, Background = PixelDataRenderer.Color.White },
        };
        var pixels = writer.Write(text);
        // PixelDataRenderer writes BGRA32; convert to RGB24 for ImageMagick's raw reader.
        var rgb = new byte[pixels.Width * pixels.Height * 3];
        for (int i = 0, p = 0; i < rgb.Length; i += 3, p += 4)
        {
            rgb[i] = pixels.Pixels[p + 2];
            rgb[i + 1] = pixels.Pixels[p + 1];
            rgb[i + 2] = pixels.Pixels[p];
        }
        var settings = new MagickReadSettings
        {
            Format = MagickFormat.Rgb,
            Width = (uint)pixels.Width,
            Height = (uint)pixels.Height,
        };
        using var image = new MagickImage(rgb, settings);
        var path = Path.Combine(_folder, $"{format}-{Guid.NewGuid():N}.png");
        image.Write(path);
        return path;
    }
}
