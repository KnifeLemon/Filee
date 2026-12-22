// Plans a HEIC or AVIF (HEIF, ISO/IEC 23008-12, in the boxes of ISO/IEC 14496-12) without its location or without its
// metadata. EXIF and XMP are items: a list names them, another says where in the file their bytes are, counted from its
// start, as it does for every tile of the picture. So nothing moves: Remove location writes over the two at the same
// length, and Remove everything leaves the items in place with only the orientation, or nothing, in them. (The picture
// is turned by a property of its own; the EXIF's orientation stays because other programs read it.)
//
// XMP that belongs to another picture in the file (a depth or gain map, which needs it) loses its place and nothing
// else. An animated picture has a movie box as well: its texts are emptied by Remove everything, and a place in them
// refuses Remove location. What Filee doesn't know in a file is reported, or refuses Remove everything.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Metadata;

internal static class HeifClean
{
    private const int MaxBoxes = 65_536;

    private const int MaxDepth = 8;

    /// <summary>The brands of HEIC and AVIF pictures and of what both are made of.</summary>
    private static readonly HashSet<string> Brands =
        ["mif1", "mif2", "msf1", "miaf", "heic", "heix", "heim", "heis", "hevc", "hevx", "hevm", "hevs", "avif", "avis", "avio", "avci"];

    /// <summary>Items that are pictures or put pictures together.</summary>
    private static readonly HashSet<string> PictureItems =
        ["hvc1", "hev1", "lhv1", "hvt1", "av01", "avc1", "vvc1", "evc1", "jpeg", "j2k1", "unci", "grid", "iovl", "iden", "tmap"];

    /// <summary>Boxes beside each other in the file that are known, or empty.</summary>
    private static readonly HashSet<string> KnownBoxes = ["ftyp", "mdat", "free", "skip", "wide"];

    private static readonly byte[] XmpBox = Convert.FromHexString("BE7ACFCB97A942E89C71999491E3AFAC");

    /// <summary>What a movie box can say a place with, in its texts: QuickTime's, 3GPP's and Apple's fields.</summary>
    private static readonly byte[][] PlaceMarks = [[0xA9, .. "xyz"u8], [.. "loci"u8], [.. "location"u8], [.. "Location"u8], [.. "GPS"u8], [.. "Gps"u8]];

    private readonly record struct Box(string Type, long Start, long Data, long End)
    {
        public long Length => End - Data;
    }

    private sealed class Item
    {
        public string Type { get; set; } = "";
        public string ContentType { get; set; } = "";

        /// <summary>Its bytes are in this file and as they are: not packed, protected or made from another item.</summary>
        public bool Readable { get; set; } = true;

        public List<FileRange> Ranges { get; } = [];

        /// <summary>The items it describes ("cdsc").</summary>
        public List<uint> Describes { get; } = [];

        public bool IsExif => Type == "Exif";
        public bool IsXmp => Type == "mime" && ContentType == "application/rdf+xml";
    }

    public static bool Is(ReadOnlySpan<byte> start)
    {
        if (start.Length < 12 || !start[4..].StartsWith("ftyp"u8))
            return false;
        // The major brand, a version, and the brands the file can be read as.
        var end = Math.Min((uint)start.Length, BinaryPrimitives.ReadUInt32BigEndian(start));
        for (var at = 8; at + 4 <= end; at += 4)
        {
            if (at != 12 && Brands.Contains(Encoding.Latin1.GetString(start.Slice(at, 4))))
                return true;
        }
        return false;
    }

    public static void Plan(CleanPlan plan)
    {
        var length = plan.File.Length;
        var boxes = Boxes(plan, new FileRange(0, length), atTop: true, out var end);
        if (boxes.Count(b => b.Type == "meta") != 1)
            throw Unreadable();
        foreach (var box in boxes)
        {
            switch (box.Type)
            {
                case "meta":
                    Items(plan, box, [.. boxes.Where(b => b.Type == "mdat")]);
                    break;
                case "moov":
                    Movie(plan, box, 0);
                    break;
                case "mpvd" or "sefd":
                    // A Motion Photo's video; Samsung's trailer in a box.
                    plan.HoldsMore = true;
                    break;
                case "uuid":
                    Own(plan, box);
                    break;
                default:
                    if (!KnownBoxes.Contains(box.Type))
                        Unknown(plan, box.Type);
                    break;
            }
        }
        plan.Keep(0, end);
        Trailer.Look(plan, end);
        plan.Keep(end, length - end);
    }

