// Workbook → XLSX package: every sheet, numbers and dates as numbers with their number formats, booleans, text as
// inline strings, fonts / fills / borders / alignment, merged cells, column widths, row heights, hidden rows and
// columns, frozen header rows, and pictures that are cells' values as pictures placed over their cells (every version of
// Excel shows those). Used for CSV, TSV, XLS, XLSB and ODS → XLSX. The page setup is in XlsxWriter.Page.cs, conditional
// formats and sparklines in XlsxWriter.Rules.cs, the drawings of sheets in XlsxWriter.Drawings.cs, and filters, tables,
// data validations and defined names in XlsxWriter.Data.cs.

using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using Filee.Engines.Charts;

namespace Filee.Engines.Office.Sheets;

internal static partial class XlsxWriter
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelationshipsNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <summary>Built-in format ids Excel knows without a numFmt element (ECMA-376 18.8.30, locale independent ones).</summary>
    private static readonly Dictionary<string, int> BuiltInIds = new()
    {
        ["0"] = 1,
        ["0.00"] = 2,
        ["#,##0"] = 3,
        ["#,##0.00"] = 4,
        ["0%"] = 9,
        ["0.00%"] = 10,
        ["0.00E+00"] = 11,
        ["@"] = 49,
    };

    /// <summary>Excel's built-in short date, which it shows in the PC's regional format (#1315).</summary>
    private const int ShortDateId = 14;

    public static void Write(Workbook book, string path)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Write(book, zip);
    }

    /// <summary>The package as bytes, for a workbook inside another file (a chart's data).</summary>
    public static byte[] ToBytes(Workbook book)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            Write(book, zip);
        return output.ToArray();
    }

    private static void Write(Workbook book, ZipArchive zip)
    {
        var sheets = book.Sheets.Count > 0 ? book.Sheets : [new Worksheet("Sheet1")];
        var names = UniqueNames(sheets.Select(s => s.Name));
        var styles = new StyleTable(book);
        // OpenDocument's column widths are lengths: Excel counts them in digits of the default font.
        var digit = 0;
        var notes = sheets.Select(s => SheetNotes.Of(book, s)).ToList();
        if (sheets.Any(s => s.WidthsInPoints) || notes.Any(n => n.Count > 0))
        {
            using var fonts = new SheetFonts();
            digit = fonts.Pixels(book.DefaultFontName, book.DefaultFontSize).DigitWidth;
        }
        var active = book.Active(sheets);
        var links = SheetLinks.Names(sheets, names);
        var external = sheets.Select(_ => new List<string>()).ToList(); // each sheet's addresses: relationships of its part
        var pictures = new CellPictureFiles();
        var charts = new ChartParts();
        var drawings = sheets.Select(s => Drawing(book, s, pictures, charts, links, digit)).ToList();
        var cluster = 1; // of VML shape ids: each thousand belongs to one drawing
        var headers = sheets.Select(s => HeaderPictures(book, s, pictures, ref cluster)).ToList();
        var ownNames = SheetNames.Of(book, sheets, links, ods: false);
        var used = ownNames.Select(n => n.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tables = sheets.Select(s => Tables(book, s, used)).ToList();
        var filters = sheets.Select((s, i) => SheetFilters.Of(book, s, tables[i].Select(t => t.Of))).ToList();
        var sheetXml = sheets.Select((s, i) =>
        {
            var formulas = new SheetFormulas(book, s, links, ods: false);
            var (rules, extended) = ConditionalFormats(book, s, styles, formulas);
            var rest = rules + Validations(book, s, formulas) + Links(book, s, links, external[i]) + Page(book, s)
                + (drawings[i] is null ? "" : "<drawing r:id=\"rId1\"/>") + (notes[i].Count > 0 ? "<legacyDrawing r:id=\"rIdNotes\"/>" : "") + (headers[i] is null ? "" : "<legacyDrawingHF r:id=\"rIdHeaders\"/>")
                + (tables[i].Count == 0 ? "" : $"<tableParts count=\"{tables[i].Count}\">{string.Concat(tables[i].Select((_, n) => $"<tablePart r:id=\"rIdTable{n + 1}\"/>"))}</tableParts>")
                + Extensions(extended, Sparklines(book, s, links));
            return SheetXml(s, styles, digit, selected: i == active, s.Formulas.Count > 0 ? formulas : null, SheetProtection.Xml(book, s) + (filters[i] is { } filter ? Filter(filter) : ""), rest);
        }).ToList();
        var definedNames = new StringBuilder();
        for (var i = 0; i < sheets.Count; i++)
            PrintNames(definedNames, book, sheets[i], i, names[i]);
        DefinedNames(definedNames, ownNames, filters.Select((f, i) => (i, names[i], f)));
        var extensions = pictures.Files.Select(f => Path.GetExtension(f.Name)).Distinct();

        Add(zip, "[Content_Types].xml",
            """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>""" +
            string.Concat(sheets.Select((_, i) => $"""<Override PartName="/xl/worksheets/sheet{i + 1}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>""")) +
            string.Concat(extensions.Select(e => $"""<Default Extension="{e[1..]}" ContentType="{CellPictureFiles.MediaType(e)}"/>""")) +
            string.Concat(drawings.Select((d, i) => d is null ? "" : $"""<Override PartName="/xl/drawings/drawing{i + 1}.xml" ContentType="application/vnd.openxmlformats-officedocument.drawing+xml"/>""")) +
            string.Concat(charts.Parts.Select((_, i) => $"""<Override PartName="/xl/charts/chart{i + 1}.xml" ContentType="{OoxmlChartWriter.ContentType}"/>""")) +
            string.Concat(Enumerable.Range(1, tables.Sum(t => t.Count)).Select(n => $"""<Override PartName="/xl/tables/table{n}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.table+xml"/>""")) +
            (notes.Any(n => n.Count > 0) || headers.Exists(h => h is not null) ? """<Default Extension="vml" ContentType="application/vnd.openxmlformats-officedocument.vmlDrawing"/>""" : "") +
            string.Concat(notes.Select((n, i) => n.Count == 0 ? "" : $"""<Override PartName="/xl/comments{i + 1}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.comments+xml"/>""")) +
            "</Types>");
        Add(zip, "_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>
            """);
        Add(zip, "xl/_rels/workbook.xml.rels",
            """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">""" +
            string.Concat(sheets.Select((_, i) => $"""<Relationship Id="rId{i + 1}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet{i + 1}.xml"/>""")) +
            """<Relationship Id="rIdStyles" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>""");
        Add(zip, "xl/workbook.xml",
            $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><workbook xmlns="{Main}" xmlns:r="{RelationshipsNs}">{BookProtection.Xml(book)}<bookViews><workbookView activeTab="{active}"/></bookViews><sheets>""" +
            string.Concat(names.Select((name, i) => $"""<sheet name="{Escape(name)}" sheetId="{i + 1}"{State(i)} r:id="rId{i + 1}"/>""")) +
            "</sheets>" + (definedNames.Length > 0 ? $"<definedNames>{definedNames}</definedNames>" : "") + "</workbook>");
        Add(zip, "xl/styles.xml", styles.Xml());
        string State(int i) => i == active ? "" : sheets[i].Visibility switch
        {
            SheetVisibility.Hidden => " state=\"hidden\"",
            SheetVisibility.VeryHidden => " state=\"veryHidden\"",
            _ => "",
        };
        var tableId = 0;
        for (var i = 0; i < sheets.Count; i++)
        {
            Add(zip, $"xl/worksheets/sheet{i + 1}.xml", sheetXml[i]);
            var relationships = string.Concat(external[i].Select((address, n) => $"""<Relationship Id="rIdLink{n + 1}" Type="{RelationshipsNs}/hyperlink" Target="{Escape(address)}" TargetMode="External"/>"""));
            if (drawings[i] is not null)
                relationships += $"""<Relationship Id="rId1" Type="{RelationshipsNs}/drawing" Target="../drawings/drawing{i + 1}.xml"/>""";
            if (notes[i].Count > 0)
            {
                relationships += $"""<Relationship Id="rIdNotes" Type="{RelationshipsNs}/vmlDrawing" Target="../drawings/vmlDrawing{i + 1}.vml"/><Relationship Id="rIdComments" Type="{RelationshipsNs}/comments" Target="../comments{i + 1}.xml"/>""";
                Add(zip, $"xl/comments{i + 1}.xml", Comments(notes[i], styles));
                Add(zip, $"xl/drawings/vmlDrawing{i + 1}.vml", NoteBoxes(notes[i], new SheetNotes.Places(sheets[i], digit, SheetPagination.MaxRow + 1, SheetPagination.MaxColumn + 1), ref cluster));
            }
            if (headers[i] is var (vml, shown))
            {
                relationships += $"""<Relationship Id="rIdHeaders" Type="{RelationshipsNs}/vmlDrawing" Target="../drawings/vmlDrawingHF{i + 1}.vml"/>""";
                Add(zip, $"xl/drawings/vmlDrawingHF{i + 1}.vml", vml);
                Add(zip, $"xl/drawings/_rels/vmlDrawingHF{i + 1}.vml.rels", Media(shown));
            }
            for (var n = 0; n < tables[i].Count; n++)
            {
                relationships += $"""<Relationship Id="rIdTable{n + 1}" Type="{RelationshipsNs}/table" Target="../tables/table{++tableId}.xml"/>""";
                Add(zip, $"xl/tables/table{tableId}.xml", TablePart(book, sheets[i], tables[i][n], tableId));
            }
            if (relationships.Length > 0)
                Add(zip, $"xl/worksheets/_rels/sheet{i + 1}.xml.rels", Relationships(relationships));
            if (drawings[i] is not { } drawing)
                continue;
            Add(zip, $"xl/drawings/drawing{i + 1}.xml", drawing.Xml);
            Add(zip, $"xl/drawings/_rels/drawing{i + 1}.xml.rels", DrawingRelationships(drawing));
        }
        charts.Write(zip);
        foreach (var (name, data) in pictures.Files)
        {
            using var stream = zip.CreateEntry("xl/media/" + name, CompressionLevel.NoCompression).Open();
            stream.Write(data);
        }
    }

    /// <summary>The relationships of a drawing: rId1 is the first of its picture files.</summary>
    private static string Media(List<string> files) =>
        Relationships(string.Concat(files.Select((file, n) => $"""<Relationship Id="rId{n + 1}" Type="{RelationshipsNs}/image" Target="../media/{file}"/>""")));

    private static string Relationships(string relationships) =>
        """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">""" +
        relationships + "</Relationships>";

    /// <summary>&lt;hyperlinks&gt;: addresses through relationships (added to <paramref name="external"/>), places in the workbook written out.</summary>
    /// <param name="names">The sheets' names in the file by the workbook's.</param>
    private static string Links(Workbook book, Worksheet sheet, IReadOnlyDictionary<string, string> names, List<string> external)
    {
        var sb = new StringBuilder();
        foreach (var link in sheet.Links)
        {
            var location = link.Location;
            if (link.Address is null)
            {
                if (SheetLinks.Place(book, sheet, link.Location ?? "", names) is not var (target, cells))
                {
                    book.LeaveOut(SheetLinks.Part);
                    continue;
                }
                location = SheetLinks.Quote(target) + "!" + SheetLinks.Cells(cells);
            }
            sb.Append(CultureInfo.InvariantCulture, $"<hyperlink ref=\"{SheetLinks.Cells(link.Range)}\"");
            if (link.Address is { } address)
            {
                external.Add(address);
                sb.Append(CultureInfo.InvariantCulture, $" r:id=\"rIdLink{external.Count}\"");
            }
            if (location is not null)
                sb.Append(CultureInfo.InvariantCulture, $" location=\"{Escape(location)}\"");
            if (link.Tooltip is { } tooltip)
                sb.Append(CultureInfo.InvariantCulture, $" tooltip=\"{Escape(tooltip)}\"");
            sb.Append("/>");
        }
        return sb.Length == 0 ? "" : $"<hyperlinks>{sb}</hyperlinks>";
    }

    /// <summary>The comments part: the notes' authors, cells and texts.</summary>
    private static string Comments(List<SheetNote> notes, StyleTable styles)
    {
        var authors = new List<string>();
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        var list = new StringBuilder();
        foreach (var note in notes)
        {
            var author = note.Author ?? "";
            if (!ids.TryGetValue(author, out var id))
            {
                ids[author] = id = authors.Count;
                authors.Add(author);
            }
            list.Append(CultureInfo.InvariantCulture, $"<comment ref=\"{SheetComments.CellName(note.Row, note.Column)}\" authorId=\"{id}\"><text>");
            Pieces(list, note.Cell, CellRuns.Of(note.Cell) ?? [(0, note.Cell.Style)], styles, always: true);
            list.Append("</text></comment>");
        }
        return $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><comments xmlns="{Main}"><authors>{string.Concat(authors.Select(a => $"<author>{Escape(a)}</author>"))}</authors><commentList>{list}</commentList></comments>""";
    }

    /// <summary>The legacy VML drawing with the notes' boxes, without which Excel doesn't show them.</summary>
    /// <param name="cluster">The first thousand of shape ids that is free; becomes the next drawing's.</param>
    private static string NoteBoxes(List<SheetNote> notes, SheetNotes.Places places, ref int cluster)
    {
        var first = cluster;
        cluster += notes.Count / 1024 + 1;
        var sb = new StringBuilder("""<xml xmlns:v="urn:schemas-microsoft-com:vml" xmlns:o="urn:schemas-microsoft-com:office:office" xmlns:x="urn:schemas-microsoft-com:office:excel">""");
        sb.Append(CultureInfo.InvariantCulture, $"<o:shapelayout v:ext=\"edit\"><o:idmap v:ext=\"edit\" data=\"{string.Join(',', Enumerable.Range(first, cluster - first))}\"/></o:shapelayout>");
        sb.Append("""<v:shapetype id="_x0000_t202" coordsize="21600,21600" o:spt="202" path="m,l,21600r21600,l21600,xe"><v:stroke joinstyle="miter"/><v:path gradientshapeok="t" o:connecttype="rect"/></v:shapetype>""");
        for (var i = 0; i < notes.Count; i++)
        {
            var note = notes[i];
            var (fill, line) = SheetNotes.Colors(note);
            var (left, x1, top, y1, right, x2, bottom, y2) = places.Of(note);
            static int Pixels(double points) => (int)Math.Round(points / 0.75);
            sb.Append(CultureInfo.InvariantCulture, $"<v:shape id=\"_x0000_s{first * 1024 + i + 1}\" type=\"#_x0000_t202\" style=\"position:absolute;z-index:{i + 1};visibility:{(note.Shown ? "visible" : "hidden")}\" fillcolor=\"#{fill.Red:x2}{fill.Green:x2}{fill.Blue:x2}\" strokecolor=\"#{line.Red:x2}{line.Green:x2}{line.Blue:x2}\" o:insetmode=\"auto\">");
            sb.Append(CultureInfo.InvariantCulture, $"<v:path o:connecttype=\"none\"/><v:textbox style=\"mso-direction-alt:auto\"><div style=\"text-align:left\"></div></v:textbox><x:ClientData ObjectType=\"Note\"><x:MoveWithCells/><x:SizeWithCells/>");
            sb.Append(CultureInfo.InvariantCulture, $"<x:Anchor>{left}, {Pixels(x1)}, {top}, {Pixels(y1)}, {right}, {Pixels(x2)}, {bottom}, {Pixels(y2)}</x:Anchor><x:AutoFill>False</x:AutoFill><x:Row>{note.Row}</x:Row><x:Column>{note.Column}</x:Column>{(note.Shown ? "<x:Visible/>" : "")}</x:ClientData></v:shape>");
        }
        return sb.Append("</xml>").ToString();
    }

    /// <param name="digit">The width of the default font's digits in pixels, for sheets whose widths are lengths.</param>
    /// <param name="filter">What comes before the merged cells: the protection and the filter.</param>
    /// <param name="rest">What follows the merged cells: conditional formats, validations, links, the page setup, drawings and extensions.</param>
    private static string SheetXml(Worksheet sheet, StyleTable styles, int digit, bool selected, SheetFormulas? formulas, string filter, string rest)
    {
        var sb = new StringBuilder("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
        sb.Append(CultureInfo.InvariantCulture, $"""<worksheet xmlns="{Main}" xmlns:r="{RelationshipsNs}">{Properties(sheet)}<sheetViews>""");
        View(sb, sheet, selected);
        sb.Append("</sheetViews>");
        var standard = sheet.DefaultRowHeight is { } stored and > 0 and <= 409 ? stored : 15;
        sb.Append(CultureInfo.InvariantCulture, $"<sheetFormatPr defaultRowHeight=\"{standard:0.##}\" {(standard == 15 ? "" : "customHeight=\"1\" ")}{(sheet.RowOutline.Deepest is > 0 and var rowLevels ? $"outlineLevelRow=\"{rowLevels}\" " : "")}{(sheet.ColumnOutline.Deepest is > 0 and var columnLevels ? $"outlineLevelCol=\"{columnLevels}\" " : "")}");
        if (sheet.WidthsInPoints || Math.Abs(sheet.DefaultColumnWidth - Worksheet.StandardColumnWidth) > 0.005)
            sb.Append(CultureInfo.InvariantCulture, $"""defaultColWidth="{SheetPagination.WidthDigits(sheet, sheet.DefaultColumnWidth, digit):0.####}" """);
        sb.Append("/>");
        Columns(sb, sheet, digit, styles);

        sb.Append("<sheetData>");
        var rows = new SortedSet<int>(sheet.Rows.Keys);
        rows.UnionWith(sheet.RowHeights.Keys);
        rows.UnionWith(sheet.AutoRowHeights.Where(r => r.Value != standard).Select(r => r.Key));
        rows.UnionWith(sheet.HiddenRows);
        rows.UnionWith(sheet.RowOutline.Levels.Keys);
        rows.UnionWith(sheet.UnlockedRows.Keys);
        rows.UnionWith(sheet.RowOutline.Collapsed.Where(r => r is >= 0 and <= SheetPagination.MaxRow));
        foreach (var row in rows)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<row r=\"{row + 1}\"");
            if (sheet.UnlockedRows.TryGetValue(row, out var unlocked))
                sb.Append(CultureInfo.InvariantCulture, $" s=\"{styles.Lock(unlocked)}\" customFormat=\"1\"");
            if (sheet.RowHeights.TryGetValue(row, out var height))
                sb.Append(CultureInfo.InvariantCulture, $" ht=\"{height:0.##}\" customHeight=\"1\"");
            else if (sheet.AutoRowHeights.TryGetValue(row, out var fitted) && fitted != standard && fitted is > 0 and <= 409.5)
                sb.Append(CultureInfo.InvariantCulture, $" ht=\"{fitted:0.##}\""); // fits its text: Excel goes on fitting it
            if (sheet.HiddenRows.Contains(row))
                sb.Append(" hidden=\"1\"");
            sb.Append(Outline(sheet.RowOutline, row)).Append('>');
            foreach (var (column, cell) in sheet.Rows.GetValueOrDefault(row) ?? [])
                Cell(sb, ColumnName(column) + (row + 1).ToString(CultureInfo.InvariantCulture), cell, styles, formulas?.Of(row, column, cell));
            sb.Append("</row>");
        }
        sb.Append("</sheetData>").Append(filter);

        if (sheet.Merges.Count > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<mergeCells count=\"{sheet.Merges.Count}\">");
            foreach (var merge in sheet.Merges)
                sb.Append(CultureInfo.InvariantCulture, $"<mergeCell ref=\"{ColumnName(merge.Left)}{merge.Top + 1}:{ColumnName(merge.Right)}{merge.Bottom + 1}\"/>");
            sb.Append("</mergeCells>");
        }
        sb.Append(rest).Append("</worksheet>");
        return sb.ToString();
    }

    /// <summary>&lt;cols&gt;: runs of neighbouring columns with the same width and visibility share one element.</summary>
    private static void Columns(StringBuilder sb, Worksheet sheet, int digit, StyleTable styles)
    {
        var outline = sheet.ColumnOutline;
        var columns = sheet.ColumnWidths.Keys.Union(sheet.HiddenColumns).Union(outline.Levels.Keys).Union(sheet.UnlockedColumns).Union(outline.Collapsed.Where(c => c is >= 0 and <= SheetPagination.MaxColumn)).Order().ToList();
        if (columns.Count == 0)
            return;
        sb.Append("<cols>");
        for (var i = 0; i < columns.Count;)
        {
            var first = columns[i];
            var width = sheet.ColumnWidth(first);
            var hidden = sheet.HiddenColumns.Contains(first);
            var group = Outline(outline, first);
            var unlocked = sheet.UnlockedColumns.Contains(first);
            var last = first;
            while (++i < columns.Count && columns[i] == last + 1 && sheet.ColumnWidth(columns[i]) == width && sheet.HiddenColumns.Contains(columns[i]) == hidden
                && !outline.Collapsed.Contains(first) && Outline(outline, columns[i]) == group && sheet.UnlockedColumns.Contains(columns[i]) == unlocked)
                last = columns[i];
            sb.Append(CultureInfo.InvariantCulture, $"<col min=\"{first + 1}\" max=\"{last + 1}\" width=\"{SheetPagination.WidthDigits(sheet, width, digit):0.####}\" customWidth=\"1\"{(hidden ? " hidden=\"1\"" : "")}{(unlocked ? $" style=\"{styles.Lock(true)}\"" : "")}{group}/>");
        }
        sb.Append("</cols>");
    }

    /// <summary>The outline level of a row or column, and the mark of a summary whose group is folded away.</summary>
    private static string Outline(SheetOutline outline, int at) => (outline.Levels.TryGetValue(at, out var level) ? $" outlineLevel=\"{level}\"" : "") + Flag("collapsed", outline.Collapsed.Contains(at));

    /// <summary>&lt;sheetPr&gt;: the tab's colour, where the outline's summaries stand and whether the pages are fitted; "" for none of them.</summary>
    private static string Properties(Worksheet sheet)
    {
        var before = (sheet.RowOutline.SummaryBefore ? " summaryBelow=\"0\"" : "") + (sheet.ColumnOutline.SummaryBefore ? " summaryRight=\"0\"" : "");
        var properties = (XlsWriter.HexColor(sheet.TabColor) is { } color ? $"<tabColor rgb=\"FF{color}\"/>" : "") + (before.Length > 0 ? $"<outlinePr{before}/>" : "")
            + (sheet.PageSetup.FitToPage ? "<pageSetUpPr fitToPage=\"1\"/>" : "");
        return properties.Length == 0 ? "" : $"<sheetPr>{properties}</sheetPr>";
    }

    /// <summary>The window: what it shows, its zoom, panes and selection.</summary>
    private static void View(StringBuilder sb, Worksheet sheet, bool selected)
    {
        var view = SheetView.Within(sheet, SheetPagination.MaxRow + 1, SheetPagination.MaxColumn + 1, out var frozenRows);
        static string Name((int Row, int Column) cell) => SheetComments.CellName(cell.Row, cell.Column);
        static string Off(string name, bool on) => on ? "" : $" {name}=\"0\"";
        sb.Append("<sheetView").Append(Off("showGridLines", view.GridLines)).Append(Off("showRowColHeaders", view.Headings)).Append(Off("showZeros", view.Zeros))
            .Append(Flag("rightToLeft", sheet.RightToLeft)).Append(Flag("tabSelected", selected));
        if (view.TopLeft != default)
            sb.Append(CultureInfo.InvariantCulture, $" topLeftCell=\"{Name(view.TopLeft)}\"");
        if (view.Zoom != 100)
            sb.Append(CultureInfo.InvariantCulture, $" zoomScale=\"{view.Zoom}\" zoomScaleNormal=\"{view.Zoom}\"");
        sb.Append(" workbookViewId=\"0\">");
        var frozen = frozenRows + view.FrozenColumns > 0;
        var (x, y) = frozen ? (view.FrozenColumns, frozenRows) : (view.Split.Width * 20, view.Split.Height * 20);
        var pane = view.ActivePane switch { SheetPane.BottomRight => "bottomRight", SheetPane.TopRight => "topRight", SheetPane.BottomLeft => "bottomLeft", _ => "topLeft" };
        if (x > 0 || y > 0)
        {
            sb.Append("<pane");
            if (x > 0)
                sb.Append(CultureInfo.InvariantCulture, $" xSplit=\"{x:0}\"");
            if (y > 0)
                sb.Append(CultureInfo.InvariantCulture, $" ySplit=\"{y:0}\"");
            sb.Append(CultureInfo.InvariantCulture, $" topLeftCell=\"{Name(view.PaneTopLeft ?? default)}\" activePane=\"{pane}\"{(frozen ? " state=\"frozen\"" : "")}/>");
        }
        if (view.ActiveCell != default || view.Selection.Count != 1 || view.Selection[0] != default)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<selection{(pane == "topLeft" ? "" : $" pane=\"{pane}\"")} activeCell=\"{Name(view.ActiveCell)}\"");
            if (view.Selection.ToList().FindIndex(r => r.Contains(view.ActiveCell.Row, view.ActiveCell.Column)) is > 0 and var at)
                sb.Append(CultureInfo.InvariantCulture, $" activeCellId=\"{at}\"");
            sb.Append(CultureInfo.InvariantCulture, $" sqref=\"{string.Join(' ', view.Selection.Select(SheetLinks.Cells))}\"/>");
        }
        sb.Append("</sheetView>");
    }

    private static void Cell(StringBuilder sb, string reference, SheetCell cell, StyleTable styles, (string Text, CellRange? Array)? formula)
    {
        var f = formula is not var (words, array) ? "" : array is { } range ? $"<f t=\"array\" ref=\"{SheetLinks.Cells(range)}\">{Escape(words)}</f>" : $"<f>{Escape(words)}</f>";
        var number = cell.Value ?? (cell.IsNumber && double.TryParse(cell.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null);
        var style = styles.Index(cell.Style, number is null || cell.IsBoolean ? null : cell.NumberFormat);
        var s = style == 0 ? "" : $" s=\"{style}\"";
        if (cell.IsBoolean && number is { } flag)
            sb.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\"{s} t=\"b\">{f}<v>{(flag != 0 ? 1 : 0)}</v></c>");
        else if (number is { } value && double.IsFinite(value))
            sb.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\"{s}>{f}<v>{value.ToString("R", CultureInfo.InvariantCulture)}</v></c>");
        else if (f.Length > 0) // the text or error the formula gave
            sb.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\"{s} t=\"{(IsError(cell) ? "e" : "str")}\">{f}<v>{Escape(cell.Text)}</v></c>");
        else if (IsError(cell))
            sb.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\"{s} t=\"e\"><v>{cell.Text}</v></c>");
        else if (cell.Text.Length == 0)
            sb.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\"{s}/>");
        else if (CellRuns.Of(cell) is { } runs)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\"{s} t=\"inlineStr\"><is>");
            Pieces(sb, cell, runs, styles, always: false);
            sb.Append("</is></c>");
        }
        else
            sb.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\"{s} t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(cell.Text)}</t></is></c>");
    }

    /// <summary>One of Excel's error values; what other programs call an error is a text here.</summary>
    private static bool IsError(SheetCell cell) => cell.IsError && XlsWriter.ErrorCode(cell.Text) is not null;

    /// <summary>Rich text as runs (r).</summary>
    /// <param name="always">Pieces in the cell's own font say so too.</param>
    private static void Pieces(StringBuilder sb, SheetCell cell, IReadOnlyList<(int Start, CellStyle Font)> runs, StyleTable styles, bool always)
    {
        for (var i = 0; i < runs.Count; i++)
        {
            var text = cell.Text[runs[i].Start..(i + 1 < runs.Count ? runs[i + 1].Start : cell.Text.Length)];
            sb.Append("<r>").Append(!always && runs[i].Font == cell.Style ? "" : styles.Run(runs[i].Font, cell.Style))
                .Append(CultureInfo.InvariantCulture, $"<t xml:space=\"preserve\">{Escape(text)}</t></r>");
        }
    }

    /// <summary>0 → "A", 26 → "AA".</summary>
    internal static string ColumnName(int column)
    {
        var name = "";
        for (var c = column + 1; c > 0; c = (c - 1) / 26)
            name = (char)('A' + (c - 1) % 26) + name;
        return name;
    }

    /// <summary>Excel sheet names: at most 31 characters, none of : \ / ? * [ ], unique ignoring case.</summary>
    internal static List<string> UniqueNames(IEnumerable<string> names)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var name in names)
        {
            var clean = new string([.. name.Where(ch => ch is not (':' or '\\' or '/' or '?' or '*' or '[' or ']'))]).Trim('\'').Trim();
            clean = clean.Length == 0 ? "Sheet" + (result.Count + 1) : clean;
            clean = clean.Length > 31 ? clean[..31] : clean;
            var unique = clean;
            for (var n = 2; !used.Add(unique); n++)
            {
                var suffix = $" ({n})";
                unique = (clean.Length + suffix.Length > 31 ? clean[..(31 - suffix.Length)] : clean) + suffix;
            }
            result.Add(unique);
        }
        return result;
    }

    internal static string Escape(string text) =>
        SecurityElement.Escape(new string([.. text.Where(ch => ch is '\t' or '\n' or '\r' || ch >= ' ')])) ?? "";

    private static void Add(ZipArchive zip, string name, string content)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    /// <summary>styles.xml: one cell format (xf) per distinct style and number format, sharing fonts, fills and borders.</summary>
    private sealed class StyleTable
    {
        private readonly Workbook _book;
        private readonly Dictionary<(CellStyle, string?), int> _xfs = new() { [(CellStyle.Default, null)] = 0 };
        private readonly List<string> _xfXml = ["""<xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>"""];
        private readonly Dictionary<string, int> _formats = [];
        private readonly List<string> _fonts = [];
        private readonly List<string> _fills = ["""<fill><patternFill patternType="none"/></fill>""", """<fill><patternFill patternType="gray125"/></fill>"""];
        private readonly List<string> _differentials = [];
        private readonly Dictionary<DifferentialStyle, int?> _differentialIndexes = [];
        private readonly List<string> _borders = ["<border><left/><right/><top/><bottom/><diagonal/></border>"];

        public StyleTable(Workbook book)
        {
            _book = book;
            _fonts.Add(Font(CellStyle.Default)); // the Normal style's: Excel counts column widths in its digits
        }

        /// <summary>The cellXfs index of plain cells that are locked or not.</summary>
        public int Lock(bool unlocked) => unlocked ? Index(CellStyle.Default with { Unlocked = true }, null) : 0;

        /// <summary>The cellXfs index of a style with a number format (null = General).</summary>
        public int Index(CellStyle style, string? format)
        {
            if (_xfs.TryGetValue((style, format), out var index))
                return index;
            // The PC's short date (what format 14 is read as here) is written as format 14, not as a format of the
            // file's own: Excel then shows the date in the short date of whoever opens the file.
            var formatId = format is null ? 0
                : BuiltInIds.TryGetValue(format, out var builtIn) ? builtIn
                : NumberFormatter.IsShortDate(format) ? ShortDateId
                : FormatId(format);
            var fontId = Add(_fonts, Font(style));
            var fillId = style.Fill is null && style.Gradient is null ? 0 : Add(_fills, Fill(style));
            // Both diagonals are one line's look; the one from the top left wins, as in XLS.
            var diagonal = style.DiagonalDown.IsVisible ? style.DiagonalDown : style.DiagonalUp;
            var borderId = Add(_borders, $"<border{(style.DiagonalUp.IsVisible ? " diagonalUp=\"1\"" : "")}{(style.DiagonalDown.IsVisible ? " diagonalDown=\"1\"" : "")}>" +
                $"{Side("left", style.Left)}{Side("right", style.Right)}{Side("top", style.Top)}{Side("bottom", style.Bottom)}{Side("diagonal", diagonal)}</border>");

            var alignment = new StringBuilder();
            var horizontal = style.SpecialAlign switch
            {
                CellSpecialAlign.Fill => "fill",
                CellSpecialAlign.Justify => "justify",
                CellSpecialAlign.Distributed => "distributed",
                CellSpecialAlign.CenterAcross => "centerContinuous",
                _ => style.Align == CellAlign.General ? null : style.Align.ToString().ToLowerInvariant(),
            };
            if (horizontal is not null)
                alignment.Append(CultureInfo.InvariantCulture, $" horizontal=\"{horizontal}\"");
            if (style.VerticalJustify)
                alignment.Append(" vertical=\"justify\"");
            else if (style.VerticalAlign != CellVerticalAlign.Bottom)
                alignment.Append(CultureInfo.InvariantCulture, $" vertical=\"{style.VerticalAlign.ToString().ToLowerInvariant()}\"");
            if (style.Wrap)
                alignment.Append(" wrapText=\"1\"");
            if (style.Shrink)
                alignment.Append(" shrinkToFit=\"1\"");
            if (style.Indent > 0)
                alignment.Append(CultureInfo.InvariantCulture, $" indent=\"{Math.Min(style.Indent, 250)}\"");
            if (style.Rotation is CellStyle.Stacked or >= -90 and <= 90 and not 0)
                alignment.Append(CultureInfo.InvariantCulture, $" textRotation=\"{(style.Rotation < 0 ? 90 - style.Rotation : style.Rotation)}\"");
            var protection = (style.Unlocked ? " locked=\"0\"" : "") + (style.HidesFormula ? " hidden=\"1\"" : "");
            var xf = $"""<xf numFmtId="{formatId}" fontId="{fontId}" fillId="{fillId}" borderId="{borderId}" xfId="0" applyNumberFormat="1" applyFont="1" applyFill="1" applyBorder="1" applyAlignment="1"{(protection.Length > 0 ? " applyProtection=\"1\"" : "")}>""" +
                     (alignment.Length > 0 ? $"<alignment{alignment}/>" : "") + (protection.Length > 0 ? $"<protection{protection}/>" : "") + "</xf>";
            _xfXml.Add(xf);
            return _xfs[(style, format)] = _xfXml.Count - 1;
        }

        public string Xml()
        {
            var sb = new StringBuilder($"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><styleSheet xmlns="{Main}">""");
            if (_formats.Count > 0)
            {
                sb.Append(CultureInfo.InvariantCulture, $"<numFmts count=\"{_formats.Count}\">");
                foreach (var (code, id) in _formats)
                    sb.Append(CultureInfo.InvariantCulture, $"<numFmt numFmtId=\"{id}\" formatCode=\"{SecurityElement.Escape(code)}\"/>");
                sb.Append("</numFmts>");
            }
            sb.Append(CultureInfo.InvariantCulture, $"<fonts count=\"{_fonts.Count}\">{string.Concat(_fonts)}</fonts>");
            sb.Append(CultureInfo.InvariantCulture, $"<fills count=\"{_fills.Count}\">{string.Concat(_fills)}</fills>");
            sb.Append(CultureInfo.InvariantCulture, $"<borders count=\"{_borders.Count}\">{string.Concat(_borders)}</borders>");
            sb.Append("""<cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>""");
            sb.Append(CultureInfo.InvariantCulture, $"<cellXfs count=\"{_xfXml.Count}\">{string.Concat(_xfXml)}</cellXfs>");
            sb.Append("""<cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>""");
            if (_differentials.Count > 0)
                sb.Append(CultureInfo.InvariantCulture, $"<dxfs count=\"{_differentials.Count}\">{string.Concat(_differentials.Select(d => $"<dxf>{d}</dxf>"))}</dxfs>");
            return sb.Append("</styleSheet>").ToString();
        }

        /// <summary>The dxf of a conditional format's look; null for one that changes nothing Excel's rules can.</summary>
        public int? DifferentialIndex(DifferentialStyle? style)
        {
            if (style is null)
                return null;
            if (!_differentialIndexes.TryGetValue(style, out var index))
            {
                if (Differential(style) is { Length: > 0 } xml)
                {
                    _differentials.Add(xml);
                    index = _differentials.Count - 1;
                }
                _differentialIndexes[style] = index;
            }
            return index;
        }

        /// <summary>What a conditional format's look changes: font, number format, fill and borders, all that Excel's rules can.</summary>
        public string Differential(DifferentialStyle? style)
        {
            if (style is null)
                return "";
            static string Switch(string name, bool? on) => on is null ? "" : on == true ? $"<{name}/>" : $"<{name} val=\"0\"/>";
            var sb = new StringBuilder();
            var font = Switch("b", style.Bold) + Switch("i", style.Italic) + Switch("strike", style.Strike) +
                (style.Underline switch { null => "", false => "<u val=\"none\"/>", _ => style.DoubleUnderline == true ? "<u val=\"double\"/>" : "<u/>" }) +
                (style.Color is { } color ? $"<color rgb=\"{Argb(color)}\"/>" : "");
            if (font.Length > 0)
                sb.Append("<font>").Append(font).Append("</font>");
            if (style.NumberFormat is { Length: > 0 and <= 255 } format)
                sb.Append(CultureInfo.InvariantCulture, $"<numFmt numFmtId=\"{(BuiltInIds.TryGetValue(format, out var builtIn) ? builtIn : FormatId(format))}\" formatCode=\"{Escape(format)}\"/>");
            // A differential fill has its colour in the background.
            if (style.Gradient is not null)
                sb.Append(Fill(new CellStyle { Gradient = style.Gradient, Fill = style.Fill }));
            else if (style.Fill is { } fill)
                sb.Append(CultureInfo.InvariantCulture, $"<fill><patternFill patternType=\"solid\"><fgColor rgb=\"{Argb(fill)}\"/><bgColor rgb=\"{Argb(fill)}\"/></patternFill></fill>");
            var sides = new[] { ("left", style.Left), ("right", style.Right), ("top", style.Top), ("bottom", style.Bottom) }.Where(side => side.Item2 is not null).ToList();
            if (sides.Count > 0)
                sb.Append("<border>").Append(string.Concat(sides.Select(side => Side(side.Item1, side.Item2!.Value)))).Append("</border>");
            return sb.ToString();
        }

        /// <summary>Custom formats are numbered from 164, the first id Excel leaves to workbooks.</summary>
        private int FormatId(string code)
        {
            if (!_formats.TryGetValue(code, out var id))
                _formats[code] = id = 164 + _formats.Count;
            return id;
        }

        private static string Fill(CellStyle style)
        {
            if (style.Gradient is { Stops.Count: > 1 } gradient)
            {
                static double Part(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
                var kind = gradient.Inner is var (left, right, top, bottom)
                    ? string.Create(CultureInfo.InvariantCulture, $" type=\"path\" left=\"{Part(left)}\" right=\"{Part(right)}\" top=\"{Part(top)}\" bottom=\"{Part(bottom)}\"")
                    : gradient.Degree != 0 && double.IsFinite(gradient.Degree) ? string.Create(CultureInfo.InvariantCulture, $" degree=\"{gradient.Degree}\"") : "";
                return $"<fill><gradientFill{kind}>{string.Concat(gradient.Stops.Select(stop => string.Create(CultureInfo.InvariantCulture,
                    $"<stop position=\"{Part(stop.Position)}\"><color rgb=\"{Argb(stop.Color)}\"/></stop>")))}</gradientFill></fill>";
            }
            if (style.FillPattern is { } pattern && XlsWriter.Patterns.ContainsKey(pattern))
                return $"""<fill><patternFill patternType="{pattern}"><fgColor rgb="{Argb(style.Fill ?? "#000000")}"/>{(style.PatternBackground is { } background ? $"<bgColor rgb=\"{Argb(background)}\"/>" : "")}</patternFill></fill>""";
            return $"""<fill><patternFill patternType="solid"><fgColor rgb="{Argb(style.Fill ?? "#FFFFFF")}"/><bgColor indexed="64"/></patternFill></fill>""";
        }

        private string Font(CellStyle style) =>
            "<font>" + (style.Bold ? "<b/>" : "") + (style.Italic ? "<i/>" : "") + (style.Strike ? "<strike/>" : "") +
            (style.DoubleUnderline ? "<u val=\"double\"/>" : style.Underline ? "<u/>" : "") + (style.Script switch { > 0 => "<vertAlign val=\"superscript\"/>", < 0 => "<vertAlign val=\"subscript\"/>", _ => "" }) +
            string.Create(CultureInfo.InvariantCulture, $"<sz val=\"{FontSize(style.FontSize ?? _book.DefaultFontSize):0.##}\"/>") +
            (style.Color is { } color ? $"<color rgb=\"{Argb(color)}\"/>" : "") + $"""<name val="{Escape(FontName(style.FontName))}"/><family val="2"/></font>""";

        /// <summary>The font of a piece of rich text (rPr): whole, and what the cell has and the piece hasn't switched off.</summary>
        public string Run(CellStyle font, CellStyle cell)
        {
            static string Flag(string name, bool on, bool under) => on ? $"<{name}/>" : under ? $"<{name} val=\"0\"/>" : "";
            return "<rPr>" + $"""<rFont val="{Escape(FontName(font.FontName))}"/>""" + Flag("b", font.Bold, cell.Bold) + Flag("i", font.Italic, cell.Italic) + Flag("strike", font.Strike, cell.Strike) +
                (font.Color is { } color ? $"<color rgb=\"{Argb(color)}\"/>" : "") +
                string.Create(CultureInfo.InvariantCulture, $"<sz val=\"{FontSize(font.FontSize ?? _book.DefaultFontSize):0.##}\"/>") +
                (font.DoubleUnderline ? "<u val=\"double\"/>" : font.Underline ? "<u/>" : cell.Underline ? "<u val=\"none\"/>" : "") +
                (font.Script switch { > 0 => "<vertAlign val=\"superscript\"/>", < 0 => "<vertAlign val=\"subscript\"/>", _ => cell.Script != 0 ? "<vertAlign val=\"baseline\"/>" : "" }) + "</rPr>";
        }

        private static double FontSize(double points) => double.IsFinite(points) ? Math.Clamp(points, 1, 409) : 11;

        /// <summary>A font's name as Excel takes it: at most 31 characters.</summary>
        private string FontName(string? name)
        {
            var clean = new string([.. (name ?? _book.DefaultFontName).Where(ch => ch >= ' ')]).Trim();
            return clean.Length == 0 ? "Calibri" : clean.Length > 31 ? clean[..31] : clean;
        }

        private static string Side(string name, CellBorder border) =>
            border.IsVisible ? $"<{name} style=\"{(XlsWriter.BorderStyles.ContainsKey(border.Style) ? border.Style : "thin")}\"><color rgb=\"{Argb(border.Color ?? "#000000")}\"/></{name}>" : $"<{name}/>";

        /// <summary>"#1F4E79" → "FF1F4E79".</summary>
        public static string Argb(string color) => "FF" + color.TrimStart('#').ToUpperInvariant();

        private static int Add(List<string> list, string xml)
        {
            var index = list.IndexOf(xml);
            if (index >= 0)
                return index;
            list.Add(xml);
            return list.Count - 1;
        }
    }
}
