// Builds small deterministic HDF5 superblock-v0 files in memory for unit tests (no sample binary files shipped).
// Layout: superblock, root symbol-table group (TREE + HEAP + SNOD), v1 object headers with dataspace,
// datatype, contiguous/compact layout, fill value and attribute messages.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Tests;

internal sealed class HdfBuilder
{
    private readonly List<(string Name, long Address)> _entries = [];
    private readonly MemoryStream _stream = new();
    private long _heapDataAddress, _heapDataSize;

    public static byte[] Int32Type(bool bigEndian = false, bool signed = true) =>
        Datatype(0, 4, (bigEndian ? 1 : 0) | (signed ? 8 : 0), 32);

    public static byte[] Float32Type(bool bigEndian = false) =>
        Datatype(1, 4, bigEndian ? 1 : 0, 32, signLoc: 31, expLoc: 23, expSize: 8, mantLoc: 0, mantSize: 23, expBias: 127);

    public static byte[] Float64Type(bool bigEndian = false) =>
        Datatype(1, 8, bigEndian ? 1 : 0, 64, signLoc: 63, expLoc: 52, expSize: 11,
            mantLoc: 0, mantSize: 52, expBias: 1023);

    public static byte[] StringType(int length) => Datatype(3, length, 0, length * 8);

