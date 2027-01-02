// HDF5 datatype, dataspace, data layout, filter pipeline, fill value and attribute records.
// Numeric types follow the HDF5 datatype message specification: class/version in byte 0, class bit fields in bytes 1-3,
// element size in bytes 4-7, then class-specific properties.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Hdf;

internal enum HdfElementKind
{
    Unsupported = 0,
    Int8, UInt8, Int16, UInt16, Int32, UInt32, Int64, UInt64,
    Float32, Float64, FixedString, VlenString,
}

internal sealed record HdfDataType(
    int Class,
    int Version,
    int ElementSize,
    HdfElementKind Kind,
    bool BigEndian,
    bool Signed,
    HdfDataType? BaseType = null,
    IReadOnlyList<(string Name, int Offset, HdfDataType Type)>? Members = null)
{
    public bool IsNumeric => Kind is >= HdfElementKind.Int8 and <= HdfElementKind.Float64;
    public bool IsFloat => Kind is HdfElementKind.Float32 or HdfElementKind.Float64;
    public bool IsString => Kind is HdfElementKind.FixedString or HdfElementKind.VlenString;
}

internal sealed record HdfFilter(int Id, uint[] ClientData, string? Name = null);

internal enum HdfLayoutKind { Compact, Contiguous, Chunked, Virtual, Unsupported }

internal sealed record HdfLayout(
    HdfLayoutKind Kind,
    byte[]? CompactData = null,
    long ContiguousAddress = 0,
    long ContiguousSize = 0,
    int[]? ChunkDimensions = null,
    long ChunkIndexAddress = 0,
    int ChunkIndexType = 0,
    int ChunkIndexVersion = 3,
    int[]? ChunkParameters = null,
    bool SingleChunkFiltered = false,
    long SingleChunkFilteredSize = 0,
    uint SingleChunkFilterMask = 0);

internal sealed record HdfAttribute(string Name, HdfDataType Type, long[] Dimensions, byte[] Data)
{
    public long ElementCount => Dimensions.Length == 0 ? 1 : Dimensions.Aggregate(1L, (a, b) => checked(a * b));
}

internal static class HdfMessages
{
    public const int Nil = 0x0000;
    public const int Dataspace = 0x0001;
    public const int Datatype = 0x0003;
    public const int FillValueOld = 0x0004;
    public const int FillValue = 0x0005;
    public const int Link = 0x0006;
    public const int ExternalFiles = 0x0007;
    public const int DataLayout = 0x0008;
    public const int GroupInfo = 0x000a;
    public const int FilterPipeline = 0x000b;
    public const int Attribute = 0x000c;
    public const int Continuation = 0x0010;
    public const int SymbolTable = 0x0011;
    public const int LinkInfo = 0x0002;
    public const int AttributeInfo = 0x0015;

