// Reads classic desktop OneNote revision-store sections (.one) into the shared section model.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Filee.Engines.OneNote;

/// <summary>Bounds-checked little-endian reader over a slice of the section file.</summary>
internal ref struct OneNoteReader
{
    private readonly ReadOnlySpan<byte> _data;
    private int _offset;

    public OneNoteReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _offset = 0;
    }

    public int Remaining => _data.Length - _offset;
    public int Position => _offset;

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || count > _data.Length - _offset)
            throw new InvalidDataException("OneNote file is truncated or has an invalid structure.");
        var result = _data.Slice(_offset, count);
        _offset += count;
        return result;
    }

    public byte U8() => Take(1)[0];
    public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public ulong U64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
    public Guid Guid() => new(Take(16));
    public ReadOnlySpan<byte> Bytes(int count) => Take(count);
    public void Skip(int count) => Take(count);
    public ReadOnlySpan<byte> Rest() => _data[_offset..];

    public string Utf16(int characterCount)
    {
        if (characterCount < 0)
            throw new InvalidDataException("OneNote text length is invalid.");
        long byteCount = (long)characterCount * 2;
        if (byteCount > Remaining)
            throw new InvalidDataException("OneNote text is truncated.");
        return Encoding.Unicode.GetString(Take((int)byteCount));
    }

    public string StorageString() => Utf16(checked((int)U32()));
}

internal readonly record struct OneNoteCompactId(byte Value, uint GuidIndex)
{
    public static OneNoteCompactId Read(ref OneNoteReader reader)
    {
        var raw = reader.U32();
        return new((byte)(raw & 0xFF), raw >> 8);
    }
}

internal readonly record struct OneNoteExGuid(Guid Guid, uint Value)
{
    public bool IsNil => Guid == Guid.Empty && Value == 0;

    public static OneNoteExGuid Read(ref OneNoteReader reader)
    {
        var guid = reader.Guid();
        var value = reader.U32();
        return new(guid, value);
    }
}

internal readonly record struct OneNoteChunkRef(ulong Location, ulong Size, bool Nil, bool Zero)
{
    public bool IsNil => Nil;
    public bool IsValid => !Nil && !Zero;

    public static OneNoteChunkRef NilRef => new(0, 0, true, false);

    public ReadOnlySpan<byte> Resolve(byte[] file)
    {
        if (Nil || Zero || Location > (ulong)file.Length || Size > (ulong)file.Length - Location || Size > int.MaxValue)
            throw new InvalidDataException("OneNote file reference points outside the file.");
        return file.AsSpan((int)Location, (int)Size);
    }
}

internal enum OneNoteValueKind
{
    Empty,
    Bool,
    UInt8,
    UInt16,
    UInt32,
    UInt64,
    Bytes,
    ObjectId,
    ObjectIds,
    ObjectSpaceId,
    ObjectSpaceIds,
    ContextId,
    ContextIds,
    PropertyValues,
    PropertySet,
}

internal sealed class OneNotePropertyValue
{
    public OneNoteValueKind Kind { get; init; }
    public bool Bool { get; init; }
    public ulong Number { get; init; }
    public byte[]? Bytes { get; init; }
    public uint NestedPropertyId { get; init; }
    public List<OneNotePropertySet>? Sets { get; init; }
    public OneNotePropertySet? Set { get; init; }
}

internal readonly record struct OneNoteProperty(uint RawId, OneNotePropertyValue Value)
{
    public uint Id => RawId & 0x03FFFFFF;
    public int Type => (int)((RawId >> 26) & 0x1F);
    public bool RawBool => (RawId & 0x80000000) != 0;
}

internal sealed class OneNotePropertySet
{
    public List<OneNoteProperty> Values { get; } = [];

    public OneNotePropertyValue? Get(uint propertyId)
    {
        var id = propertyId & 0x03FFFFFF;
        foreach (var property in Values)
            if (property.Id == id)
                return property.Value;
        return null;
    }

    public int IndexOf(uint propertyId)
    {
        var id = propertyId & 0x03FFFFFF;
        for (var i = 0; i < Values.Count; i++)
            if (Values[i].Id == id)
                return i;
        return -1;
    }

    public static OneNotePropertySet Parse(ReadOnlySpan<byte> data)
    {
        var reader = new OneNoteReader(data);
        return Parse(ref reader, 0);
    }

