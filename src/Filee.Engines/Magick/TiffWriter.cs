// A small baseline TIFF writer (TIFF 6.0) for pictures and rasters deeper or wider than ImageMagick's Q8 build stores:
// 8/16/32-bit unsigned or signed integer and 32/64-bit floating-point samples, any band count, little-endian, in
// strips, uncompressed or with LZW or Deflate (the preset's TIFF compression; integer samples with the horizontal
// predictor), plus optional extra tags (GeoTIFF placement, GDAL_NODATA). Used for FITS → TIFF (FitsRendering),
// SRTM .hgt → TIFF (Hgt) and GeoTIFF band split / stack (GeoTiffBands).

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Filee.Core.Presets;

namespace Filee.Engines.Magick;

/// <summary>How <see cref="TiffWriter"/> stores a sample.</summary>
internal enum TiffSampleKind
{
    UInt8,
    Int8,
    UInt16,
    Int16,
    UInt32,
    Int32,
    Float32,
    Float64,
}

/// <summary>An extra TIFF IFD tag (e.g. GeoTIFF placement or GDAL_NODATA) written alongside the baseline image tags.</summary>
internal readonly record struct TiffTag(ushort Tag, ushort Type, uint Count, byte[] Value)
{
    private const ushort AsciiType = 2, ShortType = 3, DoubleType = 12;

    /// <summary>A NUL-terminated ASCII tag (TIFF type 2); Count includes the trailing NUL byte.</summary>
    public static TiffTag Ascii(ushort tag, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text + '\0');
        return new(tag, AsciiType, (uint)bytes.Length, bytes);
    }

    /// <summary>A little-endian unsigned 16-bit integer array tag (TIFF type 3).</summary>
    public static TiffTag UInt16s(ushort tag, params ushort[] values)
    {
        var bytes = new byte[values.Length * 2];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), values[i]);
        return new(tag, ShortType, (uint)values.Length, bytes);
    }

    /// <summary>A little-endian IEEE 754 double array tag (TIFF type 12).</summary>
    public static TiffTag Doubles(ushort tag, params double[] values)
    {
        var bytes = new byte[values.Length * 8];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(i * 8), values[i]);
        return new(tag, DoubleType, (uint)values.Length, bytes);
    }
}

/// <summary>Writes planes of samples as a TIFF.</summary>
internal static class TiffWriter
{
    /// <summary>Uncompressed bytes per strip, about: small enough to compress strip by strip, large enough to be quick.</summary>
    private const int StripBytes = 256 * 1024;

    private const ushort Short = 3, Long = 4, Rational = 5;

    private delegate void RowFiller(Span<byte> row, int start, int width, bool predictor);

    private const ushort FirstBaselineTag = 256, LastBaselineTag = 339;

    /// <summary>Bytes per sample for <paramref name="kind"/>.</summary>
    internal static int BytesPerSample(TiffSampleKind kind) => kind switch
    {
        TiffSampleKind.UInt8 or TiffSampleKind.Int8 => 1,
        TiffSampleKind.UInt16 or TiffSampleKind.Int16 => 2,
        TiffSampleKind.UInt32 or TiffSampleKind.Int32 or TiffSampleKind.Float32 => 4,
        TiffSampleKind.Float64 => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported TIFF sample kind."),
    };

    /// <summary>
    /// Writes one (grey) or three (RGB) planes of <paramref name="width"/> × <paramref name="height"/> values. Integer
    /// kinds are rounded and clamped to their range; floating point is written as it is.
    /// </summary>
    public static void Write(string path, IReadOnlyList<float[]> planes, int width, int height, TiffSampleKind kind,
        TiffCompression compression, int dpi, CancellationToken cancellationToken = default,
        IReadOnlyList<TiffTag>? extraTags = null) =>
        WriteCore(path, planes.Count, width, height, kind, compression, dpi, extraTags, photometricMinIsBlack: false,
            (row, start, w, predictor) => FillRow(row, planes, start, w, kind, predictor), cancellationToken);

    /// <summary>
    /// Writes a single-channel signed 16-bit grid (<c>SampleFormat = 2</c>, <c>BitsPerSample = 16</c>) with optional
    /// extra IFD tags (such as GeoTIFF placement and <c>GDAL_NODATA</c>).
    /// </summary>
    public static void Write(string path, short[] samples, int width, int height, TiffCompression compression, int dpi,
        IReadOnlyList<TiffTag>? extraTags = null, CancellationToken cancellationToken = default) =>
        WriteCore(path, samples: 1, width, height, TiffSampleKind.Int16, compression, dpi, extraTags, photometricMinIsBlack: true,
            (row, start, w, predictor) => FillInt16Row(row, samples, start, w, predictor), cancellationToken);

