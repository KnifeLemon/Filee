// Plans a JPEG (ITU-T T.81) without its location or without its metadata.
//
// Remove location writes the cleaned EXIF, XMP and IPTC over the segments they came from, at the same length, so
// nothing in the file moves: what counts from somewhere in it (MPF's second pictures, a Motion Photo's video, a gain
// map, maker notes) stays right. Extended XMP is put together from its segments first, and gets the new digest it is
// named by. Second pictures after the first (MPF, a gain map) are JPEGs too and are cleaned the same way; one that can't
// be read stays as it is, and is reported.
//
// Remove everything leaves out every application segment and comment, also between the scans of the picture, but for a
// whole colour profile and Adobe's marker (without it the colours would be read wrong), and writes the orientation in an
// EXIF of its own. What comes after the picture stays: it can be the file's content.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Filee.Engines.Metadata;

internal static class JpegClean
{
    internal const byte StartOfImage = 0xD8, EndOfImage = 0xD9, StartOfScan = 0xDA, Comment = 0xFE, App0 = 0xE0, App1 = 0xE1, App2 = 0xE2, App13 = 0xED, App14 = 0xEE, App15 = 0xEF;

    /// <summary>The most segments read: a colour profile and extended XMP take some hundred at most.</summary>
    private const int MaxSegments = 100_000;

    /// <summary>The most pictures looked for after the first.</summary>
    private const int MaxPictures = 32;

    private const int ScanBuffer = 64 * 1024;

    private const int GuidLength = 32;

    /// <summary>Six bytes, of which the last is a nought too; not every camera writes it so.</summary>
    internal static ReadOnlySpan<byte> ExifName => "Exif\0\0"u8;

    internal static ReadOnlySpan<byte> XmpName => "http://ns.adobe.com/xap/1.0/\0"u8;
    private static ReadOnlySpan<byte> ExtendedName => "http://ns.adobe.com/xmp/extension/\0"u8;
    internal static ReadOnlySpan<byte> PhotoshopName => "Photoshop 3.0\0"u8;
    private static ReadOnlySpan<byte> ProfileName => "ICC_PROFILE\0"u8;
    internal static ReadOnlySpan<byte> MpfName => "MPF\0"u8;
    private static ReadOnlySpan<byte> AdobeName => "Adobe"u8;

    /// <summary>
    /// A marker with what belongs to it: its payload after the length, and for a scan the coded data behind that.
    /// </summary>
    internal readonly record struct Segment(byte Marker, long Start, long Payload, int Length, long End)
    {
        public bool IsMetadata => Marker is >= App0 and <= App15 or Comment;

        /// <summary>One of the standard's that make the picture, or JPEG-LS's (0xF7, 0xF8); the others are reserved.</summary>
        public bool IsPicture => Marker is >= 0xC0 and < App0 and not 0xC8 or 0xF7 or 0xF8;
    }

    /// <summary>What an application segment holds, told by the name it starts with.</summary>
    internal enum Kind
    {
        Other,
        Harmless,
        Exif,

        /// <summary>EXIF under a name or after bytes it shouldn't have: another program may find it there.</summary>
        OddExif,
        Xmp,
        Extended,
        Photoshop,
        Profile,
        Pictures,
    }

    public static bool Is(ReadOnlySpan<byte> start) => start.StartsWith((ReadOnlySpan<byte>)[0xFF, StartOfImage, 0xFF]);

    public static void Plan(CleanPlan plan)
    {
        var file = plan.File;
        var segments = Segments(plan, 0, file.Length, out var end);
        var kinds = Kinds(plan, segments);
        if (plan.Everything)
            KeepPicture(plan, segments, kinds, end);
        else
            RemovePlaces(plan, segments, kinds);

        OtherPictures(plan, segments, kinds, end);
        if (!plan.Everything)
        {
            foreach (var segment in segments.Where(s => !s.IsMetadata))
                plan.Picture(segment.Start, segment.End - segment.Start);
            plan.Keep(0, file.Length);
        }
        else
        {
            plan.Keep(end, file.Length - end);
        }
    }

    // ───────── Reading ─────────

