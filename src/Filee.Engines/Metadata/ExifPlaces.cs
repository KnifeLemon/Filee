// Takes the place out of an EXIF block (a TIFF header and its directories: Exif 3.0, TIFF 6.0) without moving anything
// in it: the GPS directory's entry leaves its directory, and the GPS directory and its values are overwritten with
// zeros. The block keeps its length and everything else its place, as a camera's maker notes count from places of their
// own, which nobody but the camera's maker knows for sure. XMP, IPTC and Photoshop resources inside the block are
// cleaned too. What a maker note says can't be read here, and is reported (CleanPlan.HoldsUnseen). Bytes no directory
// points at, which no reader shows, stay as they are: they can be a maker note's.
//
// Every offset and count is the file's and checked: a block whose directories don't lie inside it, or whose GPS data
// shares its bytes with something that stays, is refused rather than half cleaned.

using System.Buffers.Binary;

namespace Filee.Engines.Metadata;

internal static class ExifPlaces
{
    private const ushort Orientation = 0x0112, SubDirectories = 0x014A, JpegOffset = 0x0201, JpegLength = 0x0202, Xmp = 0x02BC,
        Iptc = 0x83BB, Photoshop = 0x8649, ExifPointer = 0x8769, GpsPointer = 0x8825, MakerNote = 0x927C,
        InteropPointer = 0xA005, SubjectLocation = 0xA214;

    /// <summary>A map's position (GeoTIFF's fields) and a raw file's block of its maker's own.</summary>
    private static bool IsUnseen(ushort tag) => tag is MakerNote or 0x830E or 0x8482 or 0x85D8 or >= 0x87AF and <= 0x87B1 or 0xC634;

    private const int MaxDirectories = 64;

    private static ReadOnlySpan<byte> Name => "Exif\0\0"u8;

    /// <summary>
    /// One entry of a directory: <paramref name="At"/> is where its 12 bytes are, <paramref name="Value"/> where its
    /// value is.
    /// </summary>
    private readonly record struct Entry(ushort Tag, ushort Type, uint Count, int At, long Value, long Size)
    {
        public bool Inline => Size <= 4;
    }

    /// <summary>Where the TIFF header is: after the "Exif" name some formats keep in front of it, or at the start.</summary>
    public static int TiffStart(ReadOnlySpan<byte> block) => block.StartsWith(Name) ? Name.Length : 0;

    public static bool IsTiff(ReadOnlySpan<byte> block) => block.StartsWith("II*\0"u8) || block.StartsWith("MM\0*"u8);

    /// <summary>The picture's orientation, 1 to 8, or null; null too when the block can't be read.</summary>
    public static int? OrientationOf(byte[] block)
    {
        if (Open(block) is not { } tiff)
            return null;
        return tiff.Number(tiff.Directory(tiff.First), Orientation) is >= 1 and <= 8 and var turned ? (int)turned : null;
    }

    /// <summary>A block that holds the orientation and nothing else.</summary>
    public static byte[] OnlyOrientation(int orientation) =>
    [
        .. "MM\0*"u8, 0, 0, 0, 8, // big-endian, the first directory right after the header
        0, 1, // one entry
        0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0,
        0, 0, 0, 0, // no other directory
    ];

    private static TiffReader? Open(byte[] block)
    {
        var start = TiffStart(block);
        return TiffReader.Open(ByteWindow.Whole(new MemoryStream(block, start, block.Length - start, writable: false)), 42);
    }

    /// <summary>
    /// Takes every place out of <paramref name="block"/>, in it. True when there was one. Refuses a block it can't read.
    /// </summary>
    public static bool Remove(byte[] block, CleanPlan plan, int depth = 0)
    {
        // A block of nothing but zeros is one someone emptied.
        var start = TiffStart(block);
        if (!block.AsSpan(start).ContainsAnyExcept((byte)0))
            return false;
        if (!IsTiff(block.AsSpan(start)))
            throw new MetadataRefusedException("The file's EXIF can't be read.");
        var found = new Cleaner(block, start, plan, depth).Run();
        // Read again, by the reader the rest of Filee uses.
        if (HoldsGps(block))
            throw new MetadataRefusedException("The GPS fields don't come out of the file's EXIF.");
        return found;
    }

    private static bool HoldsGps(byte[] block)
    {
        if (Open(block) is not { } tiff)
            return false;
        var next = tiff.First;
        for (var i = 0; i < MaxDirectories && next != 0; i++)
        {
            var directory = tiff.Directory(next, out next);
            if (directory.ContainsKey(GpsPointer))
                return true;
            if (tiff.Number(directory, ExifPointer) is { } exif)
            {
                var photo = tiff.Directory(exif);
                if (photo.ContainsKey(GpsPointer) || photo.ContainsKey(SubjectLocation))
                    return true;
            }
        }
        return false;
    }

