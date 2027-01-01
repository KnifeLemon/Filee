// Reads the container of Microsoft Paint's layered .paint projects (#2191): an ISO base media file (HEIF/MIAF) whose
// meta box names each layer as an uncompressed "unci" item, an "iovl" image overlay that composes them, and the
// compressed item extents in mdat or idat. Only the boxes the format uses are read; every offset, count and size is
// checked before anything is allocated or decompressed.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Filee.Engines.Magick;

/// <summary>The parsed boxes of one Microsoft Paint project file, and its layers' compressed item streams.</summary>
internal sealed class PaintFile : IDisposable
{
    internal sealed record Item(uint Id, string Type, string Name, ushort Protection);

    internal sealed class Location
    {
        public required int ConstructionMethod { get; init; }
        public required long BaseOffset { get; init; }
        public required List<(long Offset, long Length)> Extents { get; init; }
        public required long TotalLength { get; init; }
    }

    internal sealed record Reference(string Type, uint From, IReadOnlyList<uint> To);

    internal sealed record Property(string Type, byte[] Data);

    internal const int MaxSide = 65_535;
    internal const long MaxPixels = PaintNet.MaxPixels;
    private const int MaxLayers = 4_096;
    private const int MaxItems = 8_192;
    private const int MaxProperties = 1_024;
    private const int MaxAssociations = 64;
    private const long MaxMetaBytes = 16L * 1024 * 1024;
    internal const long MaxPackingRatio = 1_100;

    private readonly FileStream _stream;
    private readonly long _length;
    private readonly byte[]? _idat;

    internal IReadOnlyDictionary<uint, Item> Items { get; }
    internal IReadOnlyDictionary<uint, Location> Locations { get; }
    internal IReadOnlyDictionary<uint, IReadOnlyList<(int Index, bool Essential)>> Associations { get; }
    internal IReadOnlyList<Property> Properties { get; }
    internal IReadOnlyList<Reference> References { get; }
    internal uint PrimaryItem { get; }

    private PaintFile(FileStream stream, byte[]? idat, Dictionary<uint, Item> items,
        Dictionary<uint, Location> locations, Dictionary<uint, IReadOnlyList<(int Index, bool Essential)>> associations,
        List<Property> properties, List<Reference> references, uint primaryItem)
    {
        _stream = stream;
        _length = stream.Length;
        _idat = idat;
        Items = items;
        Locations = locations;
        Associations = associations;
        Properties = properties;
        References = references;
        PrimaryItem = primaryItem;
    }

