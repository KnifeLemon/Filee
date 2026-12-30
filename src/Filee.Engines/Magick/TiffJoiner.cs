// Joins single-page TIFF files written by ImageMagick into one multi-page TIFF. Each page's pixels are already
// compressed in its file; only the IFD chain and the offsets into the page's data are moved (issue #2682), so a
// conversion never has to hold more than one page in memory. BigTIFF, mixed byte orders and Exif/GPS/SubIFD pointers
// are refused, and the caller falls back to ImageMagick's own collection writer for those rare files.

using System.Buffers.Binary;

namespace Filee.Engines.Magick;

/// <summary>Moves the image file directories of single-page TIFFs into one multi-page TIFF.</summary>
internal static class TiffJoiner
{
    private const ushort StripOffsetsTag = 273;
    private const ushort TileOffsetsTag = 324;
    private const ushort FreeOffsetsTag = 288;
    private const ushort JpegInterchangeFormatTag = 513;
    private const ushort SubIfdsTag = 330;
    private const ushort ExifIfdTag = 34665;
    private const ushort GpsIfdTag = 34853;
    private const ushort InteroperabilityIfdTag = 40965;

    /// <summary>Tags whose values are file offsets (or arrays of them).</summary>
    private static readonly HashSet<ushort> OffsetTags =
        [StripOffsetsTag, TileOffsetsTag, FreeOffsetsTag, JpegInterchangeFormatTag, SubIfdsTag, ExifIfdTag, GpsIfdTag, InteroperabilityIfdTag];

    /// <summary>
    /// Writes <paramref name="pages"/> (single-page classic TIFF files) into one multi-page TIFF at
    /// <paramref name="outputPath"/>.
    /// </summary>
    public static void Join(IReadOnlyList<string> pages, string outputPath, CancellationToken cancellationToken)
    {
        if (pages.Count == 0)
            throw new ArgumentException("No TIFF pages to join.", nameof(pages));
        using var output = new FileStream(outputPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16);
        bool? bigEndian = null;
        long previousNextPointer = -1;
        var first = true;
        Span<byte> number = stackalloc byte[4];
        foreach (var path in pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var data = File.ReadAllBytes(path);
            if (data.Length < 8 || data[0] != data[1] || (data[0] != (byte)'I' && data[0] != (byte)'M'))
                throw new InvalidDataException("The TIFF page is damaged.");
            var big = data[0] == (byte)'M';
            if (ReadU16(data, 2, big) != 42)
                throw new NotSupportedException("Only classic TIFF pages can be joined.");
            if (bigEndian is null)
                bigEndian = big;
            else if (bigEndian != big)
                throw new NotSupportedException("TIFF pages with different byte orders cannot be joined.");

            long pageBase;
            if (first)
            {
                output.Write(data, 0, 8);
                pageBase = 8;
            }
            else
            {
                if ((output.Position & 1) != 0)
                    output.WriteByte(0);
                pageBase = output.Position;
            }
            var delta = pageBase - 8;
            var originalFirst = ReadU32(data, 4, big);
            if (originalFirst < 8)
                throw new InvalidDataException("The TIFF page has no image directory.");
            var lastNext = PatchDirectories(data, originalFirst, delta, big);
            output.Write(data, 8, data.Length - 8);

            var newFirst = ToUInt32(originalFirst + delta);
            if (previousNextPointer >= 0)
            {
                var end = output.Position;
                output.Position = previousNextPointer;
                if (big)
                    BinaryPrimitives.WriteUInt32BigEndian(number, newFirst);
                else
                    BinaryPrimitives.WriteUInt32LittleEndian(number, newFirst);
                output.Write(number);
                output.Position = end;
            }
            previousNextPointer = pageBase + (lastNext - 8);
            first = false;
        }
    }