    /// <summary>A part Filee doesn't know: it can hold anything.</summary>
    private static void Unknown(CleanPlan plan, string type)
    {
        if (plan.Everything)
            throw new MetadataRefusedException($"The file holds a part Filee doesn't know ({new string([.. type.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '?')])}).");
        plan.HoldsUnseen = true;
    }

    // ───────── Boxes ─────────

    /// <param name="end">After the last box: at the top, data that is no box can follow.</param>
    private static List<Box> Boxes(CleanPlan plan, FileRange range, bool atTop, out long end)
    {
        var boxes = new List<Box>();
        Span<byte> header = stackalloc byte[16];
        var at = range.Start;
        while (range.End - at >= 8)
        {
            plan.Check();
            if (boxes.Count >= MaxBoxes)
                throw Unreadable();
            plan.Fill(at, header[..8]);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = Encoding.Latin1.GetString(header.Slice(4, 4));
            var data = at + 8;
            if (size == 1 && range.End - at >= header.Length)
            {
                plan.Fill(at, header);
                size = (long)Math.Min(long.MaxValue, BinaryPrimitives.ReadUInt64BigEndian(header[8..]));
                data = at + header.Length;
            }
            else if (size == 0 && atTop && type == "mdat")
            {
                size = range.End - at; // to the end of the file
            }
            if (size < data - at || size > range.End - at)
            {
                // After the picture's boxes: no box, but a trailer.
                if (atTop && boxes.Any(b => b.Type == "meta") && boxes.Any(b => b.Type == "mdat"))
                    break;
                throw Unreadable();
            }
            boxes.Add(new Box(type, at, data, at + size));
            at += size;
        }
        end = at;
        return boxes;
    }

    /// <summary>Makes a box one no reader looks into, and empties it.</summary>
    private static void Free(CleanPlan plan, Box box)
    {
        plan.Take(box.Length, box.Length);
        plan.Overwrite(box.Start + 4, "free"u8.ToArray());
        plan.Overwrite(box.Data, new byte[box.Length]);
    }

    /// <summary>A box of someone's own, told by 16 bytes: XMP's, or not known.</summary>
    private static void Own(CleanPlan plan, Box box)
    {
        if (box.Length < XmpBox.Length)
            throw Unreadable();
        if (plan.Everything)
        {
            Free(plan, box);
            return;
        }
        var name = new byte[XmpBox.Length];
        plan.Fill(box.Data, name);
        if (name.AsSpan().SequenceEqual(XmpBox))
            RemoveFromXmp(plan, new BlockInFile([new FileRange(box.Data + XmpBox.Length, box.Length - XmpBox.Length)]));
        else
            plan.HoldsUnseen = true;
    }

    /// <summary>An animation's movie box, or a box in it.</summary>
    private static void Movie(CleanPlan plan, Box movie, int depth)
    {
        if (depth > MaxDepth)
            throw Unreadable();
        foreach (var box in Boxes(plan, new FileRange(movie.Data, movie.Length), atTop: false, out _))
        {
            if (box.Type is "trak" or "mdia" or "minf")
            {
                Movie(plan, box, depth + 1);
            }
            else if (box.Type is "udta" or "meta" or "uuid")
            {
                if (plan.Everything)
                {
                    Free(plan, box);
                    continue;
                }
                var text = plan.Read(box.Data, box.Length);
                if (PlaceMarks.Any(mark => text.AsSpan().IndexOf(mark) >= 0))
                    throw new MetadataRefusedException("The animation says a place where Filee can't take it out.");
                plan.HoldsUnseen = true;
            }
        }
    }

    // ───────── Items ─────────

