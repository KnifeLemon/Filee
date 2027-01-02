// Low-level [MS-PST] Node Database (NDB) reader for Outlook .pst and .ost files: validates the header (Unicode 64-bit,
// ANSI 32-bit, and Unicode 4 KB pages of version 36, refusing unsupported versions or encryption), walks the Node BTree
// (NBT) and Block BTree (BBT), decodes external data blocks (including version 36 deflate-compressed blocks), and
// resolves XBLOCK/XXBLOCK data trees and SLBLOCK/SIBLOCK subnode trees with strict DoS caps and cycle checks.

using System.Buffers.Binary;
using System.IO.Compression;
using Filee.Core.Conversion;

namespace Filee.Engines.Email;

/// <summary>Safety caps enforced while reading and exporting a PST or OST mailbox.</summary>
internal sealed record PstLimits
{
    public static PstLimits Default { get; } = new();

    public long MaxFileSizeBytes { get; init; } = 50L * 1024 * 1024 * 1024;
    public int MaxBTreeDepth { get; init; } = 16;
    public int MaxBTreePages { get; init; } = 200_000;
    public int MaxNodes { get; init; } = 200_000;
    public int MaxBlocks { get; init; } = 500_000;
    public int MaxSubnodeDepth { get; init; } = 8;
    public int MaxSubnodesPerNode { get; init; } = 10_000;
    public int MaxDataTreeDepth { get; init; } = 8;
    public int MaxDataTreeBytes { get; init; } = 64 * 1024 * 1024;
    public long MaxMessageReadBytes { get; init; } = 256L * 1024 * 1024;
    public long MaxFileReadBytes { get; init; } = 100L * 1024 * 1024 * 1024;
    public int MaxBthDepth { get; init; } = 16;
    public int MaxBthEntries { get; init; } = 100_000;
    public int MaxTableRows { get; init; } = 100_000;
    public int MaxFolderDepth { get; init; } = 64;
    public int MaxFolders { get; init; } = 10_000;
    public int MaxMessages { get; init; } = 50_000;
    public int MaxAttachmentsPerMessage { get; init; } = 256;
    public int MaxEmbeddedMessagesPerMessage { get; init; } = 256;
    public int MaxEmbeddedMessageDepth { get; init; } = 4;
    public long MaxTotalOutputBytes { get; init; } = 200L * 1024 * 1024 * 1024;
}

/// <summary>Tracks cumulative bytes read against a hard cap, refusing before allocating past the limit.</summary>
internal sealed class PstReadBudget(long maxBytes, string label)
{
    private long _used;

    public long Used => _used;

    public void Charge(long bytes)
    {
        if (bytes <= 0)
            return;
        if (_used > maxBytes - bytes)
            throw new ConversionRefusedException("error.document_too_large", $"{label} > {FormatBytes(maxBytes)}");
        _used += bytes;
    }

    public void EnsureCanAccept(long bytes)
    {
        if (bytes > 0 && _used > maxBytes - bytes)
            throw new ConversionRefusedException("error.document_too_large", $"{label} > {FormatBytes(maxBytes)}");
    }

    internal static string FormatBytes(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / (1024 * 1024)} MB" : $"{bytes} B";
}

internal readonly record struct PstNodeEntry(uint Nid, ulong BidData, ulong BidSub, uint NidParent);
internal readonly record struct PstBlockEntry(ulong Bid, ulong Offset, ushort Size);
internal readonly record struct PstSubnodeEntry(uint Nid, ulong BidData, ulong BidSub);

/// <summary>Reads NDB pages, blocks, data trees and subnode trees from an open PST stream.</summary>
internal sealed class PstNdb : IDisposable
{
    private const uint MagicPst = 0x4E444221; // "!BDN"
    private const ushort ClientPst = 0x4D53;  // "SM"
    private const ushort ClientOst = 0x4F53;  // "SO"

