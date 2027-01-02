// Reads HDF5 chunk indexes (v1 B-tree, fixed array, extensible array, v2 B-tree, single/implicit)
// and reverses the shuffle / deflate / fletcher32 filter pipeline used by NetCDF-4 and HDF5 datasets.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Filee.Engines.Hdf;

internal sealed record HdfChunk(long[] ScaledOffsets, long Address, long StoredSize, uint FilterMask, long UnfilteredSize);

internal static class HdfChunks
{
    private const int MaxStoredChunk = 256 * 1024 * 1024;

    public static List<HdfChunk> Read(HdfFile file, HdfLayout layout, long[] dims, int elementSize,
        CancellationToken cancellationToken)
    {
        if (layout.ChunkDimensions is not { Length: > 0 } chunkDims || chunkDims.Length != dims.Length)
            throw new InvalidDataException("HDF5: missing or mismatched chunk dimensions.");
        var chunkBytes = checked(chunkDims.Aggregate(1L, (a, b) => a * b) * elementSize);
        var chunks = layout.ChunkIndexType switch
        {
            0 => ReadV1BTree(file, layout, dims, chunkBytes, cancellationToken),
            1 => [new HdfChunk(new long[dims.Length], layout.ChunkIndexAddress,
                layout.SingleChunkFiltered ? layout.SingleChunkFilteredSize : chunkBytes,
                layout.SingleChunkFilterMask, chunkBytes)],
            2 => ReadImplicit(file, layout, dims, chunkBytes, cancellationToken),
            3 => ReadFixedArray(file, layout.ChunkIndexAddress, layout, dims, chunkBytes, cancellationToken),
            4 => ReadExtensibleArray(file, layout.ChunkIndexAddress, layout, dims, chunkBytes, cancellationToken),
            5 => ReadBtreeV2(file, layout, dims, chunkBytes, cancellationToken),
            _ => throw new InvalidDataException("HDF5: unsupported chunk index type."),
        };
        return chunks;
    }

    public static byte[] DecodeChunk(HdfFile file, HdfChunk chunk, List<HdfFilter> filters, int elementSize)
    {
        if (chunk.StoredSize < 0 || chunk.StoredSize > MaxStoredChunk)
            throw new InvalidDataException("HDF5: chunk size out of range.");
        var bytes = file.Read(chunk.Address, checked((int)chunk.StoredSize));
        for (var i = filters.Count - 1; i >= 0; i--)
        {
            if ((chunk.FilterMask & (1u << i)) != 0)
                continue;
            var filter = filters[i];
            switch (filter.Id)
            {
                case 1: // DEFLATE
                    bytes = Inflate(bytes, chunk.UnfilteredSize);
                    break;
                case 2: // SHUFFLE
                    bytes = Unshuffle(bytes, filter.ClientData.Length > 0 ? (int)filter.ClientData[0] : elementSize);
                    break;
                case 3: // FLETCHER32: checksum trailer is stripped, not validated
                    if (bytes.Length < 4)
                        throw new InvalidDataException("HDF5: truncated fletcher32 checksum.");
                    bytes = bytes[..^4];
                    break;
                default:
                    throw new InvalidDataException($"HDF5: unsupported filter {filter.Id} ({filter.Name ?? "unknown"}).");
            }
        }
        if (bytes.Length != chunk.UnfilteredSize)
            throw new InvalidDataException("HDF5: unfiltered chunk size does not match dataset layout.");
        return bytes;
    }

    private static byte[] Inflate(byte[] compressed, long expected)
    {
        if (expected < 0 || expected > MaxStoredChunk)
            throw new InvalidDataException("HDF5: unfiltered chunk size out of range.");
        using var input = new MemoryStream(compressed, writable: false);
        try
        {
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream((int)Math.Min(expected, MaxStoredChunk));
            zlib.CopyTo(output);
            if (output.Length != expected)
                throw new InvalidDataException("HDF5: inflated chunk size does not match dataset layout.");
            return output.ToArray();
        }
        catch (InvalidDataException)
        {
            throw;
        }
    }