    /// <summary>Moves every offset of a page's IFD chain by <paramref name="delta"/>; returns the last next-IFD field's offset.</summary>
    private static long PatchDirectories(byte[] data, uint first, long delta, bool bigEndian)
    {
        uint? current = first;
        var seen = new HashSet<uint>();
        while (current is { } offset)
        {
            if (!seen.Add(offset))
                throw new InvalidDataException("The TIFF directory chain loops.");
            if (offset < 8 || (long)offset + 2 > data.Length)
                throw new InvalidDataException("The TIFF directory lies outside the file.");
            var count = ReadU16(data, (int)offset, bigEndian);
            var entriesEnd = offset + 2L + count * 12L;
            if (entriesEnd + 4 > data.Length)
                throw new InvalidDataException("The TIFF directory is cut short.");
            for (var i = 0; i < count; i++)
            {
                var entry = (int)offset + 2 + i * 12;
                var tag = ReadU16(data, entry, bigEndian);
                if (tag is SubIfdsTag or ExifIfdTag or GpsIfdTag or InteroperabilityIfdTag)
                    throw new NotSupportedException($"TIFF tag {tag} cannot be relocated.");
                var type = ReadU16(data, entry + 2, bigEndian);
                var number = ReadU32(data, entry + 4, bigEndian);
                var size = (long)number * TypeSize(type);
                if (size <= 0)
                    continue;
                if (size <= 4)
                {
                    if (OffsetTags.Contains(tag))
                        PatchInlineOffsets(data, entry + 8, type, number, delta, bigEndian);
                    continue;
                }
                var value = ReadU32(data, entry + 8, bigEndian);
                if (value < 8 || value + size > data.Length)
                    throw new InvalidDataException("A TIFF value lies outside the file.");
                WriteU32(data, entry + 8, ToUInt32(value + delta), bigEndian);
                if (OffsetTags.Contains(tag))
                    PatchOffsetArray(data, value, type, number, delta, bigEndian);
            }
            var next = (int)entriesEnd;
            var nextOffset = ReadU32(data, next, bigEndian);
            if (nextOffset == 0)
                return next;
            WriteU32(data, next, ToUInt32(nextOffset + delta), bigEndian);
            current = nextOffset;
        }
        throw new InvalidDataException("The TIFF page has no image directory.");
    }

    private static void PatchInlineOffsets(byte[] data, int valuePosition, ushort type, uint count, long delta, bool bigEndian)
    {
        var elementSize = TypeSize(type);
        for (var i = 0; i < count; i++)
            PatchOffset(data, valuePosition + i * elementSize, type, delta, bigEndian);
    }

    private static void PatchOffsetArray(byte[] data, uint valueOffset, ushort type, uint count, long delta, bool bigEndian)
    {
        var elementSize = TypeSize(type);
        for (var i = 0; i < count; i++)
            PatchOffset(data, (int)(valueOffset + (long)i * elementSize), type, delta, bigEndian);
    }

    private static void PatchOffset(byte[] data, int position, ushort type, long delta, bool bigEndian)
    {
        switch (type)
        {
            case 3: // SHORT
                var shortValue = ReadU16(data, position, bigEndian);
                if (shortValue + delta > ushort.MaxValue)
                    throw new NotSupportedException("A TIFF offset does not fit in a SHORT entry.");
                WriteU16(data, position, (ushort)(shortValue + delta), bigEndian);
                break;
            case 4: // LONG
            case 13: // IFD
                var longValue = ReadU32(data, position, bigEndian);
                WriteU32(data, position, ToUInt32(longValue + delta), bigEndian);
                break;
            default:
                throw new NotSupportedException($"A TIFF offset of type {type} cannot be relocated.");
        }
    }

    private static int TypeSize(ushort type) => type switch
    {
        1 or 2 or 6 or 7 => 1,
        3 or 8 => 2,
        4 or 9 or 11 or 13 => 4,
        5 or 10 or 12 or 16 or 17 or 18 => 8,
        _ => throw new NotSupportedException($"TIFF field type {type} is not supported."),
    };

    private static uint ToUInt32(long value) =>
        value is >= 0 and <= uint.MaxValue ? (uint)value : throw new NotSupportedException("The TIFF file is too large.");

    private static ushort ReadU16(byte[] data, int position, bool bigEndian) =>
        bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position, 2))
            : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position, 2));

    private static uint ReadU32(byte[] data, int position, bool bigEndian) =>
        bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position, 4))
            : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position, 4));

    private static void WriteU16(byte[] data, int position, ushort value, bool bigEndian)
    {
        if (bigEndian)
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(position, 2), value);
        else
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(position, 2), value);
    }

    private static void WriteU32(byte[] data, int position, uint value, bool bigEndian)
    {
        if (bigEndian)
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(position, 4), value);
        else
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(position, 4), value);
    }
}