    private static OneNotePropertySet Parse(ref OneNoteReader reader, int depth)
    {
        if (depth > 32)
            throw new InvalidDataException("OneNote property nesting is too deep.");
        var count = reader.U16();
        if (count > reader.Remaining / 4)
            throw new InvalidDataException("OneNote property count is invalid.");
        var ids = new uint[count];
        for (var i = 0; i < count; i++)
            ids[i] = reader.U32();
        var set = new OneNotePropertySet();
        foreach (var rawId in ids)
        {
            var type = (int)((rawId >> 26) & 0x1F);
            OneNotePropertyValue value;
            switch (type)
            {
                case 0x1: value = new() { Kind = OneNoteValueKind.Empty }; break;
                case 0x2: value = new() { Kind = OneNoteValueKind.Bool, Bool = (rawId & 0x80000000) != 0 }; break;
                case 0x3: value = new() { Kind = OneNoteValueKind.UInt8, Number = reader.U8() }; break;
                case 0x4: value = new() { Kind = OneNoteValueKind.UInt16, Number = reader.U16() }; break;
                case 0x5: value = new() { Kind = OneNoteValueKind.UInt32, Number = reader.U32() }; break;
                case 0x6: value = new() { Kind = OneNoteValueKind.UInt64, Number = reader.U64() }; break;
                case 0x7:
                    {
                        var length = reader.U32();
                        if (length > (uint)reader.Remaining)
                            throw new InvalidDataException("OneNote property data is truncated.");
                        value = new() { Kind = OneNoteValueKind.Bytes, Bytes = reader.Bytes((int)length).ToArray() };
                        break;
                    }
                case 0x8: value = new() { Kind = OneNoteValueKind.ObjectId }; break;
                case 0x9: value = new() { Kind = OneNoteValueKind.ObjectIds, Number = reader.U32() }; break;
                case 0xA: value = new() { Kind = OneNoteValueKind.ObjectSpaceId }; break;
                case 0xB: value = new() { Kind = OneNoteValueKind.ObjectSpaceIds, Number = reader.U32() }; break;
                case 0xC: value = new() { Kind = OneNoteValueKind.ContextId }; break;
                case 0xD: value = new() { Kind = OneNoteValueKind.ContextIds, Number = reader.U32() }; break;
                case 0x10:
                    {
                        var countSets = reader.U32();
                        var nestedId = reader.U32();
                        if (countSets > (uint)reader.Remaining / 2)
                            throw new InvalidDataException("OneNote property array is invalid.");
                        var sets = new List<OneNotePropertySet>((int)Math.Min(countSets, 1024));
                        for (var i = 0; i < countSets; i++)
                            sets.Add(Parse(ref reader, depth + 1));
                        value = new() { Kind = OneNoteValueKind.PropertyValues, NestedPropertyId = nestedId, Sets = sets };
                        break;
                    }
                case 0x11:
                    value = new() { Kind = OneNoteValueKind.PropertySet, Set = Parse(ref reader, depth + 1) };
                    break;
                default:
                    throw new InvalidDataException($"OneNote property type 0x{type:X} is not supported.");
            }
            set.Values.Add(new OneNoteProperty(rawId, value));
        }
        return set;
    }
}

internal sealed class OneNoteObjectPropSet
{
    public List<OneNoteCompactId> ObjectIds { get; } = [];
    public List<OneNoteCompactId> ObjectSpaceIds { get; } = [];
    public List<OneNoteCompactId> ContextIds { get; } = [];
    public OneNotePropertySet Properties { get; private set; } = new();
    public List<OneNoteProperty> Values => Properties.Values;

    public OneNotePropertyValue? Get(uint propertyId) => Properties.Get(propertyId);
    public int IndexOf(uint propertyId) => Properties.IndexOf(propertyId);

    public static OneNoteObjectPropSet Parse(ReadOnlySpan<byte> data)
    {
        var reader = new OneNoteReader(data);
        var result = new OneNoteObjectPropSet();
        var header = reader.U32();
        var count = (int)(header & 0xFFFFFF);
        var extended = (header & 0x40000000) != 0;
        var osidNotPresent = (header & 0x80000000) != 0;
        ReadIds(ref reader, count, result.ObjectIds);
        if (!osidNotPresent)
        {
            var osidHeader = reader.U32();
            var osidCount = (int)(osidHeader & 0xFFFFFF);
            var osidExtended = (osidHeader & 0x40000000) != 0;
            ReadIds(ref reader, osidCount, result.ObjectSpaceIds);
            if (osidExtended)
            {
                var contextHeader = reader.U32();
                var contextCount = (int)(contextHeader & 0xFFFFFF);
                ReadIds(ref reader, contextCount, result.ContextIds);
            }
        }
        else if (extended)
        {
            // The extended-stream bit has no meaning without the object-space stream.
        }
        result.Properties = OneNotePropertySet.Parse(reader.Rest());
        return result;
    }

    private static void ReadIds(ref OneNoteReader reader, int count, List<OneNoteCompactId> target)
    {
        if (count < 0 || count > reader.Remaining / 4)
            throw new InvalidDataException("OneNote object reference stream is invalid.");
        for (var i = 0; i < count; i++)
            target.Add(OneNoteCompactId.Read(ref reader));
    }
}

internal sealed class OneNoteGlobalIdTable
{
    private readonly Dictionary<uint, Guid> _map = [];

    public void Add(uint index, Guid guid) => _map[index] = guid;

    public Guid? GuidAt(uint index) => _map.TryGetValue(index, out var guid) ? guid : null;

    public OneNoteGlobalIdTable Clone()
    {
        var copy = new OneNoteGlobalIdTable();
        foreach (var pair in _map)
            copy._map[pair.Key] = pair.Value;
        return copy;
    }

    public void Merge(OneNoteGlobalIdTable other)
    {
        foreach (var pair in other._map)
            _map[pair.Key] = pair.Value;
    }

    public OneNoteExGuid Resolve(OneNoteCompactId id)
    {
        if (!_map.TryGetValue(id.GuidIndex, out var guid))
            throw new InvalidDataException("OneNote object reference uses an unknown identifier.");
        return new OneNoteExGuid(guid, id.Value);
    }

