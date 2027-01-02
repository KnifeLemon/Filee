// Reads Hemera Photo-Object cutout pictures (.hpi, #2677), as sold in old clip-art collections and game mod packs:
// a 32-byte header names a JPEG photograph and the PNG grayscale mask that gives its transparency, at offset 32 and
// after the JPEG. The JPEG colours are combined with the mask's stored grayscale palette as the alpha channel; an
// all-white mask gives an opaque picture. Damaged, non-HPI, oversized and truncated files are refused before their
// pixels are decoded.

using System.Buffers.Binary;
using Filee.Core.Conversion;
using Filee.Engines.Archives;
using ImageMagick;

namespace Filee.Engines.Magick;

internal static class Hpi
{
    private static readonly byte[] Signature = [0x89, 0x48, 0x50, 0x49, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private const int HeaderSize = 32;
    private const long MaxFileBytes = 1L << 30;

    /// <summary>The longest side Filee reads from a Hemera picture (JPEG stores 16-bit dimensions).</summary>
    internal const int MaxSide = 65_535;

    /// <summary>
    /// The most pixels Filee reads from one picture (width × height), as for a Paint.NET or BLP picture: 1 GB of RGBA.
    /// Checked before anything is allocated, so a tiny file claiming a huge picture asks for nothing.
    /// </summary>
    internal const long MaxPixels = PaintNet.MaxPixels;

    /// <summary>True when a <paramref name="width"/> × <paramref name="height"/> picture fits <see cref="MaxPixels"/>.</summary>
    internal static bool FitsBudget(int width, int height) => (long)width * height <= MaxPixels;

    /// <summary>Reads the Hemera Photo-Object picture at <paramref name="path"/>.</summary>
    public static MagickImageCollection Read(string path, CancellationToken cancellationToken = default)
    {
        if (new FileInfo(path).Length > MaxFileBytes)
            throw Refuse("The Hemera HPI file is too large to read.");
        var data = File.ReadAllBytes(path);
        var (width, height, rgba, hasAlpha) = Decode(data, cancellationToken);
        var images = new MagickImageCollection();
        var image = new MagickImage();
        try
        {
            image.ReadPixels(rgba, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.RGBA));
            if (!hasAlpha)
                image.Alpha(AlphaAction.Off);
            images.Add(image);
        }
        catch
        {
            image.Dispose();
            images.Dispose();
            throw;
        }
        return images;
    }

    /// <summary>
    /// Decodes a Hemera HPI file into 8-bit RGBA pixels, top row first, and reports whether any pixel is transparent
    /// (<c>HasAlpha</c>).
    /// </summary>
    internal static (int Width, int Height, byte[] Rgba, bool HasAlpha) Decode(
        ReadOnlySpan<byte> data, CancellationToken cancellationToken = default)
    {
        if (data.Length < HeaderSize || !data[..Signature.Length].SequenceEqual(Signature))
            throw Refuse("This is not a Hemera Photo-Object (HPI) picture.");

        var version = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
        if (version is not (100 or 200))
            throw Refuse($"Unsupported Hemera HPI version ({version}).");

        var jpegOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
        var jpegLength = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
        var pngOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[20..]);
        var pngLength = BinaryPrimitives.ReadUInt32LittleEndian(data[24..]);
        if (jpegOffset < HeaderSize || jpegLength < 4)
            throw Refuse("The HPI header's JPEG position or size is invalid.");
        if (pngOffset < HeaderSize || pngLength < 8)
            throw Refuse("The HPI header's PNG mask position or size is invalid.");

        long jpegStart = jpegOffset, jpegEnd = jpegStart + jpegLength;
        long pngStart = pngOffset, pngEnd = pngStart + pngLength;
        if (jpegEnd > data.Length || pngEnd > data.Length)
            throw Refuse("The HPI file is cut off: its JPEG or PNG mask extends past the end of the file.");
        if (jpegStart < pngEnd && pngStart < jpegEnd)
            throw Refuse("The HPI header's JPEG and PNG mask overlap.");
        // Only zero alignment bytes may follow the last component.
        for (long i = Math.Max(jpegEnd, pngEnd); i < data.Length; i++)
        {
            if (data[(int)i] != 0)
                throw Refuse("The HPI file has unexpected data after its last component.");
        }