    private static byte[] Unshuffle(byte[] bytes, int elementSize)
    {
        if (elementSize <= 1)
            return bytes;
        if (elementSize > 256 || bytes.Length % elementSize != 0)
            throw new InvalidDataException("HDF5: invalid shuffle element size.");
        var groups = bytes.Length / elementSize;
        var result = new byte[bytes.Length];
        for (var b = 0; b < elementSize; b++)
            for (var g = 0; g < groups; g++)
                result[g * elementSize + b] = bytes[b * groups + g];
        return result;
    }

    private static List<HdfChunk> ReadV1BTree(HdfFile file, HdfLayout layout, long[] dims, long chunkBytes,
        CancellationToken cancellationToken)
    {
        // v1 chunk key: uint32 stored size, uint32 filter mask, (rank + 1) × uint64 chunk offsets.
        var keySize = 8 + 8 * (dims.Length + 1);
        var chunks = new List<HdfChunk>();
        var stack = new Stack<long>();
        var seen = new HashSet<long>();
        stack.Push(layout.ChunkIndexAddress);
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var address = stack.Pop();
            if (!seen.Add(address) || seen.Count > HdfFile.MaxChunks)
                throw new InvalidDataException("HDF5: too many chunk B-tree nodes.");
            var node = file.Read(address, 12 + 2 * file.OffsetSize);
            if (Encoding.ASCII.GetString(node, 0, 4) != "TREE" || node[4] != 1)
                throw new InvalidDataException("HDF5: invalid chunk B-tree node.");
            var level = node[5];
            var entries = BinaryPrimitives.ReadUInt16LittleEndian(node[6..]);
            if (entries > 1024)
                throw new InvalidDataException("HDF5: chunk B-tree node too large.");
            var full = file.Read(address, 8 + 2 * file.OffsetSize + entries * (keySize + file.OffsetSize) + keySize);
            var p = 8 + 2 * file.OffsetSize;
            for (var i = 0; i < entries; i++)
            {
                var storedSize = BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(p));
                var filterMask = BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(p + 4));
                var scaled = new long[dims.Length];
                for (var d = 0; d < dims.Length; d++)
                    scaled[d] = (long)file.ReadUInt(full, p + 8 + 8 * d, 8);
                p += keySize;
                var child = file.ReadAddress(full, p);
                p += file.OffsetSize;
                if (level == 0)
                {
                    if (chunks.Count >= HdfFile.MaxChunks)
                        throw new InvalidDataException("HDF5: too many chunks.");
                    chunks.Add(new HdfChunk(scaled, child, storedSize, filterMask, chunkBytes));
                }
                else
                    stack.Push(child);
            }
        }
        return chunks;
    }

    private static List<HdfChunk> ReadImplicit(HdfFile file, HdfLayout layout, long[] dims, long chunkBytes,
        CancellationToken cancellationToken)
    {
        var grid = Grid(dims, layout.ChunkDimensions!);
        var index = new long[dims.Length];
        var chunks = new List<HdfChunk>();
        var address = layout.ChunkIndexAddress;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (chunks.Count >= HdfFile.MaxChunks)
                throw new InvalidDataException("HDF5: too many chunks.");
            chunks.Add(new HdfChunk((long[])index.Clone(), address, chunkBytes, 0, chunkBytes));
            address = checked(address + chunkBytes);
            if (!Increment(index, grid))
                break;
        }
        return chunks;
    }

    private static List<HdfChunk> ReadFixedArray(HdfFile file, long headerAddress, HdfLayout layout, long[] dims,
        long chunkBytes, CancellationToken cancellationToken)
    {
        var head = file.Read(headerAddress, 8 + 2 * file.LengthSize + 2 * file.OffsetSize + 4);
        if (Encoding.ASCII.GetString(head, 0, 4) != "FAHD" || head[4] != 0)
            throw new InvalidDataException("HDF5: invalid fixed array header.");
        var clientId = head[5];
        var rawElmtSize = head[6];
        var pageBits = head[7];
        var nelmts = file.ReadLength(head, 8);
        var dblkAddress = file.ReadAddress(head, 8 + file.LengthSize);
        if (nelmts > HdfFile.MaxChunks || rawElmtSize > 64 || clientId > 1)
            throw new InvalidDataException("HDF5: invalid fixed array parameters.");
        var chunkSizeLen = rawElmtSize - file.OffsetSize - 4;
        var pageNelmts = pageBits > 0 ? 1 << pageBits : 0;
        var chunks = new List<HdfChunk>((int)nelmts);
        if (file.IsUndefined(dblkAddress) || nelmts == 0)
            return chunks;
        var prefixLen = 4 + 3 + file.OffsetSize;
        var prefix = file.Read(dblkAddress, prefixLen);
        if (Encoding.ASCII.GetString(prefix, 0, 4) != "FADB")
            throw new InvalidDataException("HDF5: invalid fixed array data block.");
        var dataStart = dblkAddress + prefixLen;
        var elementBytes = new byte[nelmts * rawElmtSize];
        if (pageNelmts == 0)
        {
            var inline = file.Read(dblkAddress, (int)Math.Min(nelmts * rawElmtSize + prefixLen + 4,
                HdfFile.MaxReadBytes));
            Array.Copy(inline, prefixLen, elementBytes, 0, elementBytes.Length);
        }
        else
        {
            var npages = (nelmts + pageNelmts - 1) / pageNelmts;
            var flagBytes = (npages + 7) / 8;
            var paged = file.Read(dblkAddress, (int)(prefixLen + flagBytes));
            var pageStart = dataStart + flagBytes;
            for (var page = 0; page < npages; page++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((paged[prefixLen + page / 8] & (0x80 >> (page % 8))) == 0)
                    continue;
                var count = (int)Math.Min(pageNelmts, nelmts - page * pageNelmts);
                var block = file.Read(pageStart + page * ((long)pageNelmts * rawElmtSize + 4),
                    count * rawElmtSize + 4);
                Array.Copy(block, 0, elementBytes, (int)(page * pageNelmts * rawElmtSize), count * rawElmtSize);
            }
        }
        for (var i = 0; i < nelmts; i++)
        {
            var e = i * rawElmtSize;
            var address = file.ReadAddress(elementBytes, e);
            if (file.IsUndefined(address))
                continue;
            var storedSize = clientId == 0 ? chunkBytes : (long)file.ReadUInt(elementBytes, e + file.OffsetSize, chunkSizeLen);
            var mask = clientId == 0 ? 0u : BinaryPrimitives.ReadUInt32LittleEndian(elementBytes.AsSpan(e + rawElmtSize - 4));
            chunks.Add(new HdfChunk(ChunkCoords(i, dims, layout.ChunkDimensions!), address, storedSize, mask, chunkBytes));
        }
        return chunks;
    }

    private static List<HdfChunk> ReadExtensibleArray(HdfFile file, long headerAddress, HdfLayout layout, long[] dims,
        long chunkBytes, CancellationToken cancellationToken)
    {
        var head = file.Read(headerAddress, 12 + 8 * file.LengthSize + file.OffsetSize);
        if (Encoding.ASCII.GetString(head, 0, 4) != "EAHD" || head[4] != 0)
            throw new InvalidDataException("HDF5: invalid extensible array header.");
        var clientId = head[5];
        var rawElmtSize = head[6];
        var maxBits = head[7];
        var idxBlkElmts = head[8];
        var dblkMinElmts = head[9];
        var supBlkMinPtrs = head[10];
        var pageBits = head[11];
        var p = 12;
        var nsuper = file.ReadLength(head, p); p += file.LengthSize;
        p += file.LengthSize; // super block size
        p += file.LengthSize; // number of data blocks
        p += file.LengthSize; // data block size
        p += file.LengthSize; // max index set
        var nelmts = file.ReadLength(head, p); p += file.LengthSize;
        var idxAddress = file.ReadAddress(head, p);
        if (nelmts > HdfFile.MaxChunks || rawElmtSize > 64 || clientId > 1 || supBlkMinPtrs < 2)
            throw new InvalidDataException("HDF5: invalid extensible array parameters.");
        var arrOffSize = (maxBits + 7) / 8;
        var chunkSizeLen = rawElmtSize - file.OffsetSize - 4;
        var chunks = new List<HdfChunk>((int)nelmts);
        void AddElement(byte[] buffer, int at, long index)
        {
            var address = file.ReadAddress(buffer, at);
            if (file.IsUndefined(address))
                return;
            var stored = clientId == 0 ? chunkBytes : (long)file.ReadUInt(buffer, at + file.OffsetSize, chunkSizeLen);
            var mask = clientId == 0 ? 0u : BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(at + rawElmtSize - 4));
            chunks.Add(new HdfChunk(ChunkCoords(index, dims, layout.ChunkDimensions!), address, stored, mask, chunkBytes));
        }
        if (file.IsUndefined(idxAddress))
            return chunks;
        var iblkPrefix = 4 + 3 + file.OffsetSize;
        var iblkHead = file.Read(idxAddress, iblkPrefix);
        if (Encoding.ASCII.GetString(iblkHead, 0, 4) != "EAIB")
            throw new InvalidDataException("HDF5: invalid extensible array index block.");
        var iblkNsblks = 2 * (int)Math.Log2(supBlkMinPtrs);
        var ndblkAddrs = 0;
        for (var u = 0; u < iblkNsblks; u++)
            ndblkAddrs += 1 << (u / 2);
        var nsblkAddrs = Math.Max(0, (int)nsuper - iblkNsblks);
        var dblkAddrsOffset = iblkPrefix + idxBlkElmts * rawElmtSize;
        var sblkAddrsOffset = dblkAddrsOffset + ndblkAddrs * file.OffsetSize;
        var fullIdx = file.Read(idxAddress,
            (int)Math.Min(sblkAddrsOffset + nsblkAddrs * file.OffsetSize, HdfFile.MaxReadBytes));
        for (var i = 0; i < idxBlkElmts && i < nelmts; i++)
            AddElement(fullIdx, iblkPrefix + i * rawElmtSize, i);

        long ElementOffsetOfGroup(int u) => idxBlkElmts +
            Enumerable.Range(0, u).Sum(k => (1L << (k / 2)) * (1L << ((k + 1) / 2)) * dblkMinElmts);
        long DblkNelmts(int u) => (1L << ((u + 1) / 2)) * dblkMinElmts;
        int DblkPages(int u) => pageBits > 0 ? (int)((DblkNelmts(u) + (1 << pageBits) - 1) >> pageBits) : 0;

        for (var g = 0; g < nsuper; g++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long dblkAddr;
            long firstIndex;
            int dblkNelmts;
            byte[]? initFlags = null;
            if (g < iblkNsblks)
            {
                dblkAddr = file.ReadAddress(fullIdx, dblkAddrsOffset + g * file.OffsetSize);
                firstIndex = ElementOffsetOfGroup(g);
                dblkNelmts = (int)DblkNelmts(g);
            }
            else
            {
                var sblkAddr = file.ReadAddress(fullIdx, sblkAddrsOffset + (g - iblkNsblks) * file.OffsetSize);
                if (file.IsUndefined(sblkAddr))
                    continue;
                var sPrefix = 4 + 3 + file.OffsetSize + arrOffSize;
                var sblkHead = file.Read(sblkAddr, sPrefix);
                if (Encoding.ASCII.GetString(sblkHead, 0, 4) != "EASB")
                    throw new InvalidDataException("HDF5: invalid extensible array secondary block.");
                var ndblksInGroup = 1 << (g / 2);
                dblkNelmts = (int)DblkNelmts(g);
                var npages = DblkPages(g);
                var flagLen = ndblksInGroup * ((npages + 7) / 8);
                var sblk = file.Read(sblkAddr, sPrefix + flagLen + ndblksInGroup * file.OffsetSize);
                initFlags = sblk.AsSpan(sPrefix, flagLen).ToArray();
                firstIndex = ElementOffsetOfGroup(g) + (long)file.ReadUInt(sblk, 4 + 3 + file.OffsetSize, arrOffSize);
                dblkAddr = file.ReadAddress(sblk, sPrefix + flagLen);
            }
            if (file.IsUndefined(dblkAddr))
                continue;
            var pages = DblkPages(g);
            var pageNelmts = pages > 0 ? 1 << pageBits : dblkNelmts;
            var dbPrefix = 4 + 3 + file.OffsetSize + arrOffSize;
            var dblkHead = file.Read(dblkAddr, dbPrefix);
            if (Encoding.ASCII.GetString(dblkHead, 0, 4) != "EADB")
                throw new InvalidDataException("HDF5: invalid extensible array data block.");
            var dataStart = dblkAddr + dbPrefix;
            for (var page = 0; page < Math.Max(1, pages); page++)
            {
                if (initFlags is not null)
                {
                    var bit = page / 8;
                    if (bit >= initFlags.Length || (initFlags[bit] & (0x80 >> (page % 8))) == 0)
                        continue;
                }
                var count = Math.Min(pageNelmts, dblkNelmts - page * pageNelmts);
                if (count <= 0)
                    break;
                var bytes = file.Read(dataStart + (long)page * (pageNelmts * rawElmtSize + 4),
                    count * rawElmtSize + 4);
                for (var i = 0; i < count; i++)
                {
                    var index = firstIndex + page * pageNelmts + i;
                    if (index < nelmts)
                        AddElement(bytes, i * rawElmtSize, index);
                }
            }
        }
        return chunks;
    }

    private static List<HdfChunk> ReadBtreeV2(HdfFile file, HdfLayout layout, long[] dims, long chunkBytes,
        CancellationToken cancellationToken)
    {
        var head = file.Read(layout.ChunkIndexAddress, 16 + 2 + file.OffsetSize + 2 + file.LengthSize + 4);
        if (Encoding.ASCII.GetString(head, 0, 4) != "BTHD" || head[4] != 0)
            throw new InvalidDataException("HDF5: invalid v2 B-tree header.");
        var recType = head[5];
        var nodeSize = checked((int)file.ReadUInt(head, 6, 4));
        var recSize = BinaryPrimitives.ReadUInt16LittleEndian(head[10..]);
        var depth = BinaryPrimitives.ReadUInt16LittleEndian(head[12..]);
        var rootAddr = file.ReadAddress(head, 16);
        var rootRecords = BinaryPrimitives.ReadUInt16LittleEndian(head[(16 + file.OffsetSize)..]);
        if (recType is not (10 or 11) || nodeSize < 64 || recSize is < 8 or > 512 || depth > 32)
            throw new InvalidDataException("HDF5: unsupported v2 chunk B-tree geometry.");
        var leafMax = (nodeSize - 10) / recSize;
        var nodeBytes = BytesFor(leafMax);
        var widths = new List<(int NodeBytes, int SubtreeBytes)> { (nodeBytes, 0) };
        var currentMax = leafMax;
        for (var level = 1; level <= depth; level++)
        {
            var ptr = file.OffsetSize + nodeBytes + widths[level - 1].SubtreeBytes;
            var internalMax = (nodeSize - 10 - file.OffsetSize - nodeBytes
                               - (level > 1 ? widths[level - 1].SubtreeBytes : 0)) / (recSize + ptr);
            if (internalMax < 1)
                throw new InvalidDataException("HDF5: invalid v2 B-tree node size.");
            currentMax = checked((int)Math.Min(int.MaxValue, (long)internalMax * currentMax));
            widths.Add((nodeBytes, level == 1 ? 0 : BytesFor(currentMax)));
        }
        var chunks = new List<HdfChunk>();
        var stack = new Stack<(long Address, int Records, int Level)>();
        var seen = new HashSet<long>();
        if (!file.IsUndefined(rootAddr))
            stack.Push((rootAddr, rootRecords, depth));
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (address, records, level) = stack.Pop();
            if (!seen.Add(address) || seen.Count > HdfFile.MaxChunks)
                throw new InvalidDataException("HDF5: too many v2 B-tree nodes.");
            var node = file.Read(address, nodeSize);
            var sig = Encoding.ASCII.GetString(node, 0, 4);
            if (level == 0)
            {
                if (sig != "BTLF" || node[5] != recType)
                    throw new InvalidDataException("HDF5: invalid v2 B-tree leaf node.");
                if (records > leafMax)
                    throw new InvalidDataException("HDF5: v2 B-tree leaf record count out of range.");
                for (var i = 0; i < records; i++)
                {
                    var r = 6 + i * recSize;
                    var chunkAddress = file.ReadAddress(node, r);
                    var p = r + file.OffsetSize;
                    long stored = chunkBytes;
                    uint mask = 0;
                    if (recType == 11)
                    {
                        var storedLen = recSize - file.OffsetSize - 4 - 8 * dims.Length;
                        stored = (long)file.ReadUInt(node, p, storedLen);
                        p += storedLen;
                        mask = BinaryPrimitives.ReadUInt32LittleEndian(node.AsSpan(p));
                        p += 4;
                    }
                    var scaled = new long[dims.Length];
                    for (var d = 0; d < dims.Length && p + 8 <= node.Length; d++)
                    {
                        scaled[d] = (long)file.ReadUInt(node, p, 8);
                        p += 8;
                    }
                    if (chunks.Count >= HdfFile.MaxChunks)
                        throw new InvalidDataException("HDF5: too many chunks.");
                    chunks.Add(new HdfChunk(scaled, chunkAddress, stored, mask, chunkBytes));
                }
            }
            else
            {
                if (sig != "BTIN" || node[5] != recType)
                    throw new InvalidDataException("HDF5: invalid v2 B-tree internal node.");
                var (childNodeBytes, subtreeBytes) = widths[level];
                var childPtrSize = file.OffsetSize + childNodeBytes + subtreeBytes;
                if (records > (nodeSize - 10) / (recSize + childPtrSize))
                    throw new InvalidDataException("HDF5: v2 B-tree internal record count out of range.");
                var cp = 6 + records * recSize;
                for (var i = 0; i <= records; i++)
                {
                    var child = file.ReadAddress(node, cp);
                    cp += file.OffsetSize;
                    var childRecords = (int)file.ReadUInt(node, cp, childNodeBytes);
                    cp += childNodeBytes + subtreeBytes;
                    if (!file.IsUndefined(child) && childRecords > 0)
                        stack.Push((child, childRecords, level - 1));
                }
            }
        }
        return chunks;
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

    private static long[] Grid(long[] dims, int[] chunkDims) =>
        dims.Select((d, i) => (d + chunkDims[i] - 1) / chunkDims[i]).ToArray();

    private static bool Increment(long[] index, long[] grid)
    {
        for (var d = index.Length - 1; d >= 0; d--)
        {
            index[d]++;
            if (index[d] < grid[d])
                return true;
            index[d] = 0;
        }
        return false;
    }

    private static long[] ChunkCoords(long chunkIndex, long[] dims, int[] chunkDims)
    {
        var grid = Grid(dims, chunkDims);
        var coords = new long[grid.Length];
        for (var d = grid.Length - 1; d >= 0; d--)
        {
            coords[d] = chunkIndex % grid[d];
            chunkIndex /= grid[d];
        }
        return coords;
    }
}