    private static void Items(CleanPlan plan, Box meta, List<Box> media)
    {
        // Four bytes of version and flags, then its boxes.
        if (meta.Length < 4)
            throw Unreadable();
        var boxes = Boxes(plan, new FileRange(meta.Data + 4, meta.Length - 4), atTop: false, out _);
        var items = ReadItems(plan, boxes, out var data, out var primary);
        foreach (var box in boxes)
        {
            if (box.Type == "iprp" && plan.Everything)
                EmptyDescriptions(plan, box);
            if (box.Type is not ("udta" or "uuid" or "xml " or "bxml"))
                continue;
            if (plan.Everything)
                Free(plan, box);
            else
                plan.HoldsUnseen = true;
        }

        var metadata = items.Values.Where(i => i.IsExif || i.IsXmp).ToList();
        var others = items.Values.Where(i => !i.IsExif && !i.IsXmp).ToList();
        foreach (var type in others.Select(i => i.Type).Where(t => !PictureItems.Contains(t)).Distinct())
            Unknown(plan, type);
        foreach (var range in others.SelectMany(i => i.Ranges))
            plan.Picture(range.Start, range.Length);
        Apart(plan, [.. media.Select(b => new FileRange(b.Data, b.Length)), data], metadata, others);

        var done = new HashSet<string>();
        foreach (var item in metadata)
        {
            if (!item.Readable)
                throw new MetadataRefusedException("The file's metadata is packed in a way Filee can't read.");
            // One block that two items share is cleaned once.
            if (item.Ranges.Count == 0 || !done.Add(string.Join(',', item.Ranges)))
                continue;
            var block = new BlockInFile(item.Ranges);
            if (item.IsExif)
                CleanExif(plan, block);
            else if (plan.Everything && (item.Describes.Count == 0 || primary is { } main && item.Describes.Contains(main)))
                EmptyXmp(plan, block);
            else
                RemoveFromXmp(plan, block);
        }
    }

    /// <summary>The items of a meta box's <paramref name="boxes"/>, by their number.</summary>
    /// <param name="data">Where the box for the items' data is, if there is one.</param>
    /// <param name="primary">The picture the file shows.</param>
    private static Dictionary<uint, Item> ReadItems(CleanPlan plan, List<Box> boxes, out FileRange data, out uint? primary)
    {
        var items = new Dictionary<uint, Item>();
        data = One("idat") is { } held ? new FileRange(held.Data, held.Length) : default;
        if (One("iinf") is { } names)
            ReadNames(plan, names, items);
        if (One("iloc") is { } places)
            ReadPlaces(plan, places, data, items);
        if (One("iref") is { } links)
            ReadLinks(plan, links, items);
        primary = One("pitm") is { } first ? ReadPrimary(plan, first) : null;
        return items;

        Box? One(string type)
        {
            var found = boxes.Where(b => b.Type == type).ToList();
            return found.Count switch { 0 => null, 1 => found[0], _ => throw Unreadable() };
        }
    }

    /// <summary>The EXIF and XMP of the picture the file shows, not of another in it, to read.</summary>
    public static List<(bool IsExif, BlockInFile Block)> Metadata(CleanPlan plan)
    {
        var metas = Boxes(plan, new FileRange(0, plan.File.Length), atTop: true, out _).Where(b => b.Type == "meta").ToList();
        if (metas is not [{ Length: >= 4 } meta])
            throw Unreadable();
        var items = ReadItems(plan, Boxes(plan, new FileRange(meta.Data + 4, meta.Length - 4), atTop: false, out _), out _, out var primary);
        return
        [
            .. items.Values.Where(i => (i.IsExif || i.IsXmp) && i.Readable && i.Ranges.Count > 0
                                       && (i.Describes.Count == 0 || primary is { } shown && i.Describes.Contains(shown)))
                .Select(i => (i.IsExif, new BlockInFile(i.Ranges))),
        ];
    }

    /// <summary>
    /// Refuses a file whose metadata isn't in the boxes for data (<paramref name="media"/>), or lies in its picture's.
    /// </summary>
    private static void Apart(CleanPlan plan, List<FileRange> media, List<Item> metadata, List<Item> others)
    {
        var taken = others.SelectMany(i => i.Ranges).OrderBy(r => r.Start).ToList();
        // The furthest end of the ranges up to each: they can overlap each other.
        var ends = new long[taken.Count];
        for (var i = 0; i < ends.Length; i++)
            ends[i] = Math.Max(taken[i].End, i == 0 ? 0 : ends[i - 1]);
        // Never equal: the place found is that of the first that starts at the wanted place or after it.
        var byStart = Comparer<FileRange>.Create((a, b) => a.Start < b.Start ? -1 : 1);
        foreach (var range in metadata.SelectMany(i => i.Ranges).Where(r => r.Length > 0))
        {
            plan.Check();
            var before = ~taken.BinarySearch(new FileRange(range.End, 0), byStart) - 1;
            if (!media.Any(m => range.Start >= m.Start && range.End <= m.End) || before >= 0 && ends[before] > range.Start)
                throw new MetadataRefusedException("The file's metadata shares its place with something else.");
        }
    }

