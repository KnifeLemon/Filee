// Reads newer packaged OneNote sections (FSSHTTPB container) into the shared section model.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.OneNote;

internal sealed partial class OneNoteStore
{
    private const uint DataElementPackageType = 0x15;
    private const uint DataElementType = 0x01;
    private const uint OneNotePackagingType = 0x7A;
    private const uint ObjectDataBlobType = 0x02;
    private const uint ObjectGroupDataBlobType = 0x05;
    private const uint StorageManifestRootType = 0x07;
    private const uint RevisionManifestRootType = 0x0A;
    private const uint CellManifestType = 0x0B;
    private const uint StorageManifestType = 0x0C;
    private const uint StorageIndexRevisionMappingType = 0x0D;
    private const uint StorageIndexCellMappingType = 0x0E;
    private const uint StorageIndexManifestMappingType = 0x11;
    private const uint DataElementPackageObjectType = 0x15;
    private const uint ObjectGroupDataObjectType = 0x16;
    private const uint ObjectGroupObjectType = 0x18;
    private const uint RevisionManifestGroupReferenceType = 0x19;
    private const uint RevisionManifestType = 0x1A;
    private const uint ObjectGroupBlobReferenceType = 0x1C;
    private const uint ObjectGroupDeclarationType = 0x1D;
    private const uint ObjectGroupDataType = 0x1E;
    private const uint ObjectGroupDataExcludedType = 0x03;
    private const uint ObjectGroupMetadataType = 0x78;
    private const uint ObjectGroupMetadataBlockType = 0x79;

    private static readonly Guid HeaderRootId = new("1A5A319C-C26B-41AA-B9C5-9BD8C44E07D4");
    private static readonly Guid DataRootId = new("84DEFAB9-AAA3-4A0D-A3A8-520C77AC7073");
    private static readonly Guid RevisionRootId = new("4A3717F8-1C14-49E7-9526-81D942DE1741");
    private static readonly Guid SectionSchema = new("1F937CB4-B26F-445F-B9F8-17E20160E461");

    private sealed class FssReader(byte[] data, int start, int end)
    {
        private int _position = start;
        public int Position => _position;
        public int Remaining => end - _position;

        private void Require(int count)
        {
            if (count < 0 || count > end - _position)
                throw new InvalidDataException("OneNote packaged store is truncated.");
        }

        public byte PeekU8()
        {
            Require(1);
            return data[_position];
        }

        public ushort PeekU16()
        {
            Require(2);
            return BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(_position, 2));
        }

        public byte U8()
        {
            Require(1);
            return data[_position++];
        }

