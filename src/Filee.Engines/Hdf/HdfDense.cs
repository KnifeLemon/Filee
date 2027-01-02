// Reads dense groups and dense attributes: version 2 B-trees (record types 5, 6, 8, 9) index fractal-heap IDs;
// the fractal heap stores serialized link and attribute messages.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Hdf;

internal static class HdfDense
{
    public static List<HdfLink> ReadLinks(HdfFile file, HdfLinkInfo info)
    {
        var btreeAddress = info.CreationOrderBTreeAddress is { } corder && !file.IsUndefined(corder)
            ? corder : info.NameBTreeAddress;
        var records = HdfBtreeV2.Walk(file, btreeAddress, CancellationToken.None);
        var links = new List<HdfLink>(records.Count);
        var heap = new HdfFractalHeap(file, info.FractalHeapAddress);
        foreach (var record in records)
        {
            var heapId = record[^heap.IdLength..];
            var bytes = heap.Read(heapId);
            if (bytes.Length >= 4 && bytes[0] == 1)
                links.Add(ParseLink(bytes, file));
        }
        return links;
    }

    public static List<HdfAttribute> ReadAttributes(HdfFile file, HdfAttributeInfo info)
    {
        var btreeAddress = info.NameBTreeAddress;
        var records = HdfBtreeV2.Walk(file, btreeAddress, CancellationToken.None);
        var attributes = new List<HdfAttribute>(records.Count);
        var heap = new HdfFractalHeap(file, info.FractalHeapAddress);
        foreach (var record in records)
        {
            var offset = IsHeapId(record, 0, heap.IdLength) ? 0 : 4;
            var heapId = record.AsSpan(offset, heap.IdLength).ToArray();
            var bytes = heap.Read(heapId);
            if (bytes.Length >= 8)
                attributes.Add(HdfMessages.ReadAttribute(bytes, file));
        }
        return attributes;
    }

    private static bool IsHeapId(ReadOnlySpan<byte> record, int offset, int idLength) =>
        offset + idLength <= record.Length && (record[offset] & 0xC0) == 0 && (record[offset] & 0x30) <= 0x20;

    internal static HdfLink ParseLink(ReadOnlySpan<byte> payload, HdfFile file)
    {
        if (payload.Length < 4 || payload[0] != 1)
            throw new InvalidDataException("HDF5: unsupported link record version.");
        var flags = payload[1];
        var width = 1 << (flags & 3);
        var p = 2;
        var linkType = (flags & 8) != 0 ? payload[p++] : 0;
        if ((flags & 4) != 0)
            p += 8; // creation order
        if ((flags & 16) != 0)
            p += 1; // character set
        if (p + width > payload.Length)
            throw new InvalidDataException("HDF5: truncated dense link name length.");
        var nameLength = (int)file.ReadUInt(payload, p, width);
        p += width;
        if (p + nameLength > payload.Length)
            throw new InvalidDataException("HDF5: truncated dense link name.");
        var name = Encoding.UTF8.GetString(payload.Slice(p, nameLength));
        p += nameLength;
        var address = linkType == 0 && p + file.OffsetSize <= payload.Length
            ? file.ReadAddress(payload, p) : -1;
        return new HdfLink(name, address, linkType);
    }
}