    private static void CleanExif(CleanPlan plan, BlockInFile block)
    {
        var exif = block.Read(plan);
        // Where the TIFF header is, counted from after these four bytes.
        if (exif.Length < 4)
            throw Unreadable();
        var start = 4L + BinaryPrimitives.ReadUInt32BigEndian(exif);
        if (start > exif.Length)
            throw Unreadable();
        var tiff = exif.AsSpan((int)start).ToArray();
        if (!plan.Everything)
        {
            if (!ExifPlaces.Remove(tiff, plan))
                return;
            plan.FoundPlace = true;
            tiff.CopyTo(exif.AsSpan((int)start));
        }
        else
        {
            var orientation = ExifPlaces.OrientationOf(tiff);
            plan.Orientation ??= orientation;
            // An EXIF must have a field; 1 is the picture as it is.
            var left = ExifPlaces.OnlyOrientation(orientation ?? 1);
            Array.Clear(exif);
            if (left.Length + 4 <= exif.Length)
                left.CopyTo(exif, 4);
        }
        block.Overwrite(plan, exif);
    }

    private static void RemoveFromXmp(CleanPlan plan, BlockInFile block)
    {
        var packet = block.Read(plan);
        if (!XmpPlaces.Remove(packet, plan))
            return;
        plan.FoundPlace = true;
        block.Overwrite(plan, packet);
    }

    private static void EmptyXmp(CleanPlan plan, BlockInFile block)
    {
        var packet = block.Read(plan);
        var orientation = XmpPlaces.OrientationOf(packet, plan);
        plan.XmpOrientation ??= orientation;
        var left = orientation is { } turned ? XmpPlaces.OnlyOrientation(turned) : "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>"u8.ToArray();
        packet.AsSpan().Fill((byte)' ');
        if (left.Length <= packet.Length)
            left.CopyTo(packet, 0);
        block.Overwrite(plan, packet);
    }

    /// <summary>
    /// Descriptions among the items' properties lose their text: a user's ("udes": language, name, description, tags)
    /// and one for who can't see the picture ("altt": text, language).
    /// </summary>
    private static void EmptyDescriptions(CleanPlan plan, Box properties)
    {
        foreach (var list in Boxes(plan, new FileRange(properties.Data, properties.Length), atTop: false, out _).Where(b => b.Type == "ipco"))
        {
            foreach (var box in Boxes(plan, new FileRange(list.Data, list.Length), atTop: false, out _).Where(b => b.Type is "udes" or "altt" && b.Length > 4))
            {
                plan.Take(box.Length, box.Length);
                plan.Overwrite(box.Data + 4, new byte[box.Length - 4]);
            }
        }
    }

    // ───────── The lists ─────────

    /// <summary>Reads numbers one after another from a box's bytes; refuses the file past their end.</summary>
    private sealed class Numbers(byte[] bytes)
    {
        private int _at;

        public ulong Next(int size)
        {
            if (size > bytes.Length - _at)
                throw Unreadable();
            ulong value = 0;
            for (var i = 0; i < size; i++)
                value = value << 8 | bytes[_at++];
            return value;
        }

        /// <summary>A text up to a nought, or to the end.</summary>
        public string Text()
        {
            var end = Array.IndexOf(bytes, (byte)0, _at);
            var text = Encoding.Latin1.GetString(bytes, _at, (end < 0 ? bytes.Length : end) - _at);
            _at = end < 0 ? bytes.Length : end + 1;
            return text;
        }
    }

    private static Numbers Read(CleanPlan plan, Box box) => new(plan.Read(box.Data, box.Length));

    private static uint ReadPrimary(CleanPlan plan, Box box)
    {
        var numbers = Read(plan, box);
        var version = numbers.Next(4) >> 24;
        return (uint)numbers.Next(version == 0 ? 2 : 4);
    }

