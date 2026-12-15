// [MS-PST] Lists, Tables, and Properties (LTP) layer: Heap-on-Node (HN), BTree-on-Heap (BTH), Property Context (PC),
// and Table Context (TC) readers, plus safe MAPI property value decoding.

using System.Buffers.Binary;
using System.Text;
using Filee.Core.Conversion;

namespace Filee.Engines.Email;

/// <summary>Common MAPI property types ([MS-OXCDATA] §2.11.1).</summary>
internal static class MapiType
{
    public const ushort Int16 = 0x0002;
    public const ushort Int32 = 0x0003;
    public const ushort Float32 = 0x0004;
    public const ushort Float64 = 0x0005;
    public const ushort Currency = 0x0006;
    public const ushort FloatTime = 0x0007;
    public const ushort ErrorCode = 0x000A;
    public const ushort Boolean = 0x000B;
    public const ushort Object = 0x000D;
    public const ushort Int64 = 0x0014;
    public const ushort String8 = 0x001E;
    public const ushort String = 0x001F;
    public const ushort Time = 0x0040;
    public const ushort Guid = 0x0048;
    public const ushort Binary = 0x0102;

    public static bool IsInlineInPc(ushort type) =>
        type is Int16 or Int32 or Float32 or ErrorCode or Boolean;

    public static bool IsInlineInTc(ushort type) =>
        type is Int16 or Int32 or Float32 or Float64 or Currency or FloatTime or ErrorCode or Boolean or Int64 or Time;
}

/// <summary>Heap-on-Node (HN, [MS-PST] §2.3.1): manages variable-size allocations across one or more NDB data blocks.</summary>
internal sealed class PstHeap
{
    private const byte HeapSignature = 0xEC;
    public const byte ClientPropertyContext = 0xBC;
    public const byte ClientTableContext = 0x7C;

    private readonly List<byte[]> _blocks;

    public byte ClientSig { get; }
    public uint HidUserRoot { get; }

    private PstHeap(List<byte[]> blocks, byte clientSig, uint hidUserRoot)
    {
        _blocks = blocks;
        ClientSig = clientSig;
        HidUserRoot = hidUserRoot;
    }

    public static PstHeap Open(List<byte[]> blocks)
    {
        if (blocks.Count == 0 || blocks[0].Length < 12)
            throw new ConversionRefusedException("error.pst_invalid", "hn header");

        var first = blocks[0];
        if (first[2] != HeapSignature)
            throw new ConversionRefusedException("error.pst_invalid", $"hn sig 0x{first[2]:X2}");

        var clientSig = first[3];
        var hidUserRoot = BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(4));
        return new PstHeap(blocks, clientSig, hidUserRoot);
    }

    /// <summary>Resolves a 32-bit HID to its slice within the heap's block list.</summary>
    public ReadOnlyMemory<byte> ReadHid(uint hid)
    {
        if (hid == 0)
            return ReadOnlyMemory<byte>.Empty;
        if ((hid & 0x1F) != 0)
            throw new ConversionRefusedException("error.pst_invalid", "hid type");

        var index = (int)((hid >> 5) & 0x7FF);
        if (index == 0)
            return ReadOnlyMemory<byte>.Empty;

        var blockIndex = (int)(hid >> 16);
        if ((uint)blockIndex >= (uint)_blocks.Count)
            throw new ConversionRefusedException("error.pst_invalid", "hid block");

        var block = _blocks[blockIndex];
        if (block.Length < 4)
            throw new ConversionRefusedException("error.pst_invalid", "hn block");

        var ibHnpm = BinaryPrimitives.ReadUInt16LittleEndian(block);
        if (ibHnpm + 4 > block.Length)
            throw new ConversionRefusedException("error.pst_invalid", "hnpagemap");

        var cAlloc = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(ibHnpm));
        var allocIndex = index - 1;
        if (allocIndex >= cAlloc)
            throw new ConversionRefusedException("error.pst_invalid", "hid index");

        var tableEnd = ibHnpm + 4 + (cAlloc + 1) * 2;
        if (tableEnd > block.Length)
            throw new ConversionRefusedException("error.pst_invalid", "hnpagemap entries");

        var start = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(ibHnpm + 4 + allocIndex * 2));
        var end = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(ibHnpm + 4 + (allocIndex + 1) * 2));
        if (start > end || end > block.Length)
            throw new ConversionRefusedException("error.pst_invalid", "hid range");

        return block.AsMemory(start, end - start);
    }
}