    public static HdfDataType ReadDataType(ReadOnlySpan<byte> data, HdfFile file)
    {
        if (data.Length < 8)
            throw new InvalidDataException("HDF5: truncated datatype message.");
        var version = data[0] >> 4;
        var cls = data[0] & 0x0F;
        var flags = (int)file.ReadUInt(data, 1, 3);
        var size = checked((int)file.ReadUInt(data, 4, 4));
        if (size <= 0 || size > 65536)
            return new HdfDataType(cls, version, size, HdfElementKind.Unsupported, false, false);
        var bigEndian = (flags & 1) != 0;
        var kind = HdfElementKind.Unsupported;
        HdfDataType? baseType = null;
        IReadOnlyList<(string, int, HdfDataType)>? members = null;
        var p = 8;
        switch (cls)
        {
            case 0: // Fixed point
                {
                    var bitOffset = p + 2 <= data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(data[p..]) : 0;
                    var precision = p + 4 <= data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 2)..]) : 0;
                    if (bitOffset == 0 && precision == size * 8)
                        kind = size switch
                        {
                            1 => (flags & 8) != 0 ? HdfElementKind.Int8 : HdfElementKind.UInt8,
                            2 => (flags & 8) != 0 ? HdfElementKind.Int16 : HdfElementKind.UInt16,
                            4 => (flags & 8) != 0 ? HdfElementKind.Int32 : HdfElementKind.UInt32,
                            8 => (flags & 8) != 0 ? HdfElementKind.Int64 : HdfElementKind.UInt64,
                            _ => HdfElementKind.Unsupported,
                        };
                    break;
                }
            case 1: // Floating point
                {
                    if (p + 12 <= data.Length)
                    {
                        var bitOffset = BinaryPrimitives.ReadUInt16LittleEndian(data[p..]);
                        var precision = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 2)..]);
                        var expLoc = data[p + 4];
                        var expSize = data[p + 5];
                        var mantLoc = data[p + 6];
                        var mantSize = data[p + 7];
                        var expBias = BinaryPrimitives.ReadUInt32LittleEndian(data[(p + 8)..]);
                        var signLoc = (flags >> 8) & 0xFF;
                        if (bitOffset == 0)
                        {
                            if (size == 4 && precision == 32 && signLoc == 31 && expLoc == 23 && expSize == 8
                                && mantLoc == 0 && mantSize == 23 && expBias == 127)
                                kind = HdfElementKind.Float32;
                            else if (size == 8 && precision == 64 && signLoc == 63 && expLoc == 52 && expSize == 11
                                     && mantLoc == 0 && mantSize == 52 && expBias == 1023)
                                kind = HdfElementKind.Float64;
                        }
                    }
                    break;
                }
            case 3: // Fixed-length string
                kind = HdfElementKind.FixedString;
                break;
            case 8: // Enumeration: base type followed by name/value pairs
                if (p < data.Length)
                    baseType = ReadDataType(data[p..], file);
                kind = baseType?.Kind ?? HdfElementKind.Unsupported;
                break;
            case 9: // Variable-length: type in bits 0-3, base type follows
                if ((flags & 0x0F) == 1)
                    kind = HdfElementKind.VlenString;
                else if (p < data.Length)
                    baseType = ReadDataType(data[p..], file);
                break;
            case 6: // Compound: member count in bits 0-15
                members = ReadCompoundMembers(data, p, flags & 0xFFFF, version, size, file);
                break;
            case 10: // Array: base type followed by rank and dimension sizes
                if (p < data.Length)
                    baseType = ReadDataType(data[p..], file);
                break;
        }
        return new HdfDataType(cls, version, size, kind, bigEndian, (flags & 8) != 0, baseType, members);
    }

    public static long[] ReadDataspace(ReadOnlySpan<byte> data, HdfFile file)
    {
        if (data.Length < 4)
            throw new InvalidDataException("HDF5: truncated dataspace message.");
        var version = data[0];
        if (data.Length < 4)
            throw new InvalidDataException("HDF5: truncated dataspace message.");
        var rank = data[1];
        if (rank > HdfFile.MaxRank)
            throw new InvalidDataException("HDF5: dataspace rank too large.");
        var p = version == 1 ? 8 : 4; // v1: flags + 5 reserved; v2: flags + space type
        var dims = new long[rank];
        for (var i = 0; i < rank; i++)
        {
            if (p + file.LengthSize > data.Length)
                throw new InvalidDataException("HDF5: truncated dataspace dimensions.");
            dims[i] = file.ReadLength(data, p);
            p += file.LengthSize;
        }
        return dims;
    }

    public static HdfLayout ReadLayout(ReadOnlySpan<byte> data, HdfFile file)
    {
        if (data.Length < 2)
            throw new InvalidDataException("HDF5: truncated data layout message.");
        var version = data[0];
        var p = 1;
        if (version is 1 or 2)
        {
            if (data.Length < 8)
                throw new InvalidDataException("HDF5: truncated data layout message.");
            var ndims = BinaryPrimitives.ReadUInt16LittleEndian(data[p..]);
            var layoutClass = data[p + 2];
            p += 8;
            if (ndims > HdfFile.MaxRank + 1)
                throw new InvalidDataException("HDF5: data layout dimensionality too large.");
            if (layoutClass == 0)
            {
                var dimBytes = ndims * 4;
                var sizePos = p + dimBytes;
                if (sizePos + 2 > data.Length)
                    throw new InvalidDataException("HDF5: truncated compact layout.");
                var size = BinaryPrimitives.ReadUInt16LittleEndian(data[sizePos..]);
                var raw = data.Slice(sizePos + 2, Math.Min(size, data.Length - sizePos - 2)).ToArray();
                return new HdfLayout(HdfLayoutKind.Compact, CompactData: raw);
            }
            if (layoutClass == 1)
            {
                var addr = file.ReadAddress(data, p);
                return new HdfLayout(HdfLayoutKind.Contiguous, ContiguousAddress: addr);
            }
            if (layoutClass == 2)
            {
                var idxAddr = file.ReadAddress(data, p);
                var chunkDims = new int[Math.Max(0, ndims - 1)];
                for (var i = 0; i < chunkDims.Length; i++)
                    chunkDims[i] = checked((int)file.ReadUInt(data, p + file.OffsetSize + 4 * i, 4));
                return new HdfLayout(HdfLayoutKind.Chunked, ChunkDimensions: chunkDims,
                    ChunkIndexAddress: idxAddr, ChunkIndexType: 0, ChunkIndexVersion: version);
            }
            return new HdfLayout(HdfLayoutKind.Unsupported);
        }
        var cls = data[p++];
        if (cls == 0)
        {
            if (p + 2 > data.Length)
                throw new InvalidDataException("HDF5: truncated compact layout.");
            var size = BinaryPrimitives.ReadUInt16LittleEndian(data[p..]);
            p += 2;
            return new HdfLayout(HdfLayoutKind.Compact,
                CompactData: data.Slice(p, Math.Min(size, data.Length - p)).ToArray());
        }
        if (cls == 1)
        {
            var addr = file.ReadAddress(data, p);
            p += file.OffsetSize;
            var size = file.ReadLength(data, p);
            return new HdfLayout(HdfLayoutKind.Contiguous, ContiguousAddress: addr, ContiguousSize: size);
        }
        if (cls == 2 && version >= 4)
        {
            if (p + 3 > data.Length)
                throw new InvalidDataException("HDF5: truncated chunked layout.");
            var flags = data[p++];
            var ndims = data[p++];
            var encBytes = data[p++];
            if (ndims > HdfFile.MaxRank || encBytes is < 1 or > 8)
                throw new InvalidDataException("HDF5: invalid chunked layout dimensions.");
            var chunkDims = new int[ndims];
            for (var i = 0; i < ndims; i++)
            {
                chunkDims[i] = checked((int)file.ReadUInt(data, p, encBytes));
                p += encBytes;
            }
            var idxType = data[p++];
            var idxAddr = file.ReadAddress(data, p);
            p += file.OffsetSize;
            var paramSize = idxType switch
            {
                3 => 1, // fixed array: max data block page nelmts bits
                4 => 7, // extensible array: 5 parameters
                5 => 3, // v2 B-tree: node size, split %, merge %
                _ => 0,
            };
            var parameters = new int[Math.Min(paramSize, Math.Max(0, data.Length - p))];
            for (var i = 0; i < parameters.Length; i++)
                parameters[i] = data[p + i];
            return new HdfLayout(HdfLayoutKind.Chunked, ChunkDimensions: chunkDims, ChunkIndexAddress: idxAddr,
                ChunkIndexType: idxType, ChunkIndexVersion: version, ChunkParameters: parameters,
                SingleChunkFiltered: idxType == 1 && (flags & 2) != 0);
        }
        if (cls == 2 && version == 3)
        {
            if (p + 1 + file.OffsetSize > data.Length)
                throw new InvalidDataException("HDF5: truncated chunked layout.");
            var ndims = data[p++];
            var idxAddr = file.ReadAddress(data, p);
            p += file.OffsetSize;
            if (ndims < 2 || ndims > HdfFile.MaxRank + 1)
                throw new InvalidDataException("HDF5: invalid chunked layout dimensionality.");
            // Layout v3 stores a trailing element-size sentinel in the chunk dimension array.
            var chunkDims = new int[ndims - 1];
            for (var i = 0; i < chunkDims.Length && p + 4 <= data.Length; i++)
            {
                chunkDims[i] = checked((int)file.ReadUInt(data, p, 4));
                p += 4;
            }
            return new HdfLayout(HdfLayoutKind.Chunked, ChunkDimensions: chunkDims,
                ChunkIndexAddress: idxAddr, ChunkIndexType: 0, ChunkIndexVersion: 3);
        }
        return new HdfLayout(HdfLayoutKind.Unsupported);
    }

    public static List<HdfFilter> ReadFilters(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
            return [];
        var version = data[0];
        var count = data[1];
        if (count > 32)
            throw new InvalidDataException("HDF5: too many filters.");
        // HDF5 1.8 / 1.10 use 16-bit flags + 16-bit cd_nelmts (8-byte descriptor); format 4.0 uses
        // 8-bit flags + 32-bit cd_nelmts (9-byte descriptor). Choose the layout that consumes the message.
        return TryReadFilters(data, version, count, wideCount: false)
               ?? TryReadFilters(data, version, count, wideCount: true)
               ?? throw new InvalidDataException("HDF5: invalid filter parameters.");
    }

    private static List<HdfFilter>? TryReadFilters(ReadOnlySpan<byte> data, int version, int count, bool wideCount)
    {
        var fields = wideCount ? 9 : 8;
        var p = 2 + (version == 1 ? 6 : 0);
        var filters = new List<HdfFilter>(count);
        for (var i = 0; i < count; i++)
        {
            if (p + fields > data.Length)
                return null;
            var id = BinaryPrimitives.ReadUInt16LittleEndian(data[p..]);
            var nameLen = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 2)..]);
            var cdCount = (int)(wideCount
                ? BinaryPrimitives.ReadUInt32LittleEndian(data[(p + 5)..])
                : BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 6)..]));
            p += fields;
            if (cdCount > 64 || nameLen > 256 || p + nameLen + cdCount * 4 > data.Length)
                return null;
            var name = nameLen > 0 ? Encoding.UTF8.GetString(data.Slice(p, nameLen - 1)).TrimEnd('\0') : null;
            p += nameLen;
            var cd = new uint[cdCount];
            for (var j = 0; j < cdCount; j++)
            {
                cd[j] = BinaryPrimitives.ReadUInt32LittleEndian(data[p..]);
                p += 4;
            }
            if (version == 1)
                p = (p + 7) & ~7; // v1 pads each filter descriptor to an 8-byte boundary
            filters.Add(new HdfFilter(id, cd, name));
        }
        return p == data.Length ? filters : null;
    }

    public static byte[]? ReadFillValue(ReadOnlySpan<byte> data, int version = 3)
    {
        if (version is 1 or 2)
        {
            if (data.Length < 4)
                return null;
            var defined = data[3];
            if (defined == 0 || data.Length < 8)
                return null;
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            return size > 0 && 8 + size <= data.Length ? data.Slice(8, (int)size).ToArray() : null;
        }
        if (version == 3)
        {
            if (data.Length < 1)
                return null;
            if ((data[0] & 0x20) == 0 || data.Length < 5)
                return null;
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data[1..]);
            return size > 0 && 5 + size <= data.Length ? data.Slice(5, (int)size).ToArray() : null;
        }
        // Old fill value message: 4-byte size followed by raw bytes.
        if (data.Length < 4)
            return null;
        var oldSize = BinaryPrimitives.ReadUInt32LittleEndian(data[..4]);
        return oldSize > 0 && 4 + oldSize <= data.Length ? data.Slice(4, (int)oldSize).ToArray() : null;
    }

    public static HdfAttribute ReadAttribute(ReadOnlySpan<byte> data, HdfFile file)
    {
        if (data.Length < 8)
            throw new InvalidDataException("HDF5: truncated attribute message.");
        var version = data[0];
        var nameSize = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        var dtypeSize = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
        var dspaceSize = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
        var p = 8 + (version == 3 ? 1 : 0);
        if (p + nameSize + dtypeSize + dspaceSize > data.Length)
            throw new InvalidDataException("HDF5: truncated attribute fields.");
        var name = (version == 1
            ? Encoding.UTF8.GetString(data.Slice(p, nameSize)).TrimEnd('\0')
            : Encoding.UTF8.GetString(data.Slice(p, nameSize).TrimEnd((byte)0)));
        p += version == 1 ? (nameSize + 7) & ~7 : nameSize;
        var type = ReadDataType(data.Slice(p, dtypeSize), file);
        p += version == 1 ? (dtypeSize + 7) & ~7 : dtypeSize;
        var dims = ReadDataspace(data.Slice(p, dspaceSize), file);
        p += version == 1 ? (dspaceSize + 7) & ~7 : dspaceSize;
        var count = dims.Length == 0 ? 1 : dims.Aggregate(1L, (a, b) => checked(a * b));
        var byteCount = checked((int)(count * type.ElementSize));
        if (p + byteCount > data.Length || byteCount > HdfFile.MaxElementBytes)
            throw new InvalidDataException("HDF5: attribute data out of bounds.");
        return new HdfAttribute(name, type, dims, data.Slice(p, byteCount).ToArray());
    }

    private static IReadOnlyList<(string, int, HdfDataType)>? ReadCompoundMembers(
        ReadOnlySpan<byte> data, int p, int count, int version, int elemSize, HdfFile file)
    {
        if (count is <= 0 or > 4096)
            return null;
        var list = new List<(string, int, HdfDataType)>(count);
        for (var i = 0; i < count; i++)
        {
            var zero = data[p..].IndexOf((byte)0);
            if (zero < 0)
                return null;
            var name = Encoding.UTF8.GetString(data.Slice(p, zero));
            p += (zero + 1 + 7) & ~7;
            int offset;
            if (version >= 3)
            {
                var width = elemSize < 256 ? 1 : elemSize < 65536 ? 2 : 4;
                offset = checked((int)file.ReadUInt(data, p, width));
                p += width;
            }
            else
            {
                if (p + 4 > data.Length)
                    return null;
                offset = BinaryPrimitives.ReadInt32LittleEndian(data[p..]);
                p += version == 1 ? 20 : 4; // v1 has a 16-byte legacy array descriptor
            }
            var memberType = ReadDataType(data[p..], file);
            p += 8 + MemberPropertyLength(memberType, file);
            if (offset >= 0 && offset < elemSize)
                list.Add((name, offset, memberType));
        }
        return list;
    }

    private static int MemberPropertyLength(HdfDataType type, HdfFile file) => type.Class switch
    {
        0 or 4 => 4,
        1 => 15,
        2 => 2,
        5 => (type.ElementSize + 7) & ~7,
        6 or 8 => type.Members?.Count ?? 0, // not used for nested numeric compounds here
        9 or 10 => 8,
        _ => 0,
    };
}
