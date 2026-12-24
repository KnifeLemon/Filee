// What the sheet printer doesn't draw, named before a workbook is printed: SheetPrintConverter hands such a workbook to
// LibreOffice when it is installed, and otherwise prints it and says what was left out.
//
// Only what prints is looked at: visible sheets, and drawings not set to stay off the printout.
//  * XLSX: a visible chart sheet whose chart ChartReader doesn't draw, or with pictures or shapes over its chart
//    ("charts", ...); in each visible worksheet's drawing what XlsxDrawing leaves out (charts
//    ChartReader doesn't draw, SmartArt, embedded objects, ink, freeform shapes, ...); form controls
//    (ctrlProp parts, or legacy VML controls); embedded OLE objects. Comments are printed when the page setup asks for
//    them (SheetComments) and are left out of the check.
//  * XLSB: the same relationships as XLSX (a chart sheet's drawing is the one its binary part relates to); the
//    visible sheets come from the binary workbook part.
//  * XLS: the reader takes charts (BiffChartReader) and no other drawing, so every other object of a visible sheet is
//    named by its OBJ record's type (pictures, text boxes, shapes, form controls; comments aside), as are charts and
//    chart sheets BiffChartReader doesn't read.
//  * ODS: the reader takes charts OdfChartReader draws (with their frames' replacement pictures) and the pictures and
//    shapes OdsDrawing draws; other charts and embedded objects, and what OdsDrawing leaves out (arcs, connectors, form
//    controls, SVG pictures, hatch fills, ...) of a visible table are named.
//  * Conditional formats and sparklines are found in the workbook once it is read (LeftOut), so the sheets aren't
//    parsed twice: rules ConditionalFormatting can't apply and sparklines SparklineLook can't draw, where they reach
//    cells that print.
// The parts are read within DocumentLimits; a file that can't be read gets no answer here (null), and the printer
// then refuses it with the reader's own reason.

using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Engines.Documents;
using Filee.Engines.Office.Ooxml;

namespace Filee.Engines.Office.Sheets;