/// <summary>Lazily resolves HNIDs for a Property Context or Table Context, caching results by HNID and subnode BID.</summary>
internal sealed class PstHnidResolver(
    PstHeap heap,
    IReadOnlyDictionary<uint, PstSubnodeEntry> subnodes,
    PstNdb ndb,
    PstReadBudget? messageBudget,
    CancellationToken cancellationToken)
{
    private readonly Dictionary<uint, byte[]> _byHnid = [];
    private readonly Dictionary<ulong, byte[]> _byBid = [];

    public byte[] Resolve(uint hnid)
    {
        if (hnid == 0)
            return [];
        if (_byHnid.TryGetValue(hnid, out var cached))
            return cached;

        byte[] data;
        if ((hnid & 0x1F) == 0)
        {
            var slice = heap.ReadHid(hnid);
            ndb.ChargeReadBytes(slice.Length, messageBudget);
            data = slice.ToArray();
        }
        else if (subnodes.TryGetValue(hnid, out var subnode))
        {
            var bidKey = subnode.BidData & ~1UL;
            if (bidKey == 0)
            {
                data = [];
            }
            else if (_byBid.TryGetValue(bidKey, out var cachedBid))
            {
                data = cachedBid;
            }
            else
            {
                data = ndb.ReadDataBytes(subnode.BidData, cancellationToken, messageBudget);
                _byBid[bidKey] = data;
            }
        }
        else
        {
            data = [];
        }

        _byHnid[hnid] = data;
        return data;
    }
}

/// <summary>BTree-on-Heap (BTH, [MS-PST] §2.3.2) reader with cycle and depth guards.</summary>
internal static class PstBth
{
    private const byte BthSignature = 0xB5;

    public static List<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> ReadAll(
        PstHeap heap,
        uint headerHid,
        PstLimits limits,
        CancellationToken cancellationToken)
    {
        var results = new List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>)>();
        if (headerHid == 0)
            return results;

        var header = heap.ReadHid(headerHid).Span;
        if (header.Length < 8 || header[0] != BthSignature)
            throw new ConversionRefusedException("error.pst_invalid", "bth header");

        var cbKey = header[1];
        var cbEnt = header[2];
        var levels = header[3];
        var hidRoot = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);

        if (cbKey is not (2 or 4 or 8 or 16) || cbEnt == 0)
            throw new ConversionRefusedException("error.pst_invalid", "bth sizes");
        if (levels > limits.MaxBthDepth)
            throw new ConversionRefusedException("error.document_too_large", $"bth depth {levels}");
        if (hidRoot == 0)
            return results;

        var visited = new HashSet<uint>();
        Walk(heap, hidRoot, levels, cbKey, cbEnt, visited, results, limits, cancellationToken);
        return results;
    }

    private static void Walk(
        PstHeap heap,
        uint hid,
        int level,
        int cbKey,
        int cbEnt,
        HashSet<uint> visited,
        List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>)> results,
        PstLimits limits,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!visited.Add(hid))
            throw new ConversionRefusedException("error.pst_invalid", "bth cycle");

        var data = heap.ReadHid(hid);
        if (level > 0)
        {
            var entrySize = cbKey + 4;
            var count = data.Length / entrySize;
            for (var i = 0; i < count; i++)
            {
                var childHid = BinaryPrimitives.ReadUInt32LittleEndian(data.Span.Slice(i * entrySize + cbKey, 4));
                if (childHid != 0)
                    Walk(heap, childHid, level - 1, cbKey, cbEnt, visited, results, limits, cancellationToken);
            }
            return;
        }

        var leafSize = cbKey + cbEnt;
        var leafCount = data.Length / leafSize;
        for (var i = 0; i < leafCount; i++)
        {
            if (results.Count >= limits.MaxBthEntries)
                throw new ConversionRefusedException("error.document_too_large", $"bth entries > {limits.MaxBthEntries}");

            var offset = i * leafSize;
            results.Add((data.Slice(offset, cbKey), data.Slice(offset + cbKey, cbEnt)));
        }
    }
}