internal sealed class HdfBtreeV2
{
    public static List<byte[]> Walk(HdfFile file, long headerAddress, CancellationToken cancellationToken)
    {
        var head = file.Read(headerAddress, 16 + 2 + file.OffsetSize + 2 + file.LengthSize + 4);
        if (Encoding.ASCII.GetString(head, 0, 4) != "BTHD" || head[4] != 0)
            throw new InvalidDataException("HDF5: invalid v2 B-tree header.");
        var recordType = head[5];
        var nodeSize = checked((int)file.ReadUInt(head, 6, 4));
        var recordSize = BinaryPrimitives.ReadUInt16LittleEndian(head[10..]);
        var depth = BinaryPrimitives.ReadUInt16LittleEndian(head[12..]);
        var rootAddress = file.ReadAddress(head, 16);
        var rootRecords = BinaryPrimitives.ReadUInt16LittleEndian(head[(16 + file.OffsetSize)..]);
        if (nodeSize < 64 || recordSize is < 1 or > 512 || depth > 32 || recordType is < 1 or > 11)
            throw new InvalidDataException("HDF5: invalid v2 B-tree geometry.");
        var leafMax = (nodeSize - 10) / recordSize;
        var nodeBytes = BytesFor(leafMax);
        var widths = new List<(int NodeBytes, int SubtreeBytes)> { (nodeBytes, 0) };
        var cumulative = leafMax;
        for (var level = 1; level <= depth; level++)
        {
            var ptr = file.OffsetSize + nodeBytes + widths[level - 1].SubtreeBytes;
            var internalMax = (nodeSize - 10 - file.OffsetSize - nodeBytes
                               - (level > 1 ? widths[level - 1].SubtreeBytes : 0)) / (recordSize + ptr);
            if (internalMax < 1)
                throw new InvalidDataException("HDF5: invalid v2 B-tree node size.");
            cumulative = checked((int)Math.Min(int.MaxValue, (long)internalMax * cumulative));
            widths.Add((nodeBytes, level == 1 ? 0 : BytesFor(cumulative)));
        }
        var records = new List<byte[]>();
        var stack = new Stack<(long Address, int Records, int Level)>();
        var seen = new HashSet<long>();
        if (!file.IsUndefined(rootAddress))
            stack.Push((rootAddress, rootRecords, depth));
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (address, count, level) = stack.Pop();
            if (!seen.Add(address) || seen.Count > HdfFile.MaxObjects)
                throw new InvalidDataException("HDF5: too many v2 B-tree nodes.");
            var node = file.Read(address, nodeSize);
            var sig = Encoding.ASCII.GetString(node, 0, 4);
            if (level == 0)
            {
                if (sig != "BTLF" || node[5] != recordType || count > leafMax)
                    throw new InvalidDataException("HDF5: invalid v2 B-tree leaf node.");
                for (var i = 0; i < count; i++)
                {
                    if (records.Count >= HdfFile.MaxObjects)
                        throw new InvalidDataException("HDF5: too many v2 B-tree records.");
                    records.Add(node.AsSpan(6 + i * recordSize, recordSize).ToArray());
                }
            }
            else
            {
                if (sig != "BTIN" || node[5] != recordType)
                    throw new InvalidDataException("HDF5: invalid v2 B-tree internal node.");
                var (childNodeBytes, subtreeBytes) = widths[level];
                var ptrSize = file.OffsetSize + childNodeBytes + subtreeBytes;
                if (count > (nodeSize - 10) / (recordSize + ptrSize))
                    throw new InvalidDataException("HDF5: invalid v2 B-tree internal record count.");
                var p = 6 + count * recordSize;
                for (var i = 0; i <= count; i++)
                {
                    var child = file.ReadAddress(node, p);
                    p += file.OffsetSize;
                    var childRecords = (int)file.ReadUInt(node, p, childNodeBytes);
                    p += childNodeBytes + subtreeBytes;
                    if (!file.IsUndefined(child) && childRecords > 0)
                        stack.Push((child, childRecords, level - 1));
                }
            }
        }
        return records;
    }

    private static int BytesFor(long max)
    {
        if (max <= 0)
            return 1;
        var bytes = 1;
        while (max > 0xFFL << (8 * (bytes - 1)))
            bytes++;
        return Math.Min(8, bytes);
    }
}

internal sealed class HdfFractalHeap
{
    private readonly HdfFile _file;
    private readonly int _idLength, _filterLength, _offsetSize, _lengthSize, _width;
    private readonly long _maxManagedSize, _startBlockSize, _maxDirectSize, _rootAddress;
    private readonly int _currentRootRows, _maxDirectRows;

    public int IdLength => _idLength;

    public HdfFractalHeap(HdfFile file, long address)
    {
        _file = file;
        var head = file.Read(address, 146);
        if (Encoding.ASCII.GetString(head, 0, 4) != "FRHP" || head[4] != 0)
            throw new InvalidDataException("HDF5: invalid fractal heap header.");
        _idLength = BinaryPrimitives.ReadUInt16LittleEndian(head[5..]);
        _filterLength = BinaryPrimitives.ReadUInt16LittleEndian(head[7..]);
        _maxManagedSize = BinaryPrimitives.ReadUInt32LittleEndian(head[10..]);
        var maxBits = BinaryPrimitives.ReadUInt16LittleEndian(head[128..]);
        _offsetSize = (maxBits + 7) / 8;
        _lengthSize = BitsFor(_maxManagedSize);
        _width = BinaryPrimitives.ReadUInt16LittleEndian(head[110..]);
        _startBlockSize = file.ReadLength(head, 112);
        _maxDirectSize = file.ReadLength(head, 120);
        _rootAddress = file.ReadAddress(head, 132);
        _currentRootRows = BinaryPrimitives.ReadUInt16LittleEndian(head[140..]);
        if (_width is < 1 or > 256 || _startBlockSize < 8 || _maxDirectSize < _startBlockSize
            || _offsetSize is < 1 or > 8 || _lengthSize is < 1 or > 8
            || _startBlockSize > HdfFile.MaxReadBytes)
            throw new InvalidDataException("HDF5: invalid fractal heap geometry.");
        _maxDirectRows = Log2(_maxDirectSize) - Log2(_startBlockSize) + 2;
    }