    public bool TryResolve(OneNoteCompactId id, out OneNoteExGuid result)
    {
        if (_map.TryGetValue(id.GuidIndex, out var guid))
        {
            result = new OneNoteExGuid(guid, id.Value);
            return true;
        }
        result = default;
        return false;
    }
}

internal readonly record struct OneNoteCellId(OneNoteExGuid ContextId, OneNoteExGuid ObjectSpaceId);

internal interface IOneNoteMapping
{
    OneNoteExGuid? ResolveObject(OneNoteCompactId id, int index);
    OneNoteCellId? ResolveObjectSpace(OneNoteCompactId id, int index);
    IEnumerable<OneNoteCellId> ObjectSpaces { get; }
}

internal sealed class OneNoteDesktopMapping(OneNoteGlobalIdTable table) : IOneNoteMapping
{
    public OneNoteExGuid? ResolveObject(OneNoteCompactId id, int index) =>
        table.TryResolve(id, out var result) ? result : null;

    public OneNoteCellId? ResolveObjectSpace(OneNoteCompactId id, int index) =>
        table.TryResolve(id, out var result) ? new OneNoteCellId(result, default) : null;

    public IEnumerable<OneNoteCellId> ObjectSpaces => [];
}

internal sealed class OneNoteObject
{
    public required uint JcId { get; init; }
    public required OneNoteObjectPropSet Props { get; init; }
    public required IOneNoteMapping Map { get; init; }
    public ReadOnlyMemory<byte>? FileData { get; init; }
    public string? FileExtension { get; init; }
}

internal sealed class OneNoteObjectSpace
{
    public required OneNoteExGuid Id { get; init; }
    public required OneNoteExGuid ContextId { get; init; }
    public Dictionary<uint, OneNoteExGuid> Roots { get; } = [];
    public Dictionary<OneNoteExGuid, OneNoteObject> Objects { get; } = [];

    public OneNoteExGuid? ContentRoot => Roots.TryGetValue(1, out var id) ? id : null;
    public OneNoteExGuid? MetadataRoot => Roots.TryGetValue(2, out var id) ? id : null;

    public OneNoteObject? GetObject(OneNoteExGuid id) => Objects.TryGetValue(id, out var obj) ? obj : null;
}

internal sealed class OneNoteFileNode
{
    public int Id { get; init; }
    public OneNoteChunkRef? DataRef { get; init; }
    public OneNoteNodeList? RefList { get; init; }
    public byte[] Payload { get; init; } = [];
}

internal sealed class OneNoteNodeList
{
    public List<OneNoteFileNode> Nodes { get; } = [];
}

internal sealed class OneNoteRevision
{
    public required OneNoteExGuid Id { get; init; }
    public required OneNoteExGuid ParentId { get; init; }
    public OneNoteExGuid? Context { get; init; }
    public required uint Role { get; init; }
    public Dictionary<uint, OneNoteExGuid> Roots { get; } = [];
    public Dictionary<OneNoteExGuid, OneNoteObject> Objects { get; } = [];
    public required OneNoteGlobalIdTable IdMap { get; init; }
}

/// <summary>Reads the revision store of a desktop OneNote section (.one) file.</summary>
internal sealed partial class OneNoteStore
{
    private static readonly Guid SectionFileType = new("7B5C52E4-D88C-4DA7-AEB1-5378D02996D3");
    private static readonly Guid FileFormat = new("109ADD3F-911B-49F5-A5D0-1791EDC8AED8");
    private static readonly Guid PackageStoreFormat = new("638DE92F-A6D4-4BC1-9A36-B3FC2511A5B7");
    private static readonly Guid FileDataHeader = new("BDE316E7-2665-4511-A4C4-8D4D0B7A9EAC");
    private static readonly Guid FileDataFooter = new("71FBA722-0F79-4A0B-BB13-899256426B24");
    private const ulong FragmentHeaderMagic = 0xA4567AB1F5F7F4C4;
    private const ulong FragmentFooterMagic = 0x8BC215C38233BA4B;
    private const int MaxListDepth = 32;

    private readonly byte[] _data;
    private readonly string? _baseDirectory;
    private readonly Dictionary<uint, int> _nodeCounts = [];
    private readonly HashSet<ulong> _visitedFragments = [];
    private readonly Dictionary<Guid, byte[]> _fileStore = [];
    private readonly Dictionary<OneNoteCellId, OneNoteObjectSpace> _spaces = [];
    private int _listDepth;
    private OneNoteCellId _rootCell;

    private OneNoteStore(byte[] data, string? baseDirectory)
    {
        _data = data;
        _baseDirectory = baseDirectory;
    }

    public static OneNoteStore Open(byte[] data, string? path = null)
    {
        if (data.Length < 1024)
            throw new InvalidDataException("The file is not a OneNote section.");
        var store = new OneNoteStore(data, path is null ? null : Path.GetDirectoryName(Path.GetFullPath(path)));
        store.Parse();
        return store;
    }

    public OneNoteObjectSpace? RootSpace => _spaces.TryGetValue(_rootCell, out var space) ? space : null;
    public IReadOnlyDictionary<OneNoteCellId, OneNoteObjectSpace> Spaces => _spaces;