/// <summary>Collection of MAPI properties with lazy HNID resolution and safe typed accessors.</summary>
internal sealed class PstPropertyBag(PstHnidResolver? resolver = null)
{
    private readonly record struct PstPropertyEntry(ushort Type, byte[]? InlineData, uint Hnid);

    private static readonly long MaxFileTimeTicks = DateTimeOffset.MaxValue.ToFileTime();
    private readonly Dictionary<ushort, PstPropertyEntry> _properties = [];

    public void SetInline(ushort propId, ushort propType, byte[] data) =>
        _properties[propId] = new PstPropertyEntry(propType, data, 0);

    public void SetHnid(ushort propId, ushort propType, uint hnid) =>
        _properties[propId] = new PstPropertyEntry(propType, null, hnid);

    private byte[] Resolve(PstPropertyEntry entry) =>
        entry.InlineData ?? (resolver is not null ? resolver.Resolve(entry.Hnid) : []);

    public int? GetInt32(ushort propId)
    {
        if (!_properties.TryGetValue(propId, out var prop) || prop.Type is not (MapiType.Int32 or MapiType.Int16))
            return null;
        var data = Resolve(prop);
        if (prop.Type == MapiType.Int32 && data.Length >= 4)
            return BinaryPrimitives.ReadInt32LittleEndian(data);
        if (prop.Type == MapiType.Int16 && data.Length >= 2)
            return BinaryPrimitives.ReadInt16LittleEndian(data);
        return null;
    }

    public uint? GetUInt32(ushort propId) =>
        GetInt32(propId) is { } value ? unchecked((uint)value) : null;

    public bool? GetBoolean(ushort propId)
    {
        if (!_properties.TryGetValue(propId, out var prop) || prop.Type != MapiType.Boolean)
            return null;
        var data = Resolve(prop);
        return data.Length == 0 ? null : data[0] != 0;
    }