    private const int PageSize512 = 512;
    private const int PageSize4K = 4096;
    private const int MaxBlockBytes512 = 8192;
    private const int MaxBlockBytes4K = 65536;
    private const byte PageTypeBbt = 0x80;
    private const byte PageTypeNbt = 0x81;
    private const byte BlockTypeDataTree = 0x01;
    private const byte BlockTypeSubnodeTree = 0x02;

    private readonly Stream _stream;
    private readonly bool _ownsStream;
    private readonly long _fileLength;
    private readonly Dictionary<uint, PstNodeEntry> _nodes = [];
    private readonly Dictionary<ulong, PstBlockEntry> _blocks = [];
    private readonly PstReadBudget _fileReadBudget;

    public bool IsUnicode { get; }
    public bool IsOst { get; }
    public bool Is4KPage { get; }
    public int PageSize => Is4KPage ? PageSize4K : PageSize512;
    public byte CryptMethod { get; }
    public PstLimits Limits { get; }
    public long FileReadBytes => _fileReadBudget.Used;

    /// <summary>Maximum payload bytes in a single NDB block (its size minus the block trailer), used by multi-block TCs.</summary>
    public int MaxBlockPayloadBytes => Is4KPage ? MaxBlockBytes4K - 24 : IsUnicode ? 8192 - 16 : 8192 - 12;

    private int MaxBlockBytes => Is4KPage ? MaxBlockBytes4K : MaxBlockBytes512;

    private PstNdb(
        Stream stream,
        bool ownsStream,
        long fileLength,
        bool isUnicode,
        bool is4KPage,
        bool isOst,
        byte cryptMethod,
        PstLimits limits)
    {
        _stream = stream;
        _ownsStream = ownsStream;
        _fileLength = fileLength;
        IsUnicode = isUnicode;
        Is4KPage = is4KPage;
        IsOst = isOst;
        CryptMethod = cryptMethod;
        Limits = limits;
        _fileReadBudget = new PstReadBudget(limits.MaxFileReadBytes, "read");
    }

