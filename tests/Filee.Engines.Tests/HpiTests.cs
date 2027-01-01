// Hemera Photo-Object cutouts (.hpi, #2677): a 32-byte header, an embedded JPEG photograph and a grayscale PNG mask
// that becomes its alpha channel, read only. Every test picture is built in memory byte by byte; the embedded JPEG and
// PNG mask are generated here too, including indexed and direct grayscale masks and damaged files.

using System.Buffers.Binary;
using System.IO.Compression;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Archives;
using Filee.Engines.Magick;
using ImageMagick;

namespace Filee.Engines.Tests;

public class HpiTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly byte[] HpiSignature = [0x89, 0x48, 0x50, 0x49, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static string Errors(ConversionJob job) =>
        string.Join("; ", job.Files.Select(f => $"{f.ErrorKey}: {f.ErrorDetail}"));

    private async Task<string> ConvertAsync(string source, string target)
    {
        var job = await fx.ConvertAsync([source], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, Errors(job));
        return Assert.Single(job.Outputs);
    }

    private static void AssertNear(byte[] rgba, int width, int x, int y, int r, int g, int b, int a, int tolerance = 12)
    {
        var o = (y * width + x) * 4;
        Assert.InRange(rgba[o], Math.Max(0, r - tolerance), Math.Min(255, r + tolerance));
        Assert.InRange(rgba[o + 1], Math.Max(0, g - tolerance), Math.Min(255, g + tolerance));
        Assert.InRange(rgba[o + 2], Math.Max(0, b - tolerance), Math.Min(255, b + tolerance));
        Assert.Equal((byte)a, rgba[o + 3]);
    }

    private static byte[] MakeJpeg(int width, int height, Func<int, int, (byte R, byte G, byte B)> pixelAt)
    {
        var rgb = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (r, g, b) = pixelAt(x, y);
                var o = (y * width + x) * 3;
                rgb[o] = r;
                rgb[o + 1] = g;
                rgb[o + 2] = b;
            }
        }
        using var image = new MagickImage();
        image.ReadPixels(rgb, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.RGB));
        image.Quality = 100;
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    private static void WriteChunk(MemoryStream stream, string type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(number, (uint)data.Length);
        stream.Write(number);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);
        var crc = new Crc32();
        crc.Append(typeBytes);
        crc.Append(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, crc.Value);
        stream.Write(number);
    }

    private static byte[] MakeIndexedMaskPng(int width, int height, byte bitDepth, byte[] indices, byte[] paletteGray)
    {
        var rowBytes = (width * bitDepth + 7) / 8;
        var raw = new byte[height * (rowBytes + 1)];
        var perByte = 8 / bitDepth;
        var mask = (1 << bitDepth) - 1;
        for (var y = 0; y < height; y++)
        {
            var row = y * (rowBytes + 1);
            raw[row] = 0; // no PNG row filter
            for (var x = 0; x < width; x++)
            {
                var shift = (perByte - 1 - (x % perByte)) * bitDepth;
                raw[row + 1 + (x / perByte)] |= (byte)((indices[y * width + x] & mask) << shift);
            }
        }
        var plte = new byte[paletteGray.Length * 3];
        for (var i = 0; i < paletteGray.Length; i++)
        {
            plte[i * 3] = paletteGray[i];
            plte[i * 3 + 1] = paletteGray[i];
            plte[i * 3 + 2] = paletteGray[i];
        }
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(raw);
        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        header[8] = bitDepth;
        header[9] = 3; // indexed colour
        using var png = new MemoryStream();
        png.Write(PngSignature);
        WriteChunk(png, "IHDR", header);
        WriteChunk(png, "PLTE", plte);
        WriteChunk(png, "IDAT", compressed.ToArray());
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static byte[] MakeGrayMaskPng(int width, int height, byte[] gray)
    {
        var raw = new byte[height * (width + 1)];
        for (var y = 0; y < height; y++)
        {
            var row = y * (width + 1);
            raw[row] = 0; // no PNG row filter
            Array.Copy(gray, y * width, raw, row + 1, width);
        }
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(raw);
        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        header[8] = 8;
        header[9] = 0; // grayscale
        using var png = new MemoryStream();
        png.Write(PngSignature);
        WriteChunk(png, "IHDR", header);
        WriteChunk(png, "IDAT", compressed.ToArray());
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static byte[] MakePngWithHeader(uint width, uint height, byte colorType, byte bitDepth = 8)
    {
        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), height);
        header[8] = bitDepth;
        header[9] = colorType;
        using var png = new MemoryStream();
        png.Write(PngSignature);
        WriteChunk(png, "IHDR", header);
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static byte[] BuildHpi(byte[] jpeg, byte[] png, uint version = 100, byte[]? trailing = null)
    {
        var bytes = new byte[32 + jpeg.Length + png.Length + (trailing?.Length ?? 0)];
        HpiSignature.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), version);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), (uint)jpeg.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20), (uint)(32 + jpeg.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), (uint)png.Length);
        bytes[28] = 0x00;
        bytes[29] = 0xD0;
        bytes[30] = 0xD0;
        bytes[31] = 0x00;
        jpeg.CopyTo(bytes, 32);
        png.CopyTo(bytes, 32 + jpeg.Length);
        trailing?.CopyTo(bytes, 32 + jpeg.Length + png.Length);
        return bytes;
    }

    private static (int Width, int Height, byte[] Rgba, bool HasAlpha) Decode(byte[] data) =>
        Hpi.Decode(data, TestContext.Current.CancellationToken);

    private static ConversionRefusedException AssertRefused(byte[] data)
    {
        var ex = Assert.Throws<ConversionRefusedException>(() => Decode(data));
        Assert.Equal("error.unsupported_source", ex.ErrorKey);
        return ex;
    }

    private static byte[] SimpleJpeg(int width = 2, int height = 2) =>
        MakeJpeg(width, height, (x, y) => ((byte)(40 + x * 60), (byte)(80 + y * 70), (byte)(180 - x * 20)));

    [Fact]
    public void Hpi_combines_jpeg_colours_with_mask_palette_values_as_alpha()
    {
        const int width = 4;
        const int height = 2;
        var jpeg = MakeJpeg(width, height, (x, y) => y == 0
            ? ((byte)(x * 20 + 140), (byte)90, (byte)30)
            : ((byte)40, (byte)(150 + x * 10), (byte)210));
        // Indexed mask: palette values are 0, 64 and 255, so index 1 is alpha 64, not 1, and index 2 is 255, not 2.
        byte[] indices = [2, 0, 1, 2, 1, 2, 0, 1];
        var mask = MakeIndexedMaskPng(width, height, 8, indices, [0, 64, 255]);

        var (w, h, rgba, hasAlpha) = Decode(BuildHpi(jpeg, mask));
        Assert.Equal((width, height, true), (w, h, hasAlpha));
        AssertNear(rgba, width, 0, 0, 140, 90, 30, 255);
        AssertNear(rgba, width, 1, 0, 160, 90, 30, 0);
        AssertNear(rgba, width, 2, 0, 180, 90, 30, 64);
        AssertNear(rgba, width, 3, 0, 200, 90, 30, 255);
        AssertNear(rgba, width, 0, 1, 40, 150, 210, 64);
        AssertNear(rgba, width, 1, 1, 40, 160, 210, 255);
        AssertNear(rgba, width, 2, 1, 40, 170, 210, 0);
        AssertNear(rgba, width, 3, 1, 40, 180, 210, 64);
    }

    [Fact]
    public void Four_bit_indexed_mask_uses_its_sixteen_entry_palette()
    {
        const int width = 4;
        var jpeg = SimpleJpeg(width, 1);
        byte[] indices = [0, 1, 2, 15];
        var palette = new byte[16];
        for (var i = 0; i < palette.Length; i++)
            palette[i] = (byte)(i * 17);
        var mask = MakeIndexedMaskPng(width, 1, 4, indices, palette);

        var (w, h, rgba, hasAlpha) = Decode(BuildHpi(jpeg, mask));
        Assert.Equal((width, 1, true), (w, h, hasAlpha));
        Assert.Equal(new byte[] { 0, 17, 34, 255 }, new byte[] { rgba[3], rgba[7], rgba[11], rgba[15] });
    }

    [Fact]
    public void Direct_grayscale_png_mask_sets_alpha_values()
    {
        const int width = 3;
        var jpeg = SimpleJpeg(width, 1);
        var mask = MakeGrayMaskPng(width, 1, [0, 128, 255]);

        var (w, h, rgba, hasAlpha) = Decode(BuildHpi(jpeg, mask));
        Assert.Equal((width, 1, true), (w, h, hasAlpha));
        Assert.Equal(new byte[] { 0, 128, 255 }, new byte[] { rgba[3], rgba[7], rgba[11] });
    }

    [Theory]
    [InlineData(100u)]
    [InlineData(200u)]
    public void Version_100_and_200_files_are_read(uint version)
    {
        var mask = MakeGrayMaskPng(2, 2, [255, 0, 64, 255]);
        var (w, h, rgba, hasAlpha) = Decode(BuildHpi(SimpleJpeg(), mask, version));
        Assert.Equal((2, 2, true), (w, h, hasAlpha));
        Assert.Equal(new byte[] { 255, 0, 64, 255 }, new byte[] { rgba[3], rgba[7], rgba[11], rgba[15] });
    }

    [Fact]
    public async Task An_hpi_converts_to_png_with_alpha_and_to_jpg()
    {
        const int width = 4;
        const int height = 2;
        var jpeg = MakeJpeg(width, height, (x, y) => ((byte)(50 + x * 30), (byte)(100 + y * 40), 200));
        var mask = MakeIndexedMaskPng(width, height, 8, [2, 0, 1, 2, 1, 2, 0, 1], [0, 64, 255]);
        var path = Path.Combine(fx.NewFolder(), "cutout.hpi");
        File.WriteAllBytes(path, BuildHpi(jpeg, mask));

        using (var png = new MagickImage(await ConvertAsync(path, "png")))
        {
            Assert.Equal((width, height), ((int)png.Width, (int)png.Height));
            Assert.True(png.HasAlpha);
            var rgba = png.GetPixels().ToByteArray(PixelMapping.RGBA)!;
            Assert.Equal(new byte[] { 255, 0, 64, 255, 64, 255, 0, 64 },
                new byte[] { rgba[3], rgba[7], rgba[11], rgba[15], rgba[19], rgba[23], rgba[27], rgba[31] });
            AssertNear(rgba, width, 0, 0, 50, 100, 200, 255);
            AssertNear(rgba, width, 3, 1, 140, 140, 200, 64);
        }

        using var jpg = new MagickImage(await ConvertAsync(path, "jpg"));
        Assert.Equal(MagickFormat.Jpeg, jpg.Format);
        Assert.Equal((width, height), ((int)jpg.Width, (int)jpg.Height));
        Assert.False(jpg.HasAlpha);
    }

    [Fact]
    public async Task An_all_white_mask_gives_an_opaque_picture()
    {
        var jpeg = SimpleJpeg(2, 2);
        var mask = MakeIndexedMaskPng(2, 2, 8, [1, 1, 1, 1], [0, 255]);
        var bytes = BuildHpi(jpeg, mask);

        var (w, h, rgba, hasAlpha) = Decode(bytes);
        Assert.Equal((2, 2, false), (w, h, hasAlpha));
        Assert.All(Enumerable.Range(0, 4), i => Assert.Equal(255, rgba[i * 4 + 3]));

        var path = Path.Combine(fx.NewFolder(), "opaque.hpi");
        File.WriteAllBytes(path, bytes);
        using var png = new MagickImage(await ConvertAsync(path, "png"));
        Assert.False(png.HasAlpha);
        Assert.Equal((2u, 2u), (png.Width, png.Height));
    }

    [Fact]
    public void Invalid_headers_versions_offsets_and_trailing_data_are_refused()
    {
        var jpeg = SimpleJpeg();
        var png = MakeGrayMaskPng(2, 2, [255, 255, 255, 255]);
        var valid = BuildHpi(jpeg, png);

        AssertRefused([]);
        AssertRefused("not an hpi picture at all"u8.ToArray());
        AssertRefused(valid[..31]);
        AssertRefused(BuildHpi(jpeg, png, version: 101));
        AssertRefused(BuildHpi(jpeg, png, version: 0));
        AssertRefused(BuildHpi(jpeg, png, version: 300));
        AssertRefused(BuildHpi(jpeg, png, trailing: [0, 0, 1]));
        var zeroPadded = Decode(BuildHpi(jpeg, png, trailing: [0, 0, 0]));
        Assert.Equal((2, 2, false), (zeroPadded.Width, zeroPadded.Height, zeroPadded.HasAlpha));

        // Offset and length fields outside the header, past the end, or overlapping.
        var zeroJpegOffset = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(zeroJpegOffset.AsSpan(12), 0);
        AssertRefused(zeroJpegOffset);
        var zeroJpegLength = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(zeroJpegLength.AsSpan(16), 0);
        AssertRefused(zeroJpegLength);
        var zeroPngOffset = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(zeroPngOffset.AsSpan(20), 0);
        AssertRefused(zeroPngOffset);
        var zeroPngLength = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(zeroPngLength.AsSpan(24), 0);
        AssertRefused(zeroPngLength);
        var jpegPastEnd = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(jpegPastEnd.AsSpan(16), (uint)(jpeg.Length + png.Length + 100));
        AssertRefused(jpegPastEnd);
        var pngPastEnd = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(pngPastEnd.AsSpan(24), (uint)(png.Length + 100));
        AssertRefused(pngPastEnd);
        var overlapping = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(overlapping.AsSpan(20), 32);
        AssertRefused(overlapping);
    }

    [Fact]
    public void Damaged_jpeg_and_png_mask_data_are_refused()
    {
        var jpeg = SimpleJpeg();
        var png = MakeGrayMaskPng(2, 2, [255, 0, 255, 0]);

        AssertRefused(BuildHpi(jpeg[..^2], png)); // no EOI
        AssertRefused(BuildHpi([0x01, 0x02, 0x03, 0x04], png));
        AssertRefused(BuildHpi([0xFF, 0xD8, 0xFF, 0xD9], png)); // no frame header
        var badJpegSegment = (byte[])jpeg.Clone();
        badJpegSegment[5] = 0xFF; // corrupt APP0 length high byte
        badJpegSegment[6] = 0xFF;
        AssertRefused(BuildHpi(badJpegSegment, png));

        AssertRefused(BuildHpi(jpeg, "not a png"u8.ToArray()));
        AssertRefused(BuildHpi(jpeg, png[..20]));
        var badCrc = (byte[])png.Clone();
        badCrc[30] ^= 0x01;
        AssertRefused(BuildHpi(jpeg, badCrc));
        var mismatch = MakeGrayMaskPng(3, 2, new byte[6]);
        AssertRefused(BuildHpi(jpeg, mismatch));
        var indexedWithoutPalette = MakeGrayMaskPng(2, 2, [0, 1, 2, 3]);
        indexedWithoutPalette[25] = 3; // colour type 3, but no PLTE chunk was written
        Recrc(indexedWithoutPalette, 8);
        AssertRefused(BuildHpi(jpeg, indexedWithoutPalette));
        var trueColourMask = MakePngWithHeader(2, 2, colorType: 2);
        AssertRefused(BuildHpi(jpeg, trueColourMask));
        var interlacedBad = MakePngWithHeader(2, 2, colorType: 0);
        AssertRefused(BuildHpi(jpeg, interlacedBad)); // no image data
    }

    private static void Recrc(byte[] png, int chunkStart)
    {
        var length = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(chunkStart));
        var crcStart = chunkStart + 8 + length;
        var crc = new Crc32();
        crc.Append(png.AsSpan(chunkStart + 4, 4 + length));
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(crcStart), crc.Value);
    }

    [Fact]
    public async Task Oversized_masks_and_dimensions_are_refused_before_decoding()
    {
        var jpeg = SimpleJpeg();
        var hugeMask = MakePngWithHeader(20_000, 20_000, colorType: 0);
        var ex = AssertRefused(BuildHpi(jpeg, hugeMask));
        Assert.Contains("too large", ex.Detail);
        var tooWideMask = MakePngWithHeader(65_536, 1, colorType: 0);
        AssertRefused(BuildHpi(jpeg, tooWideMask));
        var zeroMask = MakePngWithHeader(0, 1, colorType: 0);
        AssertRefused(BuildHpi(jpeg, zeroMask));
        Assert.False(Hpi.FitsBudget(20_000, 20_000));
        Assert.True(Hpi.FitsBudget(16_384, 16_384));

        // Through the converter, a damaged file fails cleanly with error.unsupported_source.
        var path = Path.Combine(fx.NewFolder(), "broken.hpi");
        File.WriteAllBytes(path, BuildHpi(jpeg, hugeMask));
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
        Assert.Equal("error.unsupported_source", Assert.Single(job.Files).ErrorKey);
    }
}