    public DateTimeOffset? GetFileTime(ushort propId)
    {
        if (!_properties.TryGetValue(propId, out var prop) || prop.Type != MapiType.Time)
            return null;
        var data = Resolve(prop);
        if (data.Length < 8)
            return null;
        var fileTime = BinaryPrimitives.ReadInt64LittleEndian(data);
        if (fileTime <= 0 || fileTime > MaxFileTimeTicks)
            return null;
        try
        {
            return DateTimeOffset.FromFileTime(fileTime).ToUniversalTime();
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    public byte[]? GetBinary(ushort propId)
    {
        if (!_properties.TryGetValue(propId, out var prop) || prop.Type is not (MapiType.Binary or MapiType.Object))
            return null;
        return Resolve(prop);
    }

    public string? GetString(ushort propId, int codePage = 65001)
    {
        if (!_properties.TryGetValue(propId, out var prop) || prop.Type is not (MapiType.String or MapiType.String8))
            return null;
        return DecodeText(prop.Type, Resolve(prop), codePage);
    }

    public string? GetHtml(ushort propId, int codePage = 65001)
    {
        if (!_properties.TryGetValue(propId, out var prop) || prop.Type is not (MapiType.String or MapiType.String8 or MapiType.Binary))
            return null;
        var data = Resolve(prop);
        if (data.Length == 0)
            return null;
        if (prop.Type is MapiType.String or MapiType.String8)
            return DecodeText(prop.Type, data, codePage);
        return DecodeBytesAsText(data, codePage);
    }

    private static string? DecodeText(ushort propType, byte[] data, int codePage)
    {
        if (data.Length == 0)
            return "";
        if (propType == MapiType.String)
        {
            var len = data.Length & ~1;
            var text = Encoding.Unicode.GetString(data, 0, len);
            return text.TrimEnd('\0');
        }
        if (propType == MapiType.String8)
            return DecodeBytesAsText(data, codePage).TrimEnd('\0');
        return null;
    }

    private const int StrictEucKrCodePage = 51949;

    private static string DecodeBytesAsText(byte[] data, int codePage)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            return Encoding.UTF8.GetString(data, 3, data.Length - 3).TrimEnd('\0');
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            return Encoding.Unicode.GetString(data, 2, (data.Length - 2) & ~1).TrimEnd('\0');

        Encoding? encoding = null;
        if (codePage > 0)
        {
            try
            {
                // Outlook marks mail that arrived as euc-kr with 51949, strict EUC-KR, which holds only the 2,350 Hangul
                // syllables of KS X 1001. Such mail is nearly always CP949, so it is read as 949 (똠, 뷁 and many names),
                // the way DeclaredEncoding reads the euc-kr label.
                encoding = Encoding.GetEncoding(codePage == StrictEucKrCodePage ? 949 : codePage);
            }
            catch (ArgumentException)
            {
            }
            catch (NotSupportedException)
            {
            }
        }
        encoding ??= Encoding.UTF8;
        return encoding.GetString(data).TrimEnd('\0');
    }
}

/// <summary>Reads Property Contexts (PC, [MS-PST] §2.3.3) and Table Contexts (TC, [MS-PST] §2.3.4).</summary>
internal static class PstLtp
{
    public static PstPropertyBag ReadPropertyContext(
        PstNdb ndb,
        ulong bidData,
        IReadOnlyDictionary<uint, PstSubnodeEntry> subnodes,
        CancellationToken cancellationToken,
        PstReadBudget? messageBudget = null)
    {
        var blocks = ndb.ReadDataBlocks(bidData, cancellationToken, messageBudget);
        var heap = PstHeap.Open(blocks);
        if (heap.ClientSig != PstHeap.ClientPropertyContext)
            throw new ConversionRefusedException("error.pst_invalid", $"pc sig 0x{heap.ClientSig:X2}");

        var entries = PstBth.ReadAll(heap, heap.HidUserRoot, ndb.Limits, cancellationToken);
        var resolver = new PstHnidResolver(heap, subnodes, ndb, messageBudget, cancellationToken);
        var bag = new PstPropertyBag(resolver);
        foreach (var (key, value) in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (key.Length < 2 || value.Length < 6)
                throw new ConversionRefusedException("error.pst_invalid", "pc record");

            var propId = BinaryPrimitives.ReadUInt16LittleEndian(key.Span);
            var propType = BinaryPrimitives.ReadUInt16LittleEndian(value.Span);

            if (MapiType.IsInlineInPc(propType))
            {
                bag.SetInline(propId, propType, value.Span.Slice(2, 4).ToArray());
            }
            else
            {
                var hnid = BinaryPrimitives.ReadUInt32LittleEndian(value.Span[2..]);
                bag.SetHnid(propId, propType, hnid);
            }
        }

        return bag;
    }

