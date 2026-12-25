// Workbook → ODS (OpenDocument spreadsheet) without LibreOffice: one table per sheet with typed cells (numbers,
// percentages, currencies, dates and times keep their value and number format as a data style, the shown text is
// the cached text:p), booleans, text with line breaks and repeated spaces, cell styles (font, colour, fill,
// borders, alignment), pictures that are cells' values in frames of their cells, merged cells, column widths, row heights,
// hidden rows and columns, and frozen rows. The page styles are in OdsWriter.Page.cs, conditional formats and sparklines in
// OdsWriter.Rules.cs, the drawings of sheets in OdsWriter.Drawings.cs, and filters, tables, data validations and defined
// names in OdsWriter.Data.cs.

using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using Filee.Engines.Charts;
using Filee.Engines.Documents;
using Filee.Engines.Odf.Draw;

namespace Filee.Engines.Office.Sheets;

internal static partial class OdsWriter
{
    private const string MimeType = "application/vnd.oasis.opendocument.spreadsheet";
    private const string Version = "1.3";
    private const string Declaration = """<?xml version="1.0" encoding="UTF-8"?>""";

    private const string Namespaces =
        "xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" " +
        "xmlns:style=\"urn:oasis:names:tc:opendocument:xmlns:style:1.0\" " +
        "xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\" " +
        "xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\" " +
        "xmlns:fo=\"urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0\" " +
        "xmlns:number=\"urn:oasis:names:tc:opendocument:xmlns:datastyle:1.0\" " +
        "xmlns:draw=\"urn:oasis:names:tc:opendocument:xmlns:drawing:1.0\" " +
        "xmlns:svg=\"urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0\" " +
        "xmlns:xlink=\"http://www.w3.org/1999/xlink\" " +
        "xmlns:dc=\"http://purl.org/dc/elements/1.1/\" " +
        "xmlns:presentation=\"urn:oasis:names:tc:opendocument:xmlns:presentation:1.0\" " +
        "xmlns:dr3d=\"urn:oasis:names:tc:opendocument:xmlns:dr3d:1.0\" " +
        "xmlns:loext=\"urn:org:documentfoundation:names:experimental:office:xmlns:loext:1.0\" " +
        "xmlns:css3t=\"http://www.w3.org/TR/css3-text/\" " +
        "xmlns:calcext=\"urn:org:documentfoundation:names:experimental:calc:xmlns:calcext:1.0\"";

    /// <summary>How Excel compares and searches text, which the formulas count on: capitals or not, whole cells, "*" and "?".</summary>
    private const string ExcelRules = "<table:calculation-settings table:case-sensitive=\"false\" table:automatic-find-labels=\"false\" table:use-regular-expressions=\"false\" table:use-wildcards=\"true\"/>";

    /// <summary>Columns written per sheet: LibreOffice before 7.4 stops at 1024 and warns about anything beyond.</summary>
    internal const int SheetColumns = 1024;

