// Reads the Windows Installer (.msi) relational tables needed for extraction (Directory, Component, File, Media)
// directly from the package's OLE compound file streams, without invoking Windows Installer.

using System.Buffers.Binary;
using System.Text;
using Filee.Core.Conversion;

namespace Filee.Engines.Archives;

internal sealed record MsiDirectoryRow(string Directory, string? Parent, string DefaultDir);
internal sealed record MsiComponentRow(string Component, string Directory);
internal sealed record MsiFileRow(string FileKey, string Component, string FileName, int? FileSize, int Sequence);
internal sealed record MsiMediaRow(int DiskId, int LastSequence, string? Cabinet);

/// <summary>The subset of an MSI database needed to resolve file names, folders and CAB media.</summary>
internal sealed class MsiDatabase
{
    private const string StreamAlphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz._";

    // Persistent column type bits in _Columns.Type.
    private const int TypeShort = 0x0400;
    private const int TypeString = 0x0800;
    private const int TypeTemporary = 0x4000;

    public IReadOnlyList<MsiDirectoryRow> Directories { get; }
    public IReadOnlyList<MsiComponentRow> Components { get; }
    public IReadOnlyList<MsiFileRow> Files { get; }
    public IReadOnlyList<MsiMediaRow> Media { get; }

    private MsiDatabase(
        IReadOnlyList<MsiDirectoryRow> directories,
        IReadOnlyList<MsiComponentRow> components,
        IReadOnlyList<MsiFileRow> files,
        IReadOnlyList<MsiMediaRow> media)
    {
        Directories = directories;
        Components = components;
        Files = files;
        Media = media;
    }

