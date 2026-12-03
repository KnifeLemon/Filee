// jamovi data files (.omv) → Workbook, read directly from the ZIP package (meta or META-INF/MANIFEST.MF,
// metadata.json, optional xdata.json, column-major data.bin and optional strings.bin). Only the data table is read;
// analyses, results and active Filter columns are ignored.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Office.Sheets;

internal static class OmvReader
{
    /// <summary>Excel's sheet row limit (1,048,576) minus the header row.</summary>
    internal const int MaxDataRows = 1_048_575;

    /// <summary>Excel's sheet column limit.</summary>
    internal const int MaxColumns = 16_384;

    /// <summary>Most cells a workbook may hold, matching <see cref="OdsReader"/>.</summary>
    internal const long MaxCells = 10_000_000;

    /// <summary>Total cell text characters across the workbook, matching <see cref="OdsReader"/>.</summary>
    internal const long MaxTextCharacters = BoundedXml.MaxPartBytes;

    /// <summary>Highest jamovi archive major version supported; jamovi itself refuses newer archives.</summary>
    internal const int MaxArchiveMajorVersion = 12;

    private const int MaxManifestBytes = 1024 * 1024;
    private const int MaxJsonBytes = 64 * 1024 * 1024;
    private const int MaxStringsBytes = 256 * 1024 * 1024;

    /// <summary>Reads the data table of a jamovi <c>.omv</c> file into a single-sheet workbook.</summary>
    public static Workbook Read(string path) => Read(path, CancellationToken.None);

    /// <summary>Reads the data table of a jamovi <c>.omv</c> file into a single-sheet workbook.</summary>
    public static Workbook Read(string path, CancellationToken cancellationToken) =>
        Read(path, cancellationToken, MaxCells, MaxTextCharacters);

    /// <summary>Reads the data table with explicit cell and text budgets (for tests).</summary>
    internal static Workbook Read(string path, CancellationToken cancellationToken, long maxCells, long maxTextCharacters)
    {
        using var zip = OpenArchive(path);

        var archiveVersion = ReadArchiveVersion(zip)
            ?? throw Refused("The archive does not contain a jamovi manifest (meta or META-INF/MANIFEST.MF with jamovi-Archive-Version).");
        if (TryParseMajorVersion(archiveVersion, out var majorVersion) && majorVersion > MaxArchiveMajorVersion)
            throw new ConversionRefusedException("error.omv_newer_version", archiveVersion);

        var metadataEntry = zip.GetEntry("metadata.json")
            ?? throw Refused("Missing metadata.json in jamovi archive.");
        var metadata = ReadMetadata(metadataEntry);

        var keptColumns = metadata.Fields.Count(f => !f.IsActiveFilter);
        if ((long)metadata.RowCount * keptColumns > maxCells)
            throw TooLarge($"over {maxCells:N0} cells");

        var dataEntry = zip.GetEntry("data.bin")
            ?? throw Refused("Missing data.bin in jamovi archive.");

        var labelsByColumn = zip.GetEntry("xdata.json") is { } xdataEntry
            ? ReadLabels(xdataEntry)
            : new Dictionary<string, Dictionary<int, string>>(StringComparer.Ordinal);

        var needsStrings = metadata.RowCount > 0 && metadata.Fields.Any(f => !f.IsActiveFilter && f.Kind == FieldKind.TextId);
        byte[]? stringsBytes = null;
        if (needsStrings && zip.GetEntry("strings.bin") is { } stringsEntry)
            stringsBytes = ReadBoundedBytes(stringsEntry, MaxStringsBytes, "strings.bin");

        var sheetName = Path.GetFileNameWithoutExtension(path);
        var sheet = new Worksheet(string.IsNullOrWhiteSpace(sheetName) ? "Data" : sheetName);
        var widths = new Dictionary<int, double>();
        var textLeft = maxTextCharacters;

        var outputColumn = 0;
        var outputColumns = new int[metadata.Fields.Count];
        for (var i = 0; i < metadata.Fields.Count; i++)
        {
            var field = metadata.Fields[i];
            if (field.IsActiveFilter)
            {
                outputColumns[i] = -1;
                continue;
            }

            outputColumns[i] = outputColumn;
            if (field.Name.Length > 0)
            {
                SpendText(ref textLeft, field.Name.Length, maxTextCharacters);
                sheet.Set(0, outputColumn, new SheetCell(field.Name, CellStyle.Default));
                TrackWidth(widths, outputColumn, field.Name);
            }
            outputColumn++;
        }

        if (metadata.RowCount > 0)
            ReadData(dataEntry, metadata, outputColumns, labelsByColumn, stringsBytes, sheet, widths, ref textLeft, maxTextCharacters, cancellationToken);

        foreach (var (column, width) in widths)
            sheet.ColumnWidths[column] = Math.Clamp(width + 1, 4, 50);

        var book = new Workbook();
        book.Sheets.Add(sheet);
        return book;
    }