    public static PstNdb Open(string path, PstLimits? limits = null, CancellationToken cancellationToken = default)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        try
        {
            return Open(stream, ownsStream: true, limits, cancellationToken);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public static PstNdb Open(Stream stream, bool ownsStream, PstLimits? limits = null, CancellationToken cancellationToken = default)
    {
        limits ??= PstLimits.Default;
        var fileLength = stream.Length;
        if (fileLength > limits.MaxFileSizeBytes)
            throw new ConversionRefusedException("error.document_too_large", $"{fileLength / (1024 * 1024)} MB");

        // Header is at least 512 bytes for ANSI and 564 bytes for Unicode.
        if (fileLength < PageSize512)
            throw new ConversionRefusedException("error.pst_invalid", "header");

        Span<byte> header = stackalloc byte[564];
        var toRead = (int)Math.Min(header.Length, fileLength);
        ReadExact(stream, 0, header[..toRead]);

        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != MagicPst)
            throw new ConversionRefusedException("error.pst_invalid", "magic");

        var clientMagic = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
        if (clientMagic is not (ClientPst or ClientOst))
            throw new ConversionRefusedException("error.pst_invalid", "client");
        var isOst = clientMagic == ClientOst;

        var version = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
        bool isUnicode;
        bool is4KPage;
        if (version is 14 or 15)
        {
            isUnicode = false;
            is4KPage = false;
        }
        else if (version == 37)
        {
            // Office 365 / Outlook with Windows Information Protection: the payload may be encrypted with a key we lack.
            throw new ConversionRefusedException("error.pst_unsupported_encryption", "WIP");
        }
        else if (version == 36)
        {
            // Outlook 2013+ OST files use 4 KB pages with compressed blocks.
            isUnicode = true;
            is4KPage = true;
            if (fileLength < header.Length)
                throw new ConversionRefusedException("error.pst_invalid", "header");
        }
        else if (version is >= 21 and < 36)
        {
            isUnicode = true;
            is4KPage = false;
            if (fileLength < header.Length)
                throw new ConversionRefusedException("error.pst_invalid", "header");
        }
        else
        {
            throw new ConversionRefusedException("error.pst_unsupported_version", $"v{version}");
        }

        var cryptMethod = isUnicode ? header[0x201] : header[0x1CD];
        if (cryptMethod is not (PstEncoding.CryptNone or PstEncoding.CryptPermute or PstEncoding.CryptCyclic))
            throw new ConversionRefusedException("error.pst_unsupported_encryption", $"0x{cryptMethod:X2}");

        ulong nbtRootOffset;
        ulong bbtRootOffset;
        if (isUnicode)
        {
            nbtRootOffset = BinaryPrimitives.ReadUInt64LittleEndian(header[0xE0..]);
            bbtRootOffset = BinaryPrimitives.ReadUInt64LittleEndian(header[0xF0..]);
        }
        else
        {
            nbtRootOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[0xBC..]);
            bbtRootOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[0xC4..]);
        }

        var ndb = new PstNdb(stream, ownsStream, fileLength, isUnicode, is4KPage, isOst, cryptMethod, limits);
        ndb.LoadBTree(bbtRootOffset, PageTypeBbt, cancellationToken);
        ndb.LoadBTree(nbtRootOffset, PageTypeNbt, cancellationToken);
        return ndb;
    }

    public bool TryGetNode(uint nid, out PstNodeEntry node) => _nodes.TryGetValue(nid, out node);

    public IEnumerable<PstNodeEntry> Nodes => _nodes.Values;

    public void Dispose()
    {
        if (_ownsStream)
            _stream.Dispose();
    }

    private void LoadBTree(ulong rootOffset, byte expectedPageType, CancellationToken cancellationToken)
    {
        if (rootOffset < (ulong)PageSize)
            throw new ConversionRefusedException("error.pst_invalid", "btree root");

        var visitedPages = new HashSet<ulong>();
        var pageBuffer = new byte[PageSize];
        WalkPage(rootOffset, expectedPageType, depth: 0, parentLevel: int.MaxValue, visitedPages, pageBuffer, cancellationToken);
    }

    private void WalkPage(
        ulong offset,
        byte expectedPageType,
        int depth,
        int parentLevel,
        HashSet<ulong> visitedPages,
        byte[] pageBuffer,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (depth > Limits.MaxBTreeDepth)
            throw new ConversionRefusedException("error.document_too_large", $"depth {depth}");
        if (!visitedPages.Add(offset))
            throw new ConversionRefusedException("error.pst_invalid", "btree cycle");
        if (visitedPages.Count > Limits.MaxBTreePages)
            throw new ConversionRefusedException("error.document_too_large", $"pages > {Limits.MaxBTreePages}");
        if (offset > (ulong)_fileLength || (ulong)_fileLength - offset < (ulong)PageSize)
            throw new ConversionRefusedException("error.pst_invalid", "truncated page");

        ReadExact(_stream, (long)offset, pageBuffer);

        int entriesArea;
        int cEnt;
        int cbEnt;
        int cLevel;
        int trailerOffset;
        if (Is4KPage)
        {
            // 4 KB BTree page: 4056 bytes of entries, then 16-bit counts at 4056, cbEnt at 4060, cLevel at 4061.
            entriesArea = 4056;
            cEnt = BinaryPrimitives.ReadUInt16LittleEndian(pageBuffer.AsSpan(entriesArea));
            cbEnt = pageBuffer[entriesArea + 4];
            cLevel = pageBuffer[entriesArea + 5];
            trailerOffset = 4072;
        }
        else
        {
            entriesArea = IsUnicode ? 488 : 496;
            cEnt = pageBuffer[entriesArea];
            cbEnt = pageBuffer[entriesArea + 2];
            cLevel = pageBuffer[entriesArea + 3];
            trailerOffset = IsUnicode ? 496 : 500;
        }

        var ptype = pageBuffer[trailerOffset];
        var ptypeRepeat = pageBuffer[trailerOffset + 1];

        if (ptype != expectedPageType || ptypeRepeat != ptype)
            throw new ConversionRefusedException("error.pst_invalid", $"page 0x{ptype:X2}");
        if (cLevel >= parentLevel)
            throw new ConversionRefusedException("error.pst_invalid", "btree level");
        if (cEnt > 0 && (cbEnt == 0 || cEnt > entriesArea / cbEnt))
            throw new ConversionRefusedException("error.pst_invalid", "btree entry size");

        if (cLevel > 0)
        {
            var minEntrySize = IsUnicode ? 24 : 12;
            if (cEnt > 0 && cbEnt < minEntrySize)
                throw new ConversionRefusedException("error.pst_invalid", "btentry");

            // Copy child offsets before recursing because pageBuffer is reused across pages.
            var childOffsets = new ulong[cEnt];
            for (var i = 0; i < cEnt; i++)
            {
                var pos = i * cbEnt;
                childOffsets[i] = IsUnicode
                    ? BinaryPrimitives.ReadUInt64LittleEndian(pageBuffer.AsSpan(pos + 16))
                    : BinaryPrimitives.ReadUInt32LittleEndian(pageBuffer.AsSpan(pos + 8));
            }
            for (var i = 0; i < childOffsets.Length; i++)
                WalkPage(childOffsets[i], expectedPageType, depth + 1, cLevel, visitedPages, pageBuffer, cancellationToken);
            return;
        }

        if (expectedPageType == PageTypeBbt)
        {
            var minEntrySize = IsUnicode ? 24 : 12;
            if (cEnt > 0 && cbEnt < minEntrySize)
                throw new ConversionRefusedException("error.pst_invalid", "bbtentry");

            for (var i = 0; i < cEnt; i++)
            {
                if (_blocks.Count >= Limits.MaxBlocks)
                    throw new ConversionRefusedException("error.document_too_large", $"blocks > {Limits.MaxBlocks}");

                var pos = i * cbEnt;
                ulong bid;
                ulong blockOffset;
                ushort size;
                if (IsUnicode)
                {
                    bid = BinaryPrimitives.ReadUInt64LittleEndian(pageBuffer.AsSpan(pos)) & ~1UL;
                    blockOffset = BinaryPrimitives.ReadUInt64LittleEndian(pageBuffer.AsSpan(pos + 8));
                    size = BinaryPrimitives.ReadUInt16LittleEndian(pageBuffer.AsSpan(pos + 16));
                }
                else
                {
                    bid = BinaryPrimitives.ReadUInt32LittleEndian(pageBuffer.AsSpan(pos)) & ~1UL;
                    blockOffset = BinaryPrimitives.ReadUInt32LittleEndian(pageBuffer.AsSpan(pos + 4));
                    size = BinaryPrimitives.ReadUInt16LittleEndian(pageBuffer.AsSpan(pos + 8));
                }
                _blocks[bid] = new PstBlockEntry(bid, blockOffset, size);
            }
        }
        else
        {
            var minEntrySize = IsUnicode ? 32 : 16;
            if (cEnt > 0 && cbEnt < minEntrySize)
                throw new ConversionRefusedException("error.pst_invalid", "nbtentry");

            for (var i = 0; i < cEnt; i++)
            {
                if (_nodes.Count >= Limits.MaxNodes)
                    throw new ConversionRefusedException("error.document_too_large", $"nodes > {Limits.MaxNodes}");

                var pos = i * cbEnt;
                uint nid;
                ulong bidData;
                ulong bidSub;
                uint nidParent;
                if (IsUnicode)
                {
                    nid = BinaryPrimitives.ReadUInt32LittleEndian(pageBuffer.AsSpan(pos));
                    bidData = BinaryPrimitives.ReadUInt64LittleEndian(pageBuffer.AsSpan(pos + 8));
                    bidSub = BinaryPrimitives.ReadUInt64LittleEndian(pageBuffer.AsSpan(pos + 16));
                    nidParent = BinaryPrimitives.ReadUInt32LittleEndian(pageBuffer.AsSpan(pos + 24));
                }
                else
                {
                    nid = BinaryPrimitives.ReadUInt32LittleEndian(pageBuffer.AsSpan(pos));
                    bidData = BinaryPrimitives.ReadUInt32LittleEndian(pageBuffer.AsSpan(pos + 4));
                    bidSub = BinaryPrimitives.ReadUInt32LittleEndian(pageBuffer.AsSpan(pos + 8));
                    nidParent = BinaryPrimitives.ReadUInt32LittleEndian(pageBuffer.AsSpan(pos + 12));
                }
                _nodes[nid] = new PstNodeEntry(nid, bidData, bidSub, nidParent);
            }
        }
    }

    internal void ChargeReadBytes(long bytes, PstReadBudget? messageBudget)
    {
        messageBudget?.EnsureCanAccept(bytes);
        _fileReadBudget.EnsureCanAccept(bytes);
        messageBudget?.Charge(bytes);
        _fileReadBudget.Charge(bytes);
    }

    private void EnsureCanReadBytes(long bytes, PstReadBudget? messageBudget)
    {
        messageBudget?.EnsureCanAccept(bytes);
        _fileReadBudget.EnsureCanAccept(bytes);
    }

    /// <summary>Reads a single block (decompressed and decoded if needed, raw if internal).</summary>
    private byte[] ReadRawBlock(ulong bid, PstReadBudget? messageBudget)
    {
        var key = bid & ~1UL;
        if (!_blocks.TryGetValue(key, out var entry))
            throw new ConversionRefusedException("error.pst_invalid", $"missing block 0x{key:X}");
        if (entry.Size > MaxBlockBytes)
            throw new ConversionRefusedException("error.pst_invalid", $"block size {entry.Size}");
        if (entry.Size == 0)
            return [];

        if (!Is4KPage)
        {
            if (entry.Offset > (ulong)_fileLength || (ulong)_fileLength - entry.Offset < entry.Size)
                throw new ConversionRefusedException("error.pst_invalid", "truncated block");

            ChargeReadBytes(entry.Size, messageBudget);
            var buffer = new byte[entry.Size];
            ReadExact(_stream, (long)entry.Offset, buffer);

            // Internal blocks (bit 1 of BID set: XBLOCK, XXBLOCK, SLBLOCK, SIBLOCK) are never encoded.
            if ((key & 0x02) == 0)
                PstEncoding.Decode(buffer, CryptMethod, key);
            return buffer;
        }

        // 4 KB-page blocks are padded to 512 bytes with a 24-byte footer at the end, and may be zlib-compressed.
        var chunkSize = (entry.Size + 24 + 511) / 512 * 512;
        if (chunkSize > MaxBlockBytes || chunkSize - entry.Size < 24)
            throw new ConversionRefusedException("error.pst_invalid", $"block size {entry.Size}");
        if (entry.Offset > (ulong)_fileLength || (ulong)_fileLength - entry.Offset < (ulong)chunkSize)
            throw new ConversionRefusedException("error.pst_invalid", "truncated block");

        ChargeReadBytes(chunkSize, messageBudget);
        var chunk = new byte[chunkSize];
        ReadExact(_stream, (long)entry.Offset, chunk);

        var footer = chunk.AsSpan(chunkSize - 24, 24);
        var footerDataSize = BinaryPrimitives.ReadUInt16LittleEndian(footer);
        if (footerDataSize != entry.Size)
            throw new ConversionRefusedException("error.pst_invalid", "block footer size");

        var uncompressedSize = BinaryPrimitives.ReadUInt16LittleEndian(footer[18..]);
        byte[] data;
        if (uncompressedSize != 0 && uncompressedSize != entry.Size)
        {
            if (uncompressedSize > MaxBlockPayloadBytes)
                throw new ConversionRefusedException("error.pst_invalid", $"block size {uncompressedSize}");
            ChargeReadBytes(uncompressedSize, messageBudget);
            data = new byte[uncompressedSize];
            try
            {
                using var compressed = new MemoryStream(chunk, 0, entry.Size, writable: false);
                using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
                var total = 0;
                while (total < uncompressedSize)
                {
                    var read = zlib.Read(data, total, uncompressedSize - total);
                    if (read == 0)
                        break;
                    total += read;
                }
                if (total != uncompressedSize || zlib.ReadByte() != -1)
                    throw new ConversionRefusedException("error.pst_invalid", "compressed block size");
            }
            catch (InvalidDataException)
            {
                throw new ConversionRefusedException("error.pst_invalid", "compressed block");
            }
        }
        else
        {
            data = new byte[entry.Size];
            Buffer.BlockCopy(chunk, 0, data, 0, entry.Size);
        }

        // Version 36 writer order is encrypt then compress, so decoding follows decompression.
        if ((key & 0x02) == 0)
            PstEncoding.Decode(data, CryptMethod, key);
        return data;
    }

    /// <summary>Reads all leaf data blocks of a data block or XBLOCK/XXBLOCK tree, preserving block boundaries.</summary>
    public List<byte[]> ReadDataBlocks(ulong bidData, CancellationToken cancellationToken, PstReadBudget? messageBudget = null)
    {
        if (bidData == 0)
            return [];

        var blocks = new List<byte[]>();
        var visited = new HashSet<ulong>();
        long totalBytes = 0;
        CollectDataBlocks(bidData, depth: 0, parentLevel: int.MaxValue, visited, blocks, ref totalBytes, messageBudget, cancellationToken);
        return blocks;
    }

    /// <summary>Reads and concatenates all leaf data bytes of a data block or XBLOCK/XXBLOCK tree.</summary>
    public byte[] ReadDataBytes(ulong bidData, CancellationToken cancellationToken, PstReadBudget? messageBudget = null)
    {
        var blocks = ReadDataBlocks(bidData, cancellationToken, messageBudget);
        if (blocks.Count == 0)
            return [];
        if (blocks.Count == 1)
            return blocks[0];

        var total = 0;
        foreach (var block in blocks)
            total += block.Length;

        var combined = new byte[total];
        var offset = 0;
        foreach (var block in blocks)
        {
            Buffer.BlockCopy(block, 0, combined, offset, block.Length);
            offset += block.Length;
        }
        return combined;
    }

    private void CollectDataBlocks(
        ulong bid,
        int depth,
        int parentLevel,
        HashSet<ulong> visited,
        List<byte[]> blocks,
        ref long totalBytes,
        PstReadBudget? messageBudget,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (depth > Limits.MaxDataTreeDepth)
            throw new ConversionRefusedException("error.document_too_large", $"data depth {depth}");

        var key = bid & ~1UL;
        if (!visited.Add(key))
            throw new ConversionRefusedException("error.pst_invalid", "data block cycle");

        var raw = ReadRawBlock(key, messageBudget);
        if ((key & 0x02) == 0)
        {
            totalBytes += raw.Length;
            if (totalBytes > Limits.MaxDataTreeBytes)
                throw new ConversionRefusedException("error.document_too_large", $"data > {Limits.MaxDataTreeBytes / (1024 * 1024)} MB");
            blocks.Add(raw);
            return;
        }

        // XBLOCK (cLevel == 1) or XXBLOCK (cLevel == 2).
        if (raw.Length < 8 || raw[0] != BlockTypeDataTree)
            throw new ConversionRefusedException("error.pst_invalid", "data tree header");

        var cLevel = raw[1];
        if (cLevel is < 1 or > 2 || cLevel >= parentLevel)
            throw new ConversionRefusedException("error.pst_invalid", $"data tree level {cLevel}");

        var cEnt = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(2));
        var declaredTotal = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(4));
        if (declaredTotal > Limits.MaxDataTreeBytes)
            throw new ConversionRefusedException("error.document_too_large", $"data > {Limits.MaxDataTreeBytes / (1024 * 1024)} MB");
        EnsureCanReadBytes(declaredTotal, messageBudget);

        var bidSize = IsUnicode ? 8 : 4;
        if (8 + cEnt * bidSize > raw.Length)
            throw new ConversionRefusedException("error.pst_invalid", "data tree entries");

        for (var i = 0; i < cEnt; i++)
        {
            var pos = 8 + i * bidSize;
            var childBid = IsUnicode
                ? BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(pos))
                : BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(pos));
            if (childBid == 0)
                continue;
            CollectDataBlocks(childBid, depth + 1, cLevel, visited, blocks, ref totalBytes, messageBudget, cancellationToken);
        }
    }

    /// <summary>Reads the SLBLOCK/SIBLOCK subnode tree rooted at <paramref name="bidSub"/>.</summary>
    public Dictionary<uint, PstSubnodeEntry> ReadSubnodes(ulong bidSub, CancellationToken cancellationToken, PstReadBudget? messageBudget = null)
    {
        var result = new Dictionary<uint, PstSubnodeEntry>();
        if (bidSub == 0)
            return result;

        var visited = new HashSet<ulong>();
        CollectSubnodes(bidSub, depth: 0, parentLevel: int.MaxValue, visited, result, messageBudget, cancellationToken);
        return result;
    }

    private void CollectSubnodes(
        ulong bid,
        int depth,
        int parentLevel,
        HashSet<ulong> visited,
        Dictionary<uint, PstSubnodeEntry> result,
        PstReadBudget? messageBudget,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (depth > Limits.MaxSubnodeDepth)
            throw new ConversionRefusedException("error.document_too_large", $"subnode depth {depth}");

        var key = bid & ~1UL;
        if ((key & 0x02) == 0)
            throw new ConversionRefusedException("error.pst_invalid", "subnode block flag");
        if (!visited.Add(key))
            throw new ConversionRefusedException("error.pst_invalid", "subnode cycle");

        var raw = ReadRawBlock(key, messageBudget);
        var headerSize = IsUnicode ? 8 : 4;
        if (raw.Length < headerSize || raw[0] != BlockTypeSubnodeTree)
            throw new ConversionRefusedException("error.pst_invalid", "subnode header");

        var cLevel = raw[1];
        if (cLevel > 1 || cLevel >= parentLevel)
            throw new ConversionRefusedException("error.pst_invalid", $"subnode level {cLevel}");

        var cEnt = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(2));
        if (cLevel == 0)
        {
            var entrySize = IsUnicode ? 24 : 12;
            if (headerSize + cEnt * entrySize > raw.Length)
                throw new ConversionRefusedException("error.pst_invalid", "slblock entries");

            for (var i = 0; i < cEnt; i++)
            {
                if (result.Count >= Limits.MaxSubnodesPerNode)
                    throw new ConversionRefusedException("error.document_too_large", $"subnodes > {Limits.MaxSubnodesPerNode}");

                var pos = headerSize + i * entrySize;
                uint nid;
                ulong bidData;
                ulong bidSub;
                if (IsUnicode)
                {
                    nid = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(pos));
                    bidData = BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(pos + 8));
                    bidSub = BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(pos + 16));
                }
                else
                {
                    nid = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(pos));
                    bidData = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(pos + 4));
                    bidSub = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(pos + 8));
                }
                result[nid] = new PstSubnodeEntry(nid, bidData, bidSub);
            }
        }
        else
        {
            var entrySize = IsUnicode ? 16 : 8;
            if (headerSize + cEnt * entrySize > raw.Length)
                throw new ConversionRefusedException("error.pst_invalid", "siblock entries");

            for (var i = 0; i < cEnt; i++)
            {
                var pos = headerSize + i * entrySize;
                var childBid = IsUnicode
                    ? BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(pos + 8))
                    : BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(pos + 4));
                if (childBid == 0)
                    continue;
                CollectSubnodes(childBid, depth + 1, cLevel, visited, result, messageBudget, cancellationToken);
            }
        }
    }

    private static void ReadExact(Stream stream, long offset, Span<byte> destination)
    {
        stream.Position = offset;
        var total = 0;
        while (total < destination.Length)
        {
            var read = stream.Read(destination[total..]);
            if (read == 0)
                throw new ConversionRefusedException("error.pst_invalid", "unexpected end of file");
            total += read;
        }
    }
}