    /// <summary>
    /// Decodes an MSI compound-file stream name: 0x4840 prefixes a database table stream, 0x3800–0x47FF packs two
    /// 6-bit symbols, 0x4800–0x483F packs one symbol, and all other characters are literal.
    /// </summary>
    internal static string DecodeStreamName(string raw, out bool isTable)
    {
        isTable = raw.Length > 0 && raw[0] == '\u4840';
        var start = isTable ? 1 : 0;
        var sb = new StringBuilder(raw.Length * 2);
        for (var i = start; i < raw.Length; i++)
        {
            var c = raw[i];
            if (c is >= '\u3800' and <= '\u47FF')
            {
                var value = c - 0x3800;
                sb.Append(StreamAlphabet[value & 0x3F]);
                sb.Append(StreamAlphabet[value >> 6]);
            }
            else if (c is >= '\u4800' and <= '\u483F')
            {
                sb.Append(StreamAlphabet[c - 0x4800]);
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>Reads the tables needed for file extraction from an open <see cref="CompoundFile"/>.</summary>
    public static MsiDatabase Read(CompoundFile file, string fileName, CancellationToken cancellationToken)
    {
        var tables = new Dictionary<string, CompoundStreamEntry>(StringComparer.Ordinal);
        foreach (var entry in file.Streams)
        {
            var decoded = DecodeStreamName(entry.Name, out var isTable);
            if (isTable)
                tables.TryAdd(decoded, entry);
        }

        if (!tables.TryGetValue("_StringPool", out var poolEntry)
            || !tables.TryGetValue("_StringData", out var dataEntry)
            || !tables.TryGetValue("_Columns", out var columnsEntry))
        {
            return new MsiDatabase([], [], [], []);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var poolBytes = file.ReadBytes(poolEntry, maxBytes: (2L * ArchiveSafety.MaxEntries + 1) * 4, cancellationToken: cancellationToken);
        var dataBytes = file.ReadBytes(dataEntry, cancellationToken: cancellationToken);
        var (strings, stringRefSize) = ReadStringPool(poolBytes, dataBytes, fileName);

        cancellationToken.ThrowIfCancellationRequested();
        var columnsBytes = file.ReadBytes(columnsEntry, cancellationToken: cancellationToken);
        var schema = ReadColumns(columnsBytes, strings, stringRefSize, fileName);

        var directories = ReadDirectoryTable(file, tables, schema, strings, stringRefSize, fileName, cancellationToken);
        var components = ReadComponentTable(file, tables, schema, strings, stringRefSize, fileName, cancellationToken);
        var files = ReadFileTable(file, tables, schema, strings, stringRefSize, fileName, cancellationToken);
        var media = ReadMediaTable(file, tables, schema, strings, stringRefSize, fileName, cancellationToken);

        return new MsiDatabase(directories, components, files, media);
    }

    private static (Dictionary<int, string> Strings, int StringRefSize) ReadStringPool(byte[] pool, byte[] data, string fileName)
    {
        if (pool.Length < 4 || pool.Length % 4 != 0)
            throw CompoundFile.Damaged(fileName, "invalid _StringPool stream");

        var header = BinaryPrimitives.ReadUInt32LittleEndian(pool);
        var codePage = (int)(header & 0xFFFFu);
        var stringRefSize = (header & 0x8000_0000u) != 0 ? 3 : 2;
        // The highest ID a string reference can hold. A string of 64 KB or more takes two slots but one ID, so the
        // pool may have up to twice as many slots; the IDs themselves are checked in the loop.
        var maxStringId = Math.Min(stringRefSize == 3 ? 0xFF_FFFF : 0xFFFF, ArchiveSafety.MaxEntries);
        var slotCount = pool.Length / 4;
        if (slotCount - 1 > 2L * maxStringId)
            throw CompoundFile.Damaged(fileName, "too many strings in _StringPool");

        var encoding = ResolveEncoding(codePage);
        var strings = new Dictionary<int, string>();
        long dataOffset = 0;

        var stringId = 1;
        for (var slot = 1; slot < slotCount; slot++, stringId++)
        {
            var len = BinaryPrimitives.ReadUInt16LittleEndian(pool.AsSpan(slot * 4));
            var refs = BinaryPrimitives.ReadUInt16LittleEndian(pool.AsSpan(slot * 4 + 2));
            if (len == 0 && refs == 0)
                continue;
            if (stringId > maxStringId)
                throw CompoundFile.Damaged(fileName, "too many strings in _StringPool");

            uint byteLength = len;
            if (len == 0)
            {
                // A zero length with a non-zero refcount means the next 4-byte entry holds the 32-bit length.
                if (slot + 1 >= slotCount)
                    throw CompoundFile.Damaged(fileName, "truncated extended length in _StringPool");
                slot++;
                byteLength = BinaryPrimitives.ReadUInt32LittleEndian(pool.AsSpan(slot * 4));
            }

            if (dataOffset + byteLength > data.Length)
                throw CompoundFile.Damaged(fileName, "_StringData is shorter than _StringPool declares");

            strings[stringId] = encoding.GetString(data, (int)dataOffset, (int)byteLength);
            dataOffset += byteLength;
        }

        return (strings, stringRefSize);
    }

    private static Encoding ResolveEncoding(int codePage)
    {
        if (codePage is 0 or 65001)
            return Encoding.UTF8;
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(codePage);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return Encoding.Latin1;
        }
    }

    private sealed record ColumnDef(string Name, int Number, int Type);

    private static Dictionary<string, List<ColumnDef>> ReadColumns(byte[] bytes, Dictionary<int, string> strings, int stringRefSize, string fileName)
    {
        // _Columns has fixed bootstrap layout: Table (str), Number (i2), Name (str), Type (i2), column-major.
        var rowWidth = 2 * stringRefSize + 4;
        if (bytes.Length % rowWidth != 0)
            throw CompoundFile.Damaged(fileName, "invalid _Columns stream length");

        var rowCount = bytes.Length / rowWidth;
        if (rowCount > ArchiveSafety.MaxEntries)
            throw CompoundFile.Damaged(fileName, "too many columns in MSI database");

        var colTable = 0;
        var colNumber = rowCount * stringRefSize;
        var colName = colNumber + rowCount * 2;
        var colType = colName + rowCount * stringRefSize;

        var result = new Dictionary<string, List<ColumnDef>>(StringComparer.Ordinal);
        for (var row = 0; row < rowCount; row++)
        {
            var tableName = ReadStringCell(bytes, colTable, row, stringRefSize, strings);
            var number = ReadInt16Cell(bytes, colNumber, row);
            var name = ReadStringCell(bytes, colName, row, stringRefSize, strings);
            var type = ReadInt16Cell(bytes, colType, row);
            if (tableName is null || name is null || number is null || type is null)
                continue;
            if ((type.Value & TypeTemporary) != 0)
                continue;
            if (!result.TryGetValue(tableName, out var list))
                result[tableName] = list = [];
            list.Add(new ColumnDef(name, number.Value, type.Value));
        }

        foreach (var list in result.Values)
            list.Sort((a, b) => a.Number.CompareTo(b.Number));
        return result;
    }

    private readonly struct TableReader
    {
        private readonly byte[] _bytes;
        private readonly Dictionary<int, string> _strings;
        private readonly int _stringRefSize;
        private readonly Dictionary<string, (int Offset, int Width, bool IsString)> _columns;

        public int RowCount { get; }

        private TableReader(byte[] bytes, Dictionary<int, string> strings, int stringRefSize, int rowCount,
            Dictionary<string, (int Offset, int Width, bool IsString)> columns)
        {
            _bytes = bytes;
            _strings = strings;
            _stringRefSize = stringRefSize;
            RowCount = rowCount;
            _columns = columns;
        }

        public static TableReader? Open(
            CompoundFile file,
            Dictionary<string, CompoundStreamEntry> tables,
            Dictionary<string, List<ColumnDef>> schema,
            Dictionary<int, string> strings,
            int stringRefSize,
            string tableName,
            string fileName,
            CancellationToken cancellationToken)
        {
            if (!schema.TryGetValue(tableName, out var cols) || !tables.TryGetValue(tableName, out var entry))
                return null;

            cancellationToken.ThrowIfCancellationRequested();
            var bytes = file.ReadBytes(entry, cancellationToken: cancellationToken);
            if (bytes.Length == 0)
                return null;

            var widths = new int[cols.Count];
            var isStrings = new bool[cols.Count];
            var rowWidth = 0;
            for (var i = 0; i < cols.Count; i++)
            {
                var type = cols[i].Type;
                var isString = (type & TypeString) != 0 && (type & TypeShort) != 0;
                var isBinary = (type & TypeString) != 0 && (type & TypeShort) == 0;
                isStrings[i] = isString;
                widths[i] = isString ? stringRefSize : isBinary ? 0 : (type & 0xFF) == 4 ? 4 : 2;
                rowWidth += widths[i];
            }

            if (rowWidth == 0 || bytes.Length % rowWidth != 0)
                throw CompoundFile.Damaged(fileName, $"invalid {tableName} table size");

            var rowCount = bytes.Length / rowWidth;
            if (rowCount > ArchiveSafety.MaxEntries)
                throw new ConversionRefusedException("error.conversion_failed",
                    $"{fileName} has more than {ArchiveSafety.MaxEntries:N0} entries; Filee does not unpack it.");

            var map = new Dictionary<string, (int Offset, int Width, bool IsString)>(StringComparer.Ordinal);
            var offset = 0;
            for (var i = 0; i < cols.Count; i++)
            {
                map[cols[i].Name] = (offset, widths[i], isStrings[i]);
                offset += rowCount * widths[i];
            }

            return new TableReader(bytes, strings, stringRefSize, rowCount, map);
        }

        public string? GetString(string column, int row)
        {
            if (!_columns.TryGetValue(column, out var col) || !col.IsString)
                return null;
            return ReadStringCell(_bytes, col.Offset, row, _stringRefSize, _strings);
        }

        public int? GetInt(string column, int row)
        {
            if (!_columns.TryGetValue(column, out var col) || col.IsString || col.Width == 0)
                return null;
            return col.Width == 4
                ? ReadInt32Cell(_bytes, col.Offset, row)
                : ReadInt16Cell(_bytes, col.Offset, row);
        }
    }

    private static List<MsiDirectoryRow> ReadDirectoryTable(
        CompoundFile file, Dictionary<string, CompoundStreamEntry> tables, Dictionary<string, List<ColumnDef>> schema,
        Dictionary<int, string> strings, int stringRefSize, string fileName, CancellationToken ct)
    {
        if (TableReader.Open(file, tables, schema, strings, stringRefSize, "Directory", fileName, ct) is not { } table)
            return [];
        var rows = new List<MsiDirectoryRow>(table.RowCount);
        for (var r = 0; r < table.RowCount; r++)
        {
            var id = table.GetString("Directory", r);
            if (string.IsNullOrEmpty(id))
                continue;
            rows.Add(new MsiDirectoryRow(id, table.GetString("Directory_Parent", r), table.GetString("DefaultDir", r) ?? ""));
        }
        return rows;
    }

    private static List<MsiComponentRow> ReadComponentTable(
        CompoundFile file, Dictionary<string, CompoundStreamEntry> tables, Dictionary<string, List<ColumnDef>> schema,
        Dictionary<int, string> strings, int stringRefSize, string fileName, CancellationToken ct)
    {
        if (TableReader.Open(file, tables, schema, strings, stringRefSize, "Component", fileName, ct) is not { } table)
            return [];
        var rows = new List<MsiComponentRow>(table.RowCount);
        for (var r = 0; r < table.RowCount; r++)
        {
            var id = table.GetString("Component", r);
            var dir = table.GetString("Directory_", r);
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(dir))
                continue;
            rows.Add(new MsiComponentRow(id, dir));
        }
        return rows;
    }

    private static List<MsiFileRow> ReadFileTable(
        CompoundFile file, Dictionary<string, CompoundStreamEntry> tables, Dictionary<string, List<ColumnDef>> schema,
        Dictionary<int, string> strings, int stringRefSize, string fileName, CancellationToken ct)
    {
        if (TableReader.Open(file, tables, schema, strings, stringRefSize, "File", fileName, ct) is not { } table)
            return [];
        var rows = new List<MsiFileRow>(table.RowCount);
        for (var r = 0; r < table.RowCount; r++)
        {
            var key = table.GetString("File", r);
            var component = table.GetString("Component_", r);
            var name = table.GetString("FileName", r);
            var sequence = table.GetInt("Sequence", r);
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(name) || sequence is null)
                continue;
            rows.Add(new MsiFileRow(key, component ?? "", name, table.GetInt("FileSize", r), sequence.Value));
        }
        return rows;
    }

    private static List<MsiMediaRow> ReadMediaTable(
        CompoundFile file, Dictionary<string, CompoundStreamEntry> tables, Dictionary<string, List<ColumnDef>> schema,
        Dictionary<int, string> strings, int stringRefSize, string fileName, CancellationToken ct)
    {
        if (TableReader.Open(file, tables, schema, strings, stringRefSize, "Media", fileName, ct) is not { } table)
            return [];
        var rows = new List<MsiMediaRow>(table.RowCount);
        for (var r = 0; r < table.RowCount; r++)
        {
            var diskId = table.GetInt("DiskId", r);
            var lastSeq = table.GetInt("LastSequence", r);
            if (diskId is null || lastSeq is null)
                continue;
            rows.Add(new MsiMediaRow(diskId.Value, lastSeq.Value, table.GetString("Cabinet", r)));
        }
        return rows;
    }

    private static string? ReadStringCell(byte[] bytes, int colOffset, int row, int refSize, Dictionary<int, string> strings)
    {
        var at = colOffset + row * refSize;
        var id = refSize == 3
            ? bytes[at] | (bytes[at + 1] << 8) | (bytes[at + 2] << 16)
            : BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at));
        return id == 0 ? null : strings.GetValueOrDefault(id);
    }

    private static int? ReadInt16Cell(byte[] bytes, int colOffset, int row)
    {
        var raw = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(colOffset + row * 2));
        return raw == 0 ? null : raw - 0x8000;
    }

    private static int? ReadInt32Cell(byte[] bytes, int colOffset, int row)
    {
        var raw = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(colOffset + row * 4));
        return raw == 0 ? null : unchecked((int)(raw ^ 0x8000_0000u));
    }
}