    private static void ReadNames(CleanPlan plan, Box box, Dictionary<uint, Item> items)
    {
        if (box.Length < 6)
            throw Unreadable();
        Span<byte> head = stackalloc byte[1];
        plan.Fill(box.Data, head);
        // The version, and how many there are in 2 bytes or 4.
        var entries = box.Data + (head[0] == 0 ? 6 : 8);
        if (entries > box.End)
            throw Unreadable();
        foreach (var entry in Boxes(plan, new FileRange(entries, box.End - entries), atTop: false, out _))
        {
            if (entry.Type != "infe")
                throw Unreadable();
            var numbers = Read(plan, entry);
            var version = numbers.Next(4) >> 24;
            var id = (uint)numbers.Next(version == 3 ? 4 : 2);
            var item = new Item { Readable = numbers.Next(2) == 0, Type = "mime" };
            if (version >= 2)
                item.Type = string.Concat(Enumerable.Range(0, 4).Select(_ => (char)numbers.Next(1)));
            // Its name; before version 2 every item was one with a content type.
            _ = numbers.Text();
            if (item.Type == "mime")
            {
                item.ContentType = numbers.Text().Trim().ToLowerInvariant();
                // How it is packed, if it is.
                item.Readable &= numbers.Text().Length == 0;
            }
            if (!items.TryAdd(id, item))
                throw Unreadable();
        }
    }

    private static void ReadPlaces(CleanPlan plan, Box box, FileRange data, Dictionary<uint, Item> items)
    {
        var numbers = Read(plan, box);
        var version = (int)(numbers.Next(4) >> 24);
        if (version > 2)
            throw Unreadable();
        var sizes = (int)numbers.Next(2);
        int offsetSize = sizes >> 12, lengthSize = sizes >> 8 & 15, baseSize = sizes >> 4 & 15, indexSize = version == 0 ? 0 : sizes & 15;
        if (new[] { offsetSize, lengthSize, baseSize, indexSize }.Any(size => size is not (0 or 4 or 8)))
            throw Unreadable();
        var idSize = version < 2 ? 2 : 4;
        var count = numbers.Next(idSize);
        var ranges = 0;
        for (ulong i = 0; i < count; i++)
        {
            plan.Check();
            var id = (uint)numbers.Next(idSize);
            var method = version == 0 ? 0 : (int)numbers.Next(2) & 15;
            var elsewhere = numbers.Next(2) != 0;
            var start = numbers.Next(baseSize);
            var extents = (int)numbers.Next(2);
            if ((ranges += extents) > CleanPlan.MaxPieces || !items.TryGetValue(id, out var item))
                throw Unreadable();
            var from = method == 1 ? data : new FileRange(0, plan.File.Length);
            for (var j = 0; j < extents; j++)
            {
                numbers.Next(indexSize);
                var offset = numbers.Next(offsetSize);
                var length = numbers.Next(lengthSize);
                // In another file, or made from another item.
                if (elsewhere || method > 1)
                {
                    item.Readable = false;
                    continue;
                }
                if (start > (ulong)from.Length || offset > (ulong)from.Length - start)
                    throw Unreadable();
                var room = (ulong)from.Length - start - offset;
                // No length: all there is.
                if (length == 0 && extents == 1)
                    length = room;
                if (length > room)
                    throw Unreadable();
                item.Ranges.Add(new FileRange(from.Start + (long)(start + offset), (long)length));
            }
        }
    }

    private static void ReadLinks(CleanPlan plan, Box box, Dictionary<uint, Item> items)
    {
        if (box.Length < 4)
            throw Unreadable();
        Span<byte> head = stackalloc byte[1];
        plan.Fill(box.Data, head);
        var size = head[0] == 0 ? 2 : 4;
        foreach (var link in Boxes(plan, new FileRange(box.Data + 4, box.Length - 4), atTop: false, out _).Where(b => b.Type == "cdsc"))
        {
            var numbers = Read(plan, link);
            var from = (uint)numbers.Next(size);
            var count = (int)numbers.Next(2);
            for (var i = 0; i < count; i++)
            {
                var to = (uint)numbers.Next(size);
                if (items.TryGetValue(from, out var item))
                    item.Describes.Add(to);
            }
        }
    }

    private static MetadataRefusedException Unreadable() => new("The file's boxes can't be read.");
}
