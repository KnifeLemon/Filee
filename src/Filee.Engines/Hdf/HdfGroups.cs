// Reads group members from HDF5 legacy symbol tables (v1 B-tree + local heap) and modern link messages.
// Dense groups (fractal heap + v2 B-tree) are handled by HdfDense.cs.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Hdf;

internal static class HdfGroups
{
    public static List<HdfLink> Read(HdfFile file, HdfObjectHeader header)
    {
        if (header.Links.Count > 0)
            return header.Links;
        if (header.LinkInfo is { } dense && !file.IsUndefined(dense.NameBTreeAddress))
            return HdfDense.ReadLinks(file, dense);
        if (header.SymbolTableBTree is { } btree && header.SymbolTableHeap is { } heap)
            return ReadSymbolTable(file, btree, heap);
        return [];
    }

    private static List<HdfLink> ReadSymbolTable(HdfFile file, long btreeAddress, long heapAddress)
    {
        var heap = ReadLocalHeap(file, heapAddress);
        var nodes = new List<long>();
        CollectSymbolNodes(file, btreeAddress, nodes);
        var links = new List<HdfLink>();
        var entrySize = file.LengthSize + file.OffsetSize + 24;
        foreach (var nodeAddress in nodes)
        {
            var head = file.Read(nodeAddress, 8);
            if (Encoding.ASCII.GetString(head, 0, 4) != "SNOD" || head[4] != 1)
                throw new InvalidDataException("HDF5: invalid symbol table node.");
            var count = BinaryPrimitives.ReadUInt16LittleEndian(head[6..]);
            if (count * entrySize > HdfFile.MaxReadBytes)
                throw new InvalidDataException("HDF5: symbol table node too large.");
            var data = file.Read(nodeAddress, 8 + count * entrySize);
            for (var i = 0; i < count; i++)
            {
                var p = 8 + i * entrySize;
                var nameOffset = file.ReadLength(data, p);
                p += file.LengthSize;
                var objectAddress = file.ReadAddress(data, p);
                p += file.OffsetSize;
                var cacheType = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p));
                if (cacheType > 2)
                    throw new InvalidDataException("HDF5: unknown symbol table cache type.");
                var name = ReadHeapString(heap, nameOffset);
                if (cacheType == 2)
                    continue; // soft link: cached target offset, no object header
                links.Add(new HdfLink(name, objectAddress, 0));
            }
        }
        return links;
    }

    private static void CollectSymbolNodes(HdfFile file, long address, List<long> nodes)
    {
        var seen = new HashSet<long>();
        var stack = new Stack<long>();
        stack.Push(address);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!seen.Add(current) || seen.Count > HdfFile.MaxObjects)
                throw new InvalidDataException("HDF5: too many group B-tree nodes.");
            var head = file.Read(current, 12 + 2 * file.OffsetSize);
            if (Encoding.ASCII.GetString(head, 0, 4) != "TREE" || head[4] != 0)
                throw new InvalidDataException("HDF5: invalid group B-tree node.");
            var level = head[5];
            var entries = BinaryPrimitives.ReadUInt16LittleEndian(head[6..]);
            var p = 8 + 2 * file.OffsetSize;
            for (var i = 0; i < entries; i++)
            {
                p += file.LengthSize; // key
                if (p + file.OffsetSize > head.Length)
                    throw new InvalidDataException("HDF5: truncated group B-tree node.");
                var child = file.ReadAddress(head, p);
                p += file.OffsetSize;
                if (level == 0)
                    nodes.Add(child);
                else
                    stack.Push(child);
            }
        }
    }

    private static byte[] ReadLocalHeap(HdfFile file, long address)
    {
        var head = file.Read(address, 8 + 2 * file.LengthSize + file.OffsetSize);
        if (Encoding.ASCII.GetString(head, 0, 4) != "HEAP" || head[4] != 0)
            throw new InvalidDataException("HDF5: invalid local heap.");
        var size = file.ReadLength(head, 8);
        var dataAddress = file.ReadAddress(head, 8 + 2 * file.LengthSize);
        if (size > HdfFile.MaxReadBytes)
            throw new InvalidDataException("HDF5: local heap too large.");
        return file.Read(dataAddress, (int)size);
    }

    private static string ReadHeapString(byte[] heap, long offset)
    {
        if (offset < 0 || offset >= heap.Length)
            throw new InvalidDataException("HDF5: local heap offset out of range.");
        var start = (int)offset;
        var end = Array.IndexOf(heap, (byte)0, start);
        if (end < 0)
            end = heap.Length;
        return Encoding.UTF8.GetString(heap, start, end - start);
    }
}