    private static ZipArchive OpenArchive(string path)
    {
        try
        {
            return ZipFile.OpenRead(path);
        }
        catch (InvalidDataException)
        {
            throw Refused("The file is not a valid ZIP / jamovi (.omv) archive.");
        }
    }

    private static string? ReadArchiveVersion(ZipArchive zip) =>
        ReadArchiveVersion(zip.GetEntry("meta")) ?? ReadArchiveVersion(zip.GetEntry("META-INF/MANIFEST.MF"));

    private static string? ReadArchiveVersion(ZipArchiveEntry? entry)
    {
        if (entry is null)
            return null;

        var bytes = ReadBoundedBytes(entry, MaxManifestBytes, entry.FullName);
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            const string Prefix = "jamovi-Archive-Version:";
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            {
                var value = trimmed[Prefix.Length..].Trim();
                if (value.Length > 0)
                    return value;
            }
        }
        return null;
    }

    private static bool TryParseMajorVersion(string version, out int major)
    {
        var dot = version.IndexOf('.');
        var majorPart = dot >= 0 ? version.AsSpan(0, dot) : version.AsSpan();
        if (int.TryParse(majorPart, NumberStyles.None, CultureInfo.InvariantCulture, out major))
            return true;
        if (majorPart.Length > 0 && majorPart.IndexOfAnyExceptInRange('0', '9') < 0)
        {
            major = int.MaxValue;
            return true;
        }
        return false;
    }

    private static Metadata ReadMetadata(ZipArchiveEntry entry)
    {
        var bytes = ReadBoundedBytes(entry, MaxJsonBytes, "metadata.json");
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(bytes);
        }
        catch (JsonException)
        {
            throw Refused("Malformed metadata.json in jamovi archive.");
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("dataSet", out var dataSet)
                || dataSet.ValueKind != JsonValueKind.Object)
                throw Refused("metadata.json does not contain a dataSet object.");

            if (!dataSet.TryGetProperty("rowCount", out var rowCountEl)
                || rowCountEl.ValueKind != JsonValueKind.Number
                || !rowCountEl.TryGetInt64(out var rowCount))
                throw Refused("metadata.json has a missing or invalid rowCount.");

            if (rowCount < 0)
                throw Refused("metadata.json has a negative rowCount.");
            if (rowCount > MaxDataRows)
                throw TooLarge($"over {MaxDataRows:N0} rows");

            if (!dataSet.TryGetProperty("fields", out var fieldsEl) || fieldsEl.ValueKind != JsonValueKind.Array)
                throw Refused("metadata.json is missing its fields array.");

            var fieldCount = fieldsEl.GetArrayLength();
            if (fieldCount > MaxColumns)
                throw TooLarge($"over {MaxColumns:N0} columns");

            var fields = new List<Field>(fieldCount);
            foreach (var fieldEl in fieldsEl.EnumerateArray())
            {
                if (fieldEl.ValueKind != JsonValueKind.Object)
                    throw Refused("metadata.json contains a non-object field entry.");

                var name = OptionalString(fieldEl, "name") ?? "";
                var columnType = OptionalString(fieldEl, "columnType");
                if (string.IsNullOrEmpty(columnType))
                    columnType = "Data";

                var measureType = OptionalString(fieldEl, "measureType");
                if (string.IsNullOrEmpty(measureType))
                    measureType = "Nominal";

                var dataType = OptionalString(fieldEl, "dataType");
                if (string.IsNullOrEmpty(dataType))
                {
                    // Older jamovi files omit dataType and encode text/continuous via measureType.
                    if (string.Equals(measureType, "NominalText", StringComparison.OrdinalIgnoreCase))
                    {
                        dataType = "Text";
                        measureType = "Nominal";
                    }
                    else if (string.Equals(measureType, "Continuous", StringComparison.OrdinalIgnoreCase))
                    {
                        dataType = "Decimal";
                    }
                    else
                    {
                        dataType = "Integer";
                    }
                }

                var kind = string.Equals(dataType, "Decimal", StringComparison.OrdinalIgnoreCase)
                    ? FieldKind.Decimal
                    : string.Equals(dataType, "Text", StringComparison.OrdinalIgnoreCase)
                        ? string.Equals(measureType, "ID", StringComparison.OrdinalIgnoreCase)
                            ? FieldKind.TextId
                            : FieldKind.TextLevels
                        : FieldKind.Integer;

                var isActiveFilter = string.Equals(columnType, "Filter", StringComparison.OrdinalIgnoreCase)
                    && OptionalBool(fieldEl, "active");
                fields.Add(new Field(name, kind, isActiveFilter));
            }

            return new Metadata((int)rowCount, fields);
        }
    }

    private static string? OptionalString(JsonElement obj, string property)
    {
        if (!obj.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.String)
            throw Refused($"metadata.json field property '{property}' is not a string.");
        return value.GetString();
    }

    private static bool OptionalBool(JsonElement obj, string property)
    {
        if (!obj.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
            return false;
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return value.GetBoolean();
        throw Refused($"metadata.json field property '{property}' is not a boolean.");
    }

    private static Dictionary<string, Dictionary<int, string>> ReadLabels(ZipArchiveEntry entry)
    {
        var bytes = ReadBoundedBytes(entry, MaxJsonBytes, "xdata.json");
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(bytes);
        }
        catch (JsonException)
        {
            throw Refused("Malformed xdata.json in jamovi archive.");
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw Refused("xdata.json root is not a JSON object.");

            var result = new Dictionary<string, Dictionary<int, string>>(StringComparer.Ordinal);
            foreach (var column in doc.RootElement.EnumerateObject())
            {
                if (column.Value.ValueKind != JsonValueKind.Object
                    || !column.Value.TryGetProperty("labels", out var labelsEl)
                    || labelsEl.ValueKind != JsonValueKind.Array)
                    continue;

                var map = new Dictionary<int, string>();
                foreach (var item in labelsEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() < 2)
                        continue;

                    var rawEl = item[0];
                    if (rawEl.ValueKind != JsonValueKind.Number || !rawEl.TryGetInt32(out var rawValue))
                        continue;

                    var labelEl = item[1];
                    string? label = labelEl.ValueKind switch
                    {
                        JsonValueKind.String => labelEl.GetString(),
                        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => labelEl.GetRawText(),
                        _ => null,
                    };
                    if (label is not null)
                        map[rawValue] = label;
                }

                result[column.Name] = map;
            }

            return result;
        }
    }

    private static void ReadData(
        ZipArchiveEntry dataEntry,
        Metadata metadata,
        int[] outputColumns,
        Dictionary<string, Dictionary<int, string>> labelsByColumn,
        byte[]? stringsBytes,
        Worksheet sheet,
        Dictionary<int, double> widths,
        ref long textLeft,
        long maxTextCharacters,
        CancellationToken cancellationToken)
    {
        var rowCount = metadata.RowCount;
        var skipBuffer = new byte[4096];

        try
        {
            using var stream = dataEntry.Open();
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: false);

            for (var i = 0; i < metadata.Fields.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var field = metadata.Fields[i];

                // Active filter columns are left out (jamovi's own CSV export leaves active filters out; inactive
                // filter columns stay as ordinary columns, and we do not evaluate filter formulas so every row is
                // kept), but their block in data.bin must still be read through so later columns stay aligned and
                // truncation is still detected.
                if (field.IsActiveFilter)
                {
                    var bytesToSkip = (long)rowCount * (field.Kind == FieldKind.Decimal ? 8L : 4L);
                    SkipExact(stream, bytesToSkip, skipBuffer, cancellationToken);
                    continue;
                }

                var col = outputColumns[i];
                switch (field.Kind)
                {
                    case FieldKind.Decimal:
                        for (var r = 0; r < rowCount; r++)
                        {
                            if ((r & 0xFFFF) == 0)
                                cancellationToken.ThrowIfCancellationRequested();
                            var value = reader.ReadDouble();
                            if (double.IsNaN(value))
                                continue;

                            SheetCell cell;
                            if (double.IsFinite(value))
                            {
                                var text = value.ToString("R", CultureInfo.InvariantCulture);
                                cell = new SheetCell(text, CellStyle.Default, IsNumber: true) { Value = value };
                            }
                            else
                            {
                                var text = value.ToString(CultureInfo.InvariantCulture);
                                SpendText(ref textLeft, text.Length, maxTextCharacters);
                                cell = new SheetCell(text, CellStyle.Default);
                            }
                            sheet.Set(r + 1, col, cell);
                            TrackWidth(widths, col, cell.Text);
                        }
                        break;

                    case FieldKind.Integer:
                        // Write the raw integer (not its xdata label), matching jamovi's own CSV export.
                        for (var r = 0; r < rowCount; r++)
                        {
                            if ((r & 0xFFFF) == 0)
                                cancellationToken.ThrowIfCancellationRequested();
                            var raw = reader.ReadInt32();
                            if (raw == int.MinValue)
                                continue;

                            var text = raw.ToString(CultureInfo.InvariantCulture);
                            sheet.Set(r + 1, col, new SheetCell(text, CellStyle.Default, IsNumber: true) { Value = raw });
                            TrackWidth(widths, col, text);
                        }
                        break;

                    case FieldKind.TextLevels:
                        labelsByColumn.TryGetValue(field.Name, out var labels);
                        for (var r = 0; r < rowCount; r++)
                        {
                            if ((r & 0xFFFF) == 0)
                                cancellationToken.ThrowIfCancellationRequested();
                            var raw = reader.ReadInt32();
                            if (raw == int.MinValue)
                                continue;

                            var text = labels is not null && labels.TryGetValue(raw, out var label)
                                ? label
                                : raw.ToString(CultureInfo.InvariantCulture);
                            if (text.Length == 0)
                                continue;

                            SpendText(ref textLeft, text.Length, maxTextCharacters);
                            sheet.Set(r + 1, col, new SheetCell(text, CellStyle.Default));
                            TrackWidth(widths, col, text);
                        }
                        break;

                    case FieldKind.TextId:
                        for (var r = 0; r < rowCount; r++)
                        {
                            if ((r & 0xFFFF) == 0)
                                cancellationToken.ThrowIfCancellationRequested();
                            var offset = reader.ReadInt32();
                            if (offset == int.MinValue)
                                continue;

                            string text;
                            if (stringsBytes is null)
                            {
                                text = offset.ToString(CultureInfo.InvariantCulture);
                                SpendText(ref textLeft, text.Length, maxTextCharacters);
                            }
                            else
                            {
                                text = ReadNullTerminatedUtf8(stringsBytes, offset, ref textLeft, maxTextCharacters);
                            }
                            if (text.Length == 0)
                                continue;

                            sheet.Set(r + 1, col, new SheetCell(text, CellStyle.Default));
                            TrackWidth(widths, col, text);
                        }
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException)
        {
            throw Refused("Truncated or damaged data.bin in jamovi archive.");
        }
    }

    private static string ReadNullTerminatedUtf8(byte[] stringsBytes, int offset, ref long textLeft, long maxTextCharacters)
    {
        if (offset < 0 || offset >= stringsBytes.Length)
            throw Refused($"String offset {offset} is out of range for strings.bin ({stringsBytes.Length} bytes).");

        var end = Array.IndexOf(stringsBytes, (byte)0, offset);
        if (end < 0)
            throw Refused("Unterminated string entry in jamovi strings.bin.");

        var byteLength = end - offset;
        if (byteLength == 0)
            return "";

        // Check byte length against the remaining budget before GetString allocates the string (UTF-16 chars <= UTF-8 bytes).
        SpendText(ref textLeft, byteLength, maxTextCharacters);
        return Encoding.UTF8.GetString(stringsBytes, offset, byteLength);
    }

    private static void SpendText(ref long textLeft, long amount, long maxTextCharacters)
    {
        textLeft -= amount;
        if (textLeft < 0)
            throw TooLarge($"over {maxTextCharacters:N0} characters");
    }

    private static void SkipExact(Stream stream, long bytesToSkip, byte[] buffer, CancellationToken cancellationToken)
    {
        var remaining = bytesToSkip;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunk = (int)Math.Min(remaining, buffer.Length);
            stream.ReadExactly(buffer.AsSpan(0, chunk));
            remaining -= chunk;
        }
    }

    private static byte[] ReadBoundedBytes(ZipArchiveEntry entry, int maxBytes, string name)
    {
        if (entry.Length > maxBytes)
            throw TooLarge($"{name}: over {BoundedXml.Size(maxBytes)}");

        try
        {
            using var stream = entry.Open();
            using var ms = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (ms.Length + read > maxBytes)
                    throw TooLarge($"{name}: over {BoundedXml.Size(maxBytes)}");
                ms.Write(buffer, 0, read);
            }
            return ms.ToArray();
        }
        catch (InvalidDataException)
        {
            throw Refused($"Damaged {name} entry in jamovi archive.");
        }
    }

    private static void TrackWidth(Dictionary<int, double> widths, int column, string text)
    {
        var current = widths.GetValueOrDefault(column);
        // Fast path: once a column already reaches the clamped cap (50), no wider text can increase it.
        if (current >= 50)
            return;

        var width = CsvFormat.DisplayWidth(text);
        if (width > current)
            widths[column] = width;
    }

    private static ConversionRefusedException Refused(string reason) => new("error.unsupported_source", reason);

    private static ConversionRefusedException TooLarge(string detail) => new("error.document_too_large", detail);

    private enum FieldKind
    {
        Integer,
        Decimal,
        TextLevels,
        TextId,
    }

    private sealed record Field(string Name, FieldKind Kind, bool IsActiveFilter);

    private sealed record Metadata(int RowCount, List<Field> Fields);
}
