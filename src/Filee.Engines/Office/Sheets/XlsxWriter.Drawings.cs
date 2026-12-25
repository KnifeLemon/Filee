// The pictures, shapes and charts on the sheets of the XLSX writer: one drawing part per sheet (ECMA-376 Part 1, 20.5),
// with the pictures that are cells' values first and what lies over the cells after them, from back to front.
//
// A drawing is anchored to the cells the workbook has it at: one that moves and sizes with its cells between two of
// them, others at one with their size. A drawing turned to its side is anchored by the box it covers, as Excel does. A
// group's members stand on their own. Shapes keep their preset with its adjust values, or their outline as a:custGeom;
// their fill, line and text are written as they were read, colours resolved. Charts are written by OoxmlChartWriter and
// follow the workbook's cells (SheetCharts); one of a kind it doesn't write is a picture of itself.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using Filee.Engines.Charts;
using Filee.Engines.Odf.Draw;
using Filee.Engines.Slides;
using SkiaSharp;

namespace Filee.Engines.Office.Sheets;

internal static partial class XlsxWriter
{
    private const string DrawingNs = "http://schemas.openxmlformats.org/drawingml/2006/main";

    /// <summary>The drawing of one sheet: its content and what it refers to, rId1 the first.</summary>
    private sealed record DrawingPart(string Xml, List<(string Type, string Target)> Relationships);

    /// <summary>The chart parts of the package ("xl/charts/chart1.xml" the first).</summary>
    private sealed class ChartParts
    {
        public List<string> Parts { get; } = [];

        /// <summary>The name of the part a chart is added as.</summary>
        public string Add(string xml)
        {
            Parts.Add(xml);
            return string.Create(CultureInfo.InvariantCulture, $"chart{Parts.Count}.xml");
        }

        public void Write(ZipArchive zip)
        {
            for (var i = 0; i < Parts.Count; i++)
                Add(zip, string.Create(CultureInfo.InvariantCulture, $"xl/charts/chart{i + 1}.xml"), """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""" + Parts[i]);
        }

        private static void Add(ZipArchive zip, string name, string content) => XlsxWriter.Add(zip, name, content);
    }

    /// <summary>The drawing part of a sheet, or null for one without anything over its cells.</summary>
    /// <param name="names">The sheets' names in the file by the workbook's.</param>
    /// <param name="digit">The width of the default font's digits in pixels.</param>
    private static DrawingPart? Drawing(Workbook book, Worksheet sheet, CellPictureFiles pictures, ChartParts charts, IReadOnlyDictionary<string, string> names, int digit)
    {
        var relationships = new List<(string Type, string Target)>();
        var sb = new StringBuilder();
        var count = 0;
        string Relate(string type, string target)
        {
            var at = relationships.IndexOf((type, target));
            if (at < 0)
            {
                at = relationships.Count;
                relationships.Add((type, target));
            }
            return string.Create(CultureInfo.InvariantCulture, $"rId{at + 1}");
        }
        string Image(string file) => Relate("image", "../media/" + file);

        foreach (var (row, column, cell) in sheet.Pictures())
        {
            var relationship = Image(pictures.Name(cell.Picture!));
            var box = cell.Picture!.PlaceIn(sheet, row, column, cell.Style);
            count++;
            sb.Append("<xdr:oneCellAnchor>").Append(Marker("from", row, column, box.Left, box.Top))
                .Append(CultureInfo.InvariantCulture, $"<xdr:ext cx=\"{Emu(box.Width)}\" cy=\"{Emu(box.Height)}\"/><xdr:pic><xdr:nvPicPr><xdr:cNvPr id=\"{count + 1}\" name=\"Picture {count}\"/><xdr:cNvPicPr><a:picLocks noChangeAspect=\"1\"/></xdr:cNvPicPr></xdr:nvPicPr>")
                .Append(CultureInfo.InvariantCulture, $"<xdr:blipFill><a:blip r:embed=\"{relationship}\"/><a:stretch><a:fillRect/></a:stretch></xdr:blipFill>")
                .Append(CultureInfo.InvariantCulture, $"<xdr:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{Emu(box.Width)}\" cy=\"{Emu(box.Height)}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></xdr:spPr></xdr:pic><xdr:clientData/></xdr:oneCellAnchor>");
        }

        var places = sheet.Drawings.Count == 0 ? null : new SheetDrawingPlaces(sheet, digit);
        foreach (var drawing in sheet.Drawings)
        {
            var box = places!.Of(drawing);
            var id = count + 2;
            var written = drawing switch
            {
                SheetPicture picture => Picture(picture, box, id, pictures, Image),
                SheetShape shape => Shape(book, sheet, shape, box, id, pictures, Image, names),
                SheetChart chart => Chart(book, sheet, chart, box, id, pictures, Image, names, xml => Relate("chart", "../charts/" + charts.Add(xml))),
                _ => null,
            };
            if (written is null)
            {
                book.LeaveOut(drawing switch { SheetPicture => SpreadsheetConverter.PicturesPart, SheetChart => SpreadsheetConverter.ChartsPart, _ => SpreadsheetConverter.ShapesPart });
                continue;
            }
            count++;
            Anchor(sb, drawing, box, places, written);
        }
        return count == 0 ? null : new DrawingPart($"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><xdr:wsDr xmlns:xdr="http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing" xmlns:a="{DrawingNs}" xmlns:r="{RelationshipsNs}">{sb}</xdr:wsDr>""", relationships);
    }

