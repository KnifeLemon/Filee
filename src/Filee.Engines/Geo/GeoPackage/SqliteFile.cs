// Minimal, read-only SQLite 3 database reader built directly from the public SQLite file-format specification
// (https://www.sqlite.org/fileformat2.html), with no native or third-party SQLite dependency.
// Reads only what GeoPackage vector tables and Audacity projects (#1767) need: the 100-byte header, table B-tree
// interior (0x05) and leaf (0x0D)
// pages, cell payload overflow chains, record headers and serial types, and column names, DEFAULT literals, and
// INTEGER PRIMARY KEY rowid aliases from sqlite_schema's CREATE TABLE statements. Pages are read on demand from a
// FileStream so large files are never loaded whole into memory; a sidecar -wal file is ignored (only the main database
// file is read).

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Filee.Core.Conversion;

namespace Filee.Engines.Geo.GeoPackage;

/// <summary>One column parsed from a table's <c>CREATE TABLE</c> statement in <c>sqlite_schema</c>.</summary>
/// <param name="Name">Unquoted column name in declaration order.</param>
/// <param name="IsRowIdAlias">True when the column is an <c>INTEGER PRIMARY KEY</c> alias for the B-tree rowid.</param>
/// <param name="DefaultValue">
/// Literal value from the column's <c>DEFAULT</c> clause (applied to trailing columns missing from short records
/// written before <c>ALTER TABLE ... ADD COLUMN</c>), or null when the column has no default, defaults to <c>NULL</c>,
/// or uses a non-literal default (parenthesised expression or <c>CURRENT_TIME</c>/<c>CURRENT_DATE</c>/<c>CURRENT_TIMESTAMP</c>)
/// which is not evaluated.
/// </param>
internal sealed record SqliteColumn(string Name, bool IsRowIdAlias, object? DefaultValue = null);

