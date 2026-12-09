// CALS Type 1 raster drawings (MIL-PRF-28002, #2175): a 2048-byte ASCII header of sixteen 128-byte "keyword: value"
// records followed by raw CCITT T.6 (Group 4) black-and-white image data (MSB-first, WhiteIsZero).
// Filee never decodes Group 4 itself:
// - CALS → TIFF wraps the Group 4 bytes directly in a minimal one-strip Group 4 TIFF (Compression 4, Photometric 0,
//   X/YResolution from rdensty, Orientation from rorient).
// - CALS → PNG / JPG / … wraps the Group 4 bytes in memory as that same TIFF and hands it to ImageMagick, which
//   applies AutoOrient and every preset option.
// - CALS → PDF embeds the raw Group 4 bytes straight into a PDF Image XObject with /CCITTFaxDecode (Pdf/CalsPictures).

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using ImageMagick;

namespace Filee.Engines.Magick;

/// <summary>Parsed metadata from a 2048-byte MIL-PRF-28002 CALS Type 1 header.</summary>
/// <param name="Width">Pels per scan line (<c>rpelcnt</c> first value).</param>
/// <param name="Height">Number of scan lines (<c>rpelcnt</c> second value).</param>
/// <param name="Dpi">Scanning resolution in dots per inch (<c>rdensty</c>, default 200).</param>
/// <param name="RotationDegrees">Clockwise display rotation in degrees (0, 90, 180 or 270) from <c>rorient</c>.</param>
/// <param name="TiffOrientation">Corresponding TIFF Orientation tag 274 value (1, 6, 3 or 8).</param>
internal sealed record CalsHeader(int Width, int Height, int Dpi, int RotationDegrees, ushort TiffOrientation);

/// <summary>A CALS Type 1 file: its parsed header and the raw CCITT Group 4 payload bytes.</summary>
internal sealed record CalsImage(CalsHeader Header, byte[] Data);

/// <summary>Reads MIL-PRF-28002 CALS Type 1 raster files and wraps their CCITT Group 4 stream into a TIFF.</summary>
internal static class Cals
{
    /// <summary>Fixed size of the CALS ASCII header block (16 × 128-byte records).</summary>
    public const int HeaderBytes = 2048;

    /// <summary>Number of fixed-width header records.</summary>
    public const int RecordCount = 16;

    /// <summary>Byte width of each header record.</summary>
    public const int RecordBytes = 128;

    /// <summary>Default scanning resolution (DPI) when <c>rdensty</c> is absent or invalid.</summary>
    public const int DefaultDpi = 200;

    /// <summary>Largest accepted scanning resolution (DPI).</summary>
    public const int MaxDpi = 100_000;

    /// <summary>Largest accepted image side in pixels.</summary>
    public const int MaxSide = 100_000;

    /// <summary>Largest accepted total pixel count, matching Filee's other own-code raster readers.</summary>
    public const long MaxPixels = PaintNet.MaxPixels;

    /// <summary>Largest accepted raw CCITT Group 4 payload size (256 MiB).</summary>
    public const long MaxPayloadBytes = 256L * 1024 * 1024;

    private const ushort ShortType = 3, LongType = 4, RationalType = 5;
    private const int IfdEntryCount = 14;
    private const int TiffHeaderBytes = 8;

    /// <summary>
    /// True when the preset leaves the drawing's pixels untouched, so CALS → TIFF and CALS → PDF can pass the raw
    /// CCITT Group 4 stream through without decoding it.
    /// </summary>
    public static bool KeptAsItIs(ImageOptions options) =>
        !options.EditsPicture && !options.ReworksPixels && options.MaxSizeMb <= 0 && options.MinSizeMb <= 0;