    /// <summary>The relationships part of a drawing.</summary>
    private static string DrawingRelationships(DrawingPart drawing) =>
        Relationships(string.Concat(drawing.Relationships.Select((r, n) => $"""<Relationship Id="rId{n + 1}" Type="{RelationshipsNs}/{r.Type}" Target="{r.Target}"/>""")));

    // ───────────────────────── Anchors ─────────────────────────

    /// <summary>Points in EMU, within what Excel's coordinates hold.</summary>
    private static long Emu(double points) => double.IsFinite(points) ? (long)Math.Round(Math.Clamp(points * 12700, -2_000_000_000, 2_000_000_000)) : 0;

    private static string Marker(string name, int row, int column, double x, double y) => string.Create(CultureInfo.InvariantCulture,
        $"<xdr:{name}><xdr:col>{column}</xdr:col><xdr:colOff>{Math.Max(0, Emu(x))}</xdr:colOff><xdr:row>{row}</xdr:row><xdr:rowOff>{Math.Max(0, Emu(y))}</xdr:rowOff></xdr:{name}>");

    /// <summary>An object in the anchor its drawing has.</summary>
    private static void Anchor(StringBuilder sb, SheetDrawing drawing, SheetDrawingPlaces.Box box, SheetDrawingPlaces places, string content)
    {
        var client = drawing.NotPrinted ? "<xdr:clientData fPrintsWithSheet=\"0\"/>" : "<xdr:clientData/>";
        // Excel anchors a drawing on its side by the box it covers.
        var side = SheetDrawingPlaces.IsQuarter(drawing.Rotation);
        var anchor = side ? box.Swapped : box;
        if (drawing.To is { } to)
        {
            var own = drawing.Part is null && side == places.IsSideways(drawing);
            var (row, column, x, y) = own ? (drawing.Row, drawing.Column, drawing.OffsetX, drawing.OffsetY) : places.Cell(anchor.X, anchor.Y);
            var (bottom, right, x2, y2) = own ? to : places.Cell(anchor.X + anchor.Width, anchor.Y + anchor.Height);
            sb.Append(drawing.KeepsSize ? "<xdr:twoCellAnchor editAs=\"oneCell\">" : "<xdr:twoCellAnchor>").Append(Marker("from", row, column, x, y)).Append(Marker("to", bottom, right, x2, y2))
                .Append(content).Append(client).Append("</xdr:twoCellAnchor>");
            return;
        }
        var from = places.Cell(anchor.X, anchor.Y);
        sb.Append("<xdr:oneCellAnchor>").Append(Marker("from", from.Row, from.Column, from.X, from.Y))
            .Append(CultureInfo.InvariantCulture, $"<xdr:ext cx=\"{Math.Max(0, Emu(anchor.Width))}\" cy=\"{Math.Max(0, Emu(anchor.Height))}\"/>")
            .Append(content).Append(client).Append("</xdr:oneCellAnchor>");
    }