    public static byte[] Datatype(int cls, int size, int flags, int precision = 0,
        int signLoc = 0, int expLoc = 0, int expSize = 0, int mantLoc = 0, int mantSize = 0, int expBias = 0)
    {
        var bytes = new byte[cls == 1 ? 23 : 12];
        bytes[0] = (byte)((1 << 4) | cls);
        bytes[1] = (byte)(flags & 0xFF);
        bytes[2] = (byte)((flags >> 8) & 0xFF);
        bytes[3] = (byte)((flags >> 16) & 0xFF);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), size);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), (ushort)precision);
        if (cls == 1)
        {
            bytes[10] = (byte)signLoc;
            bytes[11] = (byte)expLoc;
            bytes[12] = (byte)expSize;
            bytes[13] = (byte)mantLoc;
            bytes[14] = (byte)mantSize;
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(15), expBias);
        }
        return bytes;
    }

    public void AddDataset(string name, long[] dimensions, byte[] datatype, byte[] data,
        byte[]? fillValue = null, bool compact = false,
        params (string Name, byte[] Type, long[] Dims, byte[] Data)[] attributes)
    {
        var dataAddress = compact ? 0 : Append(data);
        var messages = new List<(int Type, byte[] Payload)>
        {
            (0x0001, Dataspace(dimensions)),
            (0x0003, datatype),
            (0x0008, compact ? CompactLayout(data) : ContiguousLayout(dataAddress, data.Length)),
        };
        if (fillValue is { Length: > 0 })
            messages.Add((0x0005, FillMessage(fillValue)));
        foreach (var attribute in attributes)
            messages.Add((0x000c, AttributeMessage(attribute.Name, attribute.Type, attribute.Dims, attribute.Data)));
        var address = Append(ObjectHeader(messages));
        _entries.Add((name, address));
    }

    public byte[] Build()
    {
        var heap = new MemoryStream();
        heap.WriteByte(0);
        var offsets = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (name, _) in _entries)
        {
            while (heap.Length % 8 != 0)
                heap.WriteByte(0);
            offsets[name] = heap.Length;
            var bytes = Encoding.UTF8.GetBytes(name);
            heap.Write(bytes);
            heap.WriteByte(0);
        }
        while (heap.Length % 8 != 0)
            heap.WriteByte(0);
        _heapDataSize = heap.Length;
        _heapDataAddress = Append(heap.ToArray());
        var heapHeader = new byte[8 + 2 * 8 + 8];
        Encoding.ASCII.GetBytes("HEAP").CopyTo(heapHeader, 0);
        BinaryPrimitives.WriteInt64LittleEndian(heapHeader.AsSpan(8), _heapDataSize);
        BinaryPrimitives.WriteInt64LittleEndian(heapHeader.AsSpan(16), 1);
        BinaryPrimitives.WriteInt64LittleEndian(heapHeader.AsSpan(24), _heapDataAddress);
        var heapAddress = Append(heapHeader);

        var entrySize = 8 + 8 + 4 + 4 + 16;
        var snod = new byte[8 + _entries.Count * entrySize];
        Encoding.ASCII.GetBytes("SNOD").CopyTo(snod, 0);
        snod[4] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(snod.AsSpan(6), (ushort)_entries.Count);
        for (var i = 0; i < _entries.Count; i++)
        {
            var p = 8 + i * entrySize;
            BinaryPrimitives.WriteInt64LittleEndian(snod.AsSpan(p), offsets[_entries[i].Name]);
            BinaryPrimitives.WriteInt64LittleEndian(snod.AsSpan(p + 8), _entries[i].Address);
        }
        var snodAddress = Append(snod);

        var btree = new byte[12 + 2 * 8 + (8 + 8) + 8];
        Encoding.ASCII.GetBytes("TREE").CopyTo(btree, 0);
        btree[4] = 0;
        btree[5] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(btree.AsSpan(6), 1);
        BinaryPrimitives.WriteInt64LittleEndian(btree.AsSpan(8), -1);
        BinaryPrimitives.WriteInt64LittleEndian(btree.AsSpan(16), -1);
        BinaryPrimitives.WriteInt64LittleEndian(btree.AsSpan(24), 0); // key
        BinaryPrimitives.WriteInt64LittleEndian(btree.AsSpan(32), snodAddress);
        BinaryPrimitives.WriteInt64LittleEndian(btree.AsSpan(40), _heapDataSize);
        var btreeAddress = Append(btree);

        var group = ObjectHeader([(0x0011, SymbolTableMessage(btreeAddress, heapAddress))]);
        var rootAddress = Append(group);

        var superblock = new byte[96];
        new byte[] { 0x89, (byte)'H', (byte)'D', (byte)'F', 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(superblock, 0);
        superblock[13] = 8; // size of offsets
        superblock[14] = 8; // size of lengths
        BinaryPrimitives.WriteUInt16LittleEndian(superblock.AsSpan(16), 4); // leaf K
        BinaryPrimitives.WriteUInt16LittleEndian(superblock.AsSpan(18), 16); // internal K
        BinaryPrimitives.WriteInt64LittleEndian(superblock.AsSpan(40), _stream.Length + superblock.Length);
        BinaryPrimitives.WriteInt64LittleEndian(superblock.AsSpan(56 + 8), rootAddress);
        BinaryPrimitives.WriteInt32LittleEndian(superblock.AsSpan(56 + 16), 1); // group cache type
        BinaryPrimitives.WriteInt64LittleEndian(superblock.AsSpan(56 + 24), btreeAddress);
        BinaryPrimitives.WriteInt64LittleEndian(superblock.AsSpan(56 + 32), heapAddress);
        var result = superblock.Concat(_stream.ToArray()).ToArray();
        _stream.Dispose();
        return result;
    }

    private long Append(byte[] bytes)
    {
        var address = _stream.Length;
        _stream.Write(bytes);
        return address;
    }

    private static byte[] Dataspace(long[] dimensions)
    {
        var bytes = new byte[8 + 8 * dimensions.Length];
        bytes[0] = 1;
        bytes[1] = (byte)dimensions.Length;
        for (var i = 0; i < dimensions.Length; i++)
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(8 + i * 8), dimensions[i]);
        return bytes;
    }

    private static byte[] ContiguousLayout(long address, int size)
    {
        var bytes = new byte[18];
        bytes[0] = 3;
        bytes[1] = 1;
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(2), address);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(10), size);
        return bytes;
    }

    private static byte[] CompactLayout(byte[] data)
    {
        var bytes = new byte[3 + data.Length];
        bytes[0] = 3;
        bytes[1] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)data.Length);
        data.CopyTo(bytes, 4);
        return bytes;
    }

    private static byte[] FillMessage(byte[] fill)
    {
        var bytes = new byte[5 + fill.Length];
        bytes[0] = 3;
        bytes[1] = 0x20;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(1), fill.Length);
        fill.CopyTo(bytes, 5);
        return bytes;
    }

    private static byte[] SymbolTableMessage(long btree, long heap)
    {
        var bytes = new byte[16];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, btree);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(8), heap);
        return bytes;
    }

    private static byte[] AttributeMessage(string name, byte[] datatype, long[] dims, byte[] data)
    {
        var nameBytes = Encoding.UTF8.GetBytes(name + "\0");
        var padName = (nameBytes.Length + 7) & ~7;
        var padType = (datatype.Length + 7) & ~7;
        var dspace = Dataspace(dims);
        var padSpace = (dspace.Length + 7) & ~7;
        var bytes = new byte[8 + padName + padType + padSpace + data.Length];
        bytes[0] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)nameBytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), (ushort)datatype.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), (ushort)dspace.Length);
        nameBytes.CopyTo(bytes, 8);
        datatype.CopyTo(bytes, 8 + padName);
        dspace.CopyTo(bytes, 8 + padName + padType);
        data.CopyTo(bytes, 8 + padName + padType + padSpace);
        return bytes;
    }

    private static byte[] ObjectHeader(List<(int Type, byte[] Payload)> messages)
    {
        var body = new MemoryStream();
        foreach (var (type, payload) in messages)
        {
            var prefix = new byte[8];
            BinaryPrimitives.WriteUInt16LittleEndian(prefix, (ushort)type);
            BinaryPrimitives.WriteUInt16LittleEndian(prefix.AsSpan(2), (ushort)payload.Length);
            body.Write(prefix);
            body.Write(payload);
            var pad = ((payload.Length + 7) & ~7) - payload.Length;
            for (var i = 0; i < pad; i++)
                body.WriteByte(0);
        }
        var header = new byte[16];
        header[0] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), (ushort)messages.Count);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), (int)body.Length);
        return header.Concat(body.ToArray()).ToArray();
    }
}