        public ushort U16()
        {
            Require(2);
            var value = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(_position, 2));
            _position += 2;
            return value;
        }

        public uint U32()
        {
            Require(4);
            var value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(_position, 4));
            _position += 4;
            return value;
        }

        public ulong U64()
        {
            Require(8);
            var value = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(_position, 8));
            _position += 8;
            return value;
        }

        public Guid Guid()
        {
            Require(16);
            var value = new Guid(data.AsSpan(_position, 16));
            _position += 16;
            return value;
        }

        public ReadOnlyMemory<byte> Memory(int length)
        {
            Require(length);
            var result = new ReadOnlyMemory<byte>(data, _position, length);
            _position += length;
            return result;
        }

        public ulong CompactU64()
        {
            var first = PeekU8();
            if (first == 0)
            {
                _position++;
                return 0;
            }
            if ((first & 1) != 0)
                return (ulong)(U8() >> 1);
            if ((first & 2) != 0)
                return (ulong)(U16() >> 2);
            if ((first & 4) != 0)
                return ReadLe(3) >> 3;
            if ((first & 8) != 0)
                return ReadLe(4) >> 4;
            if ((first & 16) != 0)
                return ReadLe(5) >> 5;
            if ((first & 32) != 0)
                return ReadLe(6) >> 6;
            if ((first & 64) != 0)
                return ReadLe(7) >> 7;
            if ((first & 128) != 0)
            {
                _position++;
                return U64();
            }
            throw new InvalidDataException("OneNote packaged store has an invalid compact integer.");
        }

        private ulong ReadLe(int count)
        {
            Require(count);
            ulong value = 0;
            for (var i = 0; i < count; i++)
                value |= (ulong)data[_position + i] << (8 * i);
            _position += count;
            return value;
        }

        public OneNoteExGuid ExGuid()
        {
            var first = U8();
            if (first == 0)
                return default;
            if ((first & 7) == 4)
            {
                var guid = Guid();
                return new OneNoteExGuid(guid, (uint)(first >> 3));
            }
            if ((first & 0x3F) == 0x20)
            {
                var second = U8();
                var value = ((uint)second << 2) | (uint)(first >> 6);
                return new OneNoteExGuid(Guid(), value);
            }
            if ((first & 0x7F) == 0x40)
            {
                var second = U16();
                var value = ((uint)second << 1) | (uint)(first >> 7);
                return new OneNoteExGuid(Guid(), value);
            }
            if (first == 128)
            {
                var value = U32();
                return new OneNoteExGuid(Guid(), value);
            }
            throw new InvalidDataException("OneNote packaged store has an invalid extended GUID.");
        }

        public List<OneNoteExGuid> ExGuidArray()
        {
            var count = CompactU64();
            if (count > (ulong)Remaining)
                throw new InvalidDataException("OneNote packaged store array is invalid.");
            var result = new List<OneNoteExGuid>((int)Math.Min(count, 1024));
            for (var i = 0ul; i < count; i++)
                result.Add(ExGuid());
            return result;
        }

        public OneNoteCellId CellId() => new(ExGuid(), ExGuid());

        public List<OneNoteCellId> CellIdArray()
        {
            var count = CompactU64();
            if (count > (ulong)Remaining)
                throw new InvalidDataException("OneNote packaged store cell array is invalid.");
            var result = new List<OneNoteCellId>((int)Math.Min(count, 1024));
            for (var i = 0ul; i < count; i++)
                result.Add(CellId());
            return result;
        }
    }

    private readonly record struct FssHeader(bool Compound, uint Type, ulong Length);

    private readonly record struct FssSerial(Guid Guid, ulong Value)
    {
        public bool IsNil => Guid == Guid.Empty && Value == 0;
    }

    private sealed class FssPackage
    {
        public Dictionary<OneNoteExGuid, FssStorageIndex> StorageIndexes { get; } = [];
        public Dictionary<OneNoteExGuid, FssStorageManifest> StorageManifests { get; } = [];
        public Dictionary<OneNoteExGuid, OneNoteExGuid> CellManifests { get; } = [];
        public Dictionary<OneNoteExGuid, FssRevisionManifest> RevisionManifests { get; } = [];
        public Dictionary<OneNoteExGuid, FssObjectGroup> ObjectGroups { get; } = [];
        public Dictionary<OneNoteExGuid, ReadOnlyMemory<byte>> Blobs { get; } = [];
    }

    private sealed class FssStorageIndex
    {
        public List<(OneNoteExGuid Id, FssSerial Serial)> ManifestMappings { get; } = [];
        public Dictionary<OneNoteCellId, FssCellMapping> CellMappings { get; } = [];
        public Dictionary<OneNoteExGuid, FssRevisionMapping> RevisionMappings { get; } = [];
    }

    private sealed record FssCellMapping(OneNoteCellId CellId, OneNoteExGuid Id, FssSerial Serial);
    private sealed record FssRevisionMapping(OneNoteExGuid RevisionMapping, FssSerial Serial);

    private sealed class FssStorageManifest
    {
        public Guid Id { get; init; }
        public Dictionary<OneNoteExGuid, OneNoteCellId> Roots { get; } = [];
    }

    private sealed class FssRevisionManifest
    {
        public OneNoteExGuid RevId { get; init; }
        public OneNoteExGuid BaseRevId { get; init; }
        public List<(OneNoteExGuid RootId, OneNoteExGuid ObjectId)> RootDeclares { get; } = [];
        public List<OneNoteExGuid> GroupReferences { get; } = [];
    }

    private sealed class FssObjectGroup
    {
        public List<FssDeclaration> Declarations { get; } = [];
        public List<FssGroupData> Objects { get; } = [];
    }

    private sealed class FssDeclaration
    {
        public required OneNoteExGuid ObjectId { get; init; }
        public required ulong PartitionId { get; init; }
        public OneNoteExGuid BlobId { get; init; }
        public bool IsBlob { get; init; }
    }

    private enum FssDataKind
    {
        Object,
        ObjectExcluded,
        BlobReference,
    }

    private sealed class FssGroupData
    {
        public required FssDataKind Kind { get; init; }
        public List<OneNoteExGuid> Group { get; init; } = [];
        public List<OneNoteCellId> Cells { get; init; } = [];
        public ReadOnlyMemory<byte> Data { get; init; }
        public OneNoteExGuid Blob { get; init; }
    }

    private sealed class OneNotePackagedMapping : IOneNoteMapping
    {
        private readonly Dictionary<OneNoteCompactId, List<(int Index, OneNoteExGuid Value)>> _objects = [];
        private readonly Dictionary<OneNoteCompactId, List<(int Index, OneNoteCellId Value)>> _spaces = [];
        private int _objectIndex;
        private int _spaceIndex;

        public void AddObject(OneNoteCompactId id, OneNoteExGuid value)
        {
            if (!_objects.TryGetValue(id, out var list))
                _objects[id] = list = [];
            list.Add((_objectIndex++, value));
        }

        public void AddSpace(OneNoteCompactId id, OneNoteCellId value)
        {
            if (!_spaces.TryGetValue(id, out var list))
                _spaces[id] = list = [];
            list.Add((_spaceIndex++, value));
        }

        public OneNoteExGuid? ResolveObject(OneNoteCompactId id, int index)
        {
            if (!_objects.TryGetValue(id, out var list))
                return null;
            if (list.Count == 1)
                return list[0].Value;
            foreach (var entry in list)
                if (entry.Index == index)
                    return entry.Value;
            return null;
        }

        public OneNoteCellId? ResolveObjectSpace(OneNoteCompactId id, int index)
        {
            if (!_spaces.TryGetValue(id, out var list))
                return null;
            if (list.Count == 1)
                return list[0].Value;
            foreach (var entry in list)
                if (entry.Index == index)
                    return entry.Value;
            return null;
        }

        public IEnumerable<OneNoteCellId> ObjectSpaces =>
            _spaces.Values.SelectMany(list => list.Select(entry => entry.Value)).Distinct();
    }

    private void ParsePackagedStore(int packagingOffset)
    {
        var reader = new FssReader(_data, packagingOffset, _data.Length);
        var fileType = reader.Guid();
        reader.Guid();
        var legacy = reader.Guid();
        var format = reader.Guid();
        if (fileType != SectionFileType || format != PackageStoreFormat)
            throw new InvalidDataException("The file is not a OneNote packaged section.");
        if (legacy == Guid.Empty && packagingOffset == 0)
        {
            // A packaged file may keep a zero legacy version; nothing else to read here.
        }
        if (reader.U32() != 0)
            throw new InvalidDataException("OneNote packaged store has invalid padding.");

        var packageHeader = ReadHeader32(reader);
        if (packageHeader.Type != OneNotePackagingType)
            throw new InvalidDataException("OneNote packaged store has an invalid package header.");

        var storageIndexId = reader.ExGuid();
        var schema = reader.Guid();
        if (schema != SectionSchema)
            throw new InvalidDataException("This OneNote file is not a section.");

        var package = ParseDataElementPackage(ref reader);
        ReadEnd16(reader, OneNotePackagingType);

        var storageIndex = package.StorageIndexes.TryGetValue(storageIndexId, out var selectedIndex)
            ? selectedIndex
            : package.StorageIndexes.Values.FirstOrDefault()
              ?? throw new InvalidDataException("OneNote packaged store has no storage index.");
        var storageManifest = package.StorageManifests.Values.FirstOrDefault()
            ?? throw new InvalidDataException("OneNote packaged store has no storage manifest.");

        var dataRootCell = storageManifest.Roots.TryGetValue(new OneNoteExGuid(DataRootId, 2), out var rootCell)
            ? rootCell
            : throw new InvalidDataException("OneNote section has no data root.");
        var revisionCache = new Dictionary<OneNoteCellId, FssRevision>();
        var (rootId, rootSpace) = ParsePackagedSpace(dataRootCell, storageIndex, package, revisionCache);
        _rootCell = rootId;
        _spaces[rootId] = rootSpace;

        var visited = new HashSet<OneNoteCellId> { rootId };
        var pending = new Queue<OneNoteCellId>(rootSpace.Objects.Values
            .SelectMany(obj => obj.Map.ObjectSpaces));
        while (pending.Count > 0)
        {
            var cellId = pending.Dequeue();
            if (!visited.Add(cellId))
                continue;
            if (!storageIndex.CellMappings.TryGetValue(cellId, out var mapping))
                continue;
            if (mapping.Id.IsNil)
                continue;
            var (id, space) = ParsePackagedSpace(mapping.CellId, storageIndex, package, revisionCache);
            _spaces[id] = space;
            visited.Add(id);
            foreach (var child in space.Objects.Values.SelectMany(obj => obj.Map.ObjectSpaces))
                if (!visited.Contains(child))
                    pending.Enqueue(child);
        }
    }

    private sealed class FssRevision
    {
        public Dictionary<uint, OneNoteExGuid> Roots { get; init; } = [];
        public Dictionary<OneNoteExGuid, OneNoteObject> Objects { get; init; } = [];
    }

    private static FssHeader ReadHeader16(FssReader reader)
    {
        var data = reader.U16();
        if ((data & 3) != 0)
            throw new InvalidDataException("OneNote packaged store has an invalid 16-bit object header.");
        var compound = (data & 4) != 0;
        var type = (uint)((data >> 3) & 0x3F);
        var length = (ulong)(data >> 9);
        return new FssHeader(compound, type, length);
    }

    private static FssHeader ReadHeader32(FssReader reader)
    {
        var data = reader.U32();
        if ((data & 3) != 2)
            throw new InvalidDataException("OneNote packaged store has an invalid 32-bit object header.");
        var compound = (data & 4) != 0;
        var type = (data >> 3) & 0x3FFFu;
        var length = (ulong)(data >> 17);
        if (length == 0x7FFF)
            length = reader.CompactU64();
        return new FssHeader(compound, type, length);
    }

    private static FssHeader ReadHeader(FssReader reader) =>
        (reader.PeekU8() & 3) switch
        {
            0 => ReadHeader16(reader),
            2 => ReadHeader32(reader),
            _ => throw new InvalidDataException("OneNote packaged store has an invalid object header."),
        };

    private static bool HasEnd(FssReader reader, uint type)
    {
        var first = reader.PeekU8();
        if ((first & 3) == 1)
            return (first >> 2) == type;
        if ((first & 3) == 3 && type <= 0x3FFF)
            return (reader.PeekU16() >> 2) == type;
        return false;
    }

    private static void ReadEnd(FssReader reader, uint type)
    {
        var first = reader.PeekU8();
        if ((first & 3) == 1)
        {
            var data = reader.U8();
            if ((data >> 2) != type)
                throw new InvalidDataException("OneNote packaged store has an unexpected end header.");
            return;
        }
        if ((first & 3) == 3)
        {
            var data = reader.U16();
            if ((data >> 2) != type)
                throw new InvalidDataException("OneNote packaged store has an unexpected end header.");
            return;
        }
        throw new InvalidDataException("OneNote packaged store has an invalid end header.");
    }

    private static void ReadEnd16(FssReader reader, uint type)
    {
        var data = reader.U16();
        if ((data & 3) != 3 || (data >> 2) != type)
            throw new InvalidDataException("OneNote packaged store has an invalid end header.");
    }

    private static FssSerial ReadSerial(FssReader reader)
    {
        var type = reader.U8();
        if (type == 0)
            return default;
        var guid = reader.Guid();
        var serial = reader.U64();
        return new FssSerial(guid, serial);
    }

    private static FssPackage ParseDataElementPackage(ref FssReader reader)
    {
        var header = ReadHeader16(reader);
        if (header.Type != DataElementPackageType)
            throw new InvalidDataException("OneNote packaged store has an unexpected package element.");
        if (reader.U8() != 0)
            throw new InvalidDataException("OneNote packaged store has invalid padding.");
        var package = new FssPackage();
        while (!HasEnd(reader, DataElementPackageType))
            ParseDataElement(ref reader, package);
        ReadEnd(reader, DataElementPackageType);
        return package;
    }

    private static void ParseDataElement(ref FssReader reader, FssPackage package)
    {
        var header = ReadHeader16(reader);
        if (header.Type != DataElementType)
            throw new InvalidDataException("OneNote packaged store has an invalid data element.");
        var id = reader.ExGuid();
        _ = ReadSerial(reader);
        var elementType = reader.CompactU64();
        switch (elementType)
        {
            case 0x01: package.StorageIndexes[id] = ParseStorageIndex(ref reader); break;
            case 0x02: package.StorageManifests[id] = ParseStorageManifest(ref reader); break;
            case 0x03: package.CellManifests[id] = ParseCellManifest(ref reader); break;
            case 0x04: package.RevisionManifests[id] = ParseRevisionManifest(ref reader); break;
            case 0x05: package.ObjectGroups[id] = ParseObjectGroup(ref reader); break;
            case 0x06: ParseDataElementFragment(ref reader); break;
            case 0x0A: package.Blobs[id] = ParseObjectDataBlob(ref reader); break;
            default:
                throw new InvalidDataException($"OneNote packaged store element type 0x{elementType:X} is not supported.");
        }
    }

    private static FssStorageIndex ParseStorageIndex(ref FssReader reader)
    {
        var index = new FssStorageIndex();
        while (!HasEnd(reader, DataElementType))
        {
            var header = ReadHeader16(reader);
            switch (header.Type)
            {
                case StorageIndexManifestMappingType:
                    index.ManifestMappings.Add((reader.ExGuid(), ReadSerial(reader)));
                    break;
                case StorageIndexCellMappingType:
                    {
                        var cell = reader.CellId();
                        var id = reader.ExGuid();
                        var serial = ReadSerial(reader);
                        index.CellMappings[cell] = new FssCellMapping(cell, id, serial);
                        break;
                    }
                case StorageIndexRevisionMappingType:
                    {
                        var id = reader.ExGuid();
                        var mapping = reader.ExGuid();
                        index.RevisionMappings[id] = new FssRevisionMapping(mapping, ReadSerial(reader));
                        break;
                    }
                default:
                    throw new InvalidDataException("OneNote packaged storage index has an unexpected entry.");
            }
        }
        ReadEnd(reader, DataElementType);
        return index;
    }

    private static FssStorageManifest ParseStorageManifest(ref FssReader reader)
    {
        var header = ReadHeader16(reader);
        if (header.Type != StorageManifestType)
            throw new InvalidDataException("OneNote packaged store has an invalid storage manifest.");
        var manifest = new FssStorageManifest { Id = reader.Guid() };
        while (!HasEnd(reader, DataElementType))
        {
            var rootHeader = ReadHeader16(reader);
            if (rootHeader.Type != StorageManifestRootType)
                throw new InvalidDataException("OneNote packaged storage manifest has an unexpected entry.");
            var root = reader.ExGuid();
            manifest.Roots[root] = reader.CellId();
        }
        ReadEnd(reader, DataElementType);
        return manifest;
    }

    private static OneNoteExGuid ParseCellManifest(ref FssReader reader)
    {
        var header = ReadHeader16(reader);
        if (header.Type != CellManifestType)
            throw new InvalidDataException("OneNote packaged store has an invalid cell manifest.");
        var id = reader.ExGuid();
        ReadEnd(reader, DataElementType);
        return id;
    }

    private static FssRevisionManifest ParseRevisionManifest(ref FssReader reader)
    {
        var header = ReadHeader16(reader);
        if (header.Type != RevisionManifestType)
            throw new InvalidDataException("OneNote packaged store has an invalid revision manifest.");
        var manifest = new FssRevisionManifest { RevId = reader.ExGuid(), BaseRevId = reader.ExGuid() };
        while (!HasEnd(reader, DataElementType))
        {
            var child = ReadHeader16(reader);
            switch (child.Type)
            {
                case RevisionManifestRootType:
                    manifest.RootDeclares.Add((reader.ExGuid(), reader.ExGuid()));
                    break;
                case RevisionManifestGroupReferenceType:
                    manifest.GroupReferences.Add(reader.ExGuid());
                    break;
                default:
                    throw new InvalidDataException("OneNote packaged revision manifest has an unexpected entry.");
            }
        }
        ReadEnd(reader, DataElementType);
        return manifest;
    }

    private static FssObjectGroup ParseObjectGroup(ref FssReader reader)
    {
        var group = new FssObjectGroup();
        var declarationHeader = ReadHeader(reader);
        if (declarationHeader.Type != ObjectGroupDeclarationType)
            throw new InvalidDataException("OneNote packaged object group has no declaration block.");
        while (!HasEnd(reader, ObjectGroupDeclarationType))
        {
            var item = ReadHeader(reader);
            if (item.Type == ObjectGroupObjectType)
            {
                group.Declarations.Add(new FssDeclaration
                {
                    ObjectId = reader.ExGuid(),
                    PartitionId = reader.CompactU64(),
                });
                _ = reader.CompactU64();
                _ = reader.CompactU64();
                _ = reader.CompactU64();
            }
            else if (item.Type == ObjectGroupDataBlobType)
            {
                var objectId = reader.ExGuid();
                var blobId = reader.ExGuid();
                var partition = reader.CompactU64();
                _ = reader.CompactU64();
                _ = reader.CompactU64();
                group.Declarations.Add(new FssDeclaration { ObjectId = objectId, PartitionId = partition, BlobId = blobId, IsBlob = true });
            }
            else
            {
                throw new InvalidDataException("OneNote packaged object group has an unexpected declaration.");
            }
        }
        ReadEnd(reader, ObjectGroupDeclarationType);

        var dataHeader = ReadHeader(reader);
        if (dataHeader.Type == ObjectGroupMetadataBlockType)
        {
            while (!HasEnd(reader, ObjectGroupMetadataBlockType))
            {
                var metadata = ReadHeader32(reader);
                if (metadata.Type != ObjectGroupMetadataType)
                    throw new InvalidDataException("OneNote packaged object group has invalid metadata.");
                _ = reader.CompactU64();
            }
            ReadEnd(reader, ObjectGroupMetadataBlockType);
            dataHeader = ReadHeader(reader);
        }
        if (dataHeader.Type != ObjectGroupDataType)
            throw new InvalidDataException("OneNote packaged object group has no data block.");

        while (!HasEnd(reader, ObjectGroupDataType))
        {
            var item = ReadHeader(reader);
            switch (item.Type)
            {
                case ObjectGroupDataExcludedType:
                    group.Objects.Add(new FssGroupData
                    {
                        Kind = FssDataKind.ObjectExcluded,
                        Group = reader.ExGuidArray(),
                        Cells = reader.CellIdArray(),
                    });
                    _ = reader.CompactU64();
                    break;
                case ObjectGroupDataObjectType:
                    {
                        var references = reader.ExGuidArray();
                        var cells = reader.CellIdArray();
                        var size = reader.CompactU64();
                        if (size > (ulong)reader.Remaining)
                            throw new InvalidDataException("OneNote packaged object data is truncated.");
                        group.Objects.Add(new FssGroupData
                        {
                            Kind = FssDataKind.Object,
                            Group = references,
                            Cells = cells,
                            Data = reader.Memory((int)size),
                        });
                        break;
                    }
                case ObjectGroupBlobReferenceType:
                    group.Objects.Add(new FssGroupData
                    {
                        Kind = FssDataKind.BlobReference,
                        Group = reader.ExGuidArray(),
                        Cells = reader.CellIdArray(),
                        Blob = reader.ExGuid(),
                    });
                    break;
                default:
                    throw new InvalidDataException("OneNote packaged object group has an unexpected entry.");
            }
        }
        ReadEnd(reader, ObjectGroupDataType);
        ReadEnd(reader, DataElementType);
        return group;
    }

    private static void ParseDataElementFragment(ref FssReader reader)
    {
        var header = ReadHeader(reader);
        if (header.Type != 0x06A)
            throw new InvalidDataException("OneNote packaged store has an invalid data element fragment.");
        _ = reader.ExGuid();
        var size = reader.CompactU64();
        _ = reader.CompactU64();
        _ = reader.CompactU64();
        if (size > (ulong)reader.Remaining)
            throw new InvalidDataException("OneNote packaged store fragment is truncated.");
        _ = reader.Memory((int)size);
    }

    private static ReadOnlyMemory<byte> ParseObjectDataBlob(ref FssReader reader)
    {
        var header = ReadHeader(reader);
        if (header.Type != ObjectDataBlobType)
            throw new InvalidDataException("OneNote packaged store has an invalid data blob.");
        var size = reader.CompactU64();
        if (size > (ulong)reader.Remaining)
            throw new InvalidDataException("OneNote packaged store blob is truncated.");
        var data = reader.Memory((int)size);
        ReadEnd(reader, DataElementType);
        return data;
    }

    private (OneNoteCellId Id, OneNoteObjectSpace Space) ParsePackagedSpace(
        OneNoteCellId cellId, FssStorageIndex storageIndex, FssPackage package,
        Dictionary<OneNoteCellId, FssRevision> revisionCache)
    {
        if (!storageIndex.CellMappings.TryGetValue(cellId, out var mapping))
            throw new InvalidDataException("OneNote packaged store cell mapping is missing.");
        var contextId = cellId.ContextId;
        var objectSpaceId = cellId.ObjectSpaceId;

        OneNoteExGuid? cellRevisionId = package.CellManifests.TryGetValue(mapping.Id, out var revId) ? revId : null;
        var revisionManifestId = ResolveCellRevisionManifestId(package, storageIndex, mapping.Id)
            ?? FindRevisionBySerial(storageIndex, mapping.Serial);
        if (revisionManifestId is null && cellRevisionId is { IsNil: true })
            return (cellId, new OneNoteObjectSpace { Id = objectSpaceId, ContextId = contextId });

        if (revisionManifestId is not { } startRevision)
            throw new InvalidDataException("OneNote packaged store has no revision manifest.");

        var objects = new Dictionary<OneNoteExGuid, OneNoteObject>();
        var roots = new Dictionary<uint, OneNoteExGuid>();
        var visited = new HashSet<OneNoteExGuid>();
        OneNoteExGuid? currentId = startRevision;
        while (currentId is { IsNil: false } revisionId)
        {
            if (!visited.Add(revisionId))
                throw new InvalidDataException("OneNote packaged revision chain is circular.");
            if (!package.RevisionManifests.TryGetValue(revisionId, out var manifest))
                throw new InvalidDataException("OneNote packaged revision manifest is missing.");
            OneNoteExGuid? baseRevision = null;
            if (!manifest.BaseRevId.IsNil)
            {
                baseRevision = ResolveRevisionManifestId(package, storageIndex, manifest.BaseRevId)
                    ?? throw new InvalidDataException("OneNote packaged base revision is missing.");
            }
            var cacheKey = new OneNoteCellId(contextId, manifest.RevId);
            if (revisionCache.TryGetValue(cacheKey, out var cached))
            {
                foreach (var root in cached.Roots)
                    roots[root.Key] = root.Value;
                foreach (var obj in cached.Objects)
                    objects[obj.Key] = obj.Value;
                currentId = baseRevision;
                continue;
            }

            var revisionRoots = new Dictionary<uint, OneNoteExGuid>();
            foreach (var (rootId, objectId) in manifest.RootDeclares)
                revisionRoots[ParseRevisionRole(rootId)] = objectId;
            foreach (var root in revisionRoots)
                roots[root.Key] = root.Value;

            foreach (var groupId in manifest.GroupReferences)
                ParsePackagedGroup(contextId, groupId, objectSpaceId, package, objects);

            var revisionObjects = new Dictionary<OneNoteExGuid, OneNoteObject>();
            foreach (var groupId in manifest.GroupReferences)
            {
                var group = package.ObjectGroups.TryGetValue(groupId, out var g)
                    ? g
                    : throw new InvalidDataException("OneNote packaged object group is missing.");
                if (group.Declarations.Count != group.Objects.Count)
                    throw new InvalidDataException("OneNote packaged object group declarations do not match its data.");
                foreach (var declaration in group.Declarations)
                {
                    if (!objects.TryGetValue(declaration.ObjectId, out var obj))
                        throw new InvalidDataException("OneNote packaged object is missing.");
                    revisionObjects[declaration.ObjectId] = obj;
                }
            }
            revisionCache[cacheKey] = new FssRevision { Roots = new(revisionRoots), Objects = new(revisionObjects) };
            currentId = baseRevision;
        }

        var space = new OneNoteObjectSpace { Id = objectSpaceId, ContextId = contextId };
        foreach (var root in roots)
            space.Roots[root.Key] = root.Value;
        foreach (var obj in objects)
            space.Objects[obj.Key] = obj.Value;
        return (cellId, space);
    }

    private static uint ParseRevisionRole(OneNoteExGuid rootId)
    {
        if (rootId.Guid != RevisionRootId || rootId.Value is < 1 or > 4)
            throw new InvalidDataException("OneNote packaged revision root role is invalid.");
        return rootId.Value;
    }

    private static OneNoteExGuid? ResolveCellRevisionManifestId(FssPackage package, FssStorageIndex index, OneNoteExGuid id)
    {
        if (package.CellManifests.TryGetValue(id, out var revisionId))
            return ResolveRevisionManifestId(package, index, revisionId);
        return ResolveRevisionManifestId(package, index, id);
    }

    private static OneNoteExGuid? ResolveRevisionManifestId(FssPackage package, FssStorageIndex index, OneNoteExGuid id)
    {
        if (index.RevisionMappings.TryGetValue(id, out var mapping))
            return mapping.RevisionMapping;
        if (package.RevisionManifests.ContainsKey(id))
            return id;
        return null;
    }

    private static OneNoteExGuid? FindRevisionBySerial(FssStorageIndex index, FssSerial serial)
    {
        foreach (var mapping in index.RevisionMappings.Values)
            if (!mapping.Serial.IsNil && mapping.Serial == serial)
                return mapping.RevisionMapping;
        return null;
    }

    private void ParsePackagedGroup(
        OneNoteExGuid contextId, OneNoteExGuid groupId, OneNoteExGuid objectSpaceId,
        FssPackage package, Dictionary<OneNoteExGuid, OneNoteObject> objects)
    {
        var group = package.ObjectGroups.TryGetValue(groupId, out var found)
            ? found
            : throw new InvalidDataException("OneNote packaged object group is missing.");
        if (group.Declarations.Count != group.Objects.Count)
            throw new InvalidDataException("OneNote packaged object group declarations do not match its data.");
        var data = new Dictionary<(OneNoteExGuid ObjectId, ulong Partition), FssGroupData>();
        for (var i = 0; i < group.Declarations.Count; i++)
        {
            var declaration = group.Declarations[i];
            data[(declaration.ObjectId, declaration.PartitionId)] = group.Objects[i];
        }
        foreach (var declaration in group.Declarations)
        {
            var objectId = declaration.ObjectId;
            if (objects.ContainsKey(objectId))
                continue;
            objects[objectId] = ParsePackagedObject(objectId, contextId, objectSpaceId, data, package);
        }
    }

    private static OneNoteObject ParsePackagedObject(
        OneNoteExGuid objectId, OneNoteExGuid contextId, OneNoteExGuid objectSpaceId,
        Dictionary<(OneNoteExGuid ObjectId, ulong Partition), FssGroupData> data, FssPackage package)
    {
        if (!data.TryGetValue((objectId, 4), out var metadata) || metadata.Kind != FssDataKind.Object || metadata.Data.Length < 4)
            throw new InvalidDataException("OneNote packaged object metadata is missing.");
        if (!data.TryGetValue((objectId, 1), out var content) || content.Kind != FssDataKind.Object)
            throw new InvalidDataException("OneNote packaged object data is missing.");

        var jcId = BinaryPrimitives.ReadUInt32LittleEndian(metadata.Data.Span);
        var props = OneNoteObjectPropSet.Parse(content.Data.Span);

        ReadOnlyMemory<byte>? fileData = null;
        if (data.TryGetValue((objectId, 2), out var blob) && blob.Kind == FssDataKind.BlobReference)
        {
            if (!package.Blobs.TryGetValue(blob.Blob, out var bytes))
                throw new InvalidDataException("OneNote packaged file blob is missing.");
            fileData = bytes;
        }

        var objectRefs = content.Group;
        var cells = content.Cells;
        var contextRefs = cells.Where(cell => cell.ObjectSpaceId == objectSpaceId).Select(cell => cell.ContextId).ToList();
        var spaceRefs = cells.Where(cell => cell.ObjectSpaceId != objectSpaceId).ToList();
        if (props.ObjectIds.Count < objectRefs.Count)
            throw new InvalidDataException("OneNote packaged object reference count does not match.");
        if (props.ContextIds.Count + props.ObjectSpaceIds.Count != cells.Count)
            throw new InvalidDataException("OneNote packaged object space reference count does not match.");
        var mapping = new OneNotePackagedMapping();
        for (var i = 0; i < objectRefs.Count && i < props.ObjectIds.Count; i++)
            mapping.AddObject(props.ObjectIds[i], objectRefs[i]);
        for (var i = 0; i < contextRefs.Count && i < props.ContextIds.Count; i++)
            mapping.AddObject(props.ContextIds[i], contextRefs[i]);
        for (var i = 0; i < spaceRefs.Count && i < props.ObjectSpaceIds.Count; i++)
            mapping.AddSpace(props.ObjectSpaceIds[i], spaceRefs[i]);

        return new OneNoteObject { JcId = jcId, Props = props, Map = mapping, FileData = fileData };
    }
}
