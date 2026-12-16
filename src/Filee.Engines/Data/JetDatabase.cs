// Microsoft Access Jet 4 (.mdb, Access 2000–2003, issue #1467) reader and JSON exporter.
// Reads the 4096-byte page container directly in managed code: validates page 0, RC4-unscrambles the 128-byte header
// block to check for database encoding or passwords, reads MSysObjects (page 2) for user tables, follows table
// definition chains, inline (type 0) and reference (type 1) usage maps, data pages, single-hop overflow rows and
// inline / single-page / chained LVAL values, and streams one indented JSON object keyed by table name into a
// sibling temporary file before moving it into place.

using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Filee.Core.Conversion;

namespace Filee.Engines.Data;

/// <summary>Safety caps enforced while reading and exporting a Jet 4 .mdb database.</summary>
internal sealed record JetLimits
{
    public static JetLimits Default { get; } = new();

    /// <summary>Jet 4's format maximum is 2 GB (32-bit signed file offsets).</summary>
    public long MaxFileSizeBytes { get; init; } = 2L * 1024 * 1024 * 1024;
    /// <summary>Counts every read: a memo page is read again for each memo on it, so this is far above the file's own pages.</summary>
    public int MaxPagesRead { get; init; } = 10_000_000;
    public int MaxTables { get; init; } = 32_768;
    public int MaxColumnsPerTable { get; init; } = 1_024;
    public int MaxTdefPages { get; init; } = 64;
    public int MaxRowsPerTable { get; init; } = 10_000_000;
    public long MaxTotalRows { get; init; } = 20_000_000;
    public int MaxLvalPages { get; init; } = 8_192;
    public int MaxMemoBytes { get; init; } = 16 * 1024 * 1024;
    /// <summary>Binary and OLE values above this size are written as null instead of failing the export.</summary>
    public int MaxBinaryValueBytes { get; init; } = 1024 * 1024;
    /// <summary>Sized from the 2 GB file limit: JSON keys, indentation and base64 expand binary table data.</summary>
    public long MaxTotalOutputBytes { get; init; } = 10L * 1024 * 1024 * 1024;
    /// <summary>JSON the writer may hold before it goes to the file.</summary>
    public int FlushBytes { get; init; } = 1024 * 1024;
}

/// <summary>Reads an unencoded, password-free Access Jet 4 (.mdb) database and exports its user tables as JSON.</summary>
internal sealed class JetDatabase : IDisposable
{
    internal const int PageSize = 4096;
    internal const int HeaderScrambleOffset = 0x18;
    internal const int HeaderScrambleLength = 128;

    private const uint JetVersion3 = 0;
    private const uint JetVersion4 = 1;

    private const byte PageTypeDatabase = 0x00;
    private const byte PageTypeData = 0x01;
    private const byte PageTypeTableDef = 0x02;
    private const byte PageTypeUsageMap = 0x05;

    private const uint MSysObjectsPage = 2;

    // MSysObjects.Flags bits marking system or hidden tables (system: 0x80000000 | 0x2, hidden: 0x8 | 0x1).
    private const int SystemOrHiddenFlagsMask = unchecked((int)0x8000000B);
    private const short ObjectTypeLocalTable = 1;

    // Row-offset entry flags in data pages.
    private const ushort RowFlagDeleted = 0x8000;
    private const ushort RowFlagOverflow = 0x4000;
    private const ushort RowOffsetMask = 0x1FFF;

    // Jet 4 column type codes.
    internal const byte ColBool = 0x01;
    internal const byte ColByte = 0x02;
    internal const byte ColInt16 = 0x03;
    internal const byte ColInt32 = 0x04;
    internal const byte ColMoney = 0x05;
    internal const byte ColSingle = 0x06;
    internal const byte ColDouble = 0x07;
    internal const byte ColDateTime = 0x08;
    internal const byte ColBinary = 0x09;
    internal const byte ColText = 0x0A;
    internal const byte ColOle = 0x0B;
    internal const byte ColMemo = 0x0C;
    internal const byte ColGuid = 0x0F;
    internal const byte ColNumeric = 0x10;

    // Jet 4 header RC4 key: 0x6b39dac7 in little-endian byte order.
    private static readonly byte[] HeaderRc4Key = [0xC7, 0xDA, 0x39, 0x6B];
    private static readonly byte[] StandardJetMagic = "Standard Jet DB\0"u8.ToArray();
    private static readonly byte[] StandardAceMagic = "Standard ACE DB\0"u8.ToArray();
    private static readonly byte[] LvalTag = "LVAL"u8.ToArray();

