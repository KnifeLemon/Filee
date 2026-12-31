// Which pictures of a TIFF are its pages. A TIFF chains its pictures, and some of them only belong to another one:
// smaller copies (the overviews of a map, a scanner's preview) and transparency masks. Tag 254 (NewSubfileType) marks
// them with a bit each. ImageMagick's "tiff:subfiletype" names only some of its values (not 3, a copy in a file of
// several pages, or 5, a mask's copy) and Windows' codec none, so the tag is read here, from TIFF and BigTIFF in both
// byte orders.

using System.Buffers.Binary;
using ImageMagick;

namespace Filee.Engines.Magick;

/// <summary>Tells a TIFF's pages from the smaller copies and masks kept beside them.</summary>
internal static class TiffPages
{
    private const ushort NewSubfileTypeTag = 254;

    /// <summary>Bit 0: a smaller copy of another picture of the file; bit 2: another picture's transparency mask.</summary>
    private const uint CopyOrMask = 0b101;

    /// <summary>
    /// Directory entries read in one file at most, some twenty for each picture. Directories may overlap, so a damaged or
    /// hostile file can claim far more than it has room for.
    /// </summary>
    private const long MaxEntries = 4_000_000;

    /// <summary>
    /// The places of the pages among the <paramref name="pictures"/> a decoder found in <paramref name="path"/>: all of
    /// them when the file isn't a TIFF, marks none or every one, or holds another number of pictures.
    /// </summary>
    public static IReadOnlyList<int> Of(string path, int pictures)
    {
        var all = Enumerable.Range(0, pictures);
        return pictures > 1 && Marks(path) is { } pages && pages.Count == pictures ? [.. all.Where(i => pages[i])] : [.. all];
    }

    /// <summary>Takes the copies and masks out of <paramref name="images"/>, every picture of <paramref name="path"/>.</summary>
    public static void Keep(string path, MagickImageCollection images)
    {
        foreach (var i in Enumerable.Range(0, images.Count).Except(Of(path, images.Count)).Reverse())
        {
            images[i].Dispose();
            images.RemoveAt(i);
        }
    }

    /// <summary>True when <paramref name="path"/> is a TIFF with a copy or a mask beside its pages.</summary>
    public static bool HasCopies(string path) => Marks(path) is not null;

    /// <summary>
    /// Read settings for the first page, for readers that open one picture: some programs put the preview before the
    /// page. <paramref name="settings"/> stay as they are when the first picture is a page. Not for a ping: ImageMagick
    /// reads the header of a later picture only together with those before it.
    /// </summary>
    public static MagickReadSettings First(string path, MagickReadSettings? settings = null)
    {
        settings ??= new MagickReadSettings();
        if (Marks(path)?.IndexOf(true) is > 0 and var first)
            (settings.FrameIndex, settings.FrameCount) = ((uint)first, 1);
        return settings;
    }

    /// <summary>
    /// For each picture of the file whether it is a page, or null when there is nothing to leave out: no copy or mask,
    /// only those, or not a TIFF that can be followed to its end (the decoder says what is wrong with it).
    /// </summary>
    private static List<bool>? Marks(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var pages = Read(file);
            return pages is not null && pages.Contains(true) && pages.Contains(false) ? pages : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static List<bool>? Read(FileStream file)
    {
        Span<byte> number = stackalloc byte[8];
        file.ReadExactly(number[..4]);
        var bigEndian = number[0] == 'M';
        if (!(number[..2].SequenceEqual("II"u8) || number[..2].SequenceEqual("MM"u8)))
            return null;
        var version = UInt16(number[2..], bigEndian);
        if (version is not (42 or 43))
            return null;
        // BigTIFF: 8-byte offsets and counts, 20-byte entries, and 4 more bytes before the first offset.
        var big = version == 43;
        if (big)
            file.ReadExactly(number[..4]);

        var pages = new List<bool>();
        var seen = new HashSet<ulong>();
        var total = 0L;
        while (Next(number) is > 0 and var directory)
        {
            if (directory > (ulong)file.Length || !seen.Add(directory))
                return null;
            file.Position = (long)directory;
            ulong count;
            if (big)
                count = Next(number);
            else
            {
                file.ReadExactly(number[..2]);
                count = UInt16(number, bigEndian);
            }
            if (count > ushort.MaxValue || (total += (long)count + 1) > MaxEntries) // the first as libtiff
                return null;
            var entries = new byte[(int)count * (big ? 20 : 12)];
            file.ReadExactly(entries);
            pages.Add((SubfileType(entries, big, bigEndian) & CopyOrMask) == 0);
        }
        return pages;

        ulong Next(Span<byte> buffer)
        {
            var offset = buffer[..(big ? 8 : 4)];
            file.ReadExactly(offset);
            return (big, bigEndian) switch
            {
                (true, true) => BinaryPrimitives.ReadUInt64BigEndian(offset),
                (true, false) => BinaryPrimitives.ReadUInt64LittleEndian(offset),
                (false, true) => BinaryPrimitives.ReadUInt32BigEndian(offset),
                _ => BinaryPrimitives.ReadUInt32LittleEndian(offset),
            };
        }
    }

    /// <summary>The directory's tag 254; 0, an ordinary picture, when it has none.</summary>
    private static uint SubfileType(ReadOnlySpan<byte> entries, bool big, bool bigEndian)
    {
        for (; !entries.IsEmpty; entries = entries[(big ? 20 : 12)..])
        {
            if (UInt16(entries, bigEndian) != NewSubfileTypeTag)
                continue;
            var value = entries[(big ? 12 : 8)..];
            return UInt16(entries[2..], bigEndian) switch
            {
                3 => UInt16(value, bigEndian), // SHORT, which some programs write
                4 => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(value) : BinaryPrimitives.ReadUInt32LittleEndian(value),
                _ => 0,
            };
        }
        return 0;
    }

    private static ushort UInt16(ReadOnlySpan<byte> bytes, bool bigEndian) =>
        bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes);
}