        var jpeg = data.Slice((int)jpegStart, (int)jpegLength);
        var png = data.Slice((int)pngStart, (int)pngLength);
        var (jpegWidth, jpegHeight) = ValidateJpeg(jpeg);
        var (width, height) = ValidateDimensions((uint)jpegWidth, (uint)jpegHeight);
        var (pngWidth, pngHeight) = ValidatePng(png);
        var (maskWidth, maskHeight) = ValidateDimensions((uint)pngWidth, (uint)pngHeight);
        if (width != maskWidth || height != maskHeight)
            throw Refuse($"The HPI JPEG ({width} × {height}) and PNG mask ({maskWidth} × {maskHeight}) sizes do not match.");

        byte[] rgb;
        using (var color = DecodeJpeg(jpeg))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (decodedWidth, decodedHeight) = ValidateDimensions(color.Width, color.Height);
            if (decodedWidth != width || decodedHeight != height)
                throw Refuse("The HPI JPEG image decoded at a different size than its header claims.");
            rgb = PixelBytes.Read(color, PixelMapping.RGB)
                ?? throw Refuse("The HPI JPEG pixels could not be read.");
        }

        byte[] maskGray;
        using (var mask = DecodePng(png))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mask.Width != (uint)width || mask.Height != (uint)height)
                throw Refuse("The HPI PNG mask decoded at a different size than the JPEG image.");
            // The mask's own grayscale palette gives each pixel's alpha, not its palette index.
            mask.Grayscale();
            maskGray = PixelBytes.Read(mask, PixelMapping.RGB)
                ?? throw Refuse("The HPI PNG mask pixels could not be read.");
        }

        var pixelCount = (long)width * height;
        if (rgb.Length != pixelCount * 3 || maskGray.Length != pixelCount * 3)
            throw Refuse("The HPI image pixels could not be read.");

        var rgba = new byte[pixelCount * 4];
        var hasAlpha = false;
        for (var y = 0; y < height; y++)
        {
            if ((y & 127) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var row = (long)y * width;
            for (var x = 0; x < width; x++)
            {
                var pixel = row + x;
                var src = pixel * 3;
                var dst = pixel * 4;
                rgba[dst] = rgb[src];
                rgba[dst + 1] = rgb[src + 1];
                rgba[dst + 2] = rgb[src + 2];
                var alpha = maskGray[src];
                rgba[dst + 3] = alpha;
                if (alpha != 255)
                    hasAlpha = true;
            }
        }
        return (width, height, rgba, hasAlpha);
    }

    /// <summary>Checks the embedded JPEG's markers and returns the dimensions of its frame header.</summary>
    private static (int Width, int Height) ValidateJpeg(ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8 || jpeg[^2] != 0xFF || jpeg[^1] != 0xD9)
            throw Refuse("The HPI file's JPEG image is not a complete JPEG file.");

        var position = 2;
        var width = 0;
        var height = 0;
        var sawFrame = false;
        while (position < jpeg.Length - 2)
        {
            if (jpeg[position] != 0xFF)
                throw Refuse("The HPI file's JPEG header is damaged.");
            while (position < jpeg.Length && jpeg[position] == 0xFF)
                position++;
            if (position >= jpeg.Length)
                break;
            var marker = jpeg[position++];
            if (marker == 0xD9)
                break;
            if (marker == 0x00)
                throw Refuse("The HPI file's JPEG header is damaged.");
            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD8)
                continue;
            if (position + 2 > jpeg.Length)
                throw Refuse("The HPI file's JPEG header is cut off.");
            var segmentLength = BinaryPrimitives.ReadUInt16BigEndian(jpeg[position..]);
            if (segmentLength < 2 || position + segmentLength > jpeg.Length)
                throw Refuse("The HPI file's JPEG header is cut off.");
            if (IsStartOfFrame(marker))
            {
                if (sawFrame || segmentLength < 8)
                    throw Refuse("The HPI file's JPEG frame header is invalid.");
                var precision = jpeg[position + 2];
                height = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(position + 3)..]);
                width = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(position + 5)..]);
                int components = jpeg[position + 7];
                if (precision is not (8 or 12) || components == 0 || segmentLength < 8 + components * 3)
                    throw Refuse("The HPI file's JPEG frame header is invalid.");
                sawFrame = true;
            }
            position += segmentLength;
            if (marker == 0xDA)
                break;
        }
        if (!sawFrame)
            throw Refuse("The HPI file's JPEG image has no frame header.");
        return (width, height);
    }

    /// <summary>Checks every PNG mask chunk and its checksum, returning the canvas size from its IHDR chunk.</summary>
    private static (int Width, int Height) ValidatePng(ReadOnlySpan<byte> png)
    {
        if (png.Length < 8 || !png[..PngSignature.Length].SequenceEqual(PngSignature))
            throw Refuse("The HPI file's PNG mask is not a PNG file.");

        var position = PngSignature.Length;
        int width = 0, height = 0, colorType = 0;
        var sawHeader = false;
        var sawPalette = false;
        var sawData = false;
        var sawEnd = false;
        while (position < png.Length)
        {
            if (position + 12 > png.Length)
                throw Refuse("The HPI file's PNG mask is cut off.");
            var length = BinaryPrimitives.ReadUInt32BigEndian(png[position..]);
            if (length > (uint)(png.Length - position - 12))
                throw Refuse("The HPI file's PNG mask is cut off: a chunk extends past the end of its data.");
            var type = png.Slice(position + 4, 4);
            var dataStart = position + 8;
            var crcStart = dataStart + (int)length;
            var crc = new Crc32();
            crc.Append(png.Slice(position + 4, 4 + (int)length));
            if (crc.Value != BinaryPrimitives.ReadUInt32BigEndian(png[crcStart..]))
                throw Refuse("The HPI file's PNG mask is damaged (a chunk checksum does not match).");

            if (!sawHeader)
            {
                if (!type.SequenceEqual("IHDR"u8) || length != 13)
                    throw Refuse("The HPI file's PNG mask does not start with an IHDR chunk.");
                var header = png.Slice(dataStart, 13);
                var rawWidth = BinaryPrimitives.ReadUInt32BigEndian(header);
                var rawHeight = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
                var bitDepth = header[8];
                colorType = header[9];
                var compression = header[10];
                var filter = header[11];
                var interlace = header[12];
                if (compression != 0 || filter != 0 || interlace > 1)
                    throw Refuse("The HPI file's PNG mask uses an unsupported PNG method.");
                var validDepth = colorType switch
                {
                    0 => bitDepth is 1 or 2 or 4 or 8 or 16,
                    3 => bitDepth is 1 or 2 or 4 or 8,
                    _ => false,
                };
                if (!validDepth)
                    throw Refuse("The HPI file's PNG mask is not a grayscale or indexed PNG.");
                if (rawWidth == 0 || rawHeight == 0 || rawWidth > MaxSide || rawHeight > MaxSide
                    || !FitsBudget((int)rawWidth, (int)rawHeight))
                {
                    throw Refuse($"The HPI picture is too large to read ({rawWidth} × {rawHeight}).");
                }
                width = (int)rawWidth;
                height = (int)rawHeight;
                sawHeader = true;
            }
            else if (type.SequenceEqual("IHDR"u8))
            {
                throw Refuse("The HPI file's PNG mask has more than one IHDR chunk.");
            }
            else if (type.SequenceEqual("PLTE"u8))
            {
                sawPalette = true;
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                sawData = true;
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                if (length != 0)
                    throw Refuse("The HPI file's PNG mask has an invalid IEND chunk.");
                sawEnd = true;
                position = crcStart + 4;
                break;
            }
            position = crcStart + 4;
        }
        if (!sawHeader || !sawData || !sawEnd)
            throw Refuse("The HPI file's PNG mask is incomplete.");
        if (position != png.Length)
            throw Refuse("The HPI file's PNG mask has unexpected data after its IEND chunk.");
        if (colorType == 3 && !sawPalette)
            throw Refuse("The HPI file's indexed PNG mask has no palette.");
        return (width, height);
    }

    private static bool IsStartOfFrame(byte marker) =>
        marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF;

    private static (int Width, int Height) ValidateDimensions(uint rawWidth, uint rawHeight)
    {
        if (rawWidth == 0 || rawHeight == 0)
            throw Refuse("The HPI picture has no pixels.");
        if (rawWidth > MaxSide || rawHeight > MaxSide || !FitsBudget((int)rawWidth, (int)rawHeight))
            throw Refuse($"The HPI picture is too large to read ({rawWidth} × {rawHeight}).");
        return ((int)rawWidth, (int)rawHeight);
    }

    private static MagickImage DecodeJpeg(ReadOnlySpan<byte> jpeg)
    {
        try
        {
            return new MagickImage(jpeg.ToArray(), new MagickReadSettings { Format = MagickFormat.Jpeg });
        }
        catch (MagickException)
        {
            throw Refuse("The HPI file's JPEG image could not be decoded.");
        }
    }

    private static MagickImage DecodePng(ReadOnlySpan<byte> png)
    {
        try
        {
            return new MagickImage(png.ToArray(), new MagickReadSettings { Format = MagickFormat.Png });
        }
        catch (MagickException)
        {
            throw Refuse("The HPI file's PNG mask could not be decoded.");
        }
    }

    private static ConversionRefusedException Refuse(string reason) =>
        new("error.unsupported_source", reason);
}