    public byte[] Read(byte[] heapId)
    {
        if (heapId.Length < 2 || heapId.Length != _idLength)
            throw new InvalidDataException("HDF5: invalid fractal heap ID.");
        var type = heapId[0] & 0x30;
        if (type == 0x20) // tiny object: inline bytes in the ID
        {
            var tinyLength = (heapId[0] & 0x0F) + 1;
            return heapId.AsSpan(1, Math.Min(tinyLength, heapId.Length - 1)).ToArray();
        }
        if (type == 0x10) // huge object: address + size
        {
            var address = _file.ReadAddress(heapId, 1);
            var size = _file.ReadUInt(heapId, 1 + _file.OffsetSize, _lengthSize);
            return _file.Read(address, checked((int)size));
        }
        if (type != 0)
            throw new InvalidDataException("HDF5: unsupported fractal heap ID type.");
        var offset = _file.ReadUInt(heapId, 1, _offsetSize);
        var length = _file.ReadUInt(heapId, 1 + _offsetSize, _lengthSize);
        if (length > HdfFile.MaxReadBytes)
            throw new InvalidDataException("HDF5: fractal heap object too large.");
        var (blockAddress, offsetInBlock) = Locate(offset);
        // Heap offsets in managed IDs are relative to the direct block's first data byte, i.e. dataStart is
        // already included in the row/block arithmetic and must not be added or subtracted again.
        if (offsetInBlock < 0 || (ulong)offsetInBlock + length > HdfFile.MaxReadBytes)
            throw new InvalidDataException("HDF5: fractal heap object offset out of range.");
        return _file.Read(blockAddress + offsetInBlock, checked((int)length));
    }

    private (long Address, long OffsetInBlock) Locate(ulong heapOffset)
    {
        if (_currentRootRows == 0)
        {
            if (heapOffset >= (ulong)_startBlockSize)
                throw new InvalidDataException("HDF5: fractal heap offset outside root direct block.");
            return (_rootAddress, (long)heapOffset);
        }
        var root = ReadIndirect(_rootAddress, 0);
        var rowOffset = 0UL;
        for (var row = 0; row < Math.Max(_currentRootRows, _maxDirectRows); row++)
        {
            var rowSize = RowSize(row);
            if (heapOffset >= rowOffset + (ulong)rowSize * (ulong)_width)
            {
                rowOffset += (ulong)rowSize * (ulong)_width;
                continue;
            }
            var index = (int)((heapOffset - rowOffset) / (ulong)rowSize);
            var offsetInBlock = (long)((heapOffset - rowOffset) % (ulong)rowSize);
            return (FindDirect(root, 0, row, index), offsetInBlock);
        }
        throw new InvalidDataException("HDF5: fractal heap offset not found.");
    }

    private long FindDirect(byte[] indirectBlock, int startRow, int currentRow, int index)
    {
        var p = 4 + 1 + _file.OffsetSize + _offsetSize;
        // Direct-block entries for all rows below maxDirectRows inside this indirect block's range.
        var directRows = Math.Max(0, Math.Min(_maxDirectRows - startRow, _currentRootRows - startRow));
        for (var r = 0; r < directRows; r++)
        {
            for (var i = 0; i < _width; i++)
            {
                var address = _file.ReadAddress(indirectBlock, p);
                p += _file.OffsetSize + (_filterLength > 0 ? _file.LengthSize + 4 : 0);
                if (startRow + r == currentRow && i == index)
                    return address;
            }
        }
        // Remaining rows point to child indirect blocks.
        for (var r = directRows; r < _currentRootRows - startRow; r++)
        {
            var childAddress = _file.ReadAddress(indirectBlock, p);
            p += _file.OffsetSize;
            var childStartRow = startRow + r;
            if (childStartRow <= currentRow && currentRow < childStartRow + _width)
                return FindDirect(ReadIndirect(childAddress, childStartRow), childStartRow, currentRow, index);
        }
        throw new InvalidDataException("HDF5: fractal heap direct block not found.");
    }

    private byte[] ReadIndirect(long address, int startRow)
    {
        var head = _file.Read(address, 4 + 1 + _file.OffsetSize + _offsetSize);
        if (Encoding.ASCII.GetString(head, 0, 4) != "FHIB")
            throw new InvalidDataException("HDF5: invalid fractal heap indirect block.");
        var entryBytes = _file.OffsetSize + (_filterLength > 0 ? _file.LengthSize + 4 : 0);
        var directRows = Math.Max(0, Math.Min(_maxDirectRows - startRow, _currentRootRows - startRow));
        var size = 4 + 1 + _file.OffsetSize + _offsetSize
                   + directRows * _width * entryBytes
                   + Math.Max(0, _currentRootRows - startRow - directRows) * _width * _file.OffsetSize + 4;
        return _file.Read(address, (int)Math.Min(size, HdfFile.MaxReadBytes));
    }

    private long RowSize(int row) =>
        row <= 1 ? _startBlockSize : Math.Min(_maxDirectSize, _startBlockSize << Math.Min(row - 1, 30));

    private static int BitsFor(long size) => (Bits(size) + 7) / 8;

    private static int Bits(long value)
    {
        var bits = 0;
        while (value > 0)
        {
            value >>= 1;
            bits++;
        }
        return bits;
    }

    private static int Log2(long value) => Bits(value) - 1;
}