/// <summary>Metadata for one table in <c>sqlite_schema</c>.</summary>
internal sealed record SqliteTableSchema(string Name, uint RootPage, IReadOnlyList<SqliteColumn> Columns, bool WithoutRowId)
{
    /// <summary>Returns the zero-based index of <paramref name="columnName"/> (ignoring case), or -1.</summary>
    public int IndexOf(string columnName)
    {
        for (var i = 0; i < Columns.Count; i++)
        {
            if (Columns[i].Name.Equals(columnName, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }
}

/// <summary>One row read from a SQLite table B-tree: its 64-bit rowid and column values.</summary>
internal readonly record struct SqliteRow(long RowId, object?[] Values);

/// <summary>Safety limits applied while reading a SQLite 3 database.</summary>
internal sealed record SqliteLimits(
    long MaxFileBytes = SqliteFile.DefaultMaxFileBytes,
    int MaxBTreeDepth = SqliteFile.DefaultMaxBTreeDepth,
    int MaxCellsPerPage = SqliteFile.DefaultMaxCellsPerPage,
    int MaxRecordHeaderBytes = SqliteFile.DefaultMaxRecordHeaderBytes,
    long MaxPayloadBytes = SqliteFile.DefaultMaxPayloadBytes,
    int MaxColumns = SqliteFile.DefaultMaxColumns,
    int MaxTextBytes = SqliteFile.DefaultMaxTextBytes,
    long MaxRowsTotal = SqliteFile.DefaultMaxRowsTotal,
    long MaxValuesTotal = SqliteFile.DefaultMaxValuesTotal,
    long MaxDefaultsTotal = SqliteFile.DefaultMaxDefaultsTotal);

/// <summary>Read-only SQLite 3 file reader that scans tables in rowid order directly from disk pages.</summary>
internal sealed class SqliteFile : IDisposable
{
    internal const long DefaultMaxFileBytes = 2L * 1024 * 1024 * 1024;
    internal const int DefaultMaxBTreeDepth = 32;
    internal const int DefaultMaxCellsPerPage = 16_384;
    internal const int DefaultMaxRecordHeaderBytes = 65_536;
    internal const long DefaultMaxPayloadBytes = 64L * 1024 * 1024;
    internal const int DefaultMaxColumns = 2_000;
    internal const int DefaultMaxTextBytes = 1_048_576;
    internal const long DefaultMaxRowsTotal = 5_000_000;
    internal const long DefaultMaxValuesTotal = 100_000_000;
    internal const long DefaultMaxDefaultsTotal = 256L * 1024 * 1024;

    private const int HeaderSize = 100;
    private const byte TableInteriorPage = 0x05;
    private const byte TableLeafPage = 0x0D;
    private static readonly byte[] Magic = "SQLite format 3\0"u8.ToArray();

    private readonly Stream _stream;
    private readonly bool _ownsStream;
    private readonly SqliteLimits _limits;
    private readonly int _pageSize;
    private readonly int _usableSize;
    private readonly int _pageCount;
    private readonly int _textEncoding;
    private readonly Dictionary<string, SqliteTableSchema> _tables;
    private long _rowsReadTotal;
    private long _payloadBytesTotal;
    private long _valuesTotal;
    private long _defaultsTotal;

    private SqliteFile(Stream stream, bool ownsStream, SqliteLimits limits, int pageSize, int usableSize, int pageCount, int textEncoding)
    {
        _stream = stream;
        _ownsStream = ownsStream;
        _limits = limits;
        _pageSize = pageSize;
        _usableSize = usableSize;
        _pageCount = pageCount;
        _textEncoding = textEncoding;
        _tables = new Dictionary<string, SqliteTableSchema>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Opens a SQLite 3 database from <paramref name="path"/> and loads its table schema from page 1.</summary>
    public static SqliteFile Open(string path, CancellationToken cancellationToken, SqliteLimits? limits = null)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        try
        {
            return Open(stream, ownsStream: true, cancellationToken, limits);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Opens a SQLite 3 database from a seekable <paramref name="stream"/> and loads its table schema.</summary>
    public static SqliteFile Open(Stream stream, bool ownsStream, CancellationToken cancellationToken, SqliteLimits? limits = null)
    {
        limits ??= new SqliteLimits();
        if (stream.Length > limits.MaxFileBytes)
            throw new ConversionRefusedException("error.gpkg_too_large", $"{limits.MaxFileBytes / (1L << 20)} MB");

        Span<byte> header = stackalloc byte[HeaderSize];
        stream.Position = 0;
        var read = stream.ReadAtLeast(header, HeaderSize, throwOnEndOfStream: false);
        if (read < HeaderSize || !header[..Magic.Length].SequenceEqual(Magic))
            throw new ConversionRefusedException("error.gpkg_not_gpkg");

        var pageSizeRaw = BinaryPrimitives.ReadUInt16BigEndian(header[16..18]);
        var pageSize = pageSizeRaw == 1 ? 65536 : pageSizeRaw;
        if (pageSize is < 512 or > 65536 || (pageSize & (pageSize - 1)) != 0)
            throw Damaged("page size");

        var writeVersion = header[18];
        var readVersion = header[19];
        if (writeVersion is not (1 or 2) || readVersion is not (1 or 2))
            throw Damaged("format version");

        var reserved = header[20];
        var usableSize = pageSize - reserved;
        if (usableSize < 480)
            throw Damaged("usable page size");

        if (header[21] != 64 || header[22] != 32 || header[23] != 32)
            throw Damaged("payload fractions");

        var filePageCountLong = stream.Length / pageSize;
        if (filePageCountLong < 1 || filePageCountLong > int.MaxValue)
            throw Damaged("database size");
        var filePageCount = (int)filePageCountLong;

        var changeCounter = BinaryPrimitives.ReadUInt32BigEndian(header[24..28]);
        var headerPageCount = BinaryPrimitives.ReadUInt32BigEndian(header[28..32]);
        var versionValidFor = BinaryPrimitives.ReadUInt32BigEndian(header[92..96]);
        int pageCount;
        if (headerPageCount > 0 && changeCounter == versionValidFor)
        {
            if (headerPageCount > (uint)filePageCount)
                throw Damaged("truncated database");
            pageCount = (int)headerPageCount;
        }
        else
        {
            pageCount = filePageCount;
        }

        var textEncoding = (int)BinaryPrimitives.ReadUInt32BigEndian(header[56..60]);
        if (textEncoding is not (1 or 2 or 3))
            throw Damaged("text encoding");

        var db = new SqliteFile(stream, ownsStream, limits, pageSize, usableSize, pageCount, textEncoding);
        db.LoadSchema(cancellationToken);
        return db;
    }

    /// <summary>Looks up a table by name (ignoring case), or returns null if it does not exist.</summary>
    public SqliteTableSchema? FindTable(string name) => _tables.GetValueOrDefault(name);

    /// <summary>Scans every row of <paramref name="table"/> in rowid order.</summary>
    public IEnumerable<SqliteRow> ReadRows(SqliteTableSchema table, CancellationToken cancellationToken, bool capText = true)
    {
        if (table.WithoutRowId)
            throw Damaged($"WITHOUT ROWID table {table.Name}");
        if (table.RootPage == 0)
            yield break;

        var maxTextBytes = capText ? _limits.MaxTextBytes : Math.Max(_limits.MaxTextBytes, DefaultMaxTextBytes);
        var visited = new HashSet<uint>();
        foreach (var row in ScanPage(table.RootPage, depth: 0, visited, table.Columns, maxTextBytes, cancellationToken))
            yield return row;
    }

    /// <summary>
    /// Looks up one row by its rowid, descending the table's B-tree, so no other row's payload is read. Repeated lookups
    /// don't use up the budgets of a scan: each is bounded by <see cref="SqliteLimits"/> on its own.
    /// </summary>
    public bool TryReadRow(SqliteTableSchema table, long rowId, CancellationToken cancellationToken, out SqliteRow row)
    {
        row = default;
        if (table.WithoutRowId)
            throw Damaged($"WITHOUT ROWID table {table.Name}");
        var pageNumber = table.RootPage;
        if (pageNumber == 0)
            return false;

        for (var depth = 0; ; depth++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (depth > _limits.MaxBTreeDepth)
                throw Damaged($"B-tree depth > {_limits.MaxBTreeDepth}");
            if (pageNumber < 1 || pageNumber > (uint)_pageCount)
                throw Damaged($"page {pageNumber}");

            var page = ReadPageBytes(pageNumber);
            var headerOffset = pageNumber == 1 ? HeaderSize : 0;
            var pageType = page[headerOffset];
            if (pageType is not (TableInteriorPage or TableLeafPage))
                throw Damaged($"page type 0x{pageType:X2}");
            var interior = pageType == TableInteriorPage;
            var cellCount = BinaryPrimitives.ReadUInt16BigEndian(page.AsSpan(headerOffset + 3, 2));
            var pointerStart = headerOffset + (interior ? 12 : 8);
            var pointerEnd = pointerStart + cellCount * 2;
            if (cellCount > _limits.MaxCellsPerPage || pointerEnd > _usableSize)
                throw Damaged($"cell count {cellCount}");

            // The first cell whose key is rowId or more: an interior cell's left child holds the rows up to its key.
            var (low, high) = (0, (int)cellCount);
            while (low < high)
            {
                var middle = (low + high) / 2;
                var at = CellOffset(middle);
                long key;
                if (interior)
                {
                    at += 4;
                    key = ReadVarint(page.AsSpan(0, _usableSize), ref at);
                }
                else
                {
                    _ = ReadVarint(page.AsSpan(0, _usableSize), ref at);
                    key = ReadVarint(page.AsSpan(0, _usableSize), ref at);
                }
                if (key < rowId)
                    low = middle + 1;
                else
                    high = middle;
            }

            if (interior)
            {
                pageNumber = BinaryPrimitives.ReadUInt32BigEndian(page.AsSpan(low < cellCount ? CellOffset(low) : headerOffset + 8, 4));
                continue;
            }
            if (low == cellCount)
                return false;

            var pos = CellOffset(low);
            var payloadSize = ReadVarint(page.AsSpan(0, _usableSize), ref pos);
            if (ReadVarint(page.AsSpan(0, _usableSize), ref pos) != rowId)
                return false;
            if (payloadSize < 0 || payloadSize > _stream.Length)
                throw Damaged("payload size");
            if (payloadSize > _limits.MaxPayloadBytes)
                throw new ConversionRefusedException("error.gpkg_too_large", $"{_limits.MaxPayloadBytes / (1L << 20)} MB");
            var payload = ReadLeafPayload(page, pageNumber, pos, (int)payloadSize, cancellationToken);
            var (values, defaults) = (_valuesTotal, _defaultsTotal);
            row = new SqliteRow(rowId, DecodeRecord(payload, rowId, table.Columns, _limits.MaxTextBytes));
            (_valuesTotal, _defaultsTotal) = (values, defaults);
            return true;

            int CellOffset(int index)
            {
                var offset = BinaryPrimitives.ReadUInt16BigEndian(page.AsSpan(pointerStart + index * 2, 2));
                return offset >= pointerEnd && offset + 4 <= _usableSize ? offset : throw Damaged("cell offset");
            }
        }
    }

    public void Dispose()
    {
        if (_ownsStream)
            _stream.Dispose();
    }

    private void LoadSchema(CancellationToken cancellationToken)
    {
        // Page 1 is always the root page of sqlite_schema(type, name, tbl_name, rootpage, sql).
        SqliteColumn[] schemaColumns =
        [
            new("type", false),
            new("name", false),
            new("tbl_name", false),
            new("rootpage", false),
            new("sql", false),
        ];
        var visited = new HashSet<uint>();
        var schemaTextLimit = Math.Max(_limits.MaxTextBytes, DefaultMaxTextBytes);
        foreach (var row in ScanPage(pageNumber: 1, depth: 0, visited, schemaColumns, schemaTextLimit, cancellationToken))
        {
            if (row.Values.Length < 5)
                continue;
            var type = row.Values[0] as string;
            var name = row.Values[1] as string;
            var rootPageLong = row.Values[3] as long?;
            var sql = row.Values[4] as string;
            if (!string.Equals(type, "table", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(name)
                || rootPageLong is null or < 0 or > uint.MaxValue
                || string.IsNullOrWhiteSpace(sql))
                continue;

            var (columns, withoutRowId) = ParseCreateTable(sql, _limits.MaxColumns);
            _tables[name] = new SqliteTableSchema(name, (uint)rootPageLong.Value, columns, withoutRowId);
        }
    }

    private IEnumerable<SqliteRow> ScanPage(uint pageNumber, int depth, HashSet<uint> visited,
        IReadOnlyList<SqliteColumn> columns, int maxTextBytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (depth > _limits.MaxBTreeDepth)
            throw Damaged($"B-tree depth > {_limits.MaxBTreeDepth}");
        if (pageNumber < 1 || pageNumber > (uint)_pageCount)
            throw Damaged($"page {pageNumber}");
        if (!visited.Add(pageNumber))
            throw Damaged($"page cycle {pageNumber}");

        var page = ReadPageBytes(pageNumber);
        var headerOffset = pageNumber == 1 ? HeaderSize : 0;
        var pageType = page[headerOffset];
        var cellCount = BinaryPrimitives.ReadUInt16BigEndian(page.AsSpan(headerOffset + 3, 2));
        if (cellCount > _limits.MaxCellsPerPage)
            throw Damaged($"cell count {cellCount}");

        if (pageType == TableInteriorPage)
        {
            var pointerArrayStart = headerOffset + 12;
            if (pointerArrayStart + cellCount * 2 > _usableSize)
                throw Damaged("interior cell pointer array");
            var rightMost = BinaryPrimitives.ReadUInt32BigEndian(page.AsSpan(headerOffset + 8, 4));
            var children = new uint[cellCount + 1];
            for (var i = 0; i < cellCount; i++)
            {
                var cellOffset = BinaryPrimitives.ReadUInt16BigEndian(page.AsSpan(pointerArrayStart + i * 2, 2));
                if (cellOffset < pointerArrayStart + cellCount * 2 || cellOffset + 4 > _usableSize)
                    throw Damaged("interior cell offset");
                children[i] = BinaryPrimitives.ReadUInt32BigEndian(page.AsSpan(cellOffset, 4));
                var keyPos = cellOffset + 4;
                _ = ReadVarint(page.AsSpan(0, _usableSize), ref keyPos);
            }
            children[cellCount] = rightMost;

            // Release this interior page's buffer before recursing so memory stays proportional to depth * pageSize.
            page = null!;
            foreach (var child in children)
            {
                foreach (var row in ScanPage(child, depth + 1, visited, columns, maxTextBytes, cancellationToken))
                    yield return row;
            }
            yield break;
        }

        if (pageType != TableLeafPage)
            throw Damaged($"page type 0x{pageType:X2}");

        var leafPointerStart = headerOffset + 8;
        var leafPointerEnd = leafPointerStart + cellCount * 2;
        if (leafPointerEnd > _usableSize)
            throw Damaged("leaf cell pointer array");

        for (var i = 0; i < cellCount; i++)
        {
            if ((i & 255) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (++_rowsReadTotal > _limits.MaxRowsTotal)
                throw new ConversionRefusedException("error.gpkg_too_large", _limits.MaxRowsTotal.ToString());

            var cellOffset = BinaryPrimitives.ReadUInt16BigEndian(page.AsSpan(leafPointerStart + i * 2, 2));
            if (cellOffset < leafPointerEnd || cellOffset >= _usableSize)
                throw Damaged("leaf cell offset");

            int pos = cellOffset;
            var payloadSize = ReadVarint(page.AsSpan(0, _usableSize), ref pos);
            if (payloadSize < 0)
                throw Damaged("negative payload size");
            if (payloadSize > _limits.MaxPayloadBytes)
                throw new ConversionRefusedException("error.gpkg_too_large", $"{_limits.MaxPayloadBytes / (1L << 20)} MB");
            var rowId = ReadVarint(page.AsSpan(0, _usableSize), ref pos);
            // Rows never share bytes in a real database, so together they can't be more than the file. Without this, many
            // pointers to one cell with a long overflow chain turn a small file into gigabytes.
            _payloadBytesTotal += payloadSize;
            if (_payloadBytesTotal > _stream.Length)
                throw Damaged("overlapping cells");

            var payload = ReadLeafPayload(page, pageNumber, pos, (int)payloadSize, cancellationToken);
            var values = DecodeRecord(payload, rowId, columns, maxTextBytes);
            yield return new SqliteRow(rowId, values);
        }
    }

    private byte[] ReadLeafPayload(byte[] page, uint leafPageNumber, int payloadStart, int payloadSize, CancellationToken cancellationToken)
    {
        var x = _usableSize - 35;
        if (payloadSize <= x)
        {
            if (payloadStart + payloadSize > _usableSize)
                throw Damaged("cell payload past page end");
            var inline = new byte[payloadSize];
            Buffer.BlockCopy(page, payloadStart, inline, 0, payloadSize);
            return inline;
        }

        var m = ((_usableSize - 12) * 32 / 255) - 23;
        var k = m + ((payloadSize - m) % (_usableSize - 4));
        var localSize = k <= x ? k : m;
        if (localSize < 0 || payloadStart + localSize + 4 > _usableSize)
            throw Damaged("overflow cell header");

        var buffer = new byte[payloadSize];
        Buffer.BlockCopy(page, payloadStart, buffer, 0, localSize);
        var nextOverflow = BinaryPrimitives.ReadUInt32BigEndian(page.AsSpan(payloadStart + localSize, 4));
        var copied = localSize;
        var overflowVisited = new HashSet<uint> { leafPageNumber };
        var overflowChunk = _usableSize - 4;
        var overflowPage = new byte[_pageSize];

        while (copied < payloadSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (nextOverflow < 1 || nextOverflow > (uint)_pageCount)
                throw Damaged($"overflow page {nextOverflow}");
            if (!overflowVisited.Add(nextOverflow))
                throw Damaged($"overflow cycle {nextOverflow}");

            ReadPageInto(nextOverflow, overflowPage);
            nextOverflow = BinaryPrimitives.ReadUInt32BigEndian(overflowPage.AsSpan(0, 4));
            var take = Math.Min(payloadSize - copied, overflowChunk);
            Buffer.BlockCopy(overflowPage, 4, buffer, copied, take);
            copied += take;
        }

        return buffer;
    }

    private object?[] DecodeRecord(byte[] payload, long rowId, IReadOnlyList<SqliteColumn> columns, int maxTextBytes)
    {
        if (payload.Length == 0)
            return [];

        var pos = 0;
        var headerSize = ReadVarint(payload, ref pos);
        if (headerSize < pos || headerSize > payload.Length)
            throw Damaged("record header size");
        if (headerSize > _limits.MaxRecordHeaderBytes)
            throw Damaged($"record header > {_limits.MaxRecordHeaderBytes}");

        var serialTypes = new List<long>();
        while (pos < headerSize)
        {
            var serialType = ReadVarint(payload, ref pos);
            if (serialType < 0)
                throw Damaged("negative serial type");
            serialTypes.Add(serialType);
            if (serialTypes.Count > _limits.MaxColumns)
                throw new ConversionRefusedException("error.gpkg_too_large", $"{_limits.MaxColumns} columns");
        }
        if (pos != headerSize)
            throw Damaged("record header boundary");

        var columnCount = Math.Max(serialTypes.Count, columns.Count);
        if (columnCount > _limits.MaxColumns)
            throw new ConversionRefusedException("error.gpkg_too_large", $"{_limits.MaxColumns} columns");
        // A row of a few bytes stands for every column of its table, the missing ones as defaults or nulls.
        _valuesTotal += columnCount;
        if (_valuesTotal > _limits.MaxValuesTotal)
            throw new ConversionRefusedException("error.gpkg_too_large", $"{_limits.MaxValuesTotal} values");
        var values = new object?[columnCount];
        long dataPos = headerSize;

        for (var i = 0; i < serialTypes.Count; i++)
        {
            var st = serialTypes[i];
            switch (st)
            {
                case 0:
                    values[i] = null;
                    break;
                case 1:
                    RequireBytes(payload.Length, dataPos, 1);
                    values[i] = (long)(sbyte)payload[dataPos];
                    dataPos += 1;
                    break;
                case 2:
                    RequireBytes(payload.Length, dataPos, 2);
                    values[i] = (long)BinaryPrimitives.ReadInt16BigEndian(payload.AsSpan((int)dataPos, 2));
                    dataPos += 2;
                    break;
                case 3:
                    RequireBytes(payload.Length, dataPos, 3);
                    values[i] = ((long)(sbyte)payload[dataPos] << 16)
                        | ((long)payload[dataPos + 1] << 8)
                        | payload[dataPos + 2];
                    dataPos += 3;
                    break;
                case 4:
                    RequireBytes(payload.Length, dataPos, 4);
                    values[i] = (long)BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan((int)dataPos, 4));
                    dataPos += 4;
                    break;
                case 5:
                    RequireBytes(payload.Length, dataPos, 6);
                    values[i] = ((long)(sbyte)payload[dataPos] << 40)
                        | ((long)payload[dataPos + 1] << 32)
                        | ((long)payload[dataPos + 2] << 24)
                        | ((long)payload[dataPos + 3] << 16)
                        | ((long)payload[dataPos + 4] << 8)
                        | payload[dataPos + 5];
                    dataPos += 6;
                    break;
                case 6:
                    RequireBytes(payload.Length, dataPos, 8);
                    values[i] = BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan((int)dataPos, 8));
                    dataPos += 8;
                    break;
                case 7:
                    RequireBytes(payload.Length, dataPos, 8);
                    values[i] = BinaryPrimitives.ReadDoubleBigEndian(payload.AsSpan((int)dataPos, 8));
                    dataPos += 8;
                    break;
                case 8:
                    values[i] = 0L;
                    break;
                case 9:
                    values[i] = 1L;
                    break;
                case 10 or 11:
                    throw Damaged($"reserved serial type {st}");
                default:
                    {
                        var isText = (st & 1) == 1;
                        var byteLen = (st - (isText ? 13 : 12)) / 2;
                        RequireBytes(payload.Length, dataPos, byteLen);
                        if (isText)
                        {
                            values[i] = DecodeText(payload.AsSpan((int)dataPos, (int)byteLen), maxTextBytes);
                        }
                        else
                        {
                            var blob = new byte[byteLen];
                            Buffer.BlockCopy(payload, (int)dataPos, blob, 0, (int)byteLen);
                            values[i] = blob;
                        }
                        dataPos += byteLen;
                        break;
                    }
            }
        }

        // SQLite does not rewrite existing rows on ALTER TABLE ... ADD COLUMN, leaving old records short. Missing
        // trailing columns take their parsed DEFAULT literal (or null when none / non-literal / malformed).
        for (var i = serialTypes.Count; i < columns.Count; i++)
        {
            if (columns[i].IsRowIdAlias)
                continue;
            values[i] = columns[i].DefaultValue;
            // One long default in the schema is written again for every short row, so a small file could fill the disk.
            _defaultsTotal += values[i] switch { string text => text.Length, byte[] blob => blob.Length, _ => 0 };
            if (_defaultsTotal > _limits.MaxDefaultsTotal)
                throw new ConversionRefusedException("error.gpkg_too_large", $"{_limits.MaxDefaultsTotal / (1L << 20)} MB of default values");
        }

        // An INTEGER PRIMARY KEY column is stored as NULL in the record; its value is the B-tree rowid.
        for (var i = 0; i < columns.Count && i < values.Length; i++)
        {
            if (columns[i].IsRowIdAlias && values[i] is null)
                values[i] = rowId;
        }
        return values;
    }

    private string DecodeText(ReadOnlySpan<byte> bytes, int maxTextBytes)
    {
        if (bytes.Length == 0)
            return "";
        var take = Math.Min(bytes.Length, maxTextBytes);
        if (_textEncoding == 1)
        {
            if (take < bytes.Length)
            {
                // Avoid splitting a multi-byte UTF-8 character at the cut boundary.
                while (take > 0 && (bytes[take] & 0xC0) == 0x80)
                    take--;
            }
            return Encoding.UTF8.GetString(bytes[..take]);
        }

        take &= ~1;
        var encoding = _textEncoding == 2 ? Encoding.Unicode : Encoding.BigEndianUnicode;
        var text = encoding.GetString(bytes[..take]);
        if (take < bytes.Length && text.Length > 0 && char.IsHighSurrogate(text[^1]))
            text = text[..^1];
        return text;
    }

    private byte[] ReadPageBytes(uint pageNumber)
    {
        var buffer = new byte[_pageSize];
        ReadPageInto(pageNumber, buffer);
        return buffer;
    }

    private void ReadPageInto(uint pageNumber, byte[] buffer)
    {
        var offset = (long)(pageNumber - 1) * _pageSize;
        if (offset < 0 || offset + _pageSize > _stream.Length)
            throw Damaged($"page {pageNumber} past EOF");
        _stream.Position = offset;
        var read = _stream.ReadAtLeast(buffer, _pageSize, throwOnEndOfStream: false);
        if (read < _pageSize)
            throw Damaged($"truncated page {pageNumber}");
    }

    private static void RequireBytes(int payloadLength, long position, long count)
    {
        if (count < 0 || position + count > payloadLength)
            throw Damaged("record truncated");
    }

    /// <summary>Reads a 1-to-9-byte SQLite big-endian varint from <paramref name="span"/> starting at <paramref name="position"/>.</summary>
    internal static long ReadVarint(ReadOnlySpan<byte> span, ref int position)
    {
        ulong value = 0;
        for (var i = 0; i < 8; i++)
        {
            if (position >= span.Length)
                throw Damaged("truncated varint");
            var b = span[position++];
            value = (value << 7) | (byte)(b & 0x7F);
            if ((b & 0x80) == 0)
                return unchecked((long)value);
        }
        if (position >= span.Length)
            throw Damaged("truncated 9-byte varint");
        value = (value << 8) | span[position++];
        return unchecked((long)value);
    }

    private static ConversionRefusedException Damaged(string detail) => new("error.gpkg_damaged", detail);

    // ---- CREATE TABLE parser ----

    private enum TokenKind { Word, Quoted, StringLiteral, BlobLiteral, Number, Punctuation, Invalid }

    private readonly record struct SqlToken(TokenKind Kind, string Text);

    /// <summary>
    /// Extracts the stored columns in order (including any literal <c>DEFAULT</c> value and <c>INTEGER PRIMARY KEY</c>
    /// rowid alias flag) and detects <c>WITHOUT ROWID</c> from a SQLite <c>CREATE TABLE</c> statement.
    /// </summary>
    internal static (List<SqliteColumn> Columns, bool WithoutRowId) ParseCreateTable(string sql, int maxColumns = DefaultMaxColumns)
    {
        var tokens = TokenizeSql(sql);
        var open = -1;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] is { Kind: TokenKind.Punctuation, Text: "(" })
            {
                open = i;
                break;
            }
        }
        if (open < 0)
            return ([], false);

        var close = -1;
        var depth = 0;
        for (var i = open; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != TokenKind.Punctuation)
                continue;
            if (tokens[i].Text == "(")
                depth++;
            else if (tokens[i].Text == ")")
            {
                depth--;
                if (depth == 0)
                {
                    close = i;
                    break;
                }
            }
        }
        if (close < 0)
            return ([], false);

        var withoutRowId = false;
        for (var i = close + 1; i + 1 < tokens.Count; i++)
        {
            if (IsWord(tokens[i], "WITHOUT") && IsWord(tokens[i + 1], "ROWID"))
            {
                withoutRowId = true;
                break;
            }
        }

        // Split the top-level comma-separated clauses inside CREATE TABLE (...).
        var clauses = new List<List<SqlToken>>();
        var current = new List<SqlToken>();
        depth = 0;
        for (var i = open + 1; i < close; i++)
        {
            var token = tokens[i];
            if (token.Kind == TokenKind.Punctuation)
            {
                if (token.Text == "(")
                    depth++;
                else if (token.Text == ")")
                    depth--;
                else if (token.Text == "," && depth == 0)
                {
                    if (current.Count > 0)
                        clauses.Add(current);
                    current = [];
                    continue;
                }
            }
            current.Add(token);
        }
        if (current.Count > 0)
            clauses.Add(current);

        var columns = new List<(string Name, bool IsIntegerType, bool InlinePrimaryKey, object? DefaultValue)>();
        string? tableSinglePrimaryKey = null;

        foreach (var clause in clauses)
        {
            if (IsTableConstraint(clause))
            {
                if (TryExtractSingleTablePrimaryKey(clause) is { } pkName)
                    tableSinglePrimaryKey = pkName;
                continue;
            }
            if (IsVirtualColumn(clause))
                continue;

            var name = clause[0].Text;
            var isInteger = IsExactIntegerType(clause);
            var inlinePk = HasInlinePrimaryKey(clause);
            var defaultValue = TryExtractDefaultValue(clause);
            columns.Add((name, isInteger, inlinePk, defaultValue));
            if (columns.Count > maxColumns)
                throw new ConversionRefusedException("error.gpkg_too_large", $"{maxColumns} columns");
        }

        var result = new List<SqliteColumn>(columns.Count);
        foreach (var (name, isInteger, inlinePk, defaultValue) in columns)
        {
            var isAlias = !withoutRowId && isInteger
                && (inlinePk || (tableSinglePrimaryKey is not null && name.Equals(tableSinglePrimaryKey, StringComparison.OrdinalIgnoreCase)));
            result.Add(new SqliteColumn(name, isAlias, defaultValue));
        }
        return (result, withoutRowId);
    }

    private static bool IsTableConstraint(List<SqlToken> clause)
    {
        var first = clause[0];
        if (first.Kind != TokenKind.Word)
            return false;
        return first.Text.ToUpperInvariant() is "CONSTRAINT" or "PRIMARY" or "UNIQUE" or "CHECK" or "FOREIGN";
    }

    /// <summary>
    /// True for a generated column that isn't <c>STORED</c>: its value is computed when read and isn't in the record, so
    /// counting it would shift the columns after it.
    /// </summary>
    private static bool IsVirtualColumn(List<SqlToken> clause)
    {
        var depth = 0;
        var generated = false;
        for (var i = 1; i < clause.Count; i++)
        {
            if (clause[i] is { Kind: TokenKind.Punctuation, Text: "(" })
                depth++;
            else if (clause[i] is { Kind: TokenKind.Punctuation, Text: ")" })
                depth--;
            else if (depth == 0 && IsWord(clause[i], "AS") && i + 1 < clause.Count && clause[i + 1] is { Kind: TokenKind.Punctuation, Text: "(" })
                generated = true;
            else if (depth == 0 && generated && IsWord(clause[i], "STORED"))
                return false;
        }
        return generated;
    }

    private static string? TryExtractSingleTablePrimaryKey(List<SqlToken> clause)
    {
        var i = 0;
        if (IsWord(clause[i], "CONSTRAINT"))
            i += 2;
        if (i + 2 >= clause.Count || !IsWord(clause[i], "PRIMARY") || !IsWord(clause[i + 1], "KEY"))
            return null;
        i += 2;
        if (i >= clause.Count || clause[i] is not { Kind: TokenKind.Punctuation, Text: "(" })
            return null;
        i++;
        if (i >= clause.Count)
            return null;
        var columnName = clause[i].Text;
        i++;
        // Optional ASC / COLLATE name; composite keys (comma) or DESC are not rowid aliases.
        while (i < clause.Count && clause[i] is not { Kind: TokenKind.Punctuation, Text: ")" })
        {
            if (clause[i] is { Kind: TokenKind.Punctuation, Text: "," } || IsWord(clause[i], "DESC"))
                return null;
            i++;
        }
        return columnName;
    }

    private static bool IsExactIntegerType(List<SqlToken> clause)
    {
        // SQLite rowid alias requires the declared type to be exactly INTEGER (no length args, not INT/BIGINT).
        if (clause.Count < 2 || !IsWord(clause[1], "INTEGER"))
            return false;
        if (clause.Count >= 3 && clause[2].Kind == TokenKind.Punctuation && clause[2].Text == "(")
            return false;
        // Another type word immediately following INTEGER (e.g. "INTEGER UNSIGNED") disqualifies exact INTEGER.
        if (clause.Count >= 3 && clause[2].Kind == TokenKind.Word && !IsColumnConstraintStart(clause[2].Text))
            return false;
        return true;
    }

    private static bool HasInlinePrimaryKey(List<SqlToken> clause)
    {
        var depth = 0;
        for (var i = 1; i + 1 < clause.Count; i++)
        {
            if (clause[i].Kind == TokenKind.Punctuation)
            {
                if (clause[i].Text == "(")
                    depth++;
                else if (clause[i].Text == ")")
                    depth--;
                continue;
            }
            if (depth == 0 && IsWord(clause[i], "PRIMARY") && IsWord(clause[i + 1], "KEY"))
            {
                // PRIMARY KEY DESC is not a rowid alias in SQLite.
                return !(i + 2 < clause.Count && IsWord(clause[i + 2], "DESC"));
            }
        }
        return false;
    }

    /// <summary>
    /// Extracts the column's <c>DEFAULT</c> literal when it is a constant: integer, signed real, single-quoted string,
    /// <c>NULL</c>, <c>TRUE</c>/<c>FALSE</c> (1/0 in SQLite), or <c>X'...'</c> blob. Non-literal defaults such as
    /// parenthesised expressions (<c>DEFAULT (...)</c>) and <c>CURRENT_TIME</c>/<c>CURRENT_DATE</c>/
    /// <c>CURRENT_TIMESTAMP</c> are not evaluated and return null; malformed defaults likewise return null rather than
    /// refusing the file.
    /// </summary>
    private static object? TryExtractDefaultValue(List<SqlToken> clause)
    {
        object? defaultValue = null;
        var depth = 0;
        for (var i = 1; i < clause.Count; i++)
        {
            if (clause[i].Kind == TokenKind.Punctuation)
            {
                if (clause[i].Text == "(")
                    depth++;
                else if (clause[i].Text == ")" && depth > 0)
                    depth--;
                continue;
            }
            if (depth != 0 || !IsWord(clause[i], "DEFAULT"))
                continue;
            // Ignore FOREIGN KEY / REFERENCES "... ON DELETE SET DEFAULT" and "... ON UPDATE SET DEFAULT".
            if (i >= 3 && IsWord(clause[i - 1], "SET") && (IsWord(clause[i - 2], "DELETE") || IsWord(clause[i - 2], "UPDATE")))
                continue;
            // Ignore a constraint named DEFAULT rather than a DEFAULT clause.
            if (i >= 2 && IsWord(clause[i - 1], "CONSTRAINT"))
                continue;

            // Later DEFAULT clauses override earlier ones in SQLite; reset so an unknown later default does not keep an earlier literal.
            defaultValue = null;
            var next = i + 1;
            if (next >= clause.Count)
                continue;

            var token = clause[next];
            object? parsed;
            int afterValue;
            if (token.Kind == TokenKind.StringLiteral)
            {
                parsed = token.Text;
                afterValue = next + 1;
            }
            else if (token.Kind == TokenKind.BlobLiteral)
            {
                if (!TryParseBlobLiteral(token.Text, out var blob))
                    continue;
                parsed = blob;
                afterValue = next + 1;
            }
            else if (token.Kind == TokenKind.Number)
            {
                if (!TryParseNumberLiteral(token.Text, '\0', out parsed))
                    continue;
                afterValue = next + 1;
            }
            else if (token is { Kind: TokenKind.Punctuation, Text: "+" or "-" })
            {
                if (next + 1 >= clause.Count || clause[next + 1].Kind != TokenKind.Number)
                    continue;
                if (!TryParseNumberLiteral(clause[next + 1].Text, token.Text[0], out parsed))
                    continue;
                afterValue = next + 2;
            }
            else if (IsWord(token, "NULL"))
            {
                parsed = null;
                afterValue = next + 1;
            }
            else if (IsWord(token, "TRUE"))
            {
                parsed = 1L;
                afterValue = next + 1;
            }
            else if (IsWord(token, "FALSE"))
            {
                parsed = 0L;
                afterValue = next + 1;
            }
            else
            {
                // Parenthesised expressions DEFAULT (...), CURRENT_TIME / CURRENT_DATE / CURRENT_TIMESTAMP,
                // or malformed tokens are not evaluated and count as unknown (null).
                continue;
            }

            // Only accept a literal when nothing unexpected follows it before the end of the column or the next constraint.
            if (afterValue < clause.Count
                && !(clause[afterValue].Kind == TokenKind.Word && IsColumnConstraintStart(clause[afterValue].Text)))
                continue;

            defaultValue = parsed;
            i = afterValue - 1;
        }
        return defaultValue;
    }

    private static bool TryParseNumberLiteral(string text, char sign, out object? value)
    {
        value = null;
        if (text.Length >= 2 && text[0] == '0' && text[1] is 'x' or 'X')
        {
            var hex = text.AsSpan(2);
            if (hex.Length == 0)
                return false;
            foreach (var c in hex)
            {
                if (!char.IsAsciiHexDigit(c))
                    return false;
            }
            hex = hex.TrimStart('0');
            if (hex.Length == 0)
            {
                value = 0L;
                return true;
            }
            if (hex.Length > 16 || !ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var bits))
                return false;
            if (sign == '-')
            {
                if (bits <= (ulong)long.MaxValue)
                {
                    value = -(long)bits;
                    return true;
                }
                if (bits == 0x8000_0000_0000_0000UL)
                {
                    value = long.MinValue;
                    return true;
                }
                return false;
            }
            value = unchecked((long)bits);
            return true;
        }

        var isFloat = text.IndexOfAny(['.', 'e', 'E']) >= 0;
        var signed = sign == '-' ? "-" + text : text;
        if (!isFloat)
        {
            foreach (var c in text)
            {
                if (!char.IsAsciiDigit(c))
                    return false;
            }
            if (long.TryParse(signed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole))
            {
                value = whole;
                return true;
            }
        }

        const NumberStyles FloatStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        if (double.TryParse(signed, FloatStyles, CultureInfo.InvariantCulture, out var real) && double.IsFinite(real))
        {
            value = real;
            return true;
        }
        return false;
    }