internal static partial class SheetCapabilities
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private const string OdfOffice = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private const string OdfTable = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private const string OdfStyle = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";
    private const string OdfDraw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    private const string XLink = "http://www.w3.org/1999/xlink";
    private static readonly XNamespace Manifest = "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0";

    /// <summary>Bytes of a legacy VML drawing looked through at most (they hold comments and controls: kilobytes).</summary>
    private const long MaxVmlBytes = 16L * 1024 * 1024;

    /// <summary>The first thing in the workbook the sheet printer doesn't draw; null when it draws everything (or can't read the file).</summary>
    /// <param name="format">Format id: xlsx, xlsm, xltx, xlsb, xls, xlt, ods, ots, fods or sxc.</param>
    public static string? FirstUnsupported(string path, string format)
    {
        try
        {
            return format switch
            {
                "xlsx" or "xlsm" or "xltx" => Xlsx(path),
                // An Excel 97–2003 workbook with an .xlsb name is read as one (XlsbReader).
                XlsbReader.Format => IsZip(path) ? Xlsb(path) : XlsLayout.FirstObject(path),
                // Web apps often save XLSX with an .xls name; the XLSX reader reads those (XlsReader).
                "xls" or "xlt" => IsZip(path) ? Xlsx(path) : XlsLayout.FirstObject(path),
                "ods" or "ots" => Ods(path),
                // A flat file is looked through as the package it splits into.
                "fods" => Odf.OdfVariants.Read(path, "fods", Path.GetTempPath(), Ods),
                "sxc" => Odf.OdfVariants.Read(path, "sxc", Path.GetTempPath(), Ods),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or XmlException or ConversionRefusedException)
        {
            // A damaged or hostile file: the conversion stops with the reader's own message.
            return null;
        }
    }

    /// <summary>What the printer won't draw of the cells of <paramref name="book"/>: conditional formats and sparklines.</summary>
    public static SheetLeftOut LeftOut(Workbook book, DateTime? now = null)
    {
        var result = default(SheetLeftOut);
        foreach (var sheet in book.Sheets.Where(s => s.ConditionalFormats.Count > 0 || s.Sparklines.Count > 0))
        {
            // The printed cells before the pages are laid out: the print area, else the used range.
            if (sheet.PrintArea.Count > 0)
            {
                result += Of(sheet, new CellRange(sheet.PrintArea.Min(a => a.Top), sheet.PrintArea.Min(a => a.Left),
                    sheet.PrintArea.Max(a => a.Bottom), sheet.PrintArea.Max(a => a.Right)));
            }
            else
            {
                var used = sheet.UsedRange();
                foreach (var cell in sheet.Sparklines.Select(s => new CellRange(s.Row, s.Column, s.Row, s.Column)))
                    used = used is { } u ? u.Union(cell) : cell;
                if (used is { } area)
                    result += Of(sheet, area);
            }
        }
        return result;

        SheetLeftOut Of(Worksheet sheet, CellRange area) =>
            new(new ConditionalFormatting(sheet, book, now ?? DateTime.Now).CountLeftOut(area), SparklineLook.Of(sheet, book, area).LeftOut);
    }

    private static bool IsZip(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> head = stackalloc byte[2];
        return stream.ReadAtLeast(head, 2, throwOnEndOfStream: false) == 2 && head[0] == (byte)'P' && head[1] == (byte)'K';
    }

    // ───────────────────────── XLSX ─────────────────────────

    private static string? Xlsx(string path)
    {
        using var package = new OpcPackage(path, DocumentLimits.Default);
        var workbookPath = package.MainPartPath ?? "xl/workbook.xml";
        if (package.Part(workbookPath)?.Root is not { } workbook)
            return null;
        var theme = package.TargetOfType(workbookPath, "/theme") is { } themePath ? package.Part(themePath)?.Root : null;
        var relationships = package.Relationships(workbookPath);
        foreach (var sheet in workbook.Element(S + "sheets")?.Elements(S + "sheet") ?? [])
        {
            if ((string?)sheet.Attribute("state") is "hidden" or "veryHidden")
                continue;
            if (SheetFeature(package, relationships, (string?)sheet.Attribute(R + "id"), theme) is { } feature)
                return feature;
        }
        return null;
    }

    private static string? Xlsb(string path)
    {
        using var package = new OpcPackage(path, DocumentLimits.Default);
        var workbookPath = package.MainPartPath ?? "xl/workbook.bin";
        if (workbookPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            return Xlsx(path); // an XLSX with an .xlsb name (XlsbReader)
        var theme = package.TargetOfType(workbookPath, "/theme") is { } themePath ? package.Part(themePath)?.Root : null;
        var relationships = package.Relationships(workbookPath);
        foreach (var sheet in XlsbReader.ListSheets(package, workbookPath, DocumentLimits.Default))
        {
            if (sheet.State == 0 && SheetFeature(package, relationships, sheet.RelationshipId, theme) is { } feature)
                return feature;
        }
        return null;
    }

    /// <summary>What a visible sheet holds that the printer doesn't draw, from its relationships, without reading its cells.</summary>
    private static string? SheetFeature(OpcPackage package, Dictionary<string, OpcRelationship> relationships, string? id, XElement? theme)
    {
        if (id is null || !relationships.TryGetValue(id, out var relationship) || relationship.External)
            return null;
        if (relationship.Type.EndsWith("/chartsheet", StringComparison.Ordinal))
            return ChartSheet(package, relationship.Target, theme);
        if (!relationship.Type.EndsWith("/worksheet", StringComparison.Ordinal))
            return null;
        foreach (var part in package.Relationships(relationship.Target).Values.Where(r => !r.External))
        {
            var feature = part.Type switch
            {
                var type when type.EndsWith("/drawing", StringComparison.Ordinal) => XlsxDrawing.Read(package, part.Target, theme, read: false).FirstLeftOut,
                var type when type.EndsWith("/ctrlProp", StringComparison.Ordinal) => "form controls",
                var type when type.EndsWith("/oleObject", StringComparison.Ordinal) || type.EndsWith("/package", StringComparison.Ordinal) => "embedded objects",
                var type when type.EndsWith("/vmlDrawing", StringComparison.Ordinal) => Vml(package, part.Target),
                _ => null,
            };
            if (feature is not null)
                return feature;
        }
        return null;
    }

    /// <summary>What of a chart sheet isn't printed: its chart when ChartReader doesn't draw it, or what is placed over it.</summary>
    private static string? ChartSheet(OpcPackage package, string part, XElement? theme)
    {
        string? drawing;
        if (part.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            drawing = package.TargetOfType(part, "/drawing"); // an XLSB chart sheet's records name the same relationship
        else if (package.Part(part)?.Root is { } xml)
            drawing = package.Target(part, (string?)xml.Element(S + "drawing")?.Attribute(R + "id"));
        else
            return "charts";
        if (drawing is null)
            return "charts";
        return XlsxDrawing.ChartSheet(package, drawing, theme).LeftOut;
    }

    /// <summary>
    /// Form controls of a legacy VML drawing (x:ClientData of a type other than a comment's note or a picture's).
    /// VML is often not well-formed XML, so its text is searched rather than parsed.
    /// </summary>
    private static string? Vml(OpcPackage package, string part)
    {
        if (package.Bytes(part, MaxVmlBytes) is not { } bytes)
            return null;
        foreach (Match match in ObjectType().Matches(Encoding.UTF8.GetString(bytes)))
        {
            if (match.Groups[1].Value is not ("Note" or "Pict"))
                return "form controls";
        }
        return null;
    }

    [GeneratedRegex("ObjectType\\s*=\\s*[\"']([A-Za-z]+)[\"']")]
    private static partial Regex ObjectType();

    // ───────────────────────── ODS ─────────────────────────

    private static string? Ods(string path)
    {
        using var zip = DocumentPackage.Open(path, DocumentLimits.Default, () => new InvalidDataException("The file is not an OpenDocument spreadsheet (no ZIP)."));
        if (zip.GetEntry("content.xml") is not { } content)
            return null;
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 0,
            MaxCharactersInDocument = DocumentLimits.Default.MaxPartBytes,
            IgnoreWhitespace = true,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };
        // Graphic styles say how shapes are filled (a gradient isn't drawn): the named ones and the default from styles.xml,
        // the automatic ones from content.xml before its body.
        XNamespace odfStyle = OdfStyle;
        var graphics = new Dictionary<string, XElement>(StringComparer.Ordinal);
        XElement? defaultGraphic = null;
        if (zip.GetEntry("styles.xml") is { } stylesEntry)
        {
            foreach (var element in zip.LoadXml(stylesEntry).Root?.Elements().SelectMany(container => container.Elements()) ?? [])
            {
                if ((string?)element.Attribute(odfStyle + "family") != "graphic")
                    continue;
                if (element.Name == odfStyle + "default-style")
                    defaultGraphic = element;
                else if (element.Name == odfStyle + "style" && (string?)element.Attribute(odfStyle + "name") is { } graphicName)
                    graphics[graphicName] = element;
            }
        }
        var drawings = new OdsDrawing(zip, read: false, name => graphics.GetValueOrDefault(name), defaultGraphic);
        using var stream = zip.Open(content);
        using var reader = XmlReader.Create(stream, settings);
        // Table styles that hide their table (table:display="false"), from the automatic styles before the body.
        var hiddenStyles = new HashSet<string>(StringComparer.Ordinal);
        string? style = null;
        var body = false;
        // After skipping a hidden table the reader is already on the next node.
        var skipped = false;
        while (skipped ? !reader.EOF : reader.Read())
        {
            skipped = false;
            if (reader.NodeType != XmlNodeType.Element)
                continue;
            switch (reader.NamespaceURI, reader.LocalName)
            {
                case (OdfStyle, "style") when !body && reader.GetAttribute("family", OdfStyle) == "graphic":
                    {
                        var graphic = (XElement)XNode.ReadFrom(reader);
                        skipped = true;
                        if ((string?)graphic.Attribute(odfStyle + "name") is { } graphicName)
                            graphics[graphicName] = graphic;
                        break;
                    }
                case (OdfStyle, "style") when !body:
                    style = reader.GetAttribute("family", OdfStyle) == "table" ? reader.GetAttribute("name", OdfStyle) : null;
                    break;
                case (OdfStyle, "table-properties") when !body:
                    if (style is not null && reader.GetAttribute("display", OdfTable) == "false")
                        hiddenStyles.Add(style);
                    break;
                case (OdfOffice, "body"):
                    body = true;
                    break;
                case (OdfTable, "table") when body:
                    if (reader.GetAttribute("style-name", OdfTable) is { } name && hiddenStyles.Contains(name))
                    {
                        reader.Skip();
                        skipped = true;
                    }
                    break;
                case (OdfDraw, _) when body:
                    {
                        // The whole frame or shape: a chart drawn from its data takes its replacement picture with it.
                        var drawing = (XElement)XNode.ReadFrom(reader);
                        skipped = true;
                        if (Sheets.OdsDrawing.IsObjectFrame(drawing))
                        {
                            if (OdsFrame(zip, drawing) is { } inFrame)
                                return inFrame;
                        }
                        else
                        {
                            drawings.Read(drawing, 0, 0);
                            if (drawings.FirstLeftOut is { } feature)
                                return feature;
                        }
                        break;
                    }
            }
        }
        return null;
    }

    /// <summary>What a frame with an embedded object in a visible table holds that the printer doesn't draw: nothing for a chart OdfChartReader draws.</summary>
    private static string? OdsFrame(DocumentPackage zip, XElement frame)
    {
        XNamespace draw = OdfDraw;
        var chart = false;
        if (frame.Element(draw + "object") is { } embedded && DrawnChart(zip, (string?)embedded.Attribute((XNamespace)XLink + "href"), embedded, out chart))
            return null;
        foreach (var element in frame.DescendantsAndSelf().Where(e => e.Name.NamespaceName == OdfDraw))
        {
            var feature = element.Name.LocalName switch
            {
                "object" or "object-ole" => chart || IsChart(zip, (string?)element.Attribute((XNamespace)XLink + "href")) ? "charts" : "embedded objects",
                "image" => "pictures",
                "text-box" => "text boxes",
                "control" => "form controls",
                "plugin" or "applet" or "floating-frame" => "embedded objects",
                _ => null,
            };
            if (feature is not null)
                return feature;
        }
        return null;
    }

    /// <summary>Whether the object at <paramref name="href"/> (or inline in <paramref name="embedded"/>) is a chart OdfChartReader draws.</summary>
    /// <param name="chart">Whether the object is a chart, drawn or not.</param>
    private static bool DrawnChart(DocumentPackage zip, string? href, XElement embedded, out bool chart)
    {
        XNamespace office = OdfOffice;
        chart = false;
        if (embedded.Element(office + "document") is { } inline)
        {
            chart = Charts.OdfChartReader.IsChart(inline);
            return Charts.OdfChartReader.Read(inline).Chart is not null;
        }
        var folder = href?.Trim() is { } path && path.StartsWith("./", StringComparison.Ordinal) ? path[2..] : href?.Trim();
        folder = folder?.TrimEnd('/');
        if (string.IsNullOrEmpty(folder) || folder.Contains("..", StringComparison.Ordinal) || zip.GetEntry(folder + "/content.xml") is not { } content)
            return false;
        try
        {
            var root = zip.LoadXml(content).Root;
            chart = Charts.OdfChartReader.IsChart(root);
            var styles = zip.GetEntry(folder + "/styles.xml") is { } entry ? zip.LoadXml(entry).Root : null;
            return chart && Charts.OdfChartReader.Read(root, styles).Chart is not null;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    /// <summary>Whether the embedded object at <paramref name="href"/> ("./Object 1") is a chart, from the package manifest.</summary>
    private static bool IsChart(DocumentPackage zip, string? href)
    {
        if (href is null || zip.GetEntry("META-INF/manifest.xml") is not { } entry)
            return false;
        var folder = href.StartsWith("./", StringComparison.Ordinal) ? href[2..] : href;
        folder = folder.TrimEnd('/') + "/";
        return zip.LoadXml(entry).Root?.Elements(Manifest + "file-entry")
            .Any(e => (string?)e.Attribute(Manifest + "full-path") == folder
                && ((string?)e.Attribute(Manifest + "media-type"))?.EndsWith(".chart", StringComparison.Ordinal) == true) == true;
    }
}