    /// <summary>xdr:cNvPr: the object's number, name, description and whether it is hidden.</summary>
    private static string Properties(SheetDrawing drawing, int id, string kind) => string.Create(CultureInfo.InvariantCulture,
        $"<xdr:cNvPr id=\"{id}\" name=\"{Escape(drawing.Name ?? $"{kind} {id - 1}")}\"{(drawing.Description is { } text ? $" descr=\"{Escape(text)}\"" : "")}{(drawing.Hidden ? " hidden=\"1\"" : "")}/>");

    private static string Transform(SheetDrawing drawing, SheetDrawingPlaces.Box box) => string.Create(CultureInfo.InvariantCulture,
        $"<a:xfrm{(PptxDeckWriter.Angle(drawing.Rotation) is not 0 and var angle ? $" rot=\"{angle}\"" : "")}{(drawing.FlipH ? " flipH=\"1\"" : "")}{(drawing.FlipV ? " flipV=\"1\"" : "")}><a:off x=\"{Math.Max(0, Emu(box.X))}\" y=\"{Math.Max(0, Emu(box.Y))}\"/><a:ext cx=\"{Math.Max(0, Emu(box.Width))}\" cy=\"{Math.Max(0, Emu(box.Height))}\"/></a:xfrm>");

    // ───────────────────────── Objects ─────────────────────────

    /// <summary>A picture; null for a file Excel doesn't show.</summary>
    private static string? Picture(SheetPicture picture, SheetDrawingPlaces.Box box, int id, CellPictureFiles pictures, Func<string, string> image)
    {
        if (pictures.Name(picture.Data) is not { } file)
            return null;
        var (left, top, right, bottom) = picture.Crop;
        var crop = picture.Crop == default ? "" : $"<a:srcRect {PptxDeckWriter.Insets(new SKRect((float)left, (float)top, (float)right, (float)bottom))}/>";
        return $"<xdr:pic><xdr:nvPicPr>{Properties(picture, id, "Picture")}<xdr:cNvPicPr><a:picLocks noChangeAspect=\"1\"/></xdr:cNvPicPr></xdr:nvPicPr>" +
            $"<xdr:blipFill><a:blip r:embed=\"{image(file)}\"/>{crop}<a:stretch><a:fillRect/></a:stretch></xdr:blipFill>" +
            $"<xdr:spPr>{Transform(picture, box)}<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></xdr:spPr></xdr:pic>";
    }

    /// <summary>A chart as a chart part, or as a picture of itself; null when neither can be made.</summary>
    /// <param name="add">Adds a chart part and gives its relationship.</param>
    private static string? Chart(Workbook book, Worksheet sheet, SheetChart chart, SheetDrawingPlaces.Box box, int id, CellPictureFiles pictures, Func<string, string> image,
        IReadOnlyDictionary<string, string> names, Func<string, string> add)
    {
        if (!OoxmlChartWriter.CanWrite(chart.Chart))
        {
            if (SheetSlides.Drawn(chart, box) is not { } drawn || Picture(drawn, box, id, pictures, image) is not { } picture)
                return null;
            book.LeaveOut(SheetCharts.PicturedPart);
            return picture;
        }
        var cells = SheetCharts.Cells(book, sheet, chart.Chart, names, (name, range) => SheetLinks.Quote(name) + "!" + SheetLinks.Fixed(range));
        if (SheetCharts.Lost(cells))
            book.LeaveOut(SheetCharts.CopiedPart);
        return $"<xdr:graphicFrame macro=\"\"><xdr:nvGraphicFramePr>{Properties(chart, id, "Chart")}<xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr><xdr:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/></xdr:xfrm>" +
            $"<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/chart\"><c:chart xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" r:id=\"{add(OoxmlChartWriter.Xml(chart.Chart, cells))}\"/></a:graphicData></a:graphic></xdr:graphicFrame>";
    }

    private static string Shape(Workbook book, Worksheet sheet, SheetShape shape, SheetDrawingPlaces.Box box, int id, CellPictureFiles pictures, Func<string, string> image,
        IReadOnlyDictionary<string, string> names)
    {
        string geometry;
        if (shape.Geometry is { } outline)
        {
            var own = outline(box.Width, box.Height);
            geometry = PptxDeckWriter.Custom(own.Paths, (float)box.Width, (float)box.Height, own.TextRect, 1);
        }
        else
        {
            // A name the format doesn't have: a rectangle.
            var preset = PresetShapes.Known(shape.Preset) ? shape.Preset : "rect";
            var adjust = string.Concat((shape.Adjust ?? new Dictionary<string, string>()).Select(a => $"<a:gd name=\"{Escape(a.Key)}\" fmla=\"{Escape(a.Value)}\"/>"));
            geometry = $"<a:prstGeom prst=\"{Escape(preset)}\">{(adjust.Length == 0 ? "<a:avLst/>" : $"<a:avLst>{adjust}</a:avLst>")}</a:prstGeom>";
        }
        var fill = shape.Fill is { } color ? $"<a:solidFill>{PptxDeckWriter.Color(color)}</a:solidFill>" : "<a:noFill/>";
        if (shape.Picture is { } picture)
        {
            if (pictures.Name(picture.Image.Data) is { } file)
                fill = PptxDeckWriter.BlipFill("a:blipFill", picture, image(file), 1).Replace("rotWithShape=\"1\"", shape.PictureUpright ? "rotWithShape=\"0\"" : "rotWithShape=\"1\"", StringComparison.Ordinal);
            else
                book.LeaveOut(SpreadsheetConverter.PicturesPart);
        }
        else if (shape.Gradient is { Stops.Count: > 0 } gradient)
        {
            fill = PptxDeckWriter.Gradient(gradient);
        }
        var line = shape.Line is { } stroke
            ? string.Create(CultureInfo.InvariantCulture, $"<a:ln w=\"{Math.Clamp(Emu(shape.LineWidth), 0, 20_116_800)}\"><a:solidFill>{PptxDeckWriter.Color(stroke)}</a:solidFill>{PptxDeckWriter.Dash(shape.Dash)}{PptxDeckWriter.End("headEnd", shape.Head)}{PptxDeckWriter.End("tailEnd", shape.Tail)}</a:ln>")
            : "<a:ln><a:noFill/></a:ln>";
        var link = shape.TextLink is { } reference && SheetLinks.Place(book, sheet, reference.TrimStart('='), names) is var (target, cells)
            ? SheetLinks.Quote(target) + "!" + SheetLinks.Fixed(cells with { Bottom = cells.Top, Right = cells.Left }) : "";
        return $"<xdr:sp macro=\"\" textlink=\"{Escape(link)}\"><xdr:nvSpPr>{Properties(shape, id, shape.Text is not null && shape.Preset == "rect" ? "TextBox" : "Shape")}<xdr:cNvSpPr/></xdr:nvSpPr>" +
            $"<xdr:spPr>{Transform(shape, box)}{geometry}{fill}{line}</xdr:spPr>{(shape.Text is { } text ? TextBody(book, text) : "")}</xdr:sp>";
    }

    // ───────────────────────── Text ─────────────────────────

    private static string TextBody(Workbook book, ShapeText text)
    {
        var (left, top, right, bottom) = text.Insets;
        var vertical = text.Flow switch
        {
            ShapeTextFlow.Down => " vert=\"vert\"",
            ShapeTextFlow.Up => " vert=\"vert270\"",
            ShapeTextFlow.EastAsian => " vert=\"eaVert\"",
            ShapeTextFlow.Stacked => " vert=\"wordArtVert\"",
            _ => "",
        };
        var anchor = text.Anchor switch { CellVerticalAlign.Top => "t", CellVerticalAlign.Bottom => "b", _ => "ctr" };
        var sb = new StringBuilder("<xdr:txBody>");
        sb.Append(CultureInfo.InvariantCulture, $"<a:bodyPr{vertical} wrap=\"{(text.Wrap ? "square" : "none")}\" lIns=\"{Emu(left)}\" tIns=\"{Emu(top)}\" rIns=\"{Emu(right)}\" bIns=\"{Emu(bottom)}\" anchor=\"{anchor}\"/><a:lstStyle/>");
        var numbers = new Dictionary<int, (string Scheme, int Start, int Value)>(); // of each level, by its indent
        foreach (var paragraph in text.Paragraphs)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<a:p><a:pPr marL=\"{Math.Clamp(Emu(paragraph.Left), 0, 51_206_400)}\" indent=\"{Math.Clamp(Emu(paragraph.Indent), -51_206_400, 51_206_400)}\" algn=\"{paragraph.Align switch { CellAlign.Center => "ctr", CellAlign.Right => "r", _ => "l" }}\">");
            if (paragraph.LineHeight is { } exact)
                sb.Append(CultureInfo.InvariantCulture, $"<a:lnSpc><a:spcPts val=\"{(int)Math.Clamp(Math.Round(exact * 100), 0, 158_400)}\"/></a:lnSpc>");
            else if (Math.Abs(paragraph.LineSpacing - 1) > 0.001)
                sb.Append($"<a:lnSpc><a:spcPct val=\"{PptxDeckWriter.Share(paragraph.LineSpacing, 0.1, 10)}\"/></a:lnSpc>");
            if (paragraph.Bullet is { } bullet)
            {
                if (Color(bullet.Color ?? text.Font.Color) is { } shade)
                    sb.Append($"<a:buClr>{shade}</a:buClr>");
                if (bullet.FontSize is { } size)
                    sb.Append(CultureInfo.InvariantCulture, $"<a:buSzPts val=\"{Hundredths(size)}\"/>");
                if (Numbering(book, text, paragraph, numbers) is { } numbering)
                {
                    sb.Append(numbering);
                }
                else
                {
                    if (bullet.FontName is { Length: > 0 } face)
                        sb.Append($"<a:buFont typeface=\"{Escape(face)}\"/>");
                    sb.Append($"<a:buChar char=\"{Escape(bullet.Text)}\"/>");
                }
            }
            else
            {
                sb.Append("<a:buNone/>");
            }
            sb.Append("</a:pPr>");
            foreach (var run in paragraph.Runs)
            {
                var lines = run.Text.Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    if (i > 0)
                        sb.Append("<a:br>").Append(RunProperties("rPr", book, text.Font, run)).Append("</a:br>");
                    if (lines[i].Length > 0)
                        sb.Append("<a:r>").Append(RunProperties("rPr", book, text.Font, run)).Append($"<a:t>{Escape(lines[i])}</a:t></a:r>");
                }
            }
            sb.Append(RunProperties("endParaRPr", book, text.Font, paragraph.Runs.LastOrDefault() ?? new CellRun(""))).Append("</a:p>");
        }
        if (text.Paragraphs.Count == 0)
            sb.Append("<a:p/>");
        return sb.Append("</xdr:txBody>").ToString();
    }

    /// <summary>a:buAutoNum of a paragraph whose bullet is a number, or null. Numbers that go on have the start of the first.</summary>
    /// <param name="numbers">The last number of each level, by its indent.</param>
    private static string? Numbering(Workbook book, ShapeText text, ShapeParagraph paragraph, Dictionary<int, (string Scheme, int Start, int Value)> numbers)
    {
        var level = (int)Math.Round(paragraph.Left);
        foreach (var deeper in numbers.Keys.Where(l => l > level).ToList())
            numbers.Remove(deeper);
        var before = numbers.TryGetValue(level, out var last) ? last : default((string Scheme, int Start, int Value)?);
        static string Format(string scheme) => scheme.StartsWith("arabic", StringComparison.Ordinal) ? "1" : scheme.StartsWith("alphaLc", StringComparison.Ordinal) ? "a"
            : scheme.StartsWith("alphaUc", StringComparison.Ordinal) ? "A" : scheme.StartsWith("romanLc", StringComparison.Ordinal) ? "i" : "I";
        if (OdpWriter.FindLabel(SheetSlides.Paragraph(book, text.Font, paragraph)) is not { NumberFormat: not null } found)
        {
            numbers.Remove(level);
            return null;
        }
        var label = OdpWriter.Numbered(found, before is { } b ? (Format(b.Scheme), b.Value) : null);
        var scheme = label.NumberFormat switch { "a" => "alphaLc", "A" => "alphaUc", "i" => "romanLc", "I" => "romanUc", _ => "arabic" }
            + (label.Prefix.Length > 0 ? "ParenBoth" : label.Suffix switch { ")" => "ParenR", "." => "Period", _ => "Plain" });
        if (label.Value is < 1 or > 32767)
            return null;
        var start = before is { } previous && previous.Scheme == scheme && previous.Value + 1 == label.Value ? previous.Start : label.Value;
        numbers[level] = (scheme, start, label.Value);
        return string.Create(CultureInfo.InvariantCulture, $"<a:buAutoNum type=\"{scheme}\"{(start == 1 ? "" : $" startAt=\"{start}\"")}/>");
    }

    private static int Hundredths(double points) => (int)Math.Clamp(Math.Round(points * 100), 100, 400_000);

    private static string? Color(string? color) => color is not null && SKColor.TryParse(color, out var value) ? PptxDeckWriter.Color(value) : null;

    /// <summary>A run's font: its own over the shape's over the workbook's.</summary>
    private static string RunProperties(string element, Workbook book, CellStyle font, CellRun run)
    {
        var face = Escape(run.FontName ?? font.FontName ?? book.DefaultFontName);
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"<a:{element} lang=\"en-US\" sz=\"{Hundredths(run.FontSize ?? font.FontSize ?? book.DefaultFontSize)}\" b=\"{(run.Bold ?? font.Bold ? 1 : 0)}\" i=\"{(run.Italic ?? font.Italic ? 1 : 0)}\" u=\"{(run.Underline ?? font.Underline ? "sng" : "none")}\" strike=\"{(run.Strike ?? font.Strike ? "sngStrike" : "noStrike")}\"");
        if (run.Script is not (null or 0) and var script)
            sb.Append(script > 0 ? " baseline=\"30000\"" : " baseline=\"-25000\"");
        return sb.Append($"><a:solidFill>{Color(run.Color ?? font.Color) ?? PptxDeckWriter.Color(SKColors.Black)}</a:solidFill><a:latin typeface=\"{face}\"/><a:ea typeface=\"{face}\"/><a:cs typeface=\"{face}\"/></a:{element}>").ToString();
    }
}