    private static readonly JsonWriterOptions JsonOptions = new()
    {
        Indented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly Stream _stream;
    private readonly bool _ownsStream;
    private readonly long _fileLength;
    private readonly long _pageCount;
    private readonly JetLimits _limits;
    private readonly byte[] _pageBuffer = new byte[PageSize];
    private readonly byte[] _overflowPageBuffer = new byte[PageSize];
    private readonly byte[] _lvalPageBuffer = new byte[PageSize];
    private int _pagesRead;

    private JetDatabase(Stream stream, bool ownsStream, long fileLength, JetLimits limits)
    {
        _stream = stream;
        _ownsStream = ownsStream;
        _fileLength = fileLength;
        _pageCount = fileLength / PageSize;
        _limits = limits;
    }

    /// <summary>Opens and validates a Jet 4 .mdb file from disk.</summary>
    public static JetDatabase Open(string path, JetLimits? limits = null, CancellationToken cancellationToken = default)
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

    /// <summary>Opens and validates a Jet 4 .mdb database from a seekable stream.</summary>
    public static JetDatabase Open(Stream stream, bool ownsStream = false, JetLimits? limits = null, CancellationToken cancellationToken = default)
    {
        limits ??= JetLimits.Default;
        var fileLength = stream.Length;
        if (fileLength > limits.MaxFileSizeBytes)
            throw new ConversionRefusedException("error.document_too_large", $"{fileLength / (1024 * 1024)} MB");
        if (fileLength < PageSize)
            throw new ConversionRefusedException("error.mdb_invalid", "header");

        var db = new JetDatabase(stream, ownsStream, fileLength, limits);
        db.ValidateHeader(cancellationToken);

        // Jet 4 allocates whole 4096-byte pages and MSysObjects lives at page 2, so anything shorter or cut mid-page is damaged.
        if (fileLength % PageSize != 0 || db._pageCount <= MSysObjectsPage)
            throw new ConversionRefusedException("error.mdb_invalid", "truncated");

        return db;
    }

    public void Dispose()
    {
        if (_ownsStream)
            _stream.Dispose();
    }

    /// <summary>
    /// Exports every user table in <paramref name="mdbPath"/> to one indented JSON file at <paramref name="jsonPath"/>,
    /// writing to a sibling temporary file and moving it into place only on success.
    /// </summary>
    public static void ExportToJson(
        string mdbPath,
        string jsonPath,
        IProgress<double>? progress = null,
        JetLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        using var db = Open(mdbPath, limits, cancellationToken);
        var tables = db.ReadUserTables(cancellationToken);

        var temp = $"{jsonPath}.filee-{Guid.NewGuid():N}.tmp";
        try
        {
            var tracker = new OutputByteTracker(db._limits.MaxTotalOutputBytes);
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            using (var counted = new BoundedCountingStream(file, tracker))
            {
                using (var writer = new Utf8JsonWriter(counted, JsonOptions))
                {
                    writer.WriteStartObject();
                    long totalRows = 0;
                    for (var i = 0; i < tables.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var entry = tables[i];
                        var table = db.ReadTableDef(entry.TdefPage, cancellationToken);
                        writer.WritePropertyName(entry.Name);
                        writer.WriteStartArray();
                        db.WriteTableRows(table, writer, ref totalRows, cancellationToken);
                        writer.WriteEndArray();
                        writer.Flush();
                        progress?.Report(0.1 + 0.85 * (i + 1) / tables.Count);
                    }
                    writer.WriteEndObject();
                }
                counted.WriteByte((byte)'\n');
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, jsonPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(temp);
            throw;
        }
    }

    /// <summary>RC4 stream cipher used to unscramble Jet 4's 128-byte header block (symmetric for encrypt/decrypt).</summary>
    internal static void ApplyHeaderRc4(Span<byte> data)
    {
        Span<byte> s = stackalloc byte[256];
        for (var i = 0; i < 256; i++)
            s[i] = (byte)i;

        var j = 0;
        for (var i = 0; i < 256; i++)
        {
            j = (j + s[i] + HeaderRc4Key[i & 3]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
        }

        var x = 0;
        var y = 0;
        for (var k = 0; k < data.Length; k++)
        {
            x = (x + 1) & 0xFF;
            y = (y + s[x]) & 0xFF;
            (s[x], s[y]) = (s[y], s[x]);
            data[k] ^= s[(s[x] + s[y]) & 0xFF];
        }
    }

    private void ValidateHeader(CancellationToken cancellationToken)
    {
        ReadPage(0, _pageBuffer, cancellationToken);

        // Page 0 starts with 0x00 0x01 0x00 0x00 followed by "Standard Jet DB\0".
        if (_pageBuffer[0] != PageTypeDatabase || _pageBuffer[1] != 0x01 || _pageBuffer[2] != 0x00 || _pageBuffer[3] != 0x00)
            throw new ConversionRefusedException("error.mdb_invalid", "magic");

        var formatId = _pageBuffer.AsSpan(4, 16);
        if (formatId.SequenceEqual(StandardAceMagic))
            throw new ConversionRefusedException("error.mdb_unsupported_version", "ACE");
        if (!formatId.SequenceEqual(StandardJetMagic))
            throw new ConversionRefusedException("error.mdb_invalid", "header");

        var version = BinaryPrimitives.ReadUInt32LittleEndian(_pageBuffer.AsSpan(0x14, 4));
        if (version == JetVersion3)
            throw new ConversionRefusedException("error.mdb_unsupported_version", "Jet 3");
        if (version != JetVersion4)
            throw new ConversionRefusedException("error.mdb_unsupported_version", $"v{version}");

        Span<byte> headerBlock = stackalloc byte[HeaderScrambleLength];
        _pageBuffer.AsSpan(HeaderScrambleOffset, HeaderScrambleLength).CopyTo(headerBlock);
        ApplyHeaderRc4(headerBlock);

        // Decrypted offset 0x26 (= page 0 0x3E): 4-byte database encoding key (0 means unencoded).
        var dbKey = BinaryPrimitives.ReadUInt32LittleEndian(headerBlock.Slice(0x26, 4));
        if (dbKey != 0)
            throw new ConversionRefusedException("error.mdb_encoded");

        // Decrypted offset 0x2A (= page 0 0x42): 40-byte UCS-2 database password, each byte XORed with the low 4 bytes of
        // the creation date (decrypted offset 0x5A = page 0 0x72, an OLE date truncated to whole days); after the mask
        // it is all zero when no password is set. Access writes the mask even then, so the raw bytes never are.
        var created = BinaryPrimitives.ReadDoubleLittleEndian(headerBlock.Slice(0x5A, 8));
        Span<byte> mask = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(mask, double.IsFinite(created) && Math.Abs(created) < int.MaxValue ? (int)created : 0);
        var password = headerBlock.Slice(0x2A, 40);
        for (var i = 0; i < password.Length; i++)
        {
            if ((password[i] ^ mask[i & 3]) != 0)
                throw new ConversionRefusedException("error.mdb_password_protected");
        }
    }

    private List<CatalogEntry> ReadUserTables(CancellationToken cancellationToken)
    {
        var catalog = ReadTableDef(MSysObjectsPage, cancellationToken);
        var idCol = FindColumn(catalog, "Id");
        var nameCol = FindColumn(catalog, "Name");
        var typeCol = FindColumn(catalog, "Type");
        var flagsCol = FindColumn(catalog, "Flags");
        if (idCol is null || nameCol is null || typeCol is null)
            throw new ConversionRefusedException("error.mdb_invalid", "MSysObjects");

        var tables = new List<CatalogEntry>();
        var seenPages = new HashSet<uint>();
        var rowCount = 0;

        foreach (var dataPage in EnumerateDataPages(catalog, cancellationToken))
        {
            ReadPage(dataPage, _pageBuffer, cancellationToken);
            // A usage map can name a page that holds no rows of this table: skip it and keep the rest.
            if (_pageBuffer[0] != PageTypeData || IsLvalPage(_pageBuffer) || BinaryPrimitives.ReadUInt32LittleEndian(_pageBuffer.AsSpan(4, 4)) != catalog.TdefPage)
                continue;

            var numRows = ReadDataPageRowCount(_pageBuffer, dataPage);
            var rowTableEnd = 0x0E + numRows * 2;
            for (var r = 0; r < numRows; r++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryGetDataRow(_pageBuffer, numRows, rowTableEnd, r, dataPage, out var rowBytes, cancellationToken))
                    continue;
                if (++rowCount > _limits.MaxTables * 4)
                    throw new ConversionRefusedException("error.document_too_large", "MSysObjects");

                var row = ParseRow(catalog, rowBytes);
                var objType = ReadCatalogInt16(row, typeCol);
                if (objType != ObjectTypeLocalTable)
                    continue;

                var flags = flagsCol is null ? 0 : (ReadCatalogInt32(row, flagsCol) ?? 0);
                if ((flags & SystemOrHiddenFlagsMask) != 0)
                    continue;

                var name = ReadCatalogString(row, nameCol, cancellationToken);
                if (string.IsNullOrEmpty(name) || name.StartsWith("MSys", StringComparison.OrdinalIgnoreCase))
                    continue;

                var rawId = ReadCatalogInt32(row, idCol);
                if (rawId is not { } id || id <= (int)MSysObjectsPage || id >= _pageCount)
                    throw new ConversionRefusedException("error.mdb_invalid", $"table {name}");

                var tdefPage = (uint)id;
                if (!seenPages.Add(tdefPage))
                    continue;
                if (tables.Count >= _limits.MaxTables)
                    throw new ConversionRefusedException("error.document_too_large", $"tables > {_limits.MaxTables}");

                tables.Add(new CatalogEntry(tdefPage, name));
            }
        }

        return tables;
    }

    private TableDef ReadTableDef(uint firstPage, CancellationToken cancellationToken)
    {
        var visited = new HashSet<uint>();
        using var combined = new MemoryStream(PageSize);
        var current = firstPage;
        var pageCount = 0;

        while (current != 0)
        {
            if (!visited.Add(current))
                throw new ConversionRefusedException("error.mdb_invalid", $"tdef cycle {current}");
            if (++pageCount > _limits.MaxTdefPages)
                throw new ConversionRefusedException("error.document_too_large", $"tdef pages > {_limits.MaxTdefPages}");

            ReadPage(current, _pageBuffer, cancellationToken);
            if (_pageBuffer[0] != PageTypeTableDef)
                throw new ConversionRefusedException("error.mdb_invalid", $"tdef {current}");

            var nextPage = BinaryPrimitives.ReadUInt32LittleEndian(_pageBuffer.AsSpan(4, 4));
            if (pageCount == 1)
                combined.Write(_pageBuffer, 0, PageSize);
            else
                combined.Write(_pageBuffer, 8, PageSize - 8);

            current = nextPage;
        }

        var tdef = combined.ToArray();
        if (tdef.Length < 0x3F)
            throw new ConversionRefusedException("error.mdb_invalid", $"tdef {firstPage}");

        var numVarCols = BinaryPrimitives.ReadUInt16LittleEndian(tdef.AsSpan(0x2B, 2));
        var numCols = BinaryPrimitives.ReadUInt16LittleEndian(tdef.AsSpan(0x2D, 2));
        var numRealIdx = BinaryPrimitives.ReadUInt32LittleEndian(tdef.AsSpan(0x33, 4));
        var usedPagesPtr = BinaryPrimitives.ReadUInt32LittleEndian(tdef.AsSpan(0x37, 4));

        if (numCols > _limits.MaxColumnsPerTable)
            throw new ConversionRefusedException("error.document_too_large", $"columns > {_limits.MaxColumnsPerTable}");

        var colDefsStart = 0x3FL + (long)numRealIdx * 12L;
        var colNamesStart = colDefsStart + (long)numCols * 25L;
        if (colDefsStart < 0x3F || colNamesStart > tdef.Length)
            throw new ConversionRefusedException("error.mdb_invalid", $"tdef {firstPage}");

        var defs = new (ColumnDef Col, int DefIndex)[numCols];
        var namePos = (int)colNamesStart;
        for (var i = 0; i < numCols; i++)
        {
            var pos = (int)(colDefsStart + i * 25L);
            var type = tdef[pos];
            var colNum = BinaryPrimitives.ReadUInt16LittleEndian(tdef.AsSpan(pos + 5, 2));
            var varColNum = BinaryPrimitives.ReadUInt16LittleEndian(tdef.AsSpan(pos + 7, 2));
            var precision = tdef[pos + 11];
            var scale = tdef[pos + 12];
            var flags = tdef[pos + 15];
            var isFixed = (flags & 0x01) != 0;
            var fixedOffset = BinaryPrimitives.ReadUInt16LittleEndian(tdef.AsSpan(pos + 21, 2));
            var size = BinaryPrimitives.ReadUInt16LittleEndian(tdef.AsSpan(pos + 23, 2));

            if (namePos + 2 > tdef.Length)
                throw new ConversionRefusedException("error.mdb_invalid", $"tdef {firstPage}");
            var nameLen = BinaryPrimitives.ReadUInt16LittleEndian(tdef.AsSpan(namePos, 2));
            namePos += 2;
            if (namePos + nameLen > tdef.Length)
                throw new ConversionRefusedException("error.mdb_invalid", $"tdef {firstPage}");
            var name = Encoding.Unicode.GetString(tdef, namePos, nameLen & ~1);
            namePos += nameLen;

            defs[i] = (new ColumnDef(name, type, colNum, varColNum, fixedOffset, size, isFixed, precision, scale), i);
        }

        // Order columns by their table column number (stable on definition index).
        Array.Sort(defs, static (a, b) =>
        {
            var cmp = a.Col.ColNum.CompareTo(b.Col.ColNum);
            return cmp != 0 ? cmp : a.DefIndex.CompareTo(b.DefIndex);
        });

        var columns = new ColumnDef[numCols];
        for (var i = 0; i < numCols; i++)
            columns[i] = defs[i].Col;

        return new TableDef(firstPage, numVarCols, usedPagesPtr, columns);
    }

    private List<uint> EnumerateDataPages(TableDef table, CancellationToken cancellationToken)
    {
        var mapRow = (int)(table.UsedPagesPtr & 0xFF);
        var mapPage = table.UsedPagesPtr >> 8;
        if (mapPage == 0)
            return [];

        var mapBytes = ReadStandaloneRow(mapPage, mapRow, requireLvalTag: false, cancellationToken);
        if (mapBytes.Length == 0)
            return [];

        var pages = new List<uint>();
        var seen = new HashSet<uint>();
        var mapType = mapBytes[0];

        if (mapType == 0x00)
        {
            if (mapBytes.Length < 5)
                throw new ConversionRefusedException("error.mdb_invalid", "usage map");
            var startPage = BinaryPrimitives.ReadUInt32LittleEndian(mapBytes.AsSpan(1, 4));
            CollectBitmapPages(mapBytes.AsSpan(5), startPage, pages, seen);
        }
        else if (mapType == 0x01)
        {
            var refCount = (mapBytes.Length - 1) / 4;
            var bitmapPage = new byte[PageSize];
            var seenRefPages = new HashSet<uint>();
            const long pagesPerBitmapPage = (PageSize - 4) * 8L; // 32736 pages per type-5 bitmap page

            for (var k = 0; k < refCount; k++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var refPage = BinaryPrimitives.ReadUInt32LittleEndian(mapBytes.AsSpan(1 + k * 4, 4));
                if (refPage == 0)
                    continue;
                if (!seenRefPages.Add(refPage))
                    throw new ConversionRefusedException("error.mdb_invalid", "usage map cycle");

                ReadPage(refPage, bitmapPage, cancellationToken);
                if (bitmapPage[0] != PageTypeUsageMap)
                    throw new ConversionRefusedException("error.mdb_invalid", $"usage map {refPage}");

                CollectBitmapPages(bitmapPage.AsSpan(4), k * pagesPerBitmapPage, pages, seen);
            }
        }
        else
        {
            throw new ConversionRefusedException("error.mdb_invalid", $"usage map 0x{mapType:X2}");
        }

        return pages;
    }

    private void CollectBitmapPages(ReadOnlySpan<byte> bitmap, long basePage, List<uint> pages, HashSet<uint> seen)
    {
        for (var byteIdx = 0; byteIdx < bitmap.Length; byteIdx++)
        {
            var b = bitmap[byteIdx];
            if (b == 0)
                continue;
            for (var bit = 0; bit < 8; bit++)
            {
                if ((b & (1 << bit)) == 0)
                    continue;
                var pageNum = basePage + byteIdx * 8L + bit;
                if (pageNum <= 0 || pageNum >= _pageCount)
                    throw new ConversionRefusedException("error.mdb_invalid", $"page {pageNum}");
                var p = (uint)pageNum;
                if (seen.Add(p))
                    pages.Add(p);
            }
        }
    }

    private void WriteTableRows(TableDef table, Utf8JsonWriter writer, ref long totalRows, CancellationToken cancellationToken)
    {
        var tableRows = 0;
        var dataPages = EnumerateDataPages(table, cancellationToken);

        foreach (var dataPage in dataPages)
        {
            ReadPage(dataPage, _pageBuffer, cancellationToken);
            if (_pageBuffer[0] != PageTypeData || IsLvalPage(_pageBuffer) || BinaryPrimitives.ReadUInt32LittleEndian(_pageBuffer.AsSpan(4, 4)) != table.TdefPage)
                continue;

            var numRows = ReadDataPageRowCount(_pageBuffer, dataPage);
            var rowTableEnd = 0x0E + numRows * 2;
            for (var r = 0; r < numRows; r++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryGetDataRow(_pageBuffer, numRows, rowTableEnd, r, dataPage, out var rowBytes, cancellationToken))
                    continue;

                if (++tableRows > _limits.MaxRowsPerTable)
                    throw new ConversionRefusedException("error.document_too_large", $"rows > {_limits.MaxRowsPerTable}");
                if (++totalRows > _limits.MaxTotalRows)
                    throw new ConversionRefusedException("error.document_too_large", $"rows > {_limits.MaxTotalRows}");

                var row = ParseRow(table, rowBytes);
                WriteRowObject(table, row, writer, cancellationToken);
            }
        }
    }

    private void WriteRowObject(TableDef table, ParsedRow row, Utf8JsonWriter writer, CancellationToken cancellationToken)
    {
        writer.WriteStartObject();
        foreach (var col in table.Columns)
        {
            writer.WritePropertyName(col.Name);
            WriteColumnValue(row, col, writer, cancellationToken);
            // The writer keeps everything in memory until it is flushed, and the output limit only sees what reached the
            // stream. Per value, since one row of memos can be gigabytes by itself.
            if (writer.BytesPending > _limits.FlushBytes)
                writer.Flush();
        }
        writer.WriteEndObject();
    }

    private void WriteColumnValue(ParsedRow row, ColumnDef col, Utf8JsonWriter writer, CancellationToken cancellationToken)
    {
        if (col.Type == ColBool)
        {
            writer.WriteBooleanValue(row.IsBitSet(col.ColNum));
            return;
        }

        if (!row.TryGetFieldBytes(col, out var bytes))
        {
            writer.WriteNullValue();
            return;
        }

        switch (col.Type)
        {
            case ColByte:
                RequireLength(bytes, 1, col);
                writer.WriteNumberValue(bytes[0]);
                break;

            case ColInt16:
                RequireLength(bytes, 2, col);
                writer.WriteNumberValue(BinaryPrimitives.ReadInt16LittleEndian(bytes));
                break;

            case ColInt32:
                RequireLength(bytes, 4, col);
                writer.WriteNumberValue(BinaryPrimitives.ReadInt32LittleEndian(bytes));
                break;

            case ColMoney:
                RequireLength(bytes, 8, col);
                var rawMoney = BinaryPrimitives.ReadInt64LittleEndian(bytes);
                writer.WriteNumberValue((decimal)rawMoney / 10000m);
                break;

            case ColSingle:
                RequireLength(bytes, 4, col);
                var single = BinaryPrimitives.ReadSingleLittleEndian(bytes);
                if (float.IsFinite(single))
                    writer.WriteNumberValue(single);
                else
                    writer.WriteNullValue();
                break;

            case ColDouble:
                RequireLength(bytes, 8, col);
                var dbl = BinaryPrimitives.ReadDoubleLittleEndian(bytes);
                if (double.IsFinite(dbl))
                    writer.WriteNumberValue(dbl);
                else
                    writer.WriteNullValue();
                break;

            case ColDateTime:
                RequireLength(bytes, 8, col);
                WriteOleDate(BinaryPrimitives.ReadDoubleLittleEndian(bytes), writer);
                break;

            case ColText:
                writer.WriteStringValue(DecodeJetText(bytes));
                break;

            case ColMemo:
                var memoBytes = ReadLval(bytes, _limits.MaxMemoBytes, nullOnTooLarge: false, cancellationToken);
                if (memoBytes is null)
                    writer.WriteNullValue();
                else
                    writer.WriteStringValue(DecodeJetText(memoBytes));
                break;

            case ColGuid:
                RequireLength(bytes, 16, col);
                writer.WriteStringValue(new Guid(bytes[..16]).ToString("B"));
                break;

            case ColNumeric:
                RequireLength(bytes, 17, col);
                WriteNumeric(bytes, col.Scale, writer);
                break;

            case ColBinary:
                if (bytes.Length > _limits.MaxBinaryValueBytes)
                    writer.WriteNullValue();
                else
                    writer.WriteBase64StringValue(bytes);
                break;

            case ColOle:
                var oleBytes = ReadLval(bytes, _limits.MaxBinaryValueBytes, nullOnTooLarge: true, cancellationToken);
                if (oleBytes is null)
                    writer.WriteNullValue();
                else
                    writer.WriteBase64StringValue(oleBytes);
                break;

            default:
                writer.WriteNullValue();
                break;
        }
    }

    private static void RequireLength(ReadOnlySpan<byte> bytes, int required, ColumnDef col)
    {
        if (bytes.Length < required)
            throw new ConversionRefusedException("error.mdb_invalid", $"column {col.Name}");
    }

    private static void WriteOleDate(double oaDays, Utf8JsonWriter writer)
    {
        if (!double.IsFinite(oaDays) || oaDays <= -657435.0 || oaDays >= 2958466.0)
        {
            writer.WriteNullValue();
            return;
        }

        DateTime dt;
        try
        {
            dt = DateTime.FromOADate(oaDays);
        }
        catch (ArgumentException)
        {
            writer.WriteNullValue();
            return;
        }

        // Round sub-second IEEE-754 noise to the nearest second before deciding whether a time part is present.
        var ticks = dt.Ticks;
        var rem = ticks % TimeSpan.TicksPerSecond;
        if (rem >= TimeSpan.TicksPerSecond / 2 && ticks <= DateTime.MaxValue.Ticks - (TimeSpan.TicksPerSecond - rem))
            ticks += TimeSpan.TicksPerSecond - rem;
        else
            ticks -= rem;

        var rounded = new DateTime(ticks, DateTimeKind.Unspecified);
        var formatted = rounded.TimeOfDay == TimeSpan.Zero
            ? rounded.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : rounded.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        writer.WriteStringValue(formatted);
    }

    private static void WriteNumeric(ReadOnlySpan<byte> bytes, byte scale, Utf8JsonWriter writer)
    {
        // Jet 4 stores 17-byte Numeric/Decimal as: 1 sign byte (0x80 = negative), then four 32-bit little-endian
        // words ordered most-significant word first (bits 96..127 at offset 1..4, down to bits 0..31 at offset 13..16).
        var isNegative = (bytes[0] & 0x80) != 0;
        var top = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(1, 4));
        var hi = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(5, 4));
        var mid = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(9, 4));
        var lo = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(13, 4));

        if (top == 0 && scale <= 28)
        {
            var nonZero = (lo | mid | hi) != 0;
            writer.WriteNumberValue(new decimal((int)lo, (int)mid, (int)hi, isNegative && nonZero, scale));
            return;
        }

        Span<byte> mag = stackalloc byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(mag[0..4], lo);
        BinaryPrimitives.WriteUInt32LittleEndian(mag[4..8], mid);
        BinaryPrimitives.WriteUInt32LittleEndian(mag[8..12], hi);
        BinaryPrimitives.WriteUInt32LittleEndian(mag[12..16], top);
        var unscaled = new BigInteger(mag, isUnsigned: true, isBigEndian: false);
        var digits = unscaled.ToString(CultureInfo.InvariantCulture);

        string formatted;
        if (scale == 0)
        {
            formatted = digits;
        }
        else if (digits.Length <= scale)
        {
            formatted = "0." + new string('0', scale - digits.Length) + digits;
        }
        else
        {
            var dot = digits.Length - scale;
            formatted = digits[..dot] + "." + digits[dot..];
        }

        if (isNegative && !unscaled.IsZero)
            formatted = "-" + formatted;
        writer.WriteRawValue(formatted);
    }

    /// <summary>Decodes Jet 4 UCS-2 text or compressed Unicode (0xFF 0xFE prefix with 0x00 mode toggles).</summary>
    internal static string DecodeJetText(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0)
            return "";

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            var sb = new StringBuilder(bytes.Length - 2);
            var compressed = true;
            var i = 2;
            while (i < bytes.Length)
            {
                if (bytes[i] == 0x00)
                {
                    compressed = !compressed;
                    i++;
                }
                else if (compressed)
                {
                    sb.Append((char)bytes[i]);
                    i++;
                }
                else if (i + 1 < bytes.Length)
                {
                    sb.Append((char)BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(i, 2)));
                    i += 2;
                }
                else
                {
                    break;
                }
            }
            return sb.ToString();
        }

        return Encoding.Unicode.GetString(bytes[..(bytes.Length & ~1)]);
    }

    private byte[]? ReadLval(ReadOnlySpan<byte> fieldBytes, int maxBytes, bool nullOnTooLarge, CancellationToken cancellationToken)
    {
        if (fieldBytes.Length == 0)
            return [];
        if (fieldBytes.Length < 12)
            throw new ConversionRefusedException("error.mdb_invalid", "lval");

        var header = BinaryPrimitives.ReadUInt32LittleEndian(fieldBytes[..4]);
        var declaredLength = (int)(header & 0x3FFFFFFF);
        var kind = header & 0xC0000000;

        if (declaredLength > maxBytes)
            return nullOnTooLarge ? null : throw new ConversionRefusedException("error.document_too_large", $"lval > {maxBytes} B");

        switch (kind)
        {
            case 0x80000000: // Inline LVAL
                if (12L + declaredLength > fieldBytes.Length)
                    throw new ConversionRefusedException("error.mdb_invalid", "lval inline");
                return fieldBytes.Slice(12, declaredLength).ToArray();

            case 0x40000000: // Single LVAL page
                {
                    var ptr = BinaryPrimitives.ReadUInt32LittleEndian(fieldBytes.Slice(4, 4));
                    var lvalRow = (int)(ptr & 0xFF);
                    var lvalPage = ptr >> 8;
                    var rowBytes = ReadStandaloneRow(lvalPage, lvalRow, requireLvalTag: true, cancellationToken);
                    if (declaredLength > rowBytes.Length)
                        throw new ConversionRefusedException("error.mdb_invalid", "lval length");
                    return declaredLength == rowBytes.Length ? rowBytes : rowBytes[..declaredLength];
                }

            case 0x00000000: // Multi-page LVAL chain
                {
                    var ptr = BinaryPrimitives.ReadUInt32LittleEndian(fieldBytes.Slice(4, 4));
                    var curRow = (int)(ptr & 0xFF);
                    var curPage = ptr >> 8;
                    using var ms = new MemoryStream(Math.Min(declaredLength, 65536));
                    var visited = new HashSet<(uint Page, int Row)>();
                    var chainPages = 0;

                    while (curPage != 0)
                    {
                        if (!visited.Add((curPage, curRow)))
                            throw new ConversionRefusedException("error.mdb_invalid", "lval cycle");
                        if (++chainPages > _limits.MaxLvalPages)
                            return nullOnTooLarge ? null : throw new ConversionRefusedException("error.document_too_large", $"lval pages > {_limits.MaxLvalPages}");

                        var chunk = ReadStandaloneRow(curPage, curRow, requireLvalTag: true, cancellationToken);
                        if (chunk.Length < 4)
                            throw new ConversionRefusedException("error.mdb_invalid", "lval chunk");

                        var nextRow = chunk[0];
                        var nextPage = (uint)(chunk[1] | (chunk[2] << 8) | (chunk[3] << 16));
                        var payloadLen = chunk.Length - 4;
                        if (ms.Length + payloadLen > maxBytes)
                            return nullOnTooLarge ? null : throw new ConversionRefusedException("error.document_too_large", $"lval > {maxBytes} B");

                        ms.Write(chunk, 4, payloadLen);
                        curPage = nextPage;
                        curRow = nextRow;
                    }

                    var data = ms.ToArray();
                    if (declaredLength > 0 && declaredLength < data.Length)
                        return data[..declaredLength];
                    return data;
                }

            default:
                throw new ConversionRefusedException("error.mdb_invalid", "lval flags");
        }
    }

    private byte[] ReadStandaloneRow(uint pageNum, int rowIndex, bool requireLvalTag, CancellationToken cancellationToken)
    {
        var buf = requireLvalTag ? _lvalPageBuffer : _overflowPageBuffer;
        ReadPage(pageNum, buf, cancellationToken);
        if (buf[0] != PageTypeData)
            throw new ConversionRefusedException("error.mdb_invalid", $"page {pageNum}");
        if (requireLvalTag && !IsLvalPage(buf))
            throw new ConversionRefusedException("error.mdb_invalid", $"lval page {pageNum}");

        var numRows = ReadDataPageRowCount(buf, pageNum);
        var rowTableEnd = 0x0E + numRows * 2;
        if (rowIndex < 0 || rowIndex >= numRows)
            throw new ConversionRefusedException("error.mdb_invalid", $"page {pageNum} row {rowIndex}");

        var rawEntry = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(0x0E + rowIndex * 2, 2));
        var rowStart = rawEntry & RowOffsetMask;
        var rowEnd = rowIndex == 0 ? PageSize : (BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(0x0E + (rowIndex - 1) * 2, 2)) & RowOffsetMask);
        if (rowStart < rowTableEnd || rowStart > rowEnd || rowEnd > PageSize)
            throw new ConversionRefusedException("error.mdb_invalid", $"page {pageNum} row {rowIndex}");

        if ((rawEntry & RowFlagOverflow) != 0)
        {
            if (requireLvalTag || rowEnd - rowStart < 4)
                throw new ConversionRefusedException("error.mdb_invalid", $"page {pageNum} row {rowIndex}");
            var targetRow = buf[rowStart];
            var targetPage = (uint)(buf[rowStart + 1] | (buf[rowStart + 2] << 8) | (buf[rowStart + 3] << 16));
            return ReadOverflowTargetRow(targetPage, targetRow, cancellationToken).ToArray();
        }

        return buf.AsSpan(rowStart, rowEnd - rowStart).ToArray();
    }

    private bool TryGetDataRow(
        byte[] pageBuf,
        int numRows,
        int rowTableEnd,
        int rowIndex,
        uint pageNum,
        out ReadOnlySpan<byte> rowBytes,
        CancellationToken cancellationToken)
    {
        var rawEntry = BinaryPrimitives.ReadUInt16LittleEndian(pageBuf.AsSpan(0x0E + rowIndex * 2, 2));
        // Skip deleted rows (and overflow destination rows hidden with 0x8000 from sequential scans).
        if ((rawEntry & RowFlagDeleted) != 0)
        {
            rowBytes = default;
            return false;
        }

        var rowStart = rawEntry & RowOffsetMask;
        var rowEnd = rowIndex == 0 ? PageSize : (BinaryPrimitives.ReadUInt16LittleEndian(pageBuf.AsSpan(0x0E + (rowIndex - 1) * 2, 2)) & RowOffsetMask);
        if (rowStart < rowTableEnd || rowStart > rowEnd || rowEnd > PageSize)
            throw new ConversionRefusedException("error.mdb_invalid", $"page {pageNum} row {rowIndex}");

        if ((rawEntry & RowFlagOverflow) != 0)
        {
            if (rowEnd - rowStart < 4)
                throw new ConversionRefusedException("error.mdb_invalid", $"overflow {pageNum} row {rowIndex}");
            var targetRow = pageBuf[rowStart];
            var targetPage = (uint)(pageBuf[rowStart + 1] | (pageBuf[rowStart + 2] << 8) | (pageBuf[rowStart + 3] << 16));
            rowBytes = ReadOverflowTargetRow(targetPage, targetRow, cancellationToken);
            return true;
        }

        rowBytes = pageBuf.AsSpan(rowStart, rowEnd - rowStart);
        return true;
    }

    private ReadOnlySpan<byte> ReadOverflowTargetRow(uint targetPage, int targetRow, CancellationToken cancellationToken)
    {
        ReadPage(targetPage, _overflowPageBuffer, cancellationToken);
        if (_overflowPageBuffer[0] != PageTypeData)
            throw new ConversionRefusedException("error.mdb_invalid", $"overflow page {targetPage}");

        var numRows = ReadDataPageRowCount(_overflowPageBuffer, targetPage);
        var rowTableEnd = 0x0E + numRows * 2;
        if (targetRow < 0 || targetRow >= numRows)
            throw new ConversionRefusedException("error.mdb_invalid", $"overflow page {targetPage} row {targetRow}");

        var targetEntry = BinaryPrimitives.ReadUInt16LittleEndian(_overflowPageBuffer.AsSpan(0x0E + targetRow * 2, 2));
        // Follow overflow pointers at most once per row so a cycle can never loop.
        if ((targetEntry & RowFlagOverflow) != 0)
            throw new ConversionRefusedException("error.mdb_invalid", $"overflow cycle {targetPage}");

        var start = targetEntry & RowOffsetMask;
        var end = targetRow == 0 ? PageSize : (BinaryPrimitives.ReadUInt16LittleEndian(_overflowPageBuffer.AsSpan(0x0E + (targetRow - 1) * 2, 2)) & RowOffsetMask);
        if (start < rowTableEnd || start > end || end > PageSize)
            throw new ConversionRefusedException("error.mdb_invalid", $"overflow page {targetPage} row {targetRow}");

        return _overflowPageBuffer.AsSpan(start, end - start);
    }

    private static int ReadDataPageRowCount(ReadOnlySpan<byte> page, uint pageNum)
    {
        var numRows = BinaryPrimitives.ReadUInt16LittleEndian(page.Slice(0x0C, 2));
        if (0x0E + numRows * 2 > PageSize)
            throw new ConversionRefusedException("error.mdb_invalid", $"page {pageNum}");
        return numRows;
    }

    private static ParsedRow ParseRow(TableDef table, ReadOnlySpan<byte> row)
    {
        if (row.Length < 2)
            throw new ConversionRefusedException("error.mdb_invalid", "row");

        var rowColCount = BinaryPrimitives.ReadUInt16LittleEndian(row[..2]);
        var nullMaskLen = ((long)rowColCount + 7) / 8;
        var nullMaskStart = row.Length - nullMaskLen;
        if (nullMaskStart < 2)
            throw new ConversionRefusedException("error.mdb_invalid", "row null mask");

        var varColCount = 0;
        var varColCountPos = (int)nullMaskStart;
        var fixedAreaLimit = (int)nullMaskStart;

        if (table.NumVarCols > 0)
        {
            if (nullMaskStart < 4)
                throw new ConversionRefusedException("error.mdb_invalid", "row var table");
            varColCountPos = (int)nullMaskStart - 2;
            varColCount = BinaryPrimitives.ReadUInt16LittleEndian(row.Slice(varColCountPos, 2));
            var varTableStart = varColCountPos - 2L * (varColCount + 1);
            if (varTableStart < 2)
                throw new ConversionRefusedException("error.mdb_invalid", "row var table");
            fixedAreaLimit = (int)varTableStart;
        }

        return new ParsedRow(row, rowColCount, (int)nullMaskStart, varColCount, varColCountPos, fixedAreaLimit);
    }

    private static ColumnDef? FindColumn(TableDef table, string name)
    {
        foreach (var col in table.Columns)
        {
            if (string.Equals(col.Name, name, StringComparison.OrdinalIgnoreCase))
                return col;
        }
        return null;
    }

    private static short? ReadCatalogInt16(ParsedRow row, ColumnDef col)
    {
        if (!row.TryGetFieldBytes(col, out var bytes))
            return null;
        if (bytes.Length < 2)
            throw new ConversionRefusedException("error.mdb_invalid", "MSysObjects");
        return BinaryPrimitives.ReadInt16LittleEndian(bytes);
    }

    private static int? ReadCatalogInt32(ParsedRow row, ColumnDef col)
    {
        if (!row.TryGetFieldBytes(col, out var bytes))
            return null;
        if (bytes.Length < 4)
            throw new ConversionRefusedException("error.mdb_invalid", "MSysObjects");
        return BinaryPrimitives.ReadInt32LittleEndian(bytes);
    }

    private string? ReadCatalogString(ParsedRow row, ColumnDef col, CancellationToken cancellationToken)
    {
        if (!row.TryGetFieldBytes(col, out var bytes))
            return null;
        if (col.Type == ColMemo)
        {
            var memo = ReadLval(bytes, _limits.MaxMemoBytes, nullOnTooLarge: false, cancellationToken);
            return memo is null ? null : DecodeJetText(memo);
        }
        return DecodeJetText(bytes);
    }

    private static bool IsLvalPage(ReadOnlySpan<byte> page) => page.Slice(4, 4).SequenceEqual(LvalTag);

    private void ReadPage(uint pageNum, Span<byte> destination, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var offset = (long)pageNum * PageSize;
        if (offset < 0 || offset + PageSize > _fileLength)
            throw new ConversionRefusedException("error.mdb_invalid", $"page {pageNum}");
        if (++_pagesRead > _limits.MaxPagesRead)
            throw new ConversionRefusedException("error.document_too_large", $"pages > {_limits.MaxPagesRead}");

        _stream.Position = offset;
        try
        {
            _stream.ReadExactly(destination);
        }
        catch (EndOfStreamException)
        {
            throw new ConversionRefusedException("error.mdb_invalid", $"page {pageNum}");
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private readonly record struct CatalogEntry(uint TdefPage, string Name);

    private sealed record ColumnDef(
        string Name,
        byte Type,
        ushort ColNum,
        ushort VarColNum,
        ushort FixedOffset,
        ushort Size,
        bool IsFixed,
        byte Precision,
        byte Scale);

    private sealed record TableDef(uint TdefPage, ushort NumVarCols, uint UsedPagesPtr, ColumnDef[] Columns);

    private readonly ref struct ParsedRow(
        ReadOnlySpan<byte> data,
        int rowColCount,
        int nullMaskStart,
        int varColCount,
        int varColCountPos,
        int fixedAreaLimit)
    {
        private readonly ReadOnlySpan<byte> _data = data;

        public bool IsBitSet(int colNum)
        {
            if (colNum < 0 || colNum >= rowColCount)
                return false;
            return (_data[nullMaskStart + (colNum >> 3)] & (1 << (colNum & 7))) != 0;
        }

        public bool TryGetFieldBytes(ColumnDef col, out ReadOnlySpan<byte> bytes)
        {
            if (!IsBitSet(col.ColNum))
            {
                bytes = default;
                return false;
            }

            if (col.IsFixed)
            {
                var start = 2L + col.FixedOffset;
                var end = start + col.Size;
                if (start < 2 || end > fixedAreaLimit)
                    throw new ConversionRefusedException("error.mdb_invalid", $"column {col.Name}");
                bytes = _data.Slice((int)start, col.Size);
                return true;
            }

            if (col.VarColNum >= varColCount)
            {
                bytes = default;
                return false;
            }

            var startPos = varColCountPos - 2 - col.VarColNum * 2;
            var endPos = startPos - 2;
            var fieldStart = BinaryPrimitives.ReadUInt16LittleEndian(_data.Slice(startPos, 2));
            var fieldEnd = BinaryPrimitives.ReadUInt16LittleEndian(_data.Slice(endPos, 2));
            if (fieldStart < 2 || fieldStart > fieldEnd || fieldEnd > fixedAreaLimit)
                throw new ConversionRefusedException("error.mdb_invalid", $"column {col.Name}");

            bytes = _data.Slice(fieldStart, fieldEnd - fieldStart);
            return true;
        }
    }

    private sealed class OutputByteTracker(long maxBytes)
    {
        private long _written;

        public void Add(int count)
        {
            _written += count;
            if (_written > maxBytes)
                throw new ConversionRefusedException("error.document_too_large", $"output > {FormatBytes(maxBytes)}");
        }

        private static string FormatBytes(long bytes) =>
            bytes >= 1024 * 1024 ? $"{bytes / (1024 * 1024)} MB" : $"{bytes} B";
    }

    private sealed class BoundedCountingStream(Stream inner, OutputByteTracker tracker) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position
        {
            get => inner.Position;
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            tracker.Add(count);
            inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            tracker.Add(buffer.Length);
            inner.Write(buffer);
        }

        public override void WriteByte(byte value)
        {
            tracker.Add(1);
            inner.WriteByte(value);
        }
    }
}