    /// <summary>
    /// The segments of the JPEG at <paramref name="start"/>, to its end marker (or the file's end: a picture cut short
    /// still has its metadata). Refuses one that isn't segment after segment.
    /// </summary>
    /// <param name="end">After the picture.</param>
    internal static List<Segment> Segments(CleanPlan plan, long start, long limit, out long end)
    {
        Span<byte> bytes = stackalloc byte[4];
        plan.Fill(start, bytes[..2]);
        if (bytes[0] != 0xFF || bytes[1] != StartOfImage)
            throw Unreadable();
        var segments = new List<Segment>();
        var scanned = false;
        for (var at = start + 2; at < limit;)
        {
            plan.Check();
            if (segments.Count >= MaxSegments)
                throw Unreadable();
            var from = at;
            if (limit - at < 2)
                return Ended(out end);
            plan.Fill(at, bytes[..2]);
            if (bytes[0] != 0xFF)
                throw Unreadable();
            // A marker can have any number of 0xFF before it.
            while (bytes[1] == 0xFF)
            {
                if (++at - from > ScanBuffer || limit - at < 2)
                    throw Unreadable();
                plan.Fill(at, bytes[..2]);
            }
            var marker = bytes[1];
            if (marker == EndOfImage)
            {
                if (!scanned)
                    throw Unreadable();
                end = at + 2;
                return segments;
            }
            if (marker < 0xC0 || marker is >= 0xD0 and <= StartOfImage)
                throw Unreadable();
            if (limit - at < 4)
                return Ended(out end);
            plan.Fill(at, bytes);
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]) - 2;
            if (length < 0 || length > limit - at - 4)
                throw Unreadable();
            var next = at + 4 + length;
            if (marker == StartOfScan)
            {
                scanned = true;
                next = ScanEnd(plan, next, limit);
            }
            segments.Add(new Segment(marker, from, at + 4, length, next));
            at = next;
        }
        return Ended(out end);

        List<Segment> Ended(out long end)
        {
            // Nothing drawn yet: not a picture cut short, but no picture.
            if (!scanned)
                throw Unreadable();
            end = limit;
            return segments;
        }
    }

    /// <summary>
    /// Where the coded data from <paramref name="at"/> ends: at the next marker. In it, 0xFF is followed by 0 or a
    /// restart marker (below 0x80 in JPEG-LS); an application segment or comment there must look like one, or it is
    /// damage in the data, which stays as it is.
    /// </summary>
    private static long ScanEnd(CleanPlan plan, long at, long limit)
    {
        var buffer = new byte[ScanBuffer];
        var doubts = 0;
        while (at < limit)
        {
            plan.Check();
            var block = buffer.AsSpan(0, (int)Math.Min(buffer.Length, limit - at));
            plan.Fill(at, block);
            var last = at + block.Length >= limit;
            var i = 0;
            while (true)
            {
                var found = block[i..].IndexOf((byte)0xFF);
                if (found < 0)
                {
                    at += block.Length;
                    break;
                }
                i += found;
                if (i + 1 >= block.Length)
                {
                    if (last)
                        return limit;
                    at += i; // read again from here, with what follows
                    break;
                }
                var marker = block[i + 1];
                if (marker == 0xFF)
                {
                    i++;
                    continue;
                }
                if (marker == EndOfImage || marker is >= 0xC0 and not (>= 0xD0 and <= StartOfImage) and not (>= 0xF0 and <= 0xFD and not 0xF8)
                    && LooksLikeSegment(plan, marker, at + i, limit))
                    return at + i;
                if (marker >= 0xC0 && marker is not (>= 0xD0 and <= 0xD7) && ++doubts > MaxSegments)
                    throw Unreadable();
                i += 2;
                if (i >= block.Length)
                {
                    at += block.Length;
                    // The marker's second byte was the block's last: nothing of it is left to read.
                    break;
                }
            }
        }
        return limit;
    }

    private static bool LooksLikeSegment(CleanPlan plan, byte marker, long at, long limit)
    {
        Span<byte> bytes = stackalloc byte[5];
        if (limit - at < 5)
            return false;
        plan.Fill(at, bytes);
        var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]);
        // A scan's header says itself how long it is.
        if (marker == StartOfScan)
            return length == 6 + 2 * bytes[4];
        var next = at + 2 + length;
        if (length < 2 || next >= limit)
            return false;
        plan.Fill(next, bytes[..1]);
        return bytes[0] == 0xFF;
    }

    internal static Kind[] Kinds(CleanPlan plan, List<Segment> segments)
    {
        var kinds = new Kind[segments.Count];
        Span<byte> start = stackalloc byte[128];
        for (var i = 0; i < kinds.Length; i++)
        {
            var segment = segments[i];
            if (!segment.IsMetadata || segment.Marker == Comment)
            {
                kinds[i] = segment.Marker == Comment || segment.IsPicture ? Kind.Harmless : Kind.Other;
                continue;
            }
            var name = start[..Math.Min(start.Length, segment.Length)];
            plan.Fill(segment.Payload, name);
            kinds[i] = segment.Marker switch
            {
                App0 when name.StartsWith("JFIF\0"u8) || name.StartsWith("JFXX\0"u8) => Kind.Harmless,
                App1 when name.StartsWith(ExifName[..5]) && name.Length >= ExifName.Length => Kind.Exif,
                App1 when name.StartsWith(ExtendedName) => Kind.Extended,
                App1 when name.StartsWith(XmpName) || name.IndexOf("<x:xmpmeta"u8) >= 0 || name.IndexOf("<rdf:RDF"u8) >= 0 || name.IndexOf("<?xpacket"u8) >= 0 => Kind.Xmp,
                App1 when IsOddExif(name) => Kind.OddExif,
                App2 when name.StartsWith(ProfileName) => Kind.Profile,
                App2 when name.StartsWith(MpfName) => Kind.Pictures,
                App13 when name.StartsWith(PhotoshopName) => Kind.Photoshop,
                App14 when name.StartsWith(AdobeName) => Kind.Harmless,
                _ => Kind.Other,
            };
        }
        return kinds;
    }

    private static bool IsOddExif(ReadOnlySpan<byte> name)
    {
        var start = name[..Math.Min(name.Length, 16)];
        return start.IndexOf("II*\0"u8) >= 0 || start.IndexOf("MM\0*"u8) >= 0
            || Encoding.Latin1.GetString(start).Contains("exif", StringComparison.OrdinalIgnoreCase);
    }

    internal static FileRange After(Segment segment, int name) => new(segment.Payload + name, segment.Length - name);

    /// <summary>
    /// The EXIF blocks: one a segment, or, longer than a segment, one over several in a row, of which only the first has
    /// a TIFF header.
    /// </summary>
    internal static List<BlockInFile> ExifBlocks(CleanPlan plan, List<Segment> segments, Kind[] kinds)
    {
        var blocks = new List<List<FileRange>>();
        Span<byte> header = stackalloc byte[4];
        var before = -2;
        for (var i = 0; i < kinds.Length; i++)
        {
            if (kinds[i] != Kind.Exif)
                continue;
            var range = After(segments[i], ExifName.Length);
            var starts = range.Length < 4;
            if (!starts)
            {
                plan.Fill(range.Start, header);
                starts = ExifPlaces.IsTiff(header);
            }
            if (starts || before != i - 1)
                blocks.Add([]);
            blocks[^1].Add(range);
            before = i;
        }
        return [.. blocks.Select(ranges => new BlockInFile(ranges))];
    }

    /// <summary>Where the packet is in an XMP segment: after Adobe's name, or (another name) from its first mark.</summary>
    internal static FileRange Packet(CleanPlan plan, Segment segment)
    {
        var name = new byte[Math.Min(128, segment.Length)];
        plan.Fill(segment.Payload, name);
        return After(segment, name.AsSpan().StartsWith(XmpName) ? XmpName.Length : Math.Max(0, name.AsSpan().IndexOf((byte)'<')));
    }

    // ───────── Remove location ─────────

    private static void RemovePlaces(CleanPlan plan, List<Segment> segments, Kind[] kinds)
    {
        foreach (var block in ExifBlocks(plan, segments, kinds))
        {
            var exif = block.Read(plan);
            if (!ExifPlaces.Remove(exif, plan))
                continue;
            plan.FoundPlace = true;
            block.Overwrite(plan, exif);
        }

        var renamed = RemoveFromExtended(plan, segments, kinds);
        for (var i = 0; i < kinds.Length; i++)
        {
            switch (kinds[i])
            {
                case Kind.Xmp:
                    var range = Packet(plan, segments[i]);
                    var packet = plan.Read(range.Start, range.Length);
                    var found = XmpPlaces.Remove(packet, plan);
                    var changed = false;
                    foreach (var (old, digest) in renamed)
                        changed |= Rename(packet, old, digest);
                    plan.FoundPlace |= found;
                    if (found || changed)
                        plan.Overwrite(range.Start, packet);
                    break;
                case Kind.Photoshop when i == 0 || kinds[i - 1] != Kind.Photoshop:
                    // Resources longer than a segment go on in the next.
                    var ranges = new List<FileRange>();
                    for (var j = i; j < kinds.Length && kinds[j] == Kind.Photoshop; j++)
                        ranges.Add(After(segments[j], PhotoshopName.Length));
                    var block = new BlockInFile(ranges);
                    var resources = block.Read(plan);
                    if (IptcPlaces.RemoveFromResources(resources, plan))
                    {
                        plan.FoundPlace = true;
                        block.Overwrite(plan, resources);
                    }
                    break;
                case Kind.OddExif:
                    throw new MetadataRefusedException("The file's EXIF can't be read.");
                case Kind.Other when segments[i].Length > 0:
                    plan.HoldsUnseen = true;
                    break;
            }
        }
    }

    /// <summary>
    /// Takes the place out of the extended XMP, each put together from its segments. The digests that name the changed
    /// ones, old and new.
    /// </summary>
    private static List<(byte[] Old, byte[] New)> RemoveFromExtended(CleanPlan plan, List<Segment> segments, Kind[] kinds)
    {
        var renamed = new List<(byte[], byte[])>();
        foreach (var (name, ordered) in Extended(plan, segments, kinds))
        {
            var block = new BlockInFile([.. ordered.Select(p => p.Range)]);
            var packet = block.Read(plan);
            if (!XmpPlaces.Remove(packet, plan))
                continue;
            plan.FoundPlace = true;
            block.Overwrite(plan, packet);
            var digest = Encoding.ASCII.GetBytes(Convert.ToHexString(MD5.HashData(packet)));
            foreach (var part in ordered)
                plan.Overwrite(part.Segment.Payload + ExtendedName.Length, digest);
            renamed.Add((Encoding.Latin1.GetBytes(name), digest));
        }
        return renamed;
    }

    /// <summary>A part of extended XMP: where it is in the whole, and in the file.</summary>
    internal readonly record struct ExtendedPart(string Name, uint Total, uint Offset, FileRange Range, Segment Segment);

    /// <summary>The extended XMP packets by the digest that names them, each in its parts' order; refuses one that isn't whole.</summary>
    internal static List<(string Name, List<ExtendedPart> Parts)> Extended(CleanPlan plan, List<Segment> segments, Kind[] kinds)
    {
        var packets = new List<(string, List<ExtendedPart>)>();
        var header = ExtendedName.Length + GuidLength + 8;
        var parts = new List<ExtendedPart>();
        var bytes = new byte[header];
        for (var i = 0; i < kinds.Length; i++)
        {
            if (kinds[i] != Kind.Extended)
                continue;
            if (segments[i].Length < header)
                throw NotWhole();
            plan.Fill(segments[i].Payload, bytes);
            var numbers = bytes.AsSpan(ExtendedName.Length + GuidLength);
            parts.Add(new ExtendedPart(Encoding.Latin1.GetString(bytes, ExtendedName.Length, GuidLength), BinaryPrimitives.ReadUInt32BigEndian(numbers),
                BinaryPrimitives.ReadUInt32BigEndian(numbers[4..]), After(segments[i], header), segments[i]));
        }
        foreach (var group in parts.GroupBy(p => p.Name))
        {
            var ordered = group.OrderBy(p => p.Offset).ToList();
            long at = 0;
            foreach (var part in ordered)
            {
                if (part.Offset != at || part.Total != ordered[0].Total)
                    throw NotWhole();
                at += part.Range.Length;
            }
            if (at != ordered[0].Total)
                throw NotWhole();
            packets.Add((group.Key, ordered));
        }
        return packets;

        static MetadataRefusedException NotWhole() => new("The file's extended XMP isn't whole.");
    }

    /// <summary>Puts a digest in the place of another of the same length, wherever the packet names it.</summary>
    private static bool Rename(Span<byte> packet, ReadOnlySpan<byte> old, ReadOnlySpan<byte> digest)
    {
        var changed = false;
        for (int at; (at = packet.IndexOf(old)) >= 0; packet = packet[(at + old.Length)..])
        {
            digest.CopyTo(packet[at..]);
            changed = true;
        }
        return changed;
    }

    // ───────── Remove everything ─────────

    private static void KeepPicture(CleanPlan plan, List<Segment> segments, Kind[] kinds, long end)
    {
        foreach (var block in ExifBlocks(plan, segments, kinds))
        {
            // One past the limit goes with the rest; an orientation there would be the first of its kind.
            if (block.Length <= CleanPlan.MaxBlock)
                plan.Orientation ??= ExifPlaces.OrientationOf(block.Read(plan));
        }
        var profile = WholeProfile(plan, segments, kinds);
        for (var i = 0; i < kinds.Length; i++)
        {
            if (kinds[i] != Kind.Xmp)
                continue;
            var range = Packet(plan, segments[i]);
            plan.XmpOrientation ??= XmpPlaces.OrientationOf(plan.Read(range.Start, range.Length), plan);
        }

        plan.Keep(0, 2, picture: true);
        if (NeedsJfif(plan, segments))
            plan.Put([0xFF, App0, 0, 16, .. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        if (plan.Orientation is { } orientation)
            plan.Put(AppSegment(App1, ExifName, ExifPlaces.OnlyOrientation(orientation)));
        if (plan.XmpOrientation is { } turned)
            plan.Put(AppSegment(App1, XmpName, XmpPlaces.OnlyOrientation(turned)));
        for (var i = 0; i < kinds.Length; i++)
        {
            var segment = segments[i];
            if (!segment.IsMetadata && kinds[i] == Kind.Other)
                throw new MetadataRefusedException("The JPEG holds a part Filee doesn't know.");
            if (!segment.IsMetadata)
                plan.Keep(segment.Start, segment.End - segment.Start, picture: true);
            else if (kinds[i] == Kind.Profile && profile)
                plan.Keep(segment.Start, segment.End - segment.Start);
            else if (IsAdobe(plan, segment))
                // The marker's own 12 bytes and nothing behind them.
                plan.Put(AppSegment(App14, [], plan.Read(segment.Payload, 12)));
        }
        // The end marker, unless the file ends without it.
        var last = segments.Count > 0 ? segments[^1].End : 2;
        plan.Keep(last, end - last, picture: true);
    }

    private static bool IsAdobe(CleanPlan plan, Segment segment)
    {
        if (segment.Marker != App14 || segment.Length < 12)
            return false;
        Span<byte> name = stackalloc byte[5];
        plan.Fill(segment.Payload, name);
        return name.SequenceEqual(AdobeName);
    }

    internal static byte[] AppSegment(byte marker, ReadOnlySpan<byte> name, byte[] content)
    {
        var length = 2 + name.Length + content.Length;
        return [0xFF, marker, (byte)(length >> 8), (byte)length, .. name, .. content];
    }

    /// <summary>
    /// The profile's segments are all there, each once, and hold a profile; otherwise it is no profile a viewer could
    /// use, and may be anything.
    /// </summary>
    internal static bool WholeProfile(CleanPlan plan, List<Segment> segments, Kind[] kinds)
    {
        var parts = Enumerable.Range(0, kinds.Length).Where(i => kinds[i] == Kind.Profile).Select(i => segments[i]).ToList();
        if (parts.Count is 0 or > 255)
            return false;
        var seen = new HashSet<byte>();
        Span<byte> header = stackalloc byte[14];
        var whole = false;
        foreach (var part in parts)
        {
            if (part.Length < 14)
                return false;
            plan.Fill(part.Payload, header);
            if (header[13] != parts.Count || header[12] == 0 || header[12] > parts.Count || !seen.Add(header[12]))
                return false;
            if (header[12] == 1)
                whole = ColourProfile.Is(plan, part.Payload + 14, part.Length - 14);
        }
        return whole;
    }

    /// <summary>
    /// Without JFIF's marker and Adobe's, components named R, G and B are read as RGB; with JFIF's they were YCbCr.
    /// </summary>
    private static bool NeedsJfif(CleanPlan plan, List<Segment> segments)
    {
        Span<byte> bytes = stackalloc byte[15];
        var jfif = false;
        foreach (var segment in segments)
        {
            if (IsAdobe(plan, segment))
                return false;
            if (segment.Marker == App0 && segment.Length >= 5)
            {
                plan.Fill(segment.Payload, bytes[..5]);
                jfif |= bytes[..5].SequenceEqual("JFIF\0"u8);
            }
            else if (segment.Marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC) && segment.Length >= bytes.Length)
            {
                plan.Fill(segment.Payload, bytes);
                return jfif && bytes[5] == 3 && bytes[6] == 'R' && bytes[9] == 'G' && bytes[12] == 'B';
            }
        }
        return false;
    }

    // ───────── After the picture ─────────

    /// <summary>
    /// Takes the place out of the pictures after the first (those MPF lists, and those that follow each other), and says
    /// what else is there.
    /// </summary>
    private static void OtherPictures(CleanPlan plan, List<Segment> segments, Kind[] kinds, long end)
    {
        var starts = new SortedSet<long>();
        for (var i = 0; i < kinds.Length; i++)
        {
            if (kinds[i] == Kind.Pictures)
                AddListed(plan, After(segments[i], MpfName.Length), end, starts);
        }
        if (starts.Count > 0)
            plan.HoldsMore = true;
        var after = Trailer.Look(plan, end);
        if (after is { } picture)
            starts.Add(picture);
        var covered = end;
        Span<byte> mark = stackalloc byte[3];
        for (var i = 0; i < MaxPictures && starts.Count > 0; i++)
        {
            var start = starts.Min;
            starts.Remove(start);
            if (start < covered)
                continue;
            if (CleanOther(plan, start) is not { } next)
                continue;
            covered = next;
            if (plan.File.TryRead(next, mark) && Is(mark))
                starts.Add(next);
        }
        if (starts.Count > 0)
            plan.HoldsUnseen = true;
    }

    /// <summary>Where the picture at <paramref name="start"/> ends, or null when it can't be read.</summary>
    private static long? CleanOther(CleanPlan plan, long start)
    {
        var mark = plan.Mark();
        try
        {
            var segments = Segments(plan, start, plan.File.Length, out var end);
            RemovePlaces(plan, segments, Kinds(plan, segments));
            return end;
        }
        catch (MetadataRefusedException)
        {
            // Its place in the file is known to nobody but what lists it: left whole, and said.
            plan.Undo(mark);
            plan.HoldsUnseen = true;
            return null;
        }
    }

    /// <summary>The pictures the Multi-Picture Format's index lists (CIPA DC-007), but the first.</summary>
    private static void AddListed(CleanPlan plan, FileRange index, long end, SortedSet<long> starts)
    {
        const ushort entries = 0xB002;
        const int entrySize = 16;
        if (TiffReader.Open(plan.File.Slice(index.Start, index.Length), 42) is not { } tiff)
            return;
        if (!tiff.Directory(tiff.First).TryGetValue(entries, out var list) || tiff.Value(list, entrySize * MaxPictures) is not { } table)
            return;
        for (var at = entrySize; at + entrySize <= table.Length; at += entrySize)
        {
            var offset = tiff.BigEndian ? BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(at + 8)) : BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(at + 8));
            // Counted from the index's own TIFF header. Nought is the first picture.
            var start = index.Start + offset;
            if (offset != 0 && start >= end && start < plan.File.Length)
                starts.Add(start);
        }
    }

    private static MetadataRefusedException Unreadable() => new("The JPEG's segments can't be read.");
}