    public OneNoteObjectSpace? FindSpace(OneNoteCellId id) => _spaces.TryGetValue(id, out var space) ? space : null;

    public ReadOnlySpan<byte> ReadRef(OneNoteChunkRef reference) => reference.Resolve(_data);

    private void Parse()
    {
        var fileType = new Guid(_data.AsSpan(0, 16));
        var legacy = new Guid(_data.AsSpan(32, 16));
        var format = new Guid(_data.AsSpan(48, 16));
        if (fileType != SectionFileType)
            throw new InvalidDataException("The file is not a OneNote .one section (it may be a table of contents or a packaged notebook).");
        if (format == PackageStoreFormat)
        {
            ParsePackagedStore(0);
            return;
        }
        if (format != FileFormat)
            throw new InvalidDataException("This OneNote file uses an unsupported format version.");
        if (legacy == Guid.Empty)
        {
            var logRef = ReadChunkRef64x32(_data, 160);
            if (logRef.IsValid)
            {
                var end = logRef.Location + logRef.Size;
                if (end <= (ulong)_data.Length && end + 64 <= (ulong)_data.Length &&
                    new Guid(_data.AsSpan((int)end + 48, 16)) == PackageStoreFormat)
                {
                    ParsePackagedStore((int)end);
                    return;
                }
            }
        }
        ParseDesktopStore();
    }

    private void ParseDesktopStore()
    {
        var logRef = ReadChunkRef64x32(_data, 160);
        var rootRef = ReadChunkRef64x32(_data, 172);
        if (logRef.IsValid)
            ParseTransactionLog(logRef);
        if (!rootRef.IsValid)
            throw new InvalidDataException("OneNote file has no revision store root.");

        var rootList = ParseNodeList(rootRef);
        ParseRootList(rootList);
        if (_spaces.Count == 0 || !_spaces.ContainsKey(_rootCell))
            throw new InvalidDataException("OneNote section has no data.");
    }

    private static uint U32At(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
    private static ulong U64At(byte[] data, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset, 8));

    private static OneNoteChunkRef ReadChunkRef64x32(byte[] data, int offset)
    {
        var stp = U64At(data, offset);
        var cb = U32At(data, offset + 8);
        var nil = stp == ulong.MaxValue && cb == 0;
        var zero = stp == 0 && cb == 0;
        return new(stp, cb, nil, zero);
    }

    private void ParseTransactionLog(OneNoteChunkRef firstRef)
    {
        var visited = new HashSet<ulong>();
        var current = firstRef;
        while (current.IsValid)
        {
            if (!visited.Add(current.Location))
                throw new InvalidDataException("OneNote transaction log is circular.");
            var span = current.Resolve(_data);
            if (span.Length < 12)
                throw new InvalidDataException("OneNote transaction log fragment is too small.");
            var entries = (span.Length - 12) / 8;
            var reader = new OneNoteReader(span);
            for (var i = 0; i < entries; i++)
            {
                var id = reader.U32();
                var count = reader.U32();
                if (id == 1)
                    continue;
                if (!_nodeCounts.TryGetValue(id, out var previous) || count > previous)
                    _nodeCounts[id] = (int)Math.Min(count, int.MaxValue);
            }
            var tail = new OneNoteReader(span[(span.Length - 12)..]);
            current = ReadChunkRef64x32(ref tail);
        }
    }

    private static OneNoteChunkRef ReadChunkRef64x32(ref OneNoteReader reader)
    {
        var stp = reader.U64();
        var cb = reader.U32();
        var nil = stp == ulong.MaxValue && cb == 0;
        var zero = stp == 0 && cb == 0;
        return new(stp, cb, nil, zero);
    }

    private OneNoteChunkRef ReadNodeChunkRef(ref OneNoteReader reader, int stpFormat, int cbFormat)
    {
        ulong rawStp;
        int stpBytes;
        switch (stpFormat)
        {
            case 0: rawStp = reader.U64(); stpBytes = 8; break;
            case 1: rawStp = reader.U32(); stpBytes = 4; break;
            case 2: rawStp = reader.U16(); stpBytes = 2; break;
            case 3: rawStp = reader.U32(); stpBytes = 4; break;
            default: throw new InvalidDataException("OneNote file pointer format is invalid.");
        }
        ulong rawCb;
        int cbBytes;
        switch (cbFormat)
        {
            case 0: rawCb = reader.U32(); cbBytes = 4; break;
            case 1: rawCb = reader.U64(); cbBytes = 8; break;
            case 2: rawCb = reader.U8(); cbBytes = 1; break;
            case 3: rawCb = reader.U16(); cbBytes = 2; break;
            default: throw new InvalidDataException("OneNote file length format is invalid.");
        }
        var stpMax = stpBytes == 8 ? ulong.MaxValue : (1UL << (stpBytes * 8)) - 1;
        var cbMax = cbBytes == 8 ? ulong.MaxValue : (1UL << (cbBytes * 8)) - 1;
        var nil = rawStp == stpMax && rawCb == 0;
        var zero = rawStp == 0 && rawCb == 0;
        var location = stpFormat >= 2 ? rawStp * 8 : rawStp;
        var size = cbFormat >= 2 ? rawCb * 8 : rawCb;
        if (location > ulong.MaxValue || size > ulong.MaxValue)
            throw new InvalidDataException("OneNote file pointer overflows.");
        return new(location, size, nil, zero);
    }