    private sealed class Cleaner(byte[] block, int start, CleanPlan plan, int depth)
    {
        private readonly bool _big = block[start] == 'M';
        private readonly int _length = block.Length - start;

        /// <summary>What stays: the header, the directories, their values, the thumbnail.</summary>
        private readonly List<FileRange> _kept = [new FileRange(0, 8)];

        private readonly List<FileRange> _gone = [];

        /// <summary>The entries that leave each directory, by the directory's place.</summary>
        private readonly Dictionary<long, HashSet<int>> _leaving = [];

        private readonly HashSet<long> _seen = [];
        private readonly HashSet<long> _gps = [];
        private bool _found;

        public bool Run()
        {
            if (_length < 8)
                throw Unreadable();
            var directories = new Queue<(long At, bool Chained, bool Photo)>();
            directories.Enqueue((U32(4), true, false));
            while (directories.TryDequeue(out var directory))
            {
                if (directory.At == 0 || !_seen.Add(directory.At))
                    continue;
                if (_seen.Count > MaxDirectories)
                    throw Unreadable();
                var entries = Entries(directory.At, out var next);
                foreach (var entry in entries)
                    Look(entry, directory.At, directory.Photo, directories);
                KeepThumbnail(entries);
                // Only the first directory has others after it; what stands there in the rest is often left over. One
                // that starts outside the block is no directory.
                if (directory.Chained && next != 0 && next + 2L <= _length)
                    directories.Enqueue((next, true, false));
            }
            foreach (var gps in _gps)
                TakeGps(gps);
            if (_leaving.Count > 0)
                Apply();
            return _found;
        }

        private void Look(Entry entry, long directory, bool photo, Queue<(long, bool, bool)> directories)
        {
            if (entry.Tag == GpsPointer || entry.Tag == SubjectLocation && photo)
            {
                _found = true;
                if (!_leaving.TryGetValue(directory, out var leaving))
                    _leaving[directory] = leaving = [];
                leaving.Add(entry.At);
                if (entry.Tag == GpsPointer)
                {
                    if (Pointers(entry) is not [var gps])
                        throw Unreadable();
                    // Nought: a camera's way to say it has none.
                    if (gps != 0 && _gps.Add(gps) && _gps.Count > MaxDirectories)
                        throw Unreadable();
                }
                else if (!entry.Inline)
                {
                    _gone.Add(Held(entry) ?? throw Unreadable());
                }
                return;
            }
            // A value that isn't there can't say anything.
            if (Held(entry) is not { } value)
            {
                if (entry.Tag is ExifPointer or InteropPointer or SubDirectories or Xmp or Iptc or Photoshop)
                    throw Unreadable();
                return;
            }
            if (!entry.Inline)
                _kept.Add(value);
            switch (entry.Tag)
            {
                case ExifPointer or InteropPointer or SubDirectories:
                    foreach (var pointer in Pointers(entry))
                        directories.Enqueue((pointer, false, entry.Tag == ExifPointer));
                    break;
                case var tag when IsUnseen(tag):
                    plan.HoldsUnseen = true;
                    break;
                case Xmp or Iptc or Photoshop when depth == 0:
                    var inner = block.AsSpan(start + (int)value.Start, (int)value.Length).ToArray();
                    var found = entry.Tag switch
                    {
                        Xmp => XmpPlaces.Remove(inner, plan),
                        Iptc => IptcPlaces.Remove(inner),
                        _ => IptcPlaces.RemoveFromResources(inner, plan, depth + 1),
                    };
                    if (found)
                    {
                        _found = true;
                        inner.CopyTo(block.AsSpan(start + (int)value.Start));
                    }
                    break;
                case Xmp or Iptc or Photoshop:
                    plan.HoldsUnseen = true;
                    break;
            }
        }

        private void KeepThumbnail(List<Entry> entries)
        {
            long? at = null, length = null;
            foreach (var entry in entries.Where(e => e is { Count: 1, Type: 3 or 4 }))
            {
                if (entry.Tag == JpegOffset)
                    at = Pointers(entry)[0];
                else if (entry.Tag == JpegLength)
                    length = Pointers(entry)[0];
            }
            if (at is { } from && length is { } size && from < _length)
                _kept.Add(new FileRange(from, Math.Min(size, _length - from)));
        }

        /// <summary>The GPS directory at <paramref name="at"/> and all its values go.</summary>
        private void TakeGps(long at)
        {
            foreach (var entry in Entries(at, out _, gps: true))
            {
                if (entry.Size == 0 && entry.Count != 0)
                    throw Unreadable(); // a type nobody knows: how much it holds, nobody knows either
                if (!entry.Inline && Held(entry) is { } value)
                    _gone.Add(value);
            }
        }