    /// <summary>The workbook's default font, so a workbook from Excel keeps its proportions (LibreOffice's own default is 10 pt).</summary>
    private static string StylesXml(Workbook book, AutomaticStyles styles, PageStyles pages, string drawings) => Declaration +
        $"<office:document-styles {Namespaces} office:version=\"{Version}\"><office:styles>" +
        $"<style:default-style style:family=\"table-cell\">{(book.Sheets.Any(s => s.Protection is not null) ? "<style:table-cell-properties style:cell-protect=\"protected\"/>" : "")}<style:text-properties{FontName(book.DefaultFontName)}{FontSize(book.DefaultFontSize)}/></style:default-style>" +
        "<style:style style:name=\"Default\" style:family=\"table-cell\"/>" +
        $"{styles.Named()}{drawings}</office:styles>{pages.Xml()}</office:document-styles>";

    private static string FontName(string name) =>
        Escape(name.Contains(' ') ? $"'{name.Trim()}'" : name) is { Length: > 0 } clean ? $" fo:font-family=\"{clean}\" style:font-family-asian=\"{clean}\" style:font-family-complex=\"{clean}\"" : "";

    private static string FontSize(double points) => string.Create(CultureInfo.InvariantCulture,
        $" fo:font-size=\"{points:0.##}pt\" style:font-size-asian=\"{points:0.##}pt\" style:font-size-complex=\"{points:0.##}pt\"");

    public static void Write(Workbook book, string path)
    {
        var sheets = book.Sheets.Count > 0 ? book.Sheets : [new Worksheet("Sheet1")];
        var names = XlsxWriter.UniqueNames(sheets.Select(s => s.Name));
        var styles = new AutomaticStyles(book);
        var pages = new PageStyles(book);
        var pictures = new CellPictureFiles();
        var body = new StringBuilder();
        var charts = new Dictionary<Chart, IReadOnlyDictionary<ChartSeries, ChartCells>?>(ReferenceEqualityComparer.Instance);
        using var objects = sheets.Any(s => s.Drawings.Count > 0) ? new OdpWriter.ForSheets(DocumentLimits.Default, chart => charts.GetValueOrDefault(chart)) : null;
        using var fonts = new SheetFonts();
        var defaultFont = fonts.Pixels(book.DefaultFontName, book.DefaultFontSize);
        var digit = defaultFont.DigitWidth;
        var written = SheetLinks.Names(sheets, names);
        var active = book.Active(sheets);
        var ownNames = SheetNames.Of(book, sheets, written, ods: true);
        var used = ownNames.Select(n => n.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (databases, validations, validationCount) = (new StringBuilder(), new StringBuilder(), 0);
        for (var i = 0; i < sheets.Count; i++)
        {
            var formulas = new SheetFormulas(book, sheets[i], written, ods: true);
            var drawings = objects is null ? [] : Drawings(book, sheets[i], names[i], objects, charts, written, digit);
            styles.NamesDefault = sheets[i].UnlockedColumns.Count > 0 || sheets[i].UnlockedRows.Count > 0;
            Table(body, sheets[i], names[i], SheetProtection.OdsTable(book, sheets[i]), new FittedRows(book, sheets[i], fonts, defaultFont), styles.Table(i != active && sheets[i].Visibility != SheetVisibility.Visible, sheets[i].RightToLeft, XlsWriter.HexColor(sheets[i].TabColor), pages.Master(sheets[i].PageSetup)), styles, pictures, digit, sheets[i].Formulas.Count > 0 ? formulas : null, Links(book, sheets[i], written), SheetNotes.Of(book, sheets[i]).ToDictionary(n => (n.Row, n.Column)), drawings,
                DatabaseRanges(databases, book, sheets[i], names[i], i, used), Validations(validations, book, sheets[i], names[i], formulas, ref validationCount));
            body.Append(Names(ownNames, i, names[0])).Append(ConditionalFormats(book, sheets[i], names[i], styles, formulas)).Append(Sparklines(book, sheets[i], names[i], written)).Append("</table:table>");
        }

        var content = Declaration +
                      $"<office:document-content {Namespaces} office:version=\"{Version}\"><office:automatic-styles>{styles.Xml()}{objects?.Styles}</office:automatic-styles>" +
                      $"<office:body><office:spreadsheet{BookProtection.Ods(book)}>{(sheets.Any(s => s.Formulas.Count > 0) ? ExcelRules : "")}" +
                      (validations.Length > 0 ? $"<table:content-validations>{validations}</table:content-validations>" : "") + $"{body}{Names(ownNames, null, names[0])}" +
                      (databases.Length > 0 ? $"<table:database-ranges>{databases}</table:database-ranges>" : "") + "</office:spreadsheet></office:body></office:document-content>";
        var settings = Settings(book, sheets, names, active);

        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        // OpenDocument rule: "mimetype" first and stored uncompressed, so the type can be read at a fixed offset.
        Add(zip, "mimetype", MimeType, CompressionLevel.NoCompression);
        Add(zip, "content.xml", content);
        Add(zip, "styles.xml", StylesXml(book, styles, pages, objects?.Named ?? ""));
        if (settings is not null)
            Add(zip, "settings.xml", settings);
        foreach (var (name, data) in pictures.Files)
        {
            using var stream = zip.CreateEntry("Pictures/" + name, CompressionLevel.NoCompression).Open();
            stream.Write(data);
        }
        var parts = objects?.Parts.ToList() ?? [];
        foreach (var part in parts)
        {
            if (part.Text is { } text)
                Add(zip, part.Path, text);
            if (part.Bytes is not { } bytes)
                continue;
            using var stream = zip.CreateEntry(part.Path, CompressionLevel.NoCompression).Open();
            stream.Write(bytes);
        }
        Add(zip, "META-INF/manifest.xml", Declaration +
            $"<manifest:manifest xmlns:manifest=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0\" manifest:version=\"{Version}\">" +
            $"<manifest:file-entry manifest:full-path=\"/\" manifest:version=\"{Version}\" manifest:media-type=\"{MimeType}\"/>" +
            "<manifest:file-entry manifest:full-path=\"content.xml\" manifest:media-type=\"text/xml\"/>" +
            "<manifest:file-entry manifest:full-path=\"styles.xml\" manifest:media-type=\"text/xml\"/>" +
            (settings is not null ? "<manifest:file-entry manifest:full-path=\"settings.xml\" manifest:media-type=\"text/xml\"/>" : "") +
            string.Concat(pictures.Files.Select(f => $"<manifest:file-entry manifest:full-path=\"Pictures/{f.Name}\" manifest:media-type=\"{CellPictureFiles.MediaType(f.Name)}\"/>")) +
            string.Concat(parts.Select(p => $"<manifest:file-entry manifest:full-path=\"{Escape(p.Path)}\" manifest:media-type=\"{p.MediaType}\"/>")) +
            "</manifest:manifest>");
    }

    /// <summary>The links of the sheet's cells: where each goes ("#'My sheet'.A1" for a place in the workbook) and its tooltip.</summary>
    /// <param name="names">The sheets' names in the file by the workbook's.</param>
    private static Dictionary<(int Row, int Column), Link> Links(Workbook book, Worksheet sheet, IReadOnlyDictionary<string, string> names)
    {
        var links = new Dictionary<(int, int), Link>();
        if (sheet.Links.Count == 0)
            return links;
        // A place many cells link to is looked up once.
        var places = new Dictionary<SheetLink, string?>(ReferenceEqualityComparer.Instance);
        foreach (var (cell, link) in SheetLinks.ByCell(book, sheet))
        {
            if (!places.TryGetValue(link, out var target))
            {
                if (link.Address is { } address)
                    // Relative paths start inside the package: the folder it is in is one up.
                    target = (SheetLinks.IsRelative(address) ? "../" : "") + address + (link.Location is { } part ? "#" + part : "");
                else
                    target = SheetLinks.Place(book, sheet, link.Location ?? "", names) is var (name, cells)
                        ? "#" + SheetLinks.Quote(name).Replace("%", "%25", StringComparison.Ordinal) + "." + SheetLinks.Cells(cells) : null;
                places[link] = target;
                if (target is null)
                    book.LeaveOut(SheetLinks.Part);
            }
            if (target is not null)
                links[cell] = new Link(target, link.Tooltip);
        }
        return links;
    }

    /// <summary>Where a cell's link goes and its tooltip.</summary>
    private sealed record Link(string Target, string? Tooltip);

    /// <summary>A table up to its end tag.</summary>
    /// <param name="protection">The attributes of its protection, or "".</param>
    /// <param name="heights">The heights of its rows.</param>
    /// <param name="style">The table style, from <see cref="AutomaticStyles.Table"/>.</param>
    /// <param name="digit">The width of the default font's digits in pixels: Excel counts column widths in them.</param>
    /// <param name="filtered">The rows a filter hides.</param>
    private static void Table(StringBuilder sb, Worksheet sheet, string name, string protection, FittedRows heights, string style, AutomaticStyles styles, CellPictureFiles pictures, int digit, SheetFormulas? formulas,
        Dictionary<(int Row, int Column), Link> links, Dictionary<(int Row, int Column), SheetNote> notes, Dictionary<(int Row, int Column), string> drawings,
        HashSet<int> filtered, Validated? validated)
    {
        var standard = SheetPagination.StandardWidth(sheet, digit);
        double Points(int column) => sheet.ColumnWidths.TryGetValue(column, out var own) ? SheetPagination.WidthPoints(sheet, own, digit) : standard;
        var range = sheet.UsedRange();
        // What cells have besides their values: a note and the pictures, shapes and charts that start in them.
        var extras = notes.Keys.Concat(drawings.Keys).ToHashSet();
        var extraRows = extras.Select(e => e.Row).ToHashSet();
        var (right, bottom) = (range?.Right ?? 0, range?.Bottom ?? 0);
        foreach (var (row, column) in extras.Concat(sheet.Formulas.Keys))
            (right, bottom) = (Math.Max(right, column), Math.Max(bottom, row));
        var (columns, rows) = (new Spans("column", sheet.ColumnBreaks, sheet.TitleColumns, SheetPagination.MaxColumn, sheet.ColumnOutline.Groups(sheet.HiddenColumns, SheetPagination.MaxColumn + 1)),
            new Spans("row", sheet.RowBreaks, sheet.TitleRows, SheetPagination.MaxRow, sheet.RowOutline.Groups(sheet.HiddenRows, SheetPagination.MaxRow + 1)));
        // Hidden rows and columns may follow the last cell.
        right = Math.Max(right, Math.Max(Math.Max(columns.LastTitle, columns.LastGrouped), sheet.HiddenColumns.Where(c => c < SheetColumns).DefaultIfEmpty(-1).Max()));
        bottom = Math.Max(bottom, Math.Max(Math.Max(rows.LastTitle, rows.LastGrouped), sheet.HiddenRows.Where(r => r <= SheetPagination.MaxRow).DefaultIfEmpty(-1).Max()));
        bottom = Math.Max(bottom, sheet.UnlockedRows.Keys.Where(r => r <= SheetPagination.MaxRow).DefaultIfEmpty(-1).Max());
        string Unlocked(int column) => sheet.UnlockedColumns.Contains(column) ? styles.Lock(true) : "";
        if (validated is not null)
            (right, bottom) = (Math.Max(right, Math.Min(validated.Right, SheetColumns - 1)), Math.Max(bottom, validated.Bottom));
        sb.Append(CultureInfo.InvariantCulture, $"<table:table table:name=\"{Escape(name)}\" table:style-name=\"{style}\"{PrintRanges(sheet, name)}{protection}>");

        for (var c = 0; c <= right;)
        {
            var (breaks, end) = columns.From(c);
            var width = Points(c);
            var collapsed = sheet.HiddenColumns.Contains(c);
            var count = 1;
            while (c + count <= right && c + count < end && Points(c + count) == width && sheet.HiddenColumns.Contains(c + count) == collapsed && sheet.UnlockedColumns.Contains(c + count) == sheet.UnlockedColumns.Contains(c))
                count++;
            sb.Append(columns.Open(c)).Append(CultureInfo.InvariantCulture, $"<table:table-column table:style-name=\"{styles.Column(width, breaks)}\"{Unlocked(c)}{Repeated("columns", count)}{(collapsed ? " table:visibility=\"collapse\"" : "")}/>");
            c += count;
            sb.Append(columns.Close(c));
        }
        // The rest of the sheet gets the workbook's default width (LibreOffice's own default is wider than Excel's).
        for (var c = right + 1; c < SheetColumns;)
        {
            var count = 1;
            while (c + count < SheetColumns && sheet.UnlockedColumns.Contains(c + count) == sheet.UnlockedColumns.Contains(c))
                count++;
            sb.Append(CultureInfo.InvariantCulture, $"<table:table-column table:style-name=\"{styles.Column(standard)}\"{Unlocked(c)}{Repeated("columns", count)}/>");
            c += count;
        }

        // Merged areas: the top-left cell spans, the others are covered cells.
        var anchors = new Dictionary<(int, int), CellRange>();
        var covered = new HashSet<(int, int)>();
        foreach (var merge in sheet.Merges)
        {
            if (anchors.ContainsKey((merge.Top, merge.Left)) || covered.Contains((merge.Top, merge.Left)))
                continue; // overlapping merges are invalid; keep the first
            anchors[(merge.Top, merge.Left)] = merge;
            for (var r = merge.Top; r <= merge.Bottom; r++)
                for (var c = merge.Left; c <= merge.Right; c++)
                    if (r != merge.Top || c != merge.Left)
                        covered.Add((r, c));
        }

        var full = covered.Select(c => c.Item1).Concat(extraRows).ToHashSet(); // rows with something besides their cells
        Func<int, double> widths = Points;
        string Locks(int row) => sheet.UnlockedRows.TryGetValue(row, out var unlocked) ? styles.Lock(unlocked) : "";
        for (var r = 0; r <= bottom;)
        {
            var empty = IsEmptyRow(sheet, r, full);
            var height = heights.Of(r, empty, column => anchors.ContainsKey((r, column)) || covered.Contains((r, column)), widths);
            var collapsed = sheet.HiddenRows.Contains(r);
            var visibility = !collapsed ? "" : filtered.Contains(r) ? " table:visibility=\"filter\"" : " table:visibility=\"collapse\"";
            var (breaks, end) = rows.From(r);
            var locks = Locks(r);
            if (validated is not null)
                end = Math.Min(end, validated.Row(r));
            sb.Append(rows.Open(r));
            if (empty)
            {
                // Runs of empty rows alike become one repeated row.
                var count = 1;
                while (r + count <= bottom && r + count < end && IsEmptyRow(sheet, r + count, full) && sheet.HiddenRows.Contains(r + count) == collapsed && filtered.Contains(r + count) == filtered.Contains(r) && Locks(r + count) == locks &&
                       heights.Of(r + count, true, _ => false, widths) == height)
                    count++;
                sb.Append(CultureInfo.InvariantCulture, $"<table:table-row table:style-name=\"{styles.Row(height, breaks)}\"{locks}{Repeated("rows", count)}{visibility}>");
                EmptyCells(sb, validated, right);
                sb.Append("</table:table-row>");
                r += count;
                sb.Append(rows.Close(r));
                continue;
            }

            sb.Append(CultureInfo.InvariantCulture, $"<table:table-row table:style-name=\"{styles.Row(height, breaks)}\"{locks}{visibility}>");
            for (var c = 0; c <= right;)
            {
                var cell = sheet.Get(r, c);
                var isCovered = covered.Contains((r, c));
                var note = !extraRows.Contains(r) || !extras.Contains((r, c)) ? "" : (notes.TryGetValue((r, c), out var found) ? Note(found, styles) : "") + drawings.GetValueOrDefault((r, c));
                if (isCovered && note.Length > 0)
                {
                    sb.Append("<table:covered-table-cell>").Append(note).Append("</table:covered-table-cell>");
                    c++;
                    continue;
                }
                var (validation, other) = validated is null || isCovered ? ("", int.MaxValue) : validated.At(c);
                if (isCovered || cell is null && note.Length == 0 && !anchors.ContainsKey((r, c)))
                {
                    var count = 1;
                    while (c + count <= right && c + count < other && covered.Contains((r, c + count)) == isCovered && !(extraRows.Contains(r) && extras.Contains((r, c + count))) && (isCovered || sheet.Get(r, c + count) is null && !anchors.ContainsKey((r, c + count))))
                        count++;
                    sb.Append(isCovered ? "<table:covered-table-cell" : "<table:table-cell").Append(validation).Append(Repeated("columns", count)).Append("/>");
                    c += count;
                    continue;
                }
                var frame = cell?.Picture is { } picture ? Frame(picture.PlaceIn(sheet, r, c, cell.Style), pictures.Name(picture)) : "";
                var formula = cell is null ? null : formulas?.Of(r, c, cell);
                if (formula is not null && links.Remove((r, c)))
                    formulas!.LeaveOutLink();
                Cell(sb, cell, anchors.TryGetValue((r, c), out var merge) ? merge : null, styles, note, frame, links.GetValueOrDefault((r, c)), formula, validation);
                c++;
            }
            sb.Append("</table:table-row>");
            r++;
            sb.Append(rows.Close(r));
        }
    }

    private static bool IsEmptyRow(Worksheet sheet, int row, HashSet<int> full) => !sheet.Rows.ContainsKey(row) && !full.Contains(row);

    /// <summary>A picture anchored to its cell, <paramref name="box"/> in points from the cell's corner.</summary>
    private static string Frame(SkiaSharp.SKRect box, string file) => string.Create(CultureInfo.InvariantCulture,
        $"<draw:frame svg:x=\"{box.Left:0.##}pt\" svg:y=\"{box.Top:0.##}pt\" svg:width=\"{box.Width:0.##}pt\" svg:height=\"{box.Height:0.##}pt\"><draw:image xlink:href=\"Pictures/{file}\" xlink:type=\"simple\" xlink:show=\"embed\" xlink:actuate=\"onLoad\"/></draw:frame>");

    /// <summary>A note as an annotation; Calc places its box itself, and gives text without a style its own font.</summary>
    private static string Note(SheetNote note, AutomaticStyles styles)
    {
        var sb = new StringBuilder("<office:annotation").Append(note.Shown ? " office:display=\"true\">" : ">");
        if (note.Author is { Length: > 0 } author)
            sb.Append(CultureInfo.InvariantCulture, $"<dc:creator>{Escape(author)}</dc:creator>");
        Paragraphs(sb, note.Cell, styles, null);
        return sb.Append("</office:annotation>").ToString();
    }

    /// <param name="note">The note on the cell and the drawings that start in it, or "".</param>
    /// <param name="frame">The picture that is the cell's value, or "".</param>
    /// <param name="validation">The attribute with the name of the cell's validation, or "".</param>
    private static void Cell(StringBuilder sb, SheetCell? cell, CellRange? merge, AutomaticStyles styles, string note, string frame, Link? link,
        (string Text, CellRange? Array)? formula, string validation)
    {
        sb.Append("<table:table-cell").Append(validation);
        if (merge is { } m)
        {
            if (m.Right > m.Left)
                sb.Append(CultureInfo.InvariantCulture, $" table:number-columns-spanned=\"{m.Right - m.Left + 1}\"");
            if (m.Bottom > m.Top)
                sb.Append(CultureInfo.InvariantCulture, $" table:number-rows-spanned=\"{m.Bottom - m.Top + 1}\"");
        }
        if (cell is null)
        {
            sb.Append(note.Length == 0 ? "/>" : ">" + note + "</table:table-cell>");
            return;
        }

        if (formula is var (words, array))
        {
            sb.Append(CultureInfo.InvariantCulture, $" table:formula=\"of:={Escape(words)}\"");
            if (array is { } range)
                sb.Append(CultureInfo.InvariantCulture, $" table:number-matrix-columns-spanned=\"{range.Right - range.Left + 1}\" table:number-matrix-rows-spanned=\"{range.Bottom - range.Top + 1}\"");
        }
        var number = cell.Value ?? (cell.IsNumber && double.TryParse(cell.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null);
        string? dataStyle = null;
        if (cell.IsBoolean && number is { } flag)
        {
            sb.Append(CultureInfo.InvariantCulture, $" office:value-type=\"boolean\" office:boolean-value=\"{(flag != 0 ? "true" : "false")}\"");
        }
        else if (number is { } value && double.IsFinite(value))
        {
            var (name, valueType) = styles.DataStyle(cell.NumberFormat);
            dataStyle = name;
            // Calc keeps links in text only; a number links through the formula HYPERLINK, which gives the number.
            if (link is not null)
                sb.Append(CultureInfo.InvariantCulture, $" table:formula=\"of:=HYPERLINK({Escape(Quoted(link.Target))};{value.ToString("R", CultureInfo.InvariantCulture)})\"");
            link = null;
            sb.Append(Value(value, valueType));
        }
        else if (cell.Text.Length > 0)
        {
            sb.Append(" office:value-type=\"string\"");
            if (formula is not null && cell.IsError)
                sb.Append(" calcext:value-type=\"error\"");
        }
        else if (formula is not null)
        {
            sb.Append(" office:value-type=\"string\" office:string-value=\"\"");
        }
        if (styles.Cell(cell.Style, dataStyle) is { } styleName)
            sb.Append(CultureInfo.InvariantCulture, $" table:style-name=\"{styleName}\"");

        if (cell.Text.Length == 0 && frame.Length == 0 && note.Length == 0)
        {
            sb.Append("/>");
            return;
        }
        sb.Append('>').Append(note).Append(frame);
        if (cell.Text.Length > 0)
            Paragraphs(sb, cell, styles, link);
        sb.Append("</table:table-cell>");
    }

    /// <summary>The value attributes of a number cell: dates as ISO dates, times as durations, the rest as numbers.</summary>
    private static string Value(double value, string valueType)
    {
        var number = value.ToString("R", CultureInfo.InvariantCulture);
        switch (valueType)
        {
            case "date" when value is > -657_000 and < 2_958_000:
                var date = NumberFormatter.FromSerial(value);
                var iso = date.TimeOfDay == TimeSpan.Zero
                    ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : date.ToString(date.Millisecond == 0 ? "yyyy-MM-dd'T'HH:mm:ss" : "yyyy-MM-dd'T'HH:mm:ss.fff", CultureInfo.InvariantCulture);
                return $" office:value-type=\"date\" office:date-value=\"{iso}\"";
            case "time" when Math.Abs(value) < 1e7:
                var duration = TimeSpan.FromDays(Math.Abs(value));
                return string.Create(CultureInfo.InvariantCulture,
                    $" office:value-type=\"time\" office:time-value=\"{(value < 0 ? "-" : "")}PT{(long)duration.TotalHours}H{duration.Minutes:00}M{duration.Seconds + duration.Milliseconds / 1000.0:00.###}S\"");
            case "percentage" or "currency":
                return $" office:value-type=\"{valueType}\" office:value=\"{number}\"";
            default:
                return $" office:value-type=\"float\" office:value=\"{number}\"";
        }
    }

    /// <summary>A text as formulas write it.</summary>
    private static string Quoted(string text) => "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>One text:p per line; runs of spaces and tabs as text:s and text:tab, which XML would collapse.</summary>
    private static void Paragraphs(StringBuilder sb, SheetCell cell, AutomaticStyles styles, Link? link)
    {
        var (open, close) = link is null ? ("", "")
            : ($"<text:a xlink:href=\"{Escape(link.Target)}\" xlink:type=\"simple\"{(link.Tooltip is { } tooltip ? $" office:title=\"{Escape(tooltip)}\"" : "")}>", "</text:a>");
        var text = cell.Text;
        var runs = CellRuns.Of(cell);
        if (text.Contains("\r\n", StringComparison.Ordinal))
        {
            text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
            runs = runs is null ? null : CellRuns.Of(cell with { Text = text, Runs = [.. cell.Runs!.Select(run => run with { Text = run.Text.Replace("\r\n", "\n", StringComparison.Ordinal) })] });
        }
        var (at, piece) = (0, 0); // where the line starts, and the piece of rich text it starts in
        foreach (var line in text.Split('\n'))
        {
            sb.Append("<text:p>");
            if (runs is null)
            {
                Line(sb, line, 0, line.Length, open, close);
            }
            else
            {
                for (var i = 0; i < line.Length;)
                {
                    while (piece + 1 < runs.Count && runs[piece + 1].Start <= at + i)
                        piece++;
                    var end = piece + 1 < runs.Count ? Math.Min(line.Length, runs[piece + 1].Start - at) : line.Length;
                    var plain = runs[piece].Font == cell.Style;
                    Line(sb, line, i, end, (plain ? "" : $"<text:span text:style-name=\"{styles.Text(runs[piece].Font)}\">") + open, close + (plain ? "" : "</text:span>"));
                    i = end;
                }
            }
            sb.Append("</text:p>");
            at += line.Length + 1;
        }
    }

    /// <summary>The characters of a line from <paramref name="start"/> to before <paramref name="end"/> between two tags; nothing for none.</summary>
    private static void Line(StringBuilder sb, string line, int start, int end, string open, string close)
    {
        if (start >= end)
            return;
        sb.Append(open);
        for (var i = start; i < end; i++)
        {
            var ch = line[i];
            if (ch == ' ')
            {
                var run = 1;
                while (i + run < end && line[i + run] == ' ')
                    run++;
                // The first space of a run is kept as text unless the line starts with it or another one is before it.
                var extra = i == 0 || line[i - 1] == ' ' ? run : run - 1;
                if (extra < run)
                    sb.Append(' ');
                if (extra > 0)
                    sb.Append(extra == 1 ? "<text:s/>" : string.Create(CultureInfo.InvariantCulture, $"<text:s text:c=\"{extra}\"/>"));
                i += run - 1;
            }
            else if (ch == '\t')
                sb.Append("<text:tab/>");
            else if (ch >= ' ')
                sb.Append(Escape(ch.ToString()));
        }
        sb.Append(close);
    }

    private static string Repeated(string what, int count) =>
        count > 1 ? string.Create(CultureInfo.InvariantCulture, $" table:number-{what}-repeated=\"{count}\"") : "";

    /// <summary>settings.xml with the windows of the sheets in LibreOffice's items, or null when they all are as they are without it.</summary>
    private static string? Settings(Workbook book, IList<Worksheet> sheets, List<string> names, int active)
    {
        var tables = new StringBuilder();
        for (var i = 0; i < sheets.Count; i++)
        {
            var view = SheetView.Within(sheets[i], SheetPagination.MaxRow + 1, SheetPagination.MaxColumn + 1, out var frozenRows);
            if (view.Split != default)
                book.LeaveOut(SheetView.Part);
            var (rows, columns) = (frozenRows, view.FrozenColumns);
            if (rows == 0 && columns == 0 && view is { Zoom: 100, GridLines: true, ActiveCell: (0, 0), TopLeft: (0, 0) })
                continue;
            tables.Append(CultureInfo.InvariantCulture, $"<config:config-item-map-entry config:name=\"{Escape(names[i])}\">");
            Item(tables, "CursorPositionX", "int", view.ActiveCell.Column);
            Item(tables, "CursorPositionY", "int", view.ActiveCell.Row);
            // Frozen is 2 (1 is split), and a split's position is the first row or column after the frozen ones.
            Item(tables, "HorizontalSplitMode", "short", columns > 0 ? 2 : 0);
            Item(tables, "VerticalSplitMode", "short", rows > 0 ? 2 : 0);
            Item(tables, "HorizontalSplitPosition", "int", columns > 0 ? view.TopLeft.Column + columns : 0);
            Item(tables, "VerticalSplitPosition", "int", rows > 0 ? view.TopLeft.Row + rows : 0);
            // The panes from 0: upper left, upper right, lower left, lower right. A window that isn't split is the lower left one.
            var upper = view.ActivePane is SheetPane.TopLeft or SheetPane.TopRight && rows > 0;
            var right = view.ActivePane is SheetPane.TopRight or SheetPane.BottomRight && columns > 0;
            Item(tables, "ActiveSplitRange", "short", (upper ? 0 : 2) + (right ? 1 : 0));
            var pane = view.PaneTopLeft ?? view.TopLeft;
            Item(tables, "PositionLeft", "int", view.TopLeft.Column);
            Item(tables, "PositionRight", "int", columns > 0 ? pane.Column : 0);
            Item(tables, "PositionTop", "int", rows > 0 ? view.TopLeft.Row : 0);
            Item(tables, "PositionBottom", "int", rows > 0 ? pane.Row : view.TopLeft.Row);
            Item(tables, "ZoomType", "short", 0);
            Item(tables, "ZoomValue", "int", view.Zoom);
            Switch(tables, "ShowGrid", view.GridLines);
            tables.Append("</config:config-item-map-entry>");
        }
        // Headings and zeros are shown or not in the whole workbook: hidden where every sheet hides them.
        var (headings, zeros) = (sheets.Any(s => s.View.Headings), sheets.Any(s => s.View.Zeros));
        book.LeaveOut(SheetView.Part, (headings ? sheets.Count(s => !s.View.Headings) : 0) + (zeros ? sheets.Count(s => !s.View.Zeros) : 0));
        if (tables.Length == 0 && active == 0 && headings && zeros)
            return null;

        var sb = new StringBuilder(Declaration);
        sb.Append(CultureInfo.InvariantCulture, $"<office:document-settings xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:config=\"urn:oasis:names:tc:opendocument:xmlns:config:1.0\" office:version=\"{Version}\">");
        sb.Append("<office:settings><config:config-item-set config:name=\"ooo:view-settings\"><config:config-item-map-indexed config:name=\"Views\"><config:config-item-map-entry>");
        Item(sb, "ViewId", "string", "view1");
        if (active > 0)
            Item(sb, "ActiveTable", "string", Escape(names[active]));
        if (!headings)
            Switch(sb, "HasColumnRowHeaders", false);
        if (!zeros)
            Switch(sb, "ShowZeroValues", false);
        sb.Append(CultureInfo.InvariantCulture, $"<config:config-item-map-named config:name=\"Tables\">{tables}</config:config-item-map-named>");
        sb.Append("</config:config-item-map-entry></config:config-item-map-indexed></config:config-item-set></office:settings></office:document-settings>");
        return sb.ToString();

        static void Item(StringBuilder sb, string item, string type, object value) =>
            sb.Append(CultureInfo.InvariantCulture, $"<config:config-item config:name=\"{item}\" config:type=\"{type}\">{value}</config:config-item>");
        static void Switch(StringBuilder sb, string item, bool on) => Item(sb, item, "boolean", on ? "true" : "false");
    }

    private static string Escape(string text) =>
        SecurityElement.Escape(new string([.. text.Where(ch => ch is '\t' or '\n' or '\r' || ch >= ' ')])) ?? "";

    private static void Add(ZipArchive zip, string name, string content, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name, level).Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    /// <summary>office:automatic-styles of content.xml: one style per distinct column width, row height, cell look and number format.</summary>
    private sealed class AutomaticStyles(Workbook book)
    {
        private readonly StringBuilder _columns = new();
        private readonly StringBuilder _rows = new();
        private readonly StringBuilder _data = new();
        private readonly StringBuilder _cells = new();
        private readonly StringBuilder _texts = new();
        private readonly Dictionary<string, string> _textNames = new(StringComparer.Ordinal);
        private readonly StringBuilder _tables = new();
        private readonly Dictionary<(bool, bool, string?, string?), string> _tableNames = [];
        private readonly Dictionary<(double, bool), string> _columnNames = [];
        private readonly Dictionary<((double, bool), bool), string> _rowNames = [];
        private readonly Dictionary<string, (string? Name, string ValueType)> _dataNames = [];
        private readonly Dictionary<(CellStyle, string?), string?> _cellNames = [];

        /// <param name="tab">The six digits of the tab's colour, or null.</param>
        /// <param name="master">The master page with the sheet's page setup, or null.</param>
        public string Table(bool hidden, bool rightToLeft, string? tab, string? master)
        {
            if (!_tableNames.TryGetValue((hidden, rightToLeft, tab, master), out var name))
            {
                _tableNames[(hidden, rightToLeft, tab, master)] = name = "ta" + (_tableNames.Count + 1).ToString(CultureInfo.InvariantCulture);
                _tables.Append(CultureInfo.InvariantCulture,
                    $"<style:style style:name=\"{name}\" style:family=\"table\"{(master is null ? "" : $" style:master-page-name=\"{master}\"")}><style:table-properties table:display=\"{(hidden ? "false" : "true")}\" style:writing-mode=\"{(rightToLeft ? "rl" : "lr")}-tb\"{(tab is null ? "" : $" table:tab-color=\"#{tab}\"")}/></style:style>");
            }
            return name;
        }

        /// <param name="width">In points.</param>
        /// <param name="breaks">A new page starts at the column.</param>
        public string Column(double width, bool breaks = false)
        {
            if (!_columnNames.TryGetValue((width, breaks), out var name))
            {
                _columnNames[(width, breaks)] = name = "co" + (_columnNames.Count + 1).ToString(CultureInfo.InvariantCulture);
                _columns.Append(CultureInfo.InvariantCulture,
                    $"<style:style style:name=\"{name}\" style:family=\"table-column\"><style:table-column-properties fo:break-before=\"{(breaks ? "page" : "auto")}\" style:column-width=\"{width:0.###}pt\"/></style:style>");
            }
            return name;
        }

        /// <summary>A row style: a height of the row's own, or the one that fits its content, which the program may measure again.</summary>
        /// <param name="breaks">A new page starts at the row.</param>
        public string Row((double Points, bool Own) height, bool breaks = false)
        {
            var key = (height, breaks);
            if (!_rowNames.TryGetValue(key, out var name))
            {
                _rowNames[key] = name = "ro" + (_rowNames.Count + 1).ToString(CultureInfo.InvariantCulture);
                _rows.Append(CultureInfo.InvariantCulture,
                    $"<style:style style:name=\"{name}\" style:family=\"table-row\"><style:table-row-properties style:row-height=\"{height.Points:0.##}pt\" fo:break-before=\"{(breaks ? "page" : "auto")}\" style:use-optimal-row-height=\"{(height.Own ? "false" : "true")}\"/></style:style>");
            }
            return name;
        }

        /// <summary>The data style of an Excel format code (null name = General) and the value type of its cells.</summary>
        public (string? Name, string ValueType) DataStyle(string? format)
        {
            if (format is null)
                return (null, "float");
            if (!_dataNames.TryGetValue(format, out var result))
            {
                var name = "N" + (_dataNames.Count + 1).ToString(CultureInfo.InvariantCulture);
                if (OdsNumberStyles.ToOdf(format, name) is var (xml, valueType))
                {
                    _data.Append(xml);
                    result = (name, valueType);
                }
                else
                {
                    result = (null, "float");
                }
                _dataNames[format] = result;
            }
            return result;
        }

        /// <summary>Rows or columns of the table have a style for their cells: a cell with the default look must say so.</summary>
        public bool NamesDefault { get; set; }

        /// <summary>The attribute that gives a row's or a column's cells without a style one that is locked or not.</summary>
        public string Lock(bool unlocked) => $" table:default-cell-style-name=\"{(unlocked ? Cell(CellStyle.Default with { Unlocked = true }, null) : "Default")}\"";

        /// <summary>The cell style for a look and data style; null for the default look without a number format.</summary>
        public string? Cell(CellStyle style, string? dataStyle)
        {
            if (style == CellStyle.Default && dataStyle is null)
                return NamesDefault ? "Default" : null;
            if (_cellNames.TryGetValue((style, dataStyle), out var name))
                return name;
            name = "ce" + (_cellNames.Count + 1).ToString(CultureInfo.InvariantCulture);
            _cellNames[(style, dataStyle)] = name;

            _cells.Append(CultureInfo.InvariantCulture, $"<style:style style:name=\"{name}\" style:family=\"table-cell\" style:parent-style-name=\"Default\"");
            if (dataStyle is not null)
                _cells.Append(CultureInfo.InvariantCulture, $" style:data-style-name=\"{dataStyle}\"");
            // Cells have no patterns or gradients in OpenDocument: a pattern becomes the colour it looks like from afar, a gradient its first one.
            if (style.FillPattern is not null || style.Gradient is not null)
                book.LeaveOut(SpreadsheetConverter.FillsPart);
            _cells.Append("><style:table-cell-properties");
            if (style.Fill is { } fill)
            {
                var mixed = SheetPageRenderer.FillColor(style);
                _cells.Append(CultureInfo.InvariantCulture, $" fo:background-color=\"{(style.FillPattern is null ? fill : $"#{mixed.Red:X2}{mixed.Green:X2}{mixed.Blue:X2}")}\"");
            }
            if (style.Left == style.Right && style.Left == style.Top && style.Left == style.Bottom)
            {
                if (style.Left.IsVisible)
                    _cells.Append(CultureInfo.InvariantCulture, $" fo:border=\"{Border(style.Left)}\"");
            }
            else
            {
                foreach (var (side, border) in new[] { ("left", style.Left), ("right", style.Right), ("top", style.Top), ("bottom", style.Bottom) })
                    _cells.Append(CultureInfo.InvariantCulture, $" fo:border-{side}=\"{(border.IsVisible ? Border(border) : "none")}\"");
            }
            if (style.DiagonalDown.IsVisible)
                _cells.Append(CultureInfo.InvariantCulture, $" style:diagonal-tl-br=\"{Border(style.DiagonalDown)}\"");
            if (style.DiagonalUp.IsVisible)
                _cells.Append(CultureInfo.InvariantCulture, $" style:diagonal-bl-tr=\"{Border(style.DiagonalUp)}\"");
            if (style.VerticalAlign != CellVerticalAlign.Bottom)
                _cells.Append(CultureInfo.InvariantCulture, $" style:vertical-align=\"{(style.VerticalAlign == CellVerticalAlign.Top ? "top" : "middle")}\"");
            if (style.Wrap)
                _cells.Append(" fo:wrap-option=\"wrap\"");
            if (style.Shrink)
                _cells.Append(" style:shrink-to-fit=\"true\"");
            if (style.Unlocked || style.HidesFormula)
                _cells.Append(CultureInfo.InvariantCulture, $" style:cell-protect=\"{(!style.Unlocked ? "protected formula-hidden" : style.HidesFormula ? "formula-hidden" : "none")}\"");
            if (style.Rotation == CellStyle.Stacked)
                _cells.Append(" style:direction=\"ttb\"");
            else if (style.Rotation is >= -90 and <= 90 and not 0)
                _cells.Append(CultureInfo.InvariantCulture, $" style:rotation-angle=\"{(style.Rotation + 360) % 360}\" style:rotation-align=\"none\"");
            // Centred across the empty cells to the right: centred text runs over them too, from its own cell's middle.
            var align = style.SpecialAlign switch
            {
                CellSpecialAlign.Fill => "start",
                CellSpecialAlign.Justify or CellSpecialAlign.Distributed => "justify",
                _ => style.Align switch { CellAlign.Left => "start", CellAlign.Center => "center", CellAlign.Right => "end", _ => null },
            };
            if (align is not null)
                _cells.Append(CultureInfo.InvariantCulture, $" style:text-align-source=\"fix\" style:repeat-content=\"{(style.SpecialAlign == CellSpecialAlign.Fill ? "true" : "false")}\"");
            _cells.Append("/>");
            if (align is not null || style.Indent > 0)
            {
                _cells.Append("<style:paragraph-properties");
                if (align is not null)
                    _cells.Append(CultureInfo.InvariantCulture, $" fo:text-align=\"{align}\"{(style.SpecialAlign == CellSpecialAlign.Distributed ? " css3t:text-justify=\"distribute\"" : "")}");
                if (style.Indent > 0)
                    _cells.Append(CultureInfo.InvariantCulture, $" fo:margin-left=\"{style.Indent * OdsReader.PointsPerIndent:0.##}pt\"");
                _cells.Append("/>");
            }

            var text = TextProperties(style, whole: false);
            if (text.Length > 0)
                _cells.Append("<style:text-properties").Append(text).Append("/>");
            _cells.Append("</style:style>");
            return name;
        }

        private readonly StringBuilder _named = new();
        private readonly Dictionary<DifferentialStyle, string> _namedNames = [];

        /// <summary>
        /// The style a conditional format gives its cells: one with a name of its own in office:styles, as conditions
        /// can only point to those, with nothing but what the look changes.
        /// </summary>
        public string Conditional(DifferentialStyle? style)
        {
            style ??= new DifferentialStyle();
            if (_namedNames.TryGetValue(style, out var name))
                return name;
            var number = (_namedNames.Count + 1).ToString(CultureInfo.InvariantCulture);
            _namedNames[style] = name = "Conditional" + number;
            string? data = null;
            if (style.NumberFormat is { Length: > 0 and <= 255 } format && OdsNumberStyles.ToOdf(format, "CN" + number) is var (xml, _))
            {
                _named.Append(xml);
                data = "CN" + number;
            }
            var cell = new StringBuilder();
            if (style.Fill is { } fill)
                cell.Append(CultureInfo.InvariantCulture, $" fo:background-color=\"{fill}\"");
            foreach (var (side, border) in new[] { ("left", style.Left), ("right", style.Right), ("top", style.Top), ("bottom", style.Bottom) })
            {
                if (border is { } line)
                    cell.Append(CultureInfo.InvariantCulture, $" fo:border-{side}=\"{(line.IsVisible ? Border(line) : "none")}\"");
            }
            var text = new StringBuilder();
            foreach (var (attribute, on, value) in new[] { ("font-weight", "bold", style.Bold), ("font-style", "italic", style.Italic) })
            {
                var word = value == true ? on : "normal";
                if (value is not null)
                    text.Append(CultureInfo.InvariantCulture, $" fo:{attribute}=\"{word}\" style:{attribute}-asian=\"{word}\" style:{attribute}-complex=\"{word}\"");
            }
            text.Append(style.Underline switch
            {
                true => $"{(style.DoubleUnderline == true ? " style:text-underline-type=\"double\"" : "")} style:text-underline-style=\"solid\" style:text-underline-width=\"auto\" style:text-underline-color=\"font-color\"",
                false => " style:text-underline-style=\"none\"",
                _ => "",
            });
            text.Append(style.Strike switch { true => " style:text-line-through-style=\"solid\" style:text-line-through-type=\"single\"", false => " style:text-line-through-style=\"none\"", _ => "" });
            if (style.Color is { } color)
                text.Append(CultureInfo.InvariantCulture, $" fo:color=\"{color}\"");
            _named.Append(CultureInfo.InvariantCulture, $"<style:style style:name=\"{name}\" style:family=\"table-cell\" style:parent-style-name=\"Default\"{(data is null ? "" : $" style:data-style-name=\"{data}\"")}>")
                .Append(cell.Length == 0 ? "" : $"<style:table-cell-properties{cell}/>").Append(text.Length == 0 ? "" : $"<style:text-properties{text}/>").Append("</style:style>");
            return name;
        }

        /// <summary>The styles of conditional formats, for office:styles.</summary>
        public string Named() => _named.ToString();

        /// <summary>The style of a piece of rich text.</summary>
        public string Text(CellStyle font)
        {
            var properties = TextProperties(font, whole: true).ToString();
            if (!_textNames.TryGetValue(properties, out var name))
            {
                _textNames[properties] = name = "T" + (_textNames.Count + 1).ToString(CultureInfo.InvariantCulture);
                _texts.Append(CultureInfo.InvariantCulture, $"<style:style style:name=\"{name}\" style:family=\"text\"><style:text-properties{properties}/></style:style>");
            }
            return name;
        }

        /// <param name="whole">Also says what the font isn't, for text in a cell that may be it.</param>
        public static StringBuilder TextProperties(CellStyle style, bool whole)
        {
            var text = new StringBuilder();
            foreach (var (attribute, on, off, set) in new[] { ("font-weight", "bold", "normal", style.Bold), ("font-style", "italic", "normal", style.Italic) })
            {
                if (set || whole)
                    text.Append(CultureInfo.InvariantCulture, $" fo:{attribute}=\"{(set ? on : off)}\" style:{attribute}-asian=\"{(set ? on : off)}\" style:{attribute}-complex=\"{(set ? on : off)}\"");
            }
            if (style.Underline)
                text.Append(CultureInfo.InvariantCulture, $"{(style.DoubleUnderline ? " style:text-underline-type=\"double\"" : whole ? " style:text-underline-type=\"single\"" : "")} style:text-underline-style=\"solid\" style:text-underline-width=\"auto\" style:text-underline-color=\"font-color\"");
            else if (whole)
                text.Append(" style:text-underline-style=\"none\"");
            if (style.Strike)
                text.Append(" style:text-line-through-style=\"solid\" style:text-line-through-type=\"single\"");
            else if (whole)
                text.Append(" style:text-line-through-style=\"none\"");
            if (whole || style.Script != 0)
                text.Append(style.Script switch { > 0 => " style:text-position=\"super 58%\"", < 0 => " style:text-position=\"sub 58%\"", _ => " style:text-position=\"0% 100%\"" });
            if (style.FontName is { } font)
                text.Append(FontName(font));
            if (style.FontSize is { } size)
                text.Append(FontSize(size));
            if (style.Color is { } color)
                text.Append(CultureInfo.InvariantCulture, $" fo:color=\"{color}\"");
            return text;
        }

        public string Xml() =>
            _columns.ToString() + _rows +
            _tables + _data + _cells + _texts;

        /// <summary>An Excel border as an ODF border: widths LibreOffice uses when it imports the same Excel style.</summary>
        private static string Border(CellBorder border)
        {
            var (width, pattern) = border.Style switch
            {
                "hair" => (0.1, "solid"),
                "medium" => (1.75, "solid"),
                "thick" => (2.5, "solid"),
                "double" => (2.25, "double"),
                "dotted" => (0.75, "dotted"),
                "dashed" => (0.75, "dashed"),
                "mediumDashed" => (1.75, "dashed"),
                "dashDot" => (0.75, "dot-dash"),
                "mediumDashDot" or "slantDashDot" => (1.75, "dot-dash"),
                "dashDotDot" => (0.75, "dot-dot-dash"),
                "mediumDashDotDot" => (1.75, "dot-dot-dash"),
                _ => (0.75, "solid"),
            };
            return string.Create(CultureInfo.InvariantCulture, $"{width}pt {pattern} {border.Color ?? "#000000"}");
        }
    }
}