    public static List<(uint RowId, PstPropertyBag Properties)> ReadTableContext(
        PstNdb ndb,
        ulong bidData,
        IReadOnlyDictionary<uint, PstSubnodeEntry> subnodes,
        CancellationToken cancellationToken,
        PstReadBudget? messageBudget = null)
    {
        var blocks = ndb.ReadDataBlocks(bidData, cancellationToken, messageBudget);
        var heap = PstHeap.Open(blocks);
        if (heap.ClientSig != PstHeap.ClientTableContext)
            throw new ConversionRefusedException("error.pst_invalid", $"tc sig 0x{heap.ClientSig:X2}");

        var tcInfo = heap.ReadHid(heap.HidUserRoot);
        var span = tcInfo.Span;
        if (span.Length < 22 || span[0] != PstHeap.ClientTableContext)
            throw new ConversionRefusedException("error.pst_invalid", "tcinfo");

        var cCols = span[1];
        var cebOffset = BinaryPrimitives.ReadUInt16LittleEndian(span[6..]); // rgib[2] = TCI_1b
        var rowSize = BinaryPrimitives.ReadUInt16LittleEndian(span[8..]);   // rgib[3] = TCI_bm
        var hidRowIndex = BinaryPrimitives.ReadUInt32LittleEndian(span[10..]);
        var hnidRows = BinaryPrimitives.ReadUInt32LittleEndian(span[14..]);

        if (22 + cCols * 8 > span.Length)
            throw new ConversionRefusedException("error.pst_invalid", "tc columns");

        var columns = new (ushort PropId, ushort PropType, ushort IbData, byte CbData, byte IBit)[cCols];
        for (var i = 0; i < cCols; i++)
        {
            var colSpan = span.Slice(22 + i * 8, 8);
            var tag = BinaryPrimitives.ReadUInt32LittleEndian(colSpan);
            var propType = (ushort)(tag & 0xFFFF);
            var propId = (ushort)(tag >> 16);
            var ibData = BinaryPrimitives.ReadUInt16LittleEndian(colSpan[4..]);
            var cbData = colSpan[6];
            var iBit = colSpan[7];
            columns[i] = (propId, propType, ibData, cbData, iBit);
        }

        if (hnidRows == 0 || rowSize == 0)
            return [];
        if (cebOffset > rowSize)
            throw new ConversionRefusedException("error.pst_invalid", "tc row layout");

        var indexEntries = PstBth.ReadAll(heap, hidRowIndex, ndb.Limits, cancellationToken);
        if (indexEntries.Count == 0)
            return [];
        if (indexEntries.Count > ndb.Limits.MaxTableRows)
            throw new ConversionRefusedException("error.document_too_large", $"rows > {ndb.Limits.MaxTableRows}");

        var orderedRows = new List<(uint RowId, uint RowIndex)>(indexEntries.Count);
        foreach (var (key, value) in indexEntries)
        {
            if (key.Length < 4 || value.Length < 2)
                throw new ConversionRefusedException("error.pst_invalid", "tc rowindex");
            var rowId = BinaryPrimitives.ReadUInt32LittleEndian(key.Span);
            var rowIndex = value.Length >= 4
                ? BinaryPrimitives.ReadUInt32LittleEndian(value.Span)
                : BinaryPrimitives.ReadUInt16LittleEndian(value.Span);
            orderedRows.Add((rowId, rowIndex));
        }
        orderedRows.Sort((a, b) => a.RowIndex.CompareTo(b.RowIndex));

        List<byte[]> rowBlocks;
        int rowsPerBlock;
        if ((hnidRows & 0x1F) == 0)
        {
            rowBlocks = [heap.ReadHid(hnidRows).ToArray()];
            rowsPerBlock = int.MaxValue;
        }
        else if (subnodes.TryGetValue(hnidRows, out var rowSubnode))
        {
            rowBlocks = ndb.ReadDataBlocks(rowSubnode.BidData, cancellationToken, messageBudget);
            rowsPerBlock = rowBlocks.Count <= 1 ? int.MaxValue : Math.Max(1, ndb.MaxBlockPayloadBytes / rowSize);
        }
        else
        {
            return [];
        }

        var resolver = new PstHnidResolver(heap, subnodes, ndb, messageBudget, cancellationToken);
        var result = new List<(uint, PstPropertyBag)>(orderedRows.Count);
        foreach (var (rowId, rowIndex) in orderedRows)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var blockIndex = rowIndex / (uint)rowsPerBlock;
            var indexInBlock = (long)(rowIndex % (uint)rowsPerBlock);
            if (blockIndex >= (uint)rowBlocks.Count)
                throw new ConversionRefusedException("error.pst_invalid", "tc row block");

            var block = rowBlocks[(int)blockIndex];
            var rowOffset = indexInBlock * rowSize;
            if (rowOffset < 0 || rowOffset + rowSize > block.Length)
                throw new ConversionRefusedException("error.pst_invalid", "tc row range");

            var rowSpan = block.AsSpan((int)rowOffset, rowSize);
            var bag = new PstPropertyBag(resolver);
            foreach (var (propId, propType, ibData, cbData, iBit) in columns)
            {
                var cebByteIndex = cebOffset + (iBit / 8);
                if (cebByteIndex >= rowSize)
                    continue;
                var cebMask = 1 << (7 - (iBit % 8));
                if ((rowSpan[cebByteIndex] & cebMask) == 0)
                    continue;
                if (ibData + cbData > rowSize)
                    continue;

                if (MapiType.IsInlineInTc(propType) && cbData > 0)
                {
                    bag.SetInline(propId, propType, rowSpan.Slice(ibData, cbData).ToArray());
                }
                else if (cbData == 4)
                {
                    var hnid = BinaryPrimitives.ReadUInt32LittleEndian(rowSpan.Slice(ibData, 4));
                    bag.SetHnid(propId, propType, hnid);
                }
            }

            result.Add((rowId, bag));
        }

        return result;
    }
}