        private void Apply()
        {
            // A directory that gets shorter must be alone in its place: another over it would be moved with it.
            foreach (var directory in _leaving.Keys)
            {
                var end = directory + 2 + U16(directory) * 12L;
                var table = new FileRange(directory, Math.Min(_length, end + 4) - directory);
                if (_kept.Count(range => range.Overlaps(table)) > 1)
                    throw new MetadataRefusedException("Two of the EXIF's directories share their place.");
            }
            // Sorted and joined, so each range that goes is looked up in them quickly.
            var kept = new List<FileRange>();
            foreach (var range in _kept.OrderBy(r => r.Start))
            {
                if (kept.Count > 0 && range.Start <= kept[^1].End)
                    kept[^1] = kept[^1] with { Length = Math.Max(kept[^1].End, range.End) - kept[^1].Start };
                else
                    kept.Add(range);
            }
            if (_gone.Any(range => Stays(kept, range)))
                throw new MetadataRefusedException("The GPS fields share their place with other fields.");
            // The link to a next directory, which some writers leave out: other data can start there.
            foreach (var gps in _gps)
            {
                var link = new FileRange(gps + 2 + U16(gps) * 12L, 4);
                if (link.End <= _length && !Stays(kept, link))
                    _gone.Add(link);
            }
            foreach (var range in _gone)
                block.AsSpan(start + (int)range.Start, (int)range.Length).Clear();
            foreach (var (directory, leaving) in _leaving)
                Shorten((int)directory, leaving);
        }

        private static bool Stays(List<FileRange> kept, FileRange range)
        {
            int low = 0, high = kept.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (kept[middle].End <= range.Start)
                    low = middle + 1;
                else
                    high = middle;
            }
            return low < kept.Count && kept[low].Overlaps(range);
        }

        /// <summary>
        /// Takes entries out of a directory: those after them, and the link to the next directory, move up.
        /// </summary>
        private void Shorten(int directory, HashSet<int> leaving)
        {
            var count = U16(directory);
            var end = directory + 2 + count * 12;
            var link = Math.Min(4, _length - end);
            using var stays = new MemoryStream();
            for (var at = directory + 2; at < end; at += 12)
            {
                if (!leaving.Contains(at))
                    stays.Write(block, start + at, 12);
            }
            // A link cut short is none.
            if (link == 4)
                stays.Write(block, start + end, link);
            var table = block.AsSpan(start + directory + 2, end - directory - 2 + (link == 4 ? link : 0));
            table.Clear();
            stays.ToArray().CopyTo(table);
            var left = (ushort)(count - leaving.Count);
            if (_big)
                BinaryPrimitives.WriteUInt16BigEndian(block.AsSpan(start + directory), left);
            else
                BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(start + directory), left);
        }

        /// <summary>The directory at <paramref name="at"/>; refuses one that isn't whole.</summary>
        private List<Entry> Entries(long at, out uint next, bool gps = false)
        {
            next = 0;
            if (at < 8 || at + 2 > _length)
                throw Unreadable();
            var count = U16(at);
            var end = at + 2 + count * 12L;
            if (end > _length)
                throw Unreadable();
            var hasLink = end + 4 <= _length;
            if (hasLink)
                next = U32(end);
            if (gps)
                _gone.Add(new FileRange(at, end - at));
            else
                _kept.Add(new FileRange(at, end - at + (hasLink ? 4 : 0)));
            var entries = new List<Entry>(count);
            for (var entry = (int)at + 2; entry < end; entry += 12)
            {
                var type = U16(entry + 2);
                var values = U32(entry + 4);
                var size = TiffReader.SizeOf(type) * (long)values;
                entries.Add(new Entry(U16(entry), type, values, entry, size <= 4 ? entry + 8 : U32(entry + 8), size));
            }
            return entries;
        }

        /// <summary>Where an entry's value is, or null when it isn't in the block or has no size.</summary>
        private FileRange? Held(Entry entry) =>
            entry.Size > 0 && entry.Value + entry.Size <= _length ? new FileRange(entry.Value, entry.Size) : null;

        /// <summary>The places an entry points at.</summary>
        private List<long> Pointers(Entry entry)
        {
            if (entry.Type is not (3 or 4 or 13) || entry.Count is 0 or > MaxDirectories || Held(entry) is not { } value)
                throw Unreadable();
            var size = TiffReader.SizeOf(entry.Type);
            return [.. Enumerable.Range(0, (int)entry.Count).Select(i => size == 2 ? U16(value.Start + i * 2) : (long)U32(value.Start + i * 4))];
        }

        private ushort U16(long at)
        {
            var bytes = block.AsSpan(start + (int)at, 2);
            return _big ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes);
        }

        private uint U32(long at)
        {
            var bytes = block.AsSpan(start + (int)at, 4);
            return _big ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        }

        private static MetadataRefusedException Unreadable() => new("The file's EXIF can't be read.");
    }
}