    private OneNoteNodeList ParseNodeList(OneNoteChunkRef firstRef)
    {
        if (++_listDepth > MaxListDepth)
            throw new InvalidDataException("OneNote file node lists are nested too deeply.");
        try
        {
            var result = new OneNoteNodeList();
            var expectedSequence = 0u;
            var listId = -1;
            var remaining = int.MaxValue;
            var current = firstRef;
            while (current.IsValid)
            {
                if (!_visitedFragments.Add(current.Location))
                    throw new InvalidDataException("OneNote file node list is referenced more than once.");
                var span = current.Resolve(_data);
                if (span.Length < 36)
                    throw new InvalidDataException("OneNote file node list fragment is too small.");
                var reader = new OneNoteReader(span);
                if (reader.U64() != FragmentHeaderMagic)
                    throw new InvalidDataException("OneNote file node list fragment has an invalid header.");
                var fragmentListId = reader.U32();
                if (listId < 0)
                {
                    listId = checked((int)fragmentListId);
                    if (_nodeCounts.TryGetValue(fragmentListId, out var count))
                        remaining = count;
                }
                else if (fragmentListId != (uint)listId)
                {
                    throw new InvalidDataException("OneNote file node list mixes fragments of different lists.");
                }
                var sequence = reader.U32();
                if (sequence != expectedSequence)
                    throw new InvalidDataException("OneNote file node list fragment sequence is invalid.");
                expectedSequence++;

                var nodeEnd = span.Length - 20;
                var footer = BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(span.Length - 8, 8));
                if (footer != FragmentFooterMagic)
                    throw new InvalidDataException("OneNote file node list fragment has an invalid footer.");

                var position = 16;
                while (position + 4 <= nodeEnd && remaining > 0)
                {
                    var firstLine = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(position, 4));
                    var nodeId = (int)(firstLine & 0x3FF);
                    var size = (int)((firstLine >> 10) & 0x1FFF);
                    var stpFormat = (int)((firstLine >> 23) & 0x3);
                    var cbFormat = (int)((firstLine >> 25) & 0x3);
                    var baseType = (int)((firstLine >> 27) & 0xF);
                    if (nodeId == 0)
                    {
                        position += 4;
                        continue;
                    }
                    if (size < 4 || position + size > nodeEnd)
                        throw new InvalidDataException("OneNote file node size is invalid.");
                    var nodeSpan = span.Slice(position, size);
                    position += size;
                    var nodeReader = new OneNoteReader(nodeSpan);
                    nodeReader.U32();
                    OneNoteChunkRef? dataRef = null;
                    OneNoteNodeList? refList = null;
                    if (baseType is 1 or 2)
                    {
                        var reference = ReadNodeChunkRef(ref nodeReader, stpFormat, cbFormat);
                        if (baseType == 1)
                            dataRef = reference;
                        else
                            refList = reference.IsValid ? ParseNodeList(reference) : new OneNoteNodeList();
                    }
                    else if (baseType != 0)
                    {
                        throw new InvalidDataException("OneNote file node has an invalid reference type.");
                    }
                    var payload = nodeReader.Rest().ToArray();
                    if (nodeId != 0x0FF)
                    {
                        result.Nodes.Add(new OneNoteFileNode { Id = nodeId, DataRef = dataRef, RefList = refList, Payload = payload });
                        if (remaining != int.MaxValue)
                            remaining--;
                    }
                    if (nodeId == 0x0FF)
                        break;
                }
                if (remaining != int.MaxValue)
                    _nodeCounts[(uint)listId] = remaining;
                var tail = new OneNoteReader(span.Slice(span.Length - 20, 12));
                current = ReadChunkRef64x32(ref tail);
            }
            return result;
        }
        finally
        {
            _listDepth--;
        }
    }

    private void ParseRootList(OneNoteNodeList list)
    {
        OneNoteExGuid? rootId = null;
        var spaceNodes = new List<OneNoteFileNode>();
        foreach (var node in list.Nodes)
        {
            switch (node.Id)
            {
                case 0x004:
                    {
                        var reader = new OneNoteReader(node.Payload);
                        rootId = OneNoteExGuid.Read(ref reader);
                        break;
                    }
                case 0x008:
                    spaceNodes.Add(node);
                    break;
                case 0x090:
                    ParseFileDataStore(node);
                    break;
                case 0x0B0:
                case 0x0B4:
                case 0x084:
                case 0x08C:
                    break;
                default:
                    break;
            }
        }
        if (rootId is not { } root)
            throw new InvalidDataException("OneNote section has no root object space.");
        _rootCell = new OneNoteCellId(root, default);
        foreach (var node in spaceNodes)
        {
            var reader = new OneNoteReader(node.Payload);
            var spaceId = OneNoteExGuid.Read(ref reader);
            var childList = node.RefList ?? throw new InvalidDataException("OneNote object space has no manifest list.");
            OneNoteFileNode? lastRevision = null;
            foreach (var child in childList.Nodes)
                if (child.Id == 0x010)
                    lastRevision = child;
            if (lastRevision?.RefList is null)
                throw new InvalidDataException("OneNote object space has no revisions.");
            var space = ParseRevisionManifestList(spaceId, lastRevision.RefList);
            _spaces[new OneNoteCellId(spaceId, default)] = space;
        }
    }

    private void ParseFileDataStore(OneNoteFileNode node)
    {
        if (node.RefList is null)
            return;
        foreach (var item in node.RefList.Nodes)
        {
            if (item.Id != 0x094 || item.DataRef is not { } dataRef)
                continue;
            var payload = new OneNoteReader(item.Payload);
            var guid = payload.Guid();
            var data = ReadFileDataObject(dataRef.Resolve(_data));
            _fileStore[guid] = data;
        }
    }

    private static byte[] ReadFileDataObject(ReadOnlySpan<byte> span)
    {
        if (span.Length < 52)
            throw new InvalidDataException("OneNote embedded file object is truncated.");
        if (new Guid(span[..16]) != FileDataHeader)
            throw new InvalidDataException("OneNote embedded file object has an invalid header.");
        if (new Guid(span[(span.Length - 16)..]) != FileDataFooter)
            throw new InvalidDataException("OneNote embedded file object has an invalid footer.");
        var reader = new OneNoteReader(span[(16)..]);
        var length = reader.U64();
        reader.U32();
        reader.U64();
        if (length > (ulong)reader.Remaining)
            throw new InvalidDataException("OneNote embedded file length is invalid.");
        return reader.Bytes((int)length).ToArray();
    }

    private OneNoteObjectSpace ParseRevisionManifestList(OneNoteExGuid spaceId, OneNoteNodeList list)
    {
        var revisions = new Dictionary<OneNoteExGuid, OneNoteRevision>();
        var labels = new Dictionary<(Guid? Context, uint Role), OneNoteExGuid>();
        var nodes = list.Nodes;
        var index = 0;
        if (index < nodes.Count && nodes[index].Id == 0x014)
            index++;
        while (index < nodes.Count)
        {
            var node = nodes[index];
            switch (node.Id)
            {
                case 0x05C:
                    {
                        var reader = new OneNoteReader(node.Payload);
                        var rid = OneNoteExGuid.Read(ref reader);
                        var role = reader.U32();
                        labels[(null, role)] = rid;
                        index++;
                        break;
                    }
                case 0x05D:
                    {
                        var reader = new OneNoteReader(node.Payload);
                        var rid = OneNoteExGuid.Read(ref reader);
                        var role = reader.U32();
                        var context = OneNoteExGuid.Read(ref reader);
                        labels[(context.Guid, role)] = rid;
                        index++;
                        break;
                    }
                case 0x01B:
                case 0x01E:
                case 0x01F:
                    {
                        var revision = ParseRevision(nodes, ref index, revisions);
                        revisions[revision.Id] = revision;
                        labels[(revision.Context?.Guid, revision.Role)] = revision.Id;
                        break;
                    }
                case 0x01C:
                case 0x08C:
                    index++;
                    break;
                default:
                    throw new InvalidDataException($"Unexpected OneNote node 0x{node.Id:X} in a revision manifest list.");
            }
        }
        if (!labels.TryGetValue((null, 1), out var activeId) || !revisions.TryGetValue(activeId, out var active))
            throw new InvalidDataException("OneNote object space has no active revision.");
        var chain = new List<OneNoteRevision>();
        var current = active;
        var guard = 0;
        while (current.ParentId is { IsNil: false } parentId)
        {
            chain.Add(current);
            if (!revisions.TryGetValue(parentId, out var parent) || ++guard > 1024)
                throw new InvalidDataException("OneNote revision dependency chain is invalid.");
            current = parent;
        }
        chain.Add(current);
        chain.Reverse();
        var space = new OneNoteObjectSpace { Id = spaceId, ContextId = default };
        foreach (var revision in chain)
        {
            foreach (var root in revision.Roots)
                space.Roots[root.Key] = root.Value;
            foreach (var obj in revision.Objects)
                space.Objects[obj.Key] = obj.Value;
        }
        return space;
    }

    private OneNoteRevision ParseRevision(List<OneNoteFileNode> nodes, ref int index, Dictionary<OneNoteExGuid, OneNoteRevision> revisions)
    {
        var start = nodes[index++];
        var reader = new OneNoteReader(start.Payload);
        OneNoteExGuid rid, parentId;
        uint role;
        OneNoteExGuid? context = null;
        if (start.Id == 0x01B)
        {
            rid = OneNoteExGuid.Read(ref reader);
            parentId = OneNoteExGuid.Read(ref reader);
            reader.U64();
            role = reader.U32();
            reader.U16();
        }
        else
        {
            rid = OneNoteExGuid.Read(ref reader);
            parentId = OneNoteExGuid.Read(ref reader);
            role = reader.U32();
            reader.U16();
            if (start.Id == 0x01F)
                context = OneNoteExGuid.Read(ref reader);
        }

        var idMap = new OneNoteGlobalIdTable();
        if (!parentId.IsNil)
        {
            if (!revisions.TryGetValue(parentId, out var parent))
                throw new InvalidDataException("OneNote revision depends on an undeclared revision.");
            idMap = parent.IdMap.Clone();
        }

        var revision = new OneNoteRevision { Id = rid, ParentId = parentId, Context = context, Role = role, IdMap = idMap };
        var globalTables = new List<OneNoteGlobalIdTable>();
        var advanced = true;
        while (index < nodes.Count)
        {
            var node = nodes[index];
            if (node.Id == 0x01C)
            {
                index++;
                break;
            }
            if (node.Id is 0x0B0 or 0x0B4)
            {
                if (node.Id == 0x0B0)
                {
                    index++;
                    if (node.RefList is not null)
                        ParseObjectGroup(node.RefList, revision, null);
                }
                else
                {
                    ParseObjectGroupFromList(nodes, ref index, revision, null);
                }
                if (index < nodes.Count && nodes[index].Id == 0x084)
                    index++;
                advanced = true;
            }
            else if (node.Id is 0x021 or 0x022)
            {
                if (!TryReadGlobalIdTable(nodes, ref index, parentId.IsNil ? null : revisions.GetValueOrDefault(parentId)?.IdMap, out var table))
                    throw new InvalidDataException("OneNote global identifier table is invalid.");
                revision.IdMap.Merge(table);
                globalTables.Add(table);
                while (index < nodes.Count)
                {
                    var next = nodes[index];
                    if (IsObjectDeclaration(next.Id))
                    {
                        var obj = ParseObjectDeclaration(next, revision.IdMap);
                        var id = table.Resolve(GetDeclarationCompactId(next));
                        revision.Objects[id] = obj;
                        index++;
                    }
                    else if (next.Id is 0x041 or 0x042)
                    {
                        ApplyObjectRevision(next, table, revision);
                        index++;
                    }
                    else if (next.Id == 0x084)
                    {
                        index++;
                    }
                    else
                    {
                        break;
                    }
                }
                advanced = true;
            }
            else if (node.Id == 0x05A)
            {
                var r = new OneNoteReader(node.Payload);
                var oid = OneNoteExGuid.Read(ref r);
                var rootRole = r.U32();
                revision.Roots[rootRole] = oid;
                index++;
                advanced = true;
            }
            else if (node.Id == 0x059)
            {
                var r = new OneNoteReader(node.Payload);
                var oid = OneNoteCompactId.Read(ref r);
                var rootRole = r.U32();
                if (globalTables.Count == 0)
                    throw new InvalidDataException("OneNote root reference has no identifier table.");
                revision.Roots[rootRole] = globalTables[^1].Resolve(oid);
                index++;
                advanced = true;
            }
            else if (node.Id is 0x084 or 0x08C)
            {
                index++;
                advanced = true;
            }
            else
            {
                throw new InvalidDataException($"Unexpected OneNote node 0x{node.Id:X} in a revision.");
            }
            if (!advanced)
                break;
            advanced = false;
        }
        return revision;
    }

    private static bool IsObjectDeclaration(int id) => id is 0x02D or 0x02E or 0x072 or 0x073 or 0x0A4 or 0x0A5 or 0x0C4 or 0x0C5;

    private static OneNoteCompactId GetDeclarationCompactId(OneNoteFileNode node)
    {
        var reader = new OneNoteReader(node.Payload);
        return OneNoteCompactId.Read(ref reader);
    }

    private bool TryReadGlobalIdTable(List<OneNoteFileNode> nodes, ref int index, OneNoteGlobalIdTable? parent, out OneNoteGlobalIdTable table)
    {
        table = new OneNoteGlobalIdTable();
        if (index >= nodes.Count || nodes[index].Id is not (0x021 or 0x022))
            return false;
        index++;
        while (index < nodes.Count)
        {
            var node = nodes[index++];
            switch (node.Id)
            {
                case 0x028:
                    return true;
                case 0x024:
                    {
                        var r = new OneNoteReader(node.Payload);
                        var tableIndex = r.U32();
                        var guid = r.Guid();
                        table.Add(tableIndex, guid);
                        break;
                    }
                case 0x025:
                    {
                        var r = new OneNoteReader(node.Payload);
                        var from = r.U32();
                        var to = r.U32();
                        if (parent?.GuidAt(from) is not { } guid)
                            throw new InvalidDataException("OneNote identifier table depends on a missing entry.");
                        table.Add(to, guid);
                        break;
                    }
                case 0x026:
                    {
                        var r = new OneNoteReader(node.Payload);
                        var fromStart = r.U32();
                        var count = r.U32();
                        var toStart = r.U32();
                        if (count > 0x100000)
                            throw new InvalidDataException("OneNote identifier table copy is too large.");
                        for (var i = 0u; i < count; i++)
                        {
                            if (parent?.GuidAt(fromStart + i) is not { } guid)
                                throw new InvalidDataException("OneNote identifier table depends on a missing entry.");
                            table.Add(toStart + i, guid);
                        }
                        break;
                    }
                default:
                    throw new InvalidDataException("OneNote global identifier table has an unexpected node.");
            }
        }
        return false;
    }

    private void ParseObjectGroup(OneNoteNodeList list, OneNoteRevision revision, OneNoteExGuid? unused)
    {
        var index = 0;
        ParseObjectGroupFromList(list.Nodes, ref index, revision, null);
    }

    private void ParseObjectGroupFromList(List<OneNoteFileNode> nodes, ref int index, OneNoteRevision revision, OneNoteGlobalIdTable? parent)
    {
        if (index >= nodes.Count || nodes[index].Id != 0x0B4)
            throw new InvalidDataException("OneNote object group has no start.");
        index++;
        if (!TryReadGlobalIdTable(nodes, ref index, parent, out var table))
            throw new InvalidDataException("OneNote object group has no identifier table.");
        while (index < nodes.Count)
        {
            var node = nodes[index];
            if (node.Id == 0x0B8)
            {
                index++;
                return;
            }
            if (node.Id == 0x08C)
            {
                index++;
                continue;
            }
            if (IsObjectDeclaration(node.Id))
            {
                var obj = ParseObjectDeclaration(node, table);
                var id = table.Resolve(GetDeclarationCompactId(node));
                revision.Objects[id] = obj;
                index++;
                continue;
            }
            throw new InvalidDataException($"Unexpected OneNote node 0x{node.Id:X} in an object group.");
        }
        throw new InvalidDataException("OneNote object group is truncated.");
    }

    private OneNoteObject ParseObjectDeclaration(OneNoteFileNode node, OneNoteGlobalIdTable table)
    {
        var reader = new OneNoteReader(node.Payload);
        switch (node.Id)
        {
            case 0x0A4:
            case 0x0A5:
            case 0x0C4:
            case 0x0C5:
                {
                    if (node.DataRef is not { } dataRef)
                        throw new InvalidDataException("OneNote object declaration has no property data.");
                    var props = OneNoteObjectPropSet.Parse(dataRef.Resolve(_data));
                    OneNoteCompactId.Read(ref reader);
                    var jcid = reader.U32();
                    reader.U8();
                    if (node.Id is 0x0A4 or 0x0C4)
                        reader.U8();
                    else
                        reader.U32();
                    if (node.Id is 0x0C4 or 0x0C5)
                        reader.Skip(16);
                    return new OneNoteObject { JcId = jcid, Props = props, Map = new OneNoteDesktopMapping(table) };
                }
            case 0x02D:
            case 0x02E:
                {
                    if (node.DataRef is not { } dataRef)
                        throw new InvalidDataException("OneNote object declaration has no property data.");
                    var props = OneNoteObjectPropSet.Parse(dataRef.Resolve(_data));
                    OneNoteCompactId.Read(ref reader);
                    var metadata = reader.U32();
                    var index = metadata & 0x3FF;
                    reader.Skip(2);
                    if (node.Id == 0x02D)
                        reader.U8();
                    else
                        reader.U32();
                    return new OneNoteObject { JcId = index | 0x20000u, Props = props, Map = new OneNoteDesktopMapping(table) };
                }
            case 0x072:
            case 0x073:
                {
                    var oid = OneNoteCompactId.Read(ref reader);
                    _ = oid;
                    var jcid = reader.U32();
                    if (node.Id == 0x072)
                        reader.U8();
                    else
                        reader.U32();
                    var reference = reader.StorageString();
                    var extension = reader.StorageString();
                    var bytes = ResolveFileData(reference);
                    return new OneNoteObject
                    {
                        JcId = jcid,
                        Props = new OneNoteObjectPropSet(),
                        Map = new OneNoteDesktopMapping(table),
                        FileData = bytes,
                        FileExtension = extension,
                    };
                }
            default:
                throw new InvalidDataException($"OneNote object declaration 0x{node.Id:X} is not supported.");
        }
    }

    private ReadOnlyMemory<byte>? ResolveFileData(string reference)
    {
        if (reference.StartsWith("<invfdo>", StringComparison.OrdinalIgnoreCase))
            return null;
        if (reference.StartsWith("<ifndf>", StringComparison.OrdinalIgnoreCase))
        {
            var id = reference["<ifndf>".Length..].Trim();
            if (Guid.TryParse(id, out var guid) && _fileStore.TryGetValue(guid, out var bytes))
                return bytes;
            return null;
        }
        if (reference.StartsWith("<file>", StringComparison.OrdinalIgnoreCase) && _baseDirectory is not null)
        {
            var name = reference["<file>".Length..].Trim();
            if (name.Length > 0 && name.IndexOfAny(['/', '\\']) < 0)
            {
                var path = Path.Combine(_baseDirectory, "onefiles", name);
                if (File.Exists(path))
                    return File.ReadAllBytes(path);
            }
        }
        return null;
    }

    private void ApplyObjectRevision(OneNoteFileNode node, OneNoteGlobalIdTable table, OneNoteRevision revision)
    {
        if (node.DataRef is not { } dataRef)
            throw new InvalidDataException("OneNote object revision has no property data.");
        var props = OneNoteObjectPropSet.Parse(dataRef.Resolve(_data));
        var reader = new OneNoteReader(node.Payload);
        var oid = OneNoteCompactId.Read(ref reader);
        if (node.Id == 0x041)
            reader.U8();
        else
            reader.U32();
        var id = table.Resolve(oid);
        if (!revision.Objects.TryGetValue(id, out var existing))
            throw new InvalidDataException("OneNote object revision has no declared object.");
        revision.Objects[id] = new OneNoteObject { JcId = existing.JcId, Props = props, Map = new OneNoteDesktopMapping(table), FileData = existing.FileData, FileExtension = existing.FileExtension };
    }
}