    /// <summary>
    /// Writes one or more little-endian raw sample planes (<paramref name="bandPlanes"/>) of <paramref name="width"/> ×
    /// <paramref name="height"/> samples as chunky strips with <c>PhotometricInterpretation = MinIsBlack</c> (and
    /// <c>ExtraSamples = Unspecified</c> when there are 2 or more bands). Integer kinds use the horizontal predictor
    /// when compressed; floating-point kinds do not.
    /// </summary>
    public static void Write(string path, IReadOnlyList<byte[]> bandPlanes, int width, int height, TiffSampleKind kind,
        TiffCompression compression, int dpi, IReadOnlyList<TiffTag>? extraTags = null,
        CancellationToken cancellationToken = default)
    {
        if (bandPlanes.Count == 0)
            throw new ArgumentException("At least one band plane is required.", nameof(bandPlanes));
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height));

        var bytesPerSample = BytesPerSample(kind);
        var expectedPlaneBytes = (long)width * height * bytesPerSample;
        for (var i = 0; i < bandPlanes.Count; i++)
        {
            if (bandPlanes[i].LongLength != expectedPlaneBytes)
                throw new ArgumentException($"Band plane {i} length ({bandPlanes[i].LongLength}) does not match expected {expectedPlaneBytes} bytes.", nameof(bandPlanes));
        }

        WriteCore(path, bandPlanes.Count, width, height, kind, compression, dpi, extraTags, photometricMinIsBlack: true,
            (row, start, w, predictor) => FillRawRow(row, bandPlanes, start, w, bytesPerSample, predictor), cancellationToken);
    }

    private static void WriteCore(string path, int samples, int width, int height, TiffSampleKind kind,
        TiffCompression compression, int dpi, IReadOnlyList<TiffTag>? extraTags, bool photometricMinIsBlack,
        RowFiller fillRow, CancellationToken cancellationToken)
    {
        if (samples <= 0)
            throw new ArgumentOutOfRangeException(nameof(samples));
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height));

        if (extraTags is { Count: > 0 })
        {
            HashSet<ushort>? seen = null;
            foreach (var tag in extraTags)
            {
                if (tag.Tag is >= FirstBaselineTag and <= LastBaselineTag)
                    throw new ArgumentException($"Extra TIFF tag {tag.Tag} must not override a baseline TIFF tag ({FirstBaselineTag}..{LastBaselineTag}).", nameof(extraTags));
                seen ??= new HashSet<ushort>(extraTags.Count);
                if (!seen.Add(tag.Tag))
                    throw new ArgumentException($"Duplicate extra TIFF tag {tag.Tag}.", nameof(extraTags));
            }
        }

        var bytesPerSample = BytesPerSample(kind);
        var rowBytes = (long)width * samples * bytesPerSample;
        if (rowBytes <= 0 || rowBytes > int.MaxValue)
            throw new InvalidOperationException("The picture row is too large for a TIFF strip.");
        var rowsPerStrip = (int)Math.Clamp(StripBytes / rowBytes, 1, height);
        var stripBufferBytes = (long)rowsPerStrip * rowBytes;
        if (stripBufferBytes > int.MaxValue)
            throw new InvalidOperationException("The picture strip is too large for a TIFF file.");
        var strips = (height + rowsPerStrip - 1) / rowsPerStrip;
        // The horizontal predictor (differences along a row) helps integer samples compress; it is not for floats.
        var predictor = compression != TiffCompression.None && kind is not (TiffSampleKind.Float32 or TiffSampleKind.Float64);
        var offsets = new uint[strips];
        var counts = new uint[strips];

        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        file.Write("II*\0"u8);
        file.Write(new byte[4]); // the IFD's offset, written at the end
        var strip = new byte[(int)stripBufferBytes];
        var lzw = compression == TiffCompression.Lzw ? new LzwEncoder() : null;
        var rowBytesInt = (int)rowBytes;
        for (var s = 0; s < strips; s++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var firstRow = s * rowsPerStrip;
            var rows = Math.Min(rowsPerStrip, height - firstRow);
            var data = strip.AsSpan(0, rows * rowBytesInt);
            for (var r = 0; r < rows; r++)
                fillRow(data.Slice(r * rowBytesInt, rowBytesInt), (firstRow + r) * width, width, predictor);

            byte[] encoded = compression switch
            {
                TiffCompression.Lzw => lzw!.Encode(data),
                TiffCompression.Zip => Deflate(data),
                _ => data.ToArray(),
            };
            offsets[s] = Offset(file.Position);
            counts[s] = (uint)encoded.Length;
            file.Write(encoded);
            if ((file.Position & 1) != 0)
                file.WriteByte(0);
        }

        var bits = (ushort)(bytesPerSample * 8);
        var format = (ushort)(kind switch
        {
            TiffSampleKind.Float32 or TiffSampleKind.Float64 => 3,
            TiffSampleKind.Int8 or TiffSampleKind.Int16 or TiffSampleKind.Int32 => 2,
            _ => 1,
        });
        var photometric = (ushort)(!photometricMinIsBlack && samples == 3 ? 2 : 1); // RGB for 3-plane pictures, MinIsBlack for rasters
        var entries = new List<TiffTag>
        {
            new(256, Long, 1, UInt32s((uint)width)),
            new(257, Long, 1, UInt32s((uint)height)),
            new(258, Short, (uint)samples, UInt16s([.. Enumerable.Repeat(bits, samples)])),
            new(259, Short, 1, UInt16s(compression switch { TiffCompression.Lzw => 5, TiffCompression.Zip => 8, _ => 1 })),
            new(262, Short, 1, UInt16s(photometric)),
            new(273, Long, (uint)strips, UInt32s(offsets)),
            new(277, Short, 1, UInt16s((ushort)samples)),
            new(278, Long, 1, UInt32s((uint)rowsPerStrip)),
            new(279, Long, (uint)strips, UInt32s(counts)),
            new(282, Rational, 1, UInt32s((uint)Math.Max(1, dpi), 1)),
            new(283, Rational, 1, UInt32s((uint)Math.Max(1, dpi), 1)),
            new(284, Short, 1, UInt16s(1)), // samples of a pixel side by side
            new(296, Short, 1, UInt16s(2)), // inches
        };
        if (predictor)
            entries.Add(new(317, Short, 1, UInt16s(2)));
        if (photometric == 1 && samples > 1)
            entries.Add(new(338, Short, (uint)(samples - 1), UInt16s(new ushort[samples - 1]))); // ExtraSamples = Unspecified (0)
        entries.Add(new(339, Short, (uint)samples, UInt16s([.. Enumerable.Repeat(format, samples)])));
        if (extraTags is { Count: > 0 })
        {
            entries.AddRange(extraTags);
            entries.Sort((a, b) => a.Tag.CompareTo(b.Tag));
        }

        // The IFD, then the values that don't fit into its entries' four bytes.
        var ifd = file.Position;
        var extra = ifd + 2 + entries.Count * 12 + 4;
        var directory = new MemoryStream();
        var values = new MemoryStream();
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(number, (ushort)entries.Count);
        directory.Write(number[..2]);
        foreach (var (tag, type, count, value) in entries)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(number, tag);
            directory.Write(number[..2]);
            BinaryPrimitives.WriteUInt16LittleEndian(number, type);
            directory.Write(number[..2]);
            BinaryPrimitives.WriteUInt32LittleEndian(number, count);
            directory.Write(number);
            if (value.Length <= 4)
            {
                directory.Write(value);
                directory.Write(new byte[4 - value.Length]);
                continue;
            }
            BinaryPrimitives.WriteUInt32LittleEndian(number, Offset(extra + values.Length));
            directory.Write(number);
            values.Write(value);
            if ((values.Length & 1) != 0)
                values.WriteByte(0);
        }
        directory.Write(new byte[4]); // no next IFD
        directory.WriteTo(file);
        values.WriteTo(file);
        Offset(file.Position);
        file.Position = 4;
        BinaryPrimitives.WriteUInt32LittleEndian(number, Offset(ifd));
        file.Write(number);
    }

    /// <summary>One row of signed 16-bit samples, little-endian; with the predictor, modular 16-bit differences.</summary>
    private static void FillInt16Row(Span<byte> row, short[] samples, int start, int width, bool predictor)
    {
        ushort previous = 0;
        for (var x = 0; x < width; x++)
        {
            var value = unchecked((ushort)samples[start + x]);
            var stored = value;
            if (predictor)
            {
                stored = unchecked((ushort)(value - previous));
                previous = value;
            }
            BinaryPrimitives.WriteUInt16LittleEndian(row[(x * 2)..], stored);
        }
    }

    /// <summary>One row of raw little-endian band planes, interleaved pixel by pixel; with the predictor, modular word differences.</summary>
    private static void FillRawRow(Span<byte> row, IReadOnlyList<byte[]> bandPlanes, int start, int width,
        int bytesPerSample, bool predictor)
    {
        var samples = bandPlanes.Count;
        var rowSrcOffset = start * bytesPerSample;
        if (samples == 1)
        {
            bandPlanes[0].AsSpan(rowSrcOffset, width * bytesPerSample).CopyTo(row);
        }
        else
        {
            var pixelStride = samples * bytesPerSample;
            for (var x = 0; x < width; x++)
            {
                var srcPos = rowSrcOffset + x * bytesPerSample;
                var dstPixel = x * pixelStride;
                for (var c = 0; c < samples; c++)
                {
                    var dst = dstPixel + c * bytesPerSample;
                    var plane = bandPlanes[c];
                    switch (bytesPerSample)
                    {
                        case 1:
                            row[dst] = plane[srcPos];
                            break;
                        case 2:
                            row[dst] = plane[srcPos];
                            row[dst + 1] = plane[srcPos + 1];
                            break;
                        case 4:
                            plane.AsSpan(srcPos, 4).CopyTo(row.Slice(dst, 4));
                            break;
                        default:
                            plane.AsSpan(srcPos, bytesPerSample).CopyTo(row.Slice(dst, bytesPerSample));
                            break;
                    }
                }
            }
        }
        if (predictor)
            ApplyHorizontalPredictor(row, samples, bytesPerSample);
    }

    /// <summary>One row of samples, pixel by pixel, little-endian; with the predictor, each sample minus the one before.</summary>
    private static void FillRow(Span<byte> row, IReadOnlyList<float[]> planes, int start, int width, TiffSampleKind kind, bool predictor)
    {
        var samples = planes.Count;
        switch (kind)
        {
            case TiffSampleKind.UInt8:
                for (var x = 0; x < width; x++)
                {
                    for (var c = 0; c < samples; c++)
                        row[x * samples + c] = (byte)Math.Clamp(Math.Round(Finite(planes[c][start + x])), 0, 255);
                }
                break;
            case TiffSampleKind.Int8:
                for (var x = 0; x < width; x++)
                {
                    for (var c = 0; c < samples; c++)
                        row[x * samples + c] = unchecked((byte)(sbyte)Math.Clamp(Math.Round(Finite(planes[c][start + x])), sbyte.MinValue, sbyte.MaxValue));
                }
                break;
            case TiffSampleKind.UInt16:
                for (var x = 0; x < width; x++)
                {
                    for (var c = 0; c < samples; c++)
                    {
                        var value = (ushort)Math.Clamp(Math.Round(Finite(planes[c][start + x])), 0, 65535);
                        BinaryPrimitives.WriteUInt16LittleEndian(row[((x * samples + c) * 2)..], value);
                    }
                }
                break;
            case TiffSampleKind.Int16:
                for (var x = 0; x < width; x++)
                {
                    for (var c = 0; c < samples; c++)
                    {
                        var value = (short)Math.Clamp(Math.Round(Finite(planes[c][start + x])), short.MinValue, short.MaxValue);
                        BinaryPrimitives.WriteInt16LittleEndian(row[((x * samples + c) * 2)..], value);
                    }
                }
                break;
            case TiffSampleKind.UInt32:
                for (var x = 0; x < width; x++)
                {
                    for (var c = 0; c < samples; c++)
                    {
                        var value = (uint)Math.Clamp(Math.Round(Finite(planes[c][start + x])), 0, uint.MaxValue);
                        BinaryPrimitives.WriteUInt32LittleEndian(row[((x * samples + c) * 4)..], value);
                    }
                }
                break;
            case TiffSampleKind.Int32:
                for (var x = 0; x < width; x++)
                {
                    for (var c = 0; c < samples; c++)
                    {
                        var value = (int)Math.Clamp(Math.Round(Finite(planes[c][start + x])), int.MinValue, int.MaxValue);
                        BinaryPrimitives.WriteInt32LittleEndian(row[((x * samples + c) * 4)..], value);
                    }
                }
                break;
            case TiffSampleKind.Float64:
                for (var x = 0; x < width; x++)
                {
                    for (var c = 0; c < samples; c++)
                        BinaryPrimitives.WriteDoubleLittleEndian(row[((x * samples + c) * 8)..], planes[c][start + x]);
                }
                break;
            default:
                for (var x = 0; x < width; x++)
                {
                    for (var c = 0; c < samples; c++)
                        BinaryPrimitives.WriteSingleLittleEndian(row[((x * samples + c) * 4)..], planes[c][start + x]);
                }
                break;
        }
        if (predictor)
            ApplyHorizontalPredictor(row, samples, BytesPerSample(kind));
    }

    /// <summary>In-place TIFF horizontal differencing (predictor 2) per sample word, backwards so no extra buffer is needed.</summary>
    private static void ApplyHorizontalPredictor(Span<byte> row, int samples, int bytesPerSample)
    {
        switch (bytesPerSample)
        {
            case 1:
                for (var i = row.Length - 1; i >= samples; i--)
                    row[i] = unchecked((byte)(row[i] - row[i - samples]));
                break;
            case 2:
                var stride2 = samples * 2;
                for (var i = row.Length - 2; i >= stride2; i -= 2)
                {
                    var cur = BinaryPrimitives.ReadUInt16LittleEndian(row.Slice(i, 2));
                    var prev = BinaryPrimitives.ReadUInt16LittleEndian(row.Slice(i - stride2, 2));
                    BinaryPrimitives.WriteUInt16LittleEndian(row.Slice(i, 2), unchecked((ushort)(cur - prev)));
                }
                break;
            case 4:
                var stride4 = samples * 4;
                for (var i = row.Length - 4; i >= stride4; i -= 4)
                {
                    var cur = BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(i, 4));
                    var prev = BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(i - stride4, 4));
                    BinaryPrimitives.WriteUInt32LittleEndian(row.Slice(i, 4), unchecked(cur - prev));
                }
                break;
            case 8:
                var stride8 = samples * 8;
                for (var i = row.Length - 8; i >= stride8; i -= 8)
                {
                    var cur = BinaryPrimitives.ReadUInt64LittleEndian(row.Slice(i, 8));
                    var prev = BinaryPrimitives.ReadUInt64LittleEndian(row.Slice(i - stride8, 8));
                    BinaryPrimitives.WriteUInt64LittleEndian(row.Slice(i, 8), unchecked(cur - prev));
                }
                break;
        }
    }

    private static double Finite(float value) => float.IsFinite(value) ? value : 0;

    private static byte[] Deflate(ReadOnlySpan<byte> data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(data);
        return output.ToArray();
    }

    /// <summary>A classic TIFF addresses at most 4 GB.</summary>
    private static uint Offset(long position) =>
        position <= uint.MaxValue ? (uint)position : throw new InvalidOperationException("The picture is too large for a TIFF file (over 4 GB).");

    private static byte[] UInt16s(params ushort[] values)
    {
        var bytes = new byte[values.Length * 2];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), values[i]);
        return bytes;
    }

    private static byte[] UInt32s(params uint[] values)
    {
        var bytes = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), values[i]);
        return bytes;
    }

    /// <summary>
    /// TIFF's LZW (TIFF 6.0 section 13): codes of 9 to 12 bits, most significant bit first, starting with a clear code,
    /// one bit wider as soon as the next code would not fit ("early change"), a clear code when the table is full.
    /// </summary>
    private sealed class LzwEncoder
    {
        private const int Clear = 256, End = 257, First = 258, Full = 4094;

        // The table: (prefix code << 8 | next byte) → code, valid where its stamp is the current generation.
        private readonly short[] _codes = new short[1 << 20];
        private readonly int[] _stamps = new int[1 << 20];
        private int _generation;

        public byte[] Encode(ReadOnlySpan<byte> data)
        {
            var output = new MemoryStream(data.Length / 2 + 16);
            ulong buffer = 0;
            var buffered = 0;
            void Put(int code, int width)
            {
                buffer = (buffer << width) | (uint)code;
                buffered += width;
                while (buffered >= 8)
                {
                    buffered -= 8;
                    output.WriteByte((byte)(buffer >> buffered));
                }
            }

            var width = 9;
            var next = First;
            _generation++;
            Put(Clear, width);
            if (data.Length > 0)
            {
                int prefix = data[0];
                for (var i = 1; i < data.Length; i++)
                {
                    var key = (prefix << 8) | data[i];
                    if (_stamps[key] == _generation)
                    {
                        prefix = _codes[key];
                        continue;
                    }
                    Put(prefix, width);
                    _stamps[key] = _generation;
                    _codes[key] = (short)next++;
                    prefix = data[i];
                    if (next == Full)
                    {
                        Put(Clear, width);
                        _generation++;
                        next = First;
                        width = 9;
                    }
                    else if (next > (1 << width) - 1)
                    {
                        width++;
                    }
                }
                Put(prefix, width);
                // The reader adds a table entry for the last code too, and may widen before the end code.
                next++;
                if (next == Full)
                {
                    Put(Clear, width);
                    width = 9;
                }
                else if (next > (1 << width) - 1)
                {
                    width++;
                }
            }
            Put(End, width);
            if (buffered > 0)
                output.WriteByte((byte)(buffer << (8 - buffered)));
            return output.ToArray();
        }
    }
}