    private static bool TryParseBlobLiteral(string hex, out byte[]? value)
    {
        value = null;
        if ((hex.Length & 1) != 0)
            return false;
        foreach (var c in hex)
        {
            if (!char.IsAsciiHexDigit(c))
                return false;
        }
        value = hex.Length == 0 ? [] : Convert.FromHexString(hex);
        return true;
    }

    private static bool IsColumnConstraintStart(string word) =>
        word.ToUpperInvariant() is "CONSTRAINT" or "PRIMARY" or "NOT" or "NULL" or "UNIQUE"
            or "CHECK" or "DEFAULT" or "COLLATE" or "REFERENCES" or "GENERATED" or "AS";

    private static bool IsWord(SqlToken token, string keyword) =>
        token.Kind == TokenKind.Word && token.Text.Equals(keyword, StringComparison.OrdinalIgnoreCase);

    private static List<SqlToken> TokenizeSql(string sql)
    {
        var tokens = new List<SqlToken>();
        var i = 0;
        while (i < sql.Length)
        {
            var ch = sql[i];
            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }
            if (ch == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                i += 2;
                while (i < sql.Length && sql[i] != '\n')
                    i++;
                continue;
            }
            if (ch == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < sql.Length && !(sql[i] == '*' && sql[i + 1] == '/'))
                    i++;
                i = Math.Min(i + 2, sql.Length);
                continue;
            }
            if ((ch is 'x' or 'X') && i + 1 < sql.Length && sql[i + 1] == '\'')
            {
                i += 2;
                var start = i;
                while (i < sql.Length && sql[i] != '\'')
                    i++;
                if (i < sql.Length)
                {
                    tokens.Add(new SqlToken(TokenKind.BlobLiteral, sql[start..i]));
                    i++;
                }
                else
                {
                    tokens.Add(new SqlToken(TokenKind.Invalid, sql[start..i]));
                }
                continue;
            }
            if (ch is '"' or '`' or '\'')
            {
                var quote = ch;
                i++;
                var sb = new StringBuilder();
                var closed = false;
                while (i < sql.Length)
                {
                    if (sql[i] == quote)
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == quote)
                        {
                            sb.Append(quote);
                            i += 2;
                            continue;
                        }
                        closed = true;
                        i++;
                        break;
                    }
                    sb.Append(sql[i++]);
                }
                var kind = quote != '\'' ? TokenKind.Quoted : closed ? TokenKind.StringLiteral : TokenKind.Invalid;
                tokens.Add(new SqlToken(kind, sb.ToString()));
                continue;
            }
            if (ch == '[')
            {
                i++;
                var start = i;
                while (i < sql.Length && sql[i] != ']')
                    i++;
                tokens.Add(new SqlToken(TokenKind.Quoted, sql[start..i]));
                if (i < sql.Length)
                    i++;
                continue;
            }
            if (char.IsAsciiDigit(ch) || (ch == '.' && i + 1 < sql.Length && char.IsAsciiDigit(sql[i + 1])))
            {
                var start = i;
                if (ch == '0' && i + 1 < sql.Length && sql[i + 1] is 'x' or 'X')
                {
                    i += 2;
                    while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '$' or '.'))
                        i++;
                }
                else
                {
                    while (i < sql.Length && char.IsAsciiDigit(sql[i]))
                        i++;
                    if (i < sql.Length && sql[i] == '.')
                    {
                        i++;
                        while (i < sql.Length && char.IsAsciiDigit(sql[i]))
                            i++;
                    }
                    if (i < sql.Length && sql[i] is 'e' or 'E')
                    {
                        i++;
                        if (i < sql.Length && sql[i] is '+' or '-')
                            i++;
                        while (i < sql.Length && char.IsAsciiDigit(sql[i]))
                            i++;
                    }
                    while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '$' or '.'))
                        i++;
                }
                tokens.Add(new SqlToken(TokenKind.Number, sql[start..i]));
                continue;
            }
            if (ch is '(' or ')' or ',')
            {
                tokens.Add(new SqlToken(TokenKind.Punctuation, ch.ToString()));
                i++;
                continue;
            }
            if (char.IsLetterOrDigit(ch) || ch is '_' or '$')
            {
                var start = i;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '$'))
                    i++;
                tokens.Add(new SqlToken(TokenKind.Word, sql[start..i]));
                continue;
            }
            tokens.Add(new SqlToken(TokenKind.Punctuation, ch.ToString()));
            i++;
        }
        return tokens;
    }
}