    /// <summary>Opens and parses the .paint file at <paramref name="path"/>; the caller disposes it after reading layers.</summary>
    /// <exception cref="InvalidDataException">The file is damaged, protected or not a Paint project Filee can read.</exception>
    public static PaintFile Open(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length < 16)
                throw Damaged("This is not a Microsoft Paint project (the file is too short).");
            return Parse(stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public void Dispose() => _stream.Dispose();

    private static PaintFile Parse(FileStream stream)
    {
        byte[]? meta = null;
        var sawFtyp = false;
        var length = stream.Length;
        var pos = 0L;
        var header = new byte[8];
        var large = new byte[8];
        Span<byte> headerSpan = header;
        Span<byte> largeSpan = large;
        while (pos + 8 <= length)
        {
            stream.Seek(pos, SeekOrigin.Begin);
            stream.ReadExactly(headerSpan);
            var size32 = BinaryPrimitives.ReadUInt32BigEndian(headerSpan);
            var type = Tag(headerSpan[4..]);
            long size;
            var headerSize = 8;
            if (size32 == 1)
            {
                stream.ReadExactly(largeSpan);
                size = checked((long)BinaryPrimitives.ReadUInt64BigEndian(largeSpan));
                headerSize = 16;
                if (size < 16)
                    throw Damaged("This Microsoft Paint project has a box shorter than its header.");
            }
            else if (size32 == 0)
            {
                size = length - pos;
                if (size < 8)
                    throw Damaged("This Microsoft Paint project has a box shorter than its header.");
            }
            else
            {
                size = size32;
                if (size < 8)
                    throw Damaged("This Microsoft Paint project has a box shorter than its header.");
            }
            if (size > length - pos)
                throw Damaged("This Microsoft Paint project is cut off: a box extends past the end of the file.");
            var body = size - headerSize;
            switch (type)
            {
                case "ftyp":
                    sawFtyp = true;
                    var ftyp = new byte[Math.Min(body, 256)];
                    stream.ReadExactly(ftyp);
                    CheckBrands(ftyp, body);
                    break;
                case "meta":
                    if (meta is not null)
                        throw Damaged("This Microsoft Paint project has more than one meta box.");
                    if (body > MaxMetaBytes)
                        throw Damaged("This Microsoft Paint project's metadata is too large to read.");
                    meta = new byte[body];
                    stream.ReadExactly(meta);
                    break;
                case "ipro":
                    throw Protected;
                default:
                    break;
            }
            pos += size;
        }
        if (pos != length)
            throw Damaged("This Microsoft Paint project has trailing bytes after its boxes.");
        if (!sawFtyp)
            throw new InvalidDataException("This is not a Microsoft Paint project (no HEIF file type box).");
        if (meta is null)
            throw Damaged("This Microsoft Paint project is cut off: it has no picture metadata.");
        return ParseMeta(stream, meta);
    }

    private static void CheckBrands(ReadOnlySpan<byte> ftyp, long bodyLength)
    {
        if (bodyLength < 8 || ftyp.Length < 8 || (bodyLength - 8) % 4 != 0)
            throw Damaged("This Microsoft Paint project has a damaged file type box.");
        var found = false;
        for (var i = 0; i + 4 <= ftyp.Length; i += 4)
        {
            if (i == 4)
                continue; // minor_version
            var brand = Tag(ftyp[i..(i + 4)]);
            if (brand is "mif1" or "miaf")
                found = true;
        }
        if (!found)
            throw new InvalidDataException("This .paint file is not a HEIF/MIAF container Filee can read.");
    }

    private static PaintFile ParseMeta(FileStream stream, byte[] meta)
    {
        if (meta.Length < 4)
            throw Damaged("This Microsoft Paint project has a damaged meta box.");
        if (meta[0] != 0 || meta[1] != 0 || meta[2] != 0 || meta[3] != 0)
            throw new InvalidDataException("This .paint file uses a meta box version Filee can't read.");
        var items = new Dictionary<uint, Item>();
        var locations = new Dictionary<uint, Location>();
        var associations = new Dictionary<uint, IReadOnlyList<(int Index, bool Essential)>>();
        var properties = new List<Property>();
        var references = new List<Reference>();
        byte[]? idat = null;
        uint? primary = null;
        var handler = false;
        var pos = 4;
        while (pos < meta.Length)
        {
            if (!TryBox(meta, ref pos, meta.Length, out var type, out var start, out var len))
                throw Damaged("This Microsoft Paint project has a damaged metadata box.");
            var data = meta.AsSpan(start, len);
            switch (type)
            {
                case "hdlr":
                    if (data.Length < 12)
                        throw Damaged("This Microsoft Paint project has a damaged handler box.");
                    if (Tag(data[8..12]) != "pict")
                        throw new InvalidDataException("This .paint file is not a picture project (its handler is not 'pict').");
                    handler = true;
                    break;
                case "pitm":
                    primary = ParsePitm(data);
                    break;
                case "iinf":
                    ParseIinf(data, items);
                    break;
                case "iloc":
                    ParseIloc(data, locations);
                    break;
                case "iprp":
                    ParseIprp(data, properties, associations);
                    break;
                case "iref":
                    ParseIref(data, references);
                    break;
                case "idat":
                    if (idat is not null)
                        throw Damaged("This Microsoft Paint project has more than one inline data box.");
                    idat = data.ToArray();
                    break;
                case "ipro":
                    throw Protected;
                default:
                    break;
            }
        }
        if (!handler)
            throw Damaged("This Microsoft Paint project has no picture handler.");
        if (primary is null)
            throw Damaged("This Microsoft Paint project has no primary picture.");
        if (items.Count == 0)
            throw Damaged("This Microsoft Paint project has no items.");
        if (!items.ContainsKey(primary.Value))
            throw Damaged("This Microsoft Paint project's primary item is missing.");
        foreach (var item in items.Values)
        {
            if (item.Protection != 0)
                throw Protected;
        }
        if (properties.Any(p => p.Type == "sinf"))
            throw Protected;
        foreach (var entry in associations)
        {
            foreach (var (index, _) in entry.Value)
            {
                if (index < 1 || index > properties.Count)
                    throw Damaged("This Microsoft Paint project refers to a missing item property.");
            }
        }
        return new PaintFile(stream, idat, items, locations, associations, properties, references, primary.Value);
    }

    private static uint ParsePitm(ReadOnlySpan<byte> data)
    {
        if (data.Length < 6)
            throw Damaged("This Microsoft Paint project has a damaged primary item box.");
        var version = data[0];
        if (version == 0)
            return BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
        if (version == 1 && data.Length >= 8)
            return BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        throw new InvalidDataException("This .paint file uses a primary item box version Filee can't read.");
    }

    private static void ParseIinf(ReadOnlySpan<byte> data, Dictionary<uint, Item> items)
    {
        if (data.Length < 6)
            throw Damaged("This Microsoft Paint project has a damaged item info box.");
        var version = data[0];
        var pos = 4;
        uint count;
        if (version == 0)
        {
            count = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
            pos += 2;
        }
        else if (version == 1 && data.Length >= 8)
        {
            count = BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
            pos += 4;
        }
        else
            throw new InvalidDataException("This .paint file uses an item info box version Filee can't read.");
        if (count > MaxItems)
            throw Damaged("This Microsoft Paint project lists too many items.");
        uint seen = 0;
        while (pos < data.Length)
        {
            if (!TryBox(data, ref pos, data.Length, out var type, out var start, out var len))
                throw Damaged("This Microsoft Paint project has a damaged item info entry.");
            if (type != "infe")
                continue;
            ParseInfe(data.Slice(start, len), items);
            seen++;
        }
        if (seen != count)
            throw Damaged("This Microsoft Paint project's item count does not match its entries.");
    }

    private static void ParseInfe(ReadOnlySpan<byte> data, Dictionary<uint, Item> items)
    {
        if (data.Length < 12)
            throw Damaged("This Microsoft Paint project has a damaged item info entry.");
        var version = data[0];
        uint id;
        ushort protection;
        string type;
        int nameStart;
        if (version == 2)
        {
            id = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
            protection = BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
            type = Tag(data[8..12]);
            nameStart = 12;
        }
        else if (version == 3 && data.Length >= 14)
        {
            id = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
            protection = BinaryPrimitives.ReadUInt16BigEndian(data[8..]);
            type = Tag(data[10..14]);
            nameStart = 14;
        }
        else
            throw new InvalidDataException("This .paint file uses an item info entry version Filee can't read.");
        if (id == 0 || items.ContainsKey(id))
            throw Damaged("This Microsoft Paint project has a missing or repeated item number.");
        var nameBytes = data[nameStart..];
        var nul = nameBytes.IndexOf((byte)0);
        if (nul >= 0)
            nameBytes = nameBytes[..nul];
        var name = Encoding.UTF8.GetString(nameBytes);
        if (name.Length > 1_000)
            name = name[..1_000];
        items.Add(id, new Item(id, type, name, protection));
    }

    private static void ParseIloc(ReadOnlySpan<byte> data, Dictionary<uint, Location> locations)
    {
        if (data.Length < 8)
            throw Damaged("This Microsoft Paint project has a damaged item location box.");
        var version = data[0];
        if (version > 2)
            throw new InvalidDataException("This .paint file uses an item location box version Filee can't read.");
        var offsetSize = data[4] >> 4;
        var lengthSize = data[4] & 0xF;
        var baseSize = data[5] >> 4;
        var indexSize = version >= 1 ? data[5] & 0xF : 0;
        if (!ValidSize(offsetSize) || !ValidSize(lengthSize) || !ValidSize(baseSize) || !ValidSize(indexSize))
            throw Damaged("This Microsoft Paint project's item locations use an unsupported field width.");
        var pos = 6;
        var wideCount = version == 2;
        uint count;
        if (wideCount)
        {
            Need(data, pos, 4);
            count = BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
            pos += 4;
        }
        else
        {
            Need(data, pos, 2);
            count = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
            pos += 2;
        }
        if (count > MaxItems)
            throw Damaged("This Microsoft Paint project lists too many item locations.");
        for (var n = 0; n < count; n++)
        {
            uint id;
            if (wideCount)
            {
                Need(data, pos, 4);
                id = BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
                pos += 4;
            }
            else
            {
                Need(data, pos, 2);
                id = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
                pos += 2;
            }
            var construction = 0;
            if (version >= 1)
            {
                Need(data, pos, 4);
                var raw = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
                if ((raw & 0xFFF0) != 0)
                    throw Damaged("This Microsoft Paint project has reserved bits set in an item location.");
                construction = raw & 0xF;
                pos += 4; // construction_method and data_reference_index
                if (construction > 1)
                    throw new InvalidDataException("This .paint file builds items in a way Filee can't read.");
                if (BinaryPrimitives.ReadUInt16BigEndian(data[(pos - 2)..]) != 0)
                    throw new InvalidDataException("This .paint file references external data, which Filee can't read.");
            }
            else
            {
                Need(data, pos, 2);
                if (BinaryPrimitives.ReadUInt16BigEndian(data[pos..]) != 0)
                    throw new InvalidDataException("This .paint file references external data, which Filee can't read.");
                pos += 2;
            }
            var baseOffset = ReadSized(data, ref pos, baseSize);
            Need(data, pos, 2);
            var extentCount = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
            pos += 2;
            if (extentCount > MaxItems)
                throw Damaged("This Microsoft Paint project has too many extents for one item.");
            var extents = new List<(long Offset, long Length)>(extentCount);
            long total = 0;
            for (var e = 0; e < extentCount; e++)
            {
                _ = ReadSized(data, ref pos, indexSize);
                var offset = ReadSized(data, ref pos, offsetSize);
                var length = ReadSized(data, ref pos, lengthSize);
                if (offset < 0 || length < 0 || offset > long.MaxValue - baseOffset)
                    throw Damaged("This Microsoft Paint project has an invalid item extent.");
                if (length > long.MaxValue - total)
                    throw Damaged("This Microsoft Paint project has too much item data.");
                total += length;
                extents.Add((baseOffset + offset, length));
            }
            if (locations.ContainsKey(id))
                throw Damaged("This Microsoft Paint project has a repeated item location.");
            locations.Add(id, new Location
            {
                ConstructionMethod = construction,
                BaseOffset = baseOffset,
                Extents = extents,
                TotalLength = total,
            });
        }
        if (pos != data.Length)
            throw Damaged("This Microsoft Paint project's item location box has unexpected bytes.");
    }

    private static void ParseIprp(ReadOnlySpan<byte> data, List<Property> properties,
        Dictionary<uint, IReadOnlyList<(int Index, bool Essential)>> associations)
    {
        var children = new List<(string Type, int Start, int Length)>();
        var pos = 0;
        while (pos < data.Length)
        {
            if (!TryBox(data, ref pos, data.Length, out var type, out var start, out var len))
                throw Damaged("This Microsoft Paint project has a damaged property box.");
            children.Add((type, start, len));
        }
        var propertiesFound = false;
        foreach (var child in children.Where(c => c.Type == "ipco"))
        {
            if (propertiesFound)
                throw Damaged("This Microsoft Paint project has more than one property list.");
            propertiesFound = true;
            var p = child.Start;
            var end = child.Start + child.Length;
            while (p < end)
            {
                if (!TryBox(data, ref p, end, out var type, out var start, out var len))
                    throw Damaged("This Microsoft Paint project has a damaged property.");
                if (properties.Count >= MaxProperties)
                    throw Damaged("This Microsoft Paint project lists too many properties.");
                properties.Add(new Property(type, data.Slice(start, len).ToArray()));
            }
        }
        foreach (var child in children.Where(c => c.Type == "ipma"))
            ParseIpma(data.Slice(child.Start, child.Length), properties.Count, associations);
    }

    private static void ParseIpma(ReadOnlySpan<byte> data, int propertyCount,
        Dictionary<uint, IReadOnlyList<(int Index, bool Essential)>> associations)
    {
        if (data.Length < 8)
            throw Damaged("This Microsoft Paint project has a damaged property association box.");
        var version = data[0];
        var flags = ((uint)data[1] << 16) | ((uint)data[2] << 8) | data[3];
        if (version > 1 || (flags & ~1u) != 0)
            throw new InvalidDataException("This .paint file uses a property association box version Filee can't read.");
        var pos = 4;
        var count = BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
        pos += 4;
        if (count > MaxItems)
            throw Damaged("This Microsoft Paint project lists too many property associations.");
        var wideAssociation = (flags & 1) != 0;
        for (var n = 0; n < count; n++)
        {
            uint id;
            if (version == 0)
            {
                Need(data, pos, 2);
                id = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
                pos += 2;
            }
            else
            {
                Need(data, pos, 4);
                id = BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
                pos += 4;
            }
            Need(data, pos, 1);
            var associationCount = data[pos++];
            if (associationCount > MaxAssociations)
                throw Damaged("This Microsoft Paint project has too many properties on one item.");
            var list = new List<(int Index, bool Essential)>(associationCount);
            for (var a = 0; a < associationCount; a++)
            {
                int value;
                if (wideAssociation)
                {
                    Need(data, pos, 2);
                    value = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
                    pos += 2;
                }
                else
                {
                    Need(data, pos, 1);
                    value = data[pos++];
                }
                var mask = wideAssociation ? 0x7FFF : 0x7F;
                var essential = (value & ~mask) != 0;
                var index = value & mask;
                if (index == 0 || index > propertyCount)
                    throw Damaged("This Microsoft Paint project refers to a missing item property.");
                list.Add((index, essential));
            }
            if (associations.ContainsKey(id))
                throw Damaged("This Microsoft Paint project repeats an item property list.");
            associations.Add(id, list);
        }
        if (pos != data.Length)
            throw Damaged("This Microsoft Paint project's property association box has unexpected bytes.");
    }

    private static void ParseIref(ReadOnlySpan<byte> data, List<Reference> references)
    {
        if (data.Length < 4)
            throw Damaged("This Microsoft Paint project has a damaged item reference box.");
        var version = data[0];
        if (version > 1)
            throw new InvalidDataException("This .paint file uses an item reference box version Filee can't read.");
        var pos = 4;
        var idSize = version == 0 ? 2 : 4;
        while (pos < data.Length)
        {
            if (!TryBox(data, ref pos, data.Length, out var type, out var start, out var len))
                throw Damaged("This Microsoft Paint project has a damaged item reference.");
            if (type is not ("dimg" or "cdsc"))
                continue;
            var body = data.Slice(start, len);
            if (body.Length < idSize + 2)
                throw Damaged("This Microsoft Paint project has a damaged item reference entry.");
            uint from;
            if (idSize == 2)
                from = BinaryPrimitives.ReadUInt16BigEndian(body);
            else
                from = BinaryPrimitives.ReadUInt32BigEndian(body);
            var count = BinaryPrimitives.ReadUInt16BigEndian(body[idSize..]);
            var expected = idSize + 2 + (long)count * idSize;
            if (expected != body.Length)
                throw Damaged("This Microsoft Paint project's item reference lists the wrong number of items.");
            if (count > MaxItems)
                throw Damaged("This Microsoft Paint project references too many items.");
            var to = new List<uint>(count);
            var q = idSize + 2;
            for (var i = 0; i < count; i++)
            {
                uint target = idSize == 2
                    ? BinaryPrimitives.ReadUInt16BigEndian(body[q..])
                    : BinaryPrimitives.ReadUInt32BigEndian(body[q..]);
                if (target == 0)
                    throw Damaged("This Microsoft Paint project references item zero.");
                to.Add(target);
                q += idSize;
            }
            references.Add(new Reference(type, from, to));
        }
    }

    /// <summary>The properties associated with an item, in their order.</summary>
    public IReadOnlyList<Property> PropertiesOf(uint itemId)
    {
        if (!Associations.TryGetValue(itemId, out var list))
            return [];
        var result = new List<Property>(list.Count);
        foreach (var (index, _) in list)
            result.Add(Properties[index - 1]);
        return result;
    }

    /// <summary>Reads one item's bytes, for the small overlay payload.</summary>
    public byte[] ReadItem(uint itemId, long maxBytes)
    {
        if (!Locations.TryGetValue(itemId, out var location))
            throw Damaged("This Microsoft Paint project is missing the data of one of its items.");
        ValidateLocation(location);
        var total = location.TotalLength;
        if (total > maxBytes || total > int.MaxValue)
            throw Damaged("This Microsoft Paint project's overlay is too large to read.");
        var result = new byte[total];
        var written = 0;
        foreach (var (offset, length) in location.Extents)
        {
            var span = result.AsSpan(written, (int)length);
            ReadExtent(location, offset, length, span);
            written += (int)length;
        }
        return result;
    }

    /// <summary>A stream over one item's compressed extents, without loading them all in memory.</summary>
    public Stream OpenItem(uint itemId)
    {
        if (!Locations.TryGetValue(itemId, out var location))
            throw Damaged("This Microsoft Paint project is missing the data of one of its items.");
        ValidateLocation(location);
        return new ExtentStream(_stream, location.ConstructionMethod == 1 ? _idat : null, location.Extents, location.TotalLength);
    }

    public long ItemLength(uint itemId)
    {
        if (!Locations.TryGetValue(itemId, out var location))
            throw Damaged("This Microsoft Paint project is missing the data of one of its items.");
        ValidateLocation(location);
        return location.TotalLength;
    }

    private void ValidateLocation(Location location)
    {
        if (location.ConstructionMethod == 1 && _idat is null)
            throw Damaged("This Microsoft Paint project puts item data inline but has no inline data box.");
        foreach (var (offset, length) in location.Extents)
        {
            if (offset < 0 || length < 0)
                throw Damaged("This Microsoft Paint project has an invalid item extent.");
            var limit = location.ConstructionMethod == 0 ? _length : _idat!.Length;
            if (offset > limit || length > limit - offset)
                throw Damaged("This Microsoft Paint project's item data extends past the end of the file.");
        }
    }

    private void ReadExtent(Location location, long offset, long length, Span<byte> destination)
    {
        if (location.ConstructionMethod == 0)
        {
            _stream.Seek(offset, SeekOrigin.Begin);
            _stream.ReadExactly(destination);
        }
        else
        {
            _idat.AsSpan((int)offset, (int)length).CopyTo(destination);
        }
    }

    private sealed class ExtentStream(FileStream file, byte[]? idat, IReadOnlyList<(long Offset, long Length)> extents,
        long length) : Stream
    {
        private int _extent;
        private long _inExtent;
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var total = 0;
            while (buffer.Length > 0 && _extent < extents.Count)
            {
                var (offset, length) = extents[_extent];
                var remaining = length - _inExtent;
                if (remaining == 0)
                {
                    _extent++;
                    _inExtent = 0;
                    continue;
                }
                var take = (int)Math.Min(buffer.Length, remaining);
                if (idat is not null)
                {
                    idat.AsSpan((int)(offset + _inExtent), take).CopyTo(buffer);
                }
                else
                {
                    file.Seek(offset + _inExtent, SeekOrigin.Begin);
                    var read = file.Read(buffer[..take]);
                    if (read == 0)
                        break;
                    take = read;
                }
                _inExtent += take;
                _position += take;
                total += take;
                buffer = buffer[take..];
            }
            return total;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    internal static string Tag(ReadOnlySpan<byte> bytes) => Encoding.ASCII.GetString(bytes);

    internal static bool TryBox(ReadOnlySpan<byte> data, ref int pos, int end, out string type, out int start, out int length)
    {
        type = "";
        start = 0;
        length = 0;
        if (pos + 8 > end)
            return false;
        var size = BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
        var header = 8;
        long full;
        if (size == 1)
        {
            if (pos + 16 > end)
                return false;
            full = (long)BinaryPrimitives.ReadUInt64BigEndian(data[(pos + 8)..]);
            header = 16;
        }
        else if (size == 0)
        {
            full = end - pos;
        }
        else
        {
            full = size;
        }
        if (full < header || full > end - pos)
            return false;
        type = Tag(data.Slice(pos + 4, 4));
        start = pos + header;
        length = (int)(full - header);
        pos += (int)full;
        return true;
    }

    private static long ReadSized(ReadOnlySpan<byte> data, ref int pos, int size)
    {
        Need(data, pos, size);
        long value = 0;
        for (var i = 0; i < size; i++)
            value = (value << 8) | data[pos + i];
        pos += size;
        if (value < 0)
            throw Damaged("This Microsoft Paint project has an item location out of range.");
        return value;
    }

    private static bool ValidSize(int size) => size is 0 or 4 or 8;

    private static void Need(ReadOnlySpan<byte> data, int pos, int count)
    {
        if (count < 0 || pos < 0 || pos > data.Length - count)
            throw Damaged("This Microsoft Paint project is cut off inside its metadata.");
    }

    internal static InvalidDataException Damaged(string message) => new(message);

    internal static readonly InvalidDataException Protected =
        new("This Microsoft Paint project is encrypted or protected, which Filee can't read.");
}