    /// <summary>
    /// True when <paramref name="bytes"/> begins with a valid 2048-byte CALS Type 1 header containing
    /// <c>rtype: 1</c> and a bounded <c>rpelcnt</c>.
    /// </summary>
    public static bool IsCalsHeader(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < HeaderBytes)
            return false;
        try
        {
            ParseHeader(bytes);
            return true;
        }
        catch (ConversionRefusedException)
        {
            return false;
        }
    }

    /// <summary>Parses and validates the 2048-byte MIL-PRF-28002 ASCII header.</summary>
    /// <exception cref="ConversionRefusedException">
    /// The header is not a CALS raster header, declares an unsupported raster type (Type 2/3), or has invalid or
    /// out-of-bounds dimensions.
    /// </exception>
    public static CalsHeader ParseHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < HeaderBytes)
            throw new ConversionRefusedException("error.cal_not_cals");

        string? rtypeValue = null;
        string? rpelcntValue = null;
        string? rdenstyValue = null;
        string? rorientValue = null;

        for (var i = 0; i < RecordCount; i++)
        {
            var record = header.Slice(i * RecordBytes, RecordBytes);
            var effectiveLength = ValidateAndTrimRecord(record);
            if (effectiveLength == 0)
                continue;

            var text = Encoding.ASCII.GetString(record[..effectiveLength]).Trim();
            if (text.Length == 0)
                continue;

            var colon = text.IndexOf(':');
            if (colon <= 0)
                continue;

            var keyword = text.AsSpan(0, colon).Trim();
            var value = text.AsSpan(colon + 1).Trim();

            if (keyword.Equals("rtype", StringComparison.OrdinalIgnoreCase))
                rtypeValue = value.ToString();
            else if (keyword.Equals("rpelcnt", StringComparison.OrdinalIgnoreCase))
                rpelcntValue = value.ToString();
            else if (keyword.Equals("rdensty", StringComparison.OrdinalIgnoreCase))
                rdenstyValue = value.ToString();
            else if (keyword.Equals("rorient", StringComparison.OrdinalIgnoreCase))
                rorientValue = value.ToString();
        }

        if (rtypeValue is null || !int.TryParse(rtypeValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rtype))
            throw new ConversionRefusedException("error.cal_not_cals", "rtype");

        if (rtype != 1)
            throw new ConversionRefusedException("error.cal_unsupported_type", rtype.ToString(CultureInfo.InvariantCulture));

        if (rpelcntValue is null)
            throw new ConversionRefusedException("error.cal_not_cals", "rpelcnt");

        var (width, height) = ParsePelCount(rpelcntValue);
        var dpi = ParseDensity(rdenstyValue);
        var (rotationDegrees, tiffOrientation) = ParseOrientation(rorientValue);

        return new CalsHeader(width, height, dpi, rotationDegrees, tiffOrientation);
    }

    /// <summary>Reads and validates a CALS Type 1 file from disk, enforcing header and payload size limits.</summary>
    public static CalsImage Read(string path, CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var length = stream.Length;
        if (length < HeaderBytes)
            throw new ConversionRefusedException("error.cal_not_cals");

        var headerBytes = new byte[HeaderBytes];
        try
        {
            stream.ReadExactly(headerBytes);
        }
        catch (EndOfStreamException)
        {
            throw new ConversionRefusedException("error.cal_not_cals");
        }

        var header = ParseHeader(headerBytes);

        var payloadLength = length - HeaderBytes;
        if (payloadLength <= 0)
            throw new ConversionRefusedException("error.cal_truncated");
        if (payloadLength > MaxPayloadBytes)
            throw new ConversionRefusedException("error.cal_too_large",
                string.Create(CultureInfo.InvariantCulture, $"{payloadLength / (1024 * 1024)} MB"));

        var data = new byte[(int)payloadLength];
        var offset = 0;
        while (offset < data.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = stream.Read(data, offset, Math.Min(65_536, data.Length - offset));
            if (read == 0)
                throw new ConversionRefusedException("error.cal_truncated");
            offset += read;
        }

        return new CalsImage(header, data);
    }

    /// <summary>
    /// Wraps <paramref name="image"/> in a minimal little-endian one-strip CCITT Group 4 TIFF (Compression 4,
    /// PhotometricInterpretation 0 / WhiteIsZero, FillOrder 1, RowsPerStrip = height, Orientation from
    /// <c>rorient</c>, X/YResolution from <paramref name="dpi"/>) and writes it sequentially to
    /// <paramref name="output"/>.
    /// </summary>
    public static void WriteTiffStream(Stream output, CalsImage image, int dpi)
    {
        var width = (uint)image.Header.Width;
        var height = (uint)image.Header.Height;
        var effectiveDpi = (uint)Math.Clamp(dpi, 1, MaxDpi);
        var data = image.Data;
        var padByte = (data.Length & 1) != 0 ? 1 : 0;
        var ifdOffset = (uint)(TiffHeaderBytes + data.Length + padByte);
        var valuesOffset = ifdOffset + 2u + IfdEntryCount * 12u + 4u;

        // 8-byte TIFF header: little-endian "II", magic 42, offset to the single IFD.
        Span<byte> header = stackalloc byte[TiffHeaderBytes];
        header[0] = (byte)'I';
        header[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(header[2..], 42);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], ifdOffset);
        output.Write(header);

        // Single strip containing the raw CCITT Group 4 bitstream at offset 8.
        output.Write(data);
        if (padByte != 0)
            output.WriteByte(0);

        // IFD entries in strictly ascending tag order (TIFF 6.0 requirement) followed by the two RATIONAL values.
        Span<byte> trailer = stackalloc byte[2 + IfdEntryCount * 12 + 4 + 16];
        var pos = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(trailer[pos..], IfdEntryCount);
        pos += 2;

        WriteLongEntry(trailer, ref pos, 256, width);                        // ImageWidth
        WriteLongEntry(trailer, ref pos, 257, height);                       // ImageLength
        WriteShortEntry(trailer, ref pos, 258, 1);                           // BitsPerSample
        WriteShortEntry(trailer, ref pos, 259, 4);                           // Compression = CCITT Group 4 (T.6)
        WriteShortEntry(trailer, ref pos, 262, 0);                           // PhotometricInterpretation = WhiteIsZero
        WriteShortEntry(trailer, ref pos, 266, 1);                           // FillOrder = MSB-first
        WriteLongEntry(trailer, ref pos, 273, TiffHeaderBytes);              // StripOffsets
        WriteShortEntry(trailer, ref pos, 274, image.Header.TiffOrientation);// Orientation
        WriteShortEntry(trailer, ref pos, 277, 1);                           // SamplesPerPixel
        WriteLongEntry(trailer, ref pos, 278, height);                       // RowsPerStrip
        WriteLongEntry(trailer, ref pos, 279, (uint)data.Length);            // StripByteCounts
        WriteOffsetEntry(trailer, ref pos, 282, RationalType, valuesOffset); // XResolution
        WriteOffsetEntry(trailer, ref pos, 283, RationalType, valuesOffset + 8); // YResolution
        WriteShortEntry(trailer, ref pos, 296, 2);                           // ResolutionUnit = inches

        // Next IFD offset = 0 (single-page TIFF).
        BinaryPrimitives.WriteUInt32LittleEndian(trailer[pos..], 0);
        pos += 4;

        // XResolution and YResolution RATIONAL values (dpi / 1).
        BinaryPrimitives.WriteUInt32LittleEndian(trailer[pos..], effectiveDpi);
        BinaryPrimitives.WriteUInt32LittleEndian(trailer[(pos + 4)..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(trailer[(pos + 8)..], effectiveDpi);
        BinaryPrimitives.WriteUInt32LittleEndian(trailer[(pos + 12)..], 1);

        output.Write(trailer);
    }

    /// <summary>
    /// Converts a CALS Type 1 file directly to a Group 4 TIFF without decoding the G4 stream. Writes to a temporary
    /// file beside the target and moves it into place so a failure never harms an existing file.
    /// </summary>
    public static IReadOnlyList<string> WriteTiff(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var image = Read(step.InputPath, cancellationToken);
        progress?.Report(0.4);

        var output = step.Output.Allocate("tiff");
        if (output is null)
            return [];

        var dpi = step.Preset.Image.Dpi is > 0 ? step.Preset.Image.Dpi.Value : image.Header.Dpi;
        var directory = Path.GetDirectoryName(Path.GetFullPath(output))!;
        var temp = Path.Combine(directory, $".{Path.GetFileName(output)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                WriteTiffStream(file, image, dpi);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, output, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        progress?.Report(1);
        return [output];
    }

    /// <summary>
    /// Reads a CALS Type 1 file into ImageMagick by wrapping its CCITT Group 4 bytes in a minimal one-strip TIFF in
    /// memory, so PNG, JPG, WEBP and every other picture target (plus resize, rotate and other edits) work through the
    /// standard ImageMagick pipeline.
    /// </summary>
    public static MagickImageCollection ReadToMagick(string path, CancellationToken cancellationToken = default)
    {
        var cals = Read(path, cancellationToken);
        using var tiff = new MemoryStream(cals.Data.Length + 256);
        WriteTiffStream(tiff, cals, cals.Header.Dpi);
        tiff.Position = 0;

        var images = new MagickImageCollection();
        try
        {
            images.Read(tiff, new MagickReadSettings { Format = MagickFormat.Tiff });
            return images;
        }
        catch
        {
            images.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Validates that a 128-byte header record holds printable ASCII (with optional trailing NUL padding or line
    /// endings) and returns the length before any trailing NUL bytes.
    /// </summary>
    private static int ValidateAndTrimRecord(ReadOnlySpan<byte> record)
    {
        var end = record.Length;
        while (end > 0 && record[end - 1] == 0)
            end--;

        for (var i = 0; i < end; i++)
        {
            var b = record[i];
            if (b is >= 0x20 and <= 0x7E or (byte)'\t' or (byte)'\r' or (byte)'\n')
                continue;
            throw new ConversionRefusedException("error.cal_not_cals");
        }

        return end;
    }

    private static (int Width, int Height) ParsePelCount(string value)
    {
        var parts = value.Split(',');
        if (parts.Length != 2)
            throw new ConversionRefusedException("error.cal_not_cals", "rpelcnt");

        var width = ParseDimension(parts[0], value);
        var height = ParseDimension(parts[1], value);

        if (width > MaxSide || height > MaxSide || width > MaxPixels / height)
            throw new ConversionRefusedException("error.cal_too_large",
                string.Create(CultureInfo.InvariantCulture, $"{width}×{height}"));

        return ((int)width, (int)height);
    }

    private static long ParseDimension(string part, string rawValue)
    {
        var trimmed = part.AsSpan().Trim();
        if (trimmed.IsEmpty)
            throw new ConversionRefusedException("error.cal_not_cals", "rpelcnt");

        if (!long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            // Pure ASCII digits that overflow Int64 are an out-of-bounds size rather than a syntax error.
            var allDigits = true;
            foreach (var ch in trimmed)
            {
                if (!char.IsAsciiDigit(ch))
                {
                    allDigits = false;
                    break;
                }
            }
            if (allDigits)
                throw new ConversionRefusedException("error.cal_too_large", rawValue);
            throw new ConversionRefusedException("error.cal_not_cals", "rpelcnt");
        }

        if (parsed <= 0)
            throw new ConversionRefusedException("error.cal_not_cals", rawValue);

        return parsed;
    }

    private static int ParseDensity(string? value)
    {
        if (value is not null
            && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dpi)
            && dpi is >= 1 and <= MaxDpi)
        {
            return dpi;
        }
        return DefaultDpi;
    }

    /// <summary>
    /// Maps <c>rorient</c> (<c>pelPath,lineProgression</c>) to a clockwise display rotation and TIFF Orientation tag.
    /// Accepts both the MIL-PRF-28002 relative line-progression form (<c>000,270</c>, <c>090,270</c>, <c>180,270</c>,
    /// <c>270,270</c>) and the absolute-angle pairs (<c>090,180</c>, <c>180,090</c>, <c>270,000</c>); anything else
    /// is treated as normal (<c>000,270</c>).
    /// </summary>
    private static (int RotationDegrees, ushort TiffOrientation) ParseOrientation(string? value)
    {
        if (value is null)
            return (0, 1);

        var parts = value.Split(',');
        if (parts.Length != 2
            || !int.TryParse(parts[0].AsSpan().Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pelPath)
            || !int.TryParse(parts[1].AsSpan().Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lineProg))
        {
            return (0, 1);
        }

        return (pelPath, lineProg) switch
        {
            (0, 270) => (0, 1),
            (90, 180) or (90, 270) => (90, 6),
            (180, 90) or (180, 270) => (180, 3),
            (270, 0) or (270, 270) => (270, 8),
            _ => (0, 1),
        };
    }

    private static void WriteShortEntry(Span<byte> target, ref int pos, ushort tag, ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(target[pos..], tag);
        BinaryPrimitives.WriteUInt16LittleEndian(target[(pos + 2)..], ShortType);
        BinaryPrimitives.WriteUInt32LittleEndian(target[(pos + 4)..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(target[(pos + 8)..], value);
        BinaryPrimitives.WriteUInt16LittleEndian(target[(pos + 10)..], 0);
        pos += 12;
    }

    private static void WriteLongEntry(Span<byte> target, ref int pos, ushort tag, uint value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(target[pos..], tag);
        BinaryPrimitives.WriteUInt16LittleEndian(target[(pos + 2)..], LongType);
        BinaryPrimitives.WriteUInt32LittleEndian(target[(pos + 4)..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(target[(pos + 8)..], value);
        pos += 12;
    }

    private static void WriteOffsetEntry(Span<byte> target, ref int pos, ushort tag, ushort type, uint offset)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(target[pos..], tag);
        BinaryPrimitives.WriteUInt16LittleEndian(target[(pos + 2)..], type);
        BinaryPrimitives.WriteUInt32LittleEndian(target[(pos + 4)..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(target[(pos + 8)..], offset);
        pos += 12;
    }
}
