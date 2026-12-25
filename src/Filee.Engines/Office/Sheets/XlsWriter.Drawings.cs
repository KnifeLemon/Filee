// The pictures, shapes and charts on the sheets of the XLS writer, as OfficeArt objects (XlsObjects): the pictures that
// are cells' values first and what lies over the cells after them, from back to front.
//
// An object is anchored to the cells under its corners; one that doesn't size with its cells says so. A drawing turned
// to its side is anchored by the box it covers, as in XLSX. A group's members stand on their own.
//  * Pictures: one stored picture for all its copies (OfficeArtBlipStore), with crop, turn and mirroring.
//  * Shapes: as OfficeArt's own type where it surely looks the same (OfficeArtPresets), else as the outline Filee draws
//    (pVertices, pSegmentInfo), so that nothing depends on how adjust values are measured. A shape in several shades of
//    its fill (a cube, a can) has OfficeArt's type while it has no adjust values, and is a picture of itself otherwise,
//    with its text as the description.
//  * A picture fill that is cropped, shifted or recoloured is a picture of the fill, cut to the outline.
//  * Text: TXO holds one alignment for the whole text and no indents, line spacing or bullets: a bullet is put before
//    its paragraph as text, and the rest is counted.
//  * Charts are pictures of themselves.
// What lies beyond row 65,536 or column 256 is left out and counted.

using System.Globalization;
using Filee.Engines.Office.OfficeArt;
using Filee.Engines.Slides;
using SkiaSharp;
using static Filee.Engines.Office.OfficeArt.OfficeArtWriter;

namespace Filee.Engines.Office.Sheets;

internal static partial class XlsWriter
{
    // OfficeArt's shape types and FSP flags.
    private const int NotPrimitive = 0, PictureFrame = 75, TextBox = 202;
    private const int HasAnchorAndType = 0xA00;

    // Properties ([MS-ODRAW] 2.3) only the writer needs.
    private const int WrapText = 0x85, AnchorText = 0x87, TextFlow = 0x88, TextBooleans = 0xBF, ProtectionBooleans = 0x7F;
    private const int ShapePath = 0x144, Inscribe = 0x157, FillBackOpacity = 0x184, FillAngle = 0x18B, FillFocus = 0x18C, FillToLeft = 0x18D, FillShadeColors = 0x197;
    private const int LineOpacity = 0x1C1, LineDashing = 0x1CE, LineStartArrow = 0x1D0, LineStartWidth = 0x1D2, ShapeName = 0x380, ShapeDescription = 0x381;

    /// <summary>Points of a shape's outline at most: their number is 16 bits.</summary>
    private const int MaxVertices = 0xFFFF;

    /// <summary>The largest side of a shape its outline or picture is worked out for, in points.</summary>
    private const double MaxSide = 1_000_000;

    /// <summary>Runs of an object's text at most: the length of their array is 16 bits.</summary>
    private const int MaxTextRuns = 8_000;

    /// <summary>The objects over the cells of a sheet, those the file can't hold counted in <paramref name="book"/>.</summary>
    /// <param name="digit">The width of the default font's digits in pixels.</param>
    /// <param name="most">Objects at most.</param>
    private static List<XlsObject> Drawings(Workbook book, Worksheet sheet, int digit, Context context, OfficeArtBlipStore pictures, int most, CancellationToken cancellationToken)
    {
        var objects = new List<XlsObject>();
        var places = new SheetDrawingPlaces(sheet, digit);
        foreach (var (row, column, cell) in sheet.Pictures())
        {
            var box = cell.Picture!.PlaceIn(sheet, row, column, cell.Style);
            var at = new SheetPicture(cell.Picture.Data, row, column, box.Left, box.Top, box.Width, box.Height);
            if (objects.Count < most && Picture(at, places.Of(at), places, pictures) is { } picture)
                objects.Add(picture);
            else
                book.LeaveOut(SpreadsheetConverter.PicturesPart);
        }
        foreach (var drawing in sheet.Drawings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var box = places.Of(drawing);
            var written = objects.Count >= most ? null : drawing switch
            {
                SheetPicture picture => Picture(picture, box, places, pictures),
                SheetShape shape => Shape(book, shape, box, places, context, pictures),
                SheetChart chart => Chart(book, chart, box, places, pictures),
                _ => null,
            };
            if (written is not null)
                objects.Add(written);
            else
                book.LeaveOut(drawing switch { SheetPicture => SpreadsheetConverter.PicturesPart, SheetChart => SpreadsheetConverter.ChartsPart, _ => SpreadsheetConverter.ShapesPart });
        }
        return objects;
    }

    // ───────────────────────── Anchors ─────────────────────────

    /// <summary>The cells under the corners of a drawing; null for one that starts outside BIFF8's sheet.</summary>
    /// <param name="own">The drawing's own cells are taken where it has two; otherwise those under <paramref name="box"/>.</param>
    private static XlsAnchor? Anchor(SheetDrawing drawing, SheetDrawingPlaces.Box box, SheetDrawingPlaces places, bool own = true)
    {
        // As in XLSX, a drawing on its side is anchored by the box it covers.
        var side = SheetDrawingPlaces.IsQuarter(Turn(drawing));
        var anchor = side ? box.Swapped : box;
        var (x, y) = (Math.Max(0, Finite(anchor.X)), Math.Max(0, Finite(anchor.Y)));
        var cells = own && drawing.To is not null && drawing.Part is null && side == places.IsSideways(drawing);
        var (top, left, x1, y1) = cells ? (drawing.Row, drawing.Column, drawing.OffsetX, drawing.OffsetY) : places.Cell(x, y);
        var (bottom, right, x2, y2) = cells ? drawing.To!.Value : places.Cell(x + anchor.Width, y + anchor.Height);
        if (top is < 0 or >= MaxRows || left is < 0 or >= MaxColumns)
            return null;
        if (bottom >= MaxRows)
            (bottom, y2) = (MaxRows - 1, double.MaxValue);
        if (right >= MaxColumns)
            (right, x2) = (MaxColumns - 1, double.MaxValue);
        (bottom, right) = (Math.Max(bottom, top), Math.Max(right, left));
        double Width(int column) => places.Left(column + 1) - places.Left(column);
        double Height(int row) => places.Top(row + 1) - places.Top(row);
        static int Part(double offset, double size, int parts) => size > 0 && offset > 0 ? (int)Math.Clamp(Math.Round(offset / size * parts), 0, parts - 1) : 0;
        return new XlsAnchor(left, Part(x1, Width(left), 1024), top, Part(y1, Height(top), 256), right, Part(x2, Width(right), 1024), bottom, Part(y2, Height(bottom), 256),
            Moves: drawing.To is null || drawing.KeepsSize ? 2 : 0);
    }

    private static double Finite(double value) => double.IsFinite(value) ? value : 0;

    /// <summary>The turn of a drawing, from 0 to 360 degrees.</summary>
    private static double Turn(SheetDrawing drawing) => (Finite(drawing.Rotation) % 360 + 360) % 360;

    // ───────────────────────── Objects ─────────────────────────

    /// <summary>OBJ of an object: ftCmo (locked, printed or not), for a picture its format, the end.</summary>
    /// <param name="kind">ftCmo's type: 1 line, 2 rectangle, 3 oval, 6 text box, 8 picture, 0x1E another shape.</param>
    private static Func<int, int, byte[]> Object(int kind, SheetDrawing drawing, bool metafile = false) => (id, _) =>
    [
        .. U16(0x15), .. U16(0x12), .. U16(kind), .. U16(id), .. U16(drawing.NotPrinted ? 0x01 : 0x11), .. new byte[12],
        .. kind != 8 ? (byte[])[] : [.. U16(0x07), .. U16(2), .. U16(metafile ? 2 : 0xFFFF), .. U16(0x08), .. U16(2), .. U16(1)], // keeps its proportions
        .. new byte[4],
    ];

    /// <summary>What every object says of itself: its turn, name, description, and whether it shows and prints.</summary>
    private static OfficeArtPropertyTable Properties(SheetDrawing drawing)
    {
        static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : new string([.. text.Take(MaxText).Where(ch => ch != '\0' && !char.IsSurrogate(ch))]);
        var table = new OfficeArtPropertyTable();
        if (Turn(drawing) is not 0 and var turn)
            table.Fixed(OfficeArtProperties.Rotation, turn);
        if (Clean(drawing.Name) is { } name)
            table.Text(ShapeName, name);
        if (Clean(drawing.Description) is { } description)
            table.Text(ShapeDescription, description);
        if (drawing.Hidden)
            table.Flags(OfficeArtProperties.GroupBooleans, (1, true));
        if (drawing.NotPrinted)
            table.Flags(OfficeArtProperties.GroupBooleans, (0, false));
        return table;
    }

    private static int Flags(SheetDrawing drawing) => HasAnchorAndType | (drawing.FlipH ? (int)OfficeArtShape.FlipH : 0) | (drawing.FlipV ? (int)OfficeArtShape.FlipV : 0);

    /// <summary>A picture; null for a file no one draws, or one beyond the sheet.</summary>
    private static XlsObject? Picture(SheetPicture picture, SheetDrawingPlaces.Box box, SheetDrawingPlaces places, OfficeArtBlipStore pictures, bool own = true)
    {
        if (Anchor(picture, box, places, own) is not { } anchor || pictures.Use(picture.Data) is not (> 0 and var number))
            return null;
        var table = Properties(picture);
        table.Flags(ProtectionBooleans, (7, true)); // keeps its proportions
        table.Blip(OfficeArtProperties.Pib, number);
        var (left, top, right, bottom) = picture.Crop;
        foreach (var (pid, crop) in new[] { (OfficeArtProperties.CropFromTop, top), (OfficeArtProperties.CropFromBottom, bottom), (OfficeArtProperties.CropFromLeft, left), (OfficeArtProperties.CropFromRight, right) })
        {
            if (Finite(crop) != 0)
                table.Fixed(pid, Math.Clamp(crop, -100, 1));
        }
        table.Flags(OfficeArtProperties.FillBooleans, (4, false));
        table.Flags(OfficeArtProperties.LineBooleans, (3, false));
        return new XlsObject(PictureFrame, Flags(picture), table.ToRecord(), anchor, Object(8, picture, pictures.IsMetafile(number)));
    }

    /// <summary>A chart as a picture of itself; null when it can't be drawn.</summary>
    private static XlsObject? Chart(Workbook book, SheetChart chart, SheetDrawingPlaces.Box box, SheetDrawingPlaces places, OfficeArtBlipStore pictures)
    {
        if (Anchor(chart, box, places) is null || SheetSlides.Drawn(chart, box) is not { } drawn || Picture(drawn, box, places, pictures) is not { } picture)
            return null;
        book.LeaveOut(SheetCharts.PicturedPart);
        return picture;
    }

    private static XlsObject? Shape(Workbook book, SheetShape shape, SheetDrawingPlaces.Box box, SheetDrawingPlaces places, Context context, OfficeArtBlipStore pictures)
    {
        if (Anchor(shape, box, places) is not { } anchor)
            return null;
        var (width, height) = (Math.Min(box.Width, MaxSide), Math.Min(box.Height, MaxSide));
        var table = Properties(shape);
        var text = shape.Text is { } words ? Text(book, words, table, context) : null;
        if (shape.TextLink is not null)
            book.LeaveOut(SheetDrawingLosses.DetailsPart); // the text stays, but follows its cell no more

        // A name no format has: a rectangle.
        var preset = shape.Geometry is null && PresetShapes.Known(shape.Preset) ? shape.Preset : "rect";
        int type;
        if (shape.Geometry is null && OfficeArtPresets.Type(preset, width, height, shape.Adjust) is var (own, adjust))
        {
            type = own == 1 && text is not null ? TextBox : own;
            for (var i = 0; i < adjust.Length; i++)
                table.Set(OfficeArtPresets.Adjust + i, adjust[i]);
        }
        else if (Outline(shape, preset, width, height, text is not null, table))
        {
            type = NotPrimitive;
        }
        else if (shape.Geometry is null && shape.Adjust is not { Count: > 0 } && OfficeArtPresets.Shaded(preset) is { } shaded)
        {
            type = shaded;
        }
        else
        {
            book.LeaveOut(SheetDrawingLosses.DetailsPart);
            return SheetSlides.Drawn(book, shape, box) is var (drawn, around) ? Picture(drawn, around, places, pictures, own: false) : null;
        }

        Fill(book, shape, width, height, table, pictures);
        Line(book, shape, table);
        return new XlsObject(type, Flags(shape), table.ToRecord(), anchor, Object(type switch { 20 => 1, 1 => 2, 3 => 3, TextBox => 6, _ => 0x1E }, shape), text);
    }

    // ───────────────────────── Outlines ─────────────────────────

    /// <summary>
    /// Writes the outline Filee draws for a shape, in hundredths of a point; false when its parts are filled in different
    /// shades or it has too many points.
    /// </summary>
    private static bool Outline(SheetShape shape, string preset, double width, double height, bool hasText, OfficeArtPropertyTable table)
    {
        const double EmuPerPoint = 12700, Units = 100;
        var geometry = shape.Geometry is { } outline ? outline(width, height)
            : ShapeGeometry.Evaluate(PresetShapes.Find(preset)!, width * EmuPerPoint, height * EmuPerPoint, shape.Adjust, 1 / EmuPerPoint);
        var (vertices, segments) = (new List<byte[]>(), new List<byte[]>());
        static int Unit(double points) => (int)Math.Clamp(Math.Round(Finite(points) * Units), -1e9, 1e9);
        void Vertex(SKPoint point) => vertices.Add([.. U32(Unit(point.X)), .. U32(Unit(point.Y))]);
        void Segment(int segment) => segments.Add(U16(segment));
        try
        {
            if (geometry.Paths.Any(p => p.Fill is not (PathFill.None or PathFill.Normal)) && (shape.Fill ?? (shape.Gradient is null ? null : SKColors.Black)) is not null)
                return false;
            var points = new SKPoint[4];
            foreach (var path in geometry.Paths.Where(p => p.Fill != PathFill.None || p.Stroke))
            {
                using var iterator = path.Path.CreateRawIterator();
                var drawn = false;
                for (SKPathVerb verb; (verb = iterator.Next(points)) != SKPathVerb.Done && vertices.Count <= MaxVertices;)
                {
                    drawn = true;
                    switch (verb)
                    {
                        case SKPathVerb.Move:
                            Segment(0x4000);
                            Vertex(points[0]);
                            break;
                        case SKPathVerb.Line:
                            Segment(0x0001);
                            Vertex(points[1]);
                            break;
                        case SKPathVerb.Quad:
                            Quad(points[0], points[1], points[2]);
                            break;
                        case SKPathVerb.Conic:
                            var quads = SKPath.ConvertConicToQuads(points[0], points[1], points[2], iterator.ConicWeight(), 2);
                            for (var i = 0; i + 2 < quads.Length; i += 2)
                                Quad(quads[i], quads[i + 1], quads[i + 2]);
                            break;
                        case SKPathVerb.Cubic:
                            Curve(points[1], points[2], points[3]);
                            break;
                        case SKPathVerb.Close:
                            Segment(0x6001);
                            break;
                    }
                }
                if (!drawn)
                    continue;
                if (path.Fill == PathFill.None)
                    Segment(0xAA00);
                if (!path.Stroke)
                    Segment(0xAB00);
                Segment(0x8000);
            }
        }
        finally
        {
            foreach (var path in geometry.Paths)
                path.Path.Dispose();
        }
        if (vertices.Count is 0 or > MaxVertices || segments.Count > MaxVertices)
            return false;
        table.Set(OfficeArtProperties.GeoLeft, 0);
        table.Set(OfficeArtProperties.GeoTop, 0);
        table.Set(OfficeArtProperties.GeoRight, Math.Max(1, Unit(width)));
        table.Set(OfficeArtProperties.GeoBottom, Math.Max(1, Unit(height)));
        table.Set(ShapePath, 4); // as the segments say
        table.Array(OfficeArtProperties.Vertices, vertices, 8);
        table.Array(OfficeArtProperties.SegmentInfo, segments, 2);
        if (hasText && geometry.TextRect is { } area)
            table.Array(Inscribe, [[.. U32(Unit(area.Left)), .. U32(Unit(area.Top)), .. U32(Unit(area.Right)), .. U32(Unit(area.Bottom))]], 16);
        return true;

        void Curve(SKPoint a, SKPoint b, SKPoint end)
        {
            Segment(0x2001);
            Vertex(a);
            Vertex(b);
            Vertex(end);
        }

        void Quad(SKPoint start, SKPoint control, SKPoint end) => Curve(
            new SKPoint(start.X + (control.X - start.X) * 2 / 3, start.Y + (control.Y - start.Y) * 2 / 3),
            new SKPoint(end.X + (control.X - end.X) * 2 / 3, end.Y + (control.Y - end.Y) * 2 / 3), end);
    }

    // ───────────────────────── Fills and lines ─────────────────────────

    /// <summary>A colour as OfficeArtCOLORREF.</summary>
    private static uint Bgr(SKColor color) => (uint)(color.Blue << 16 | color.Green << 8 | color.Red);

    private static void Fill(Workbook book, SheetShape shape, double width, double height, OfficeArtPropertyTable table, OfficeArtBlipStore pictures)
    {
        if (shape.Picture is { } picture)
        {
            var plain = picture.Crop == default && picture.Stretch == default && picture.Tile is null && picture.Effects is null or { IsNone: true };
            // Otherwise what the fill looks like, cut to the outline and laid over the shape's box.
            var file = plain ? picture.Image.Data : SheetPageRenderer.FillPicture(shape, width, height, MaxPicturePixels);
            if (file is not null && pictures.Use(file) is > 0 and var number)
            {
                table.Set(OfficeArtProperties.FillType, 3);
                table.Blip(OfficeArtProperties.FillBlip, number);
                table.Flags(OfficeArtProperties.FillBooleans, (4, true), (5, !shape.PictureUpright));
                return;
            }
            book.LeaveOut(SpreadsheetConverter.PicturesPart);
        }
        if (shape.Gradient is { Stops.Count: > 0 } gradient)
        {
            Gradient(book, gradient, table);
            return;
        }
        if (shape.Picture is null && shape.Fill is { } color)
        {
            table.Set(OfficeArtProperties.FillColor, Bgr(color));
            if (color.Alpha < 255)
                table.Fixed(OfficeArtProperties.FillOpacity, color.Alpha / 255.0);
        }
        table.Flags(OfficeArtProperties.FillBooleans, (4, shape.Picture is null && shape.Fill is not null));
    }

    /// <summary>Pixels of a picture drawn for a fill or a shape at most.</summary>
    private const double MaxPicturePixels = 8_000_000;

    /// <summary>
    /// A gradient, by the rules the PPT reader has for OfficeArt's: along a line, which points up at angle 0, from the first
    /// colour (focus 100); or outwards from a rectangle (focus 0). Circles become rectangles.
    /// </summary>
    private static void Gradient(Workbook book, GradientFill gradient, OfficeArtPropertyTable table)
    {
        var stops = gradient.Stops.Select(s => (Position: Math.Clamp(Finite(s.Position), 0, 1), s.Color)).OrderBy(s => s.Position).ToList();
        var linear = gradient.Shape == GradientShape.Linear;
        if (gradient.Shape == GradientShape.Circle)
            book.LeaveOut(SheetDrawingLosses.DetailsPart);
        table.Set(OfficeArtProperties.FillType, linear ? gradient.Scaled ? 7 : 4 : 5);
        var (first, last) = (stops[0].Color, stops[^1].Color);
        table.Set(OfficeArtProperties.FillColor, Bgr(first));
        table.Set(OfficeArtProperties.FillBackColor, Bgr(last));
        if (first.Alpha < 255 || last.Alpha < 255)
        {
            table.Fixed(OfficeArtProperties.FillOpacity, first.Alpha / 255.0);
            table.Fixed(FillBackOpacity, last.Alpha / 255.0);
        }
        table.Set(FillFocus, linear ? 100 : 0);
        if (linear)
        {
            var angle = ((Finite(gradient.Angle) + 90) % 360 + 360) % 360;
            if (angle != 0)
                table.Fixed(FillAngle, angle);
        }
        else
        {
            var focus = gradient.Focus;
            foreach (var (i, edge) in new[] { focus.Left, focus.Top, 1 - focus.Right, 1 - focus.Bottom }.Index())
                table.Fixed(FillToLeft + i, Math.Clamp(Finite(edge), 0, 1));
        }
        if (stops.Count > 2 || stops[0].Position > 0 || stops[^1].Position < 1)
        {
            if (stops.Exists(s => s.Color.Alpha != first.Alpha))
                book.LeaveOut(SheetDrawingLosses.DetailsPart); // one opacity for all colours between
            table.Array(FillShadeColors, [.. stops.Take(1000).Select(s => (byte[])[.. U32((int)Bgr(s.Color)), .. U32((int)Math.Round(s.Position * 65536))])], 8);
        }
        table.Flags(OfficeArtProperties.FillBooleans, (4, true), (5, gradient.RotateWithShape));
    }

    /// <summary>The dashes of MSOLINEDASHING from 1 on, as multiples of the line's width.</summary>
    internal static readonly float[][] Dashes = [[3, 1], [1, 1], [3, 1, 1, 1], [3, 1, 1, 1, 1, 1], [1, 3], [4, 3], [8, 3], [4, 3, 1, 3], [8, 3, 1, 3], [8, 3, 1, 3, 1, 3]];

    private static void Line(Workbook book, SheetShape shape, OfficeArtPropertyTable table)
    {
        if (shape.Line is not { } color)
        {
            table.Flags(OfficeArtProperties.LineBooleans, (3, false));
            return;
        }
        table.Set(OfficeArtProperties.LineColor, Bgr(color));
        if (color.Alpha < 255)
            table.Fixed(LineOpacity, color.Alpha / 255.0);
        table.Set(OfficeArtProperties.LineWidth, (int)Math.Clamp(Finite(shape.LineWidth) * 12700, 0, 20_116_800));
        if (shape.Dash is { Length: > 0 } dash && dash.All(d => float.IsFinite(d) && d >= 0) && dash.Sum() > 0)
        {
            if (dash.Length % 2 != 0)
                dash = [.. dash, .. dash];
            var same = Array.FindIndex(Dashes, d => d.Length == dash.Length && d.Zip(dash).All(p => Math.Abs(p.First - p.Second) < 0.05f));
            if (same < 0)
            {
                // The nearest in the number of its strokes and the length of the first.
                same = Enumerable.Range(0, Dashes.Length).MinBy(i => Math.Abs(Dashes[i].Length - Math.Min(dash.Length, 6)) * 100 + Math.Abs(Dashes[i][0] - Math.Min(dash[0], 90)));
                book.LeaveOut(SheetDrawingLosses.DetailsPart);
            }
            table.Set(LineDashing, same + 1);
        }
        foreach (var (i, end) in new[] { shape.Head, shape.Tail }.Index())
        {
            if (end.Kind == LineEndKind.None)
                continue;
            static int Step(float multiple) => multiple < 2.5f ? 0 : multiple < 4 ? 1 : 2;
            table.Set(LineStartArrow + i, end.Kind switch { LineEndKind.Stealth => 2, LineEndKind.Diamond => 3, LineEndKind.Oval => 4, LineEndKind.Arrow => 5, _ => 1 });
            table.Set(LineStartWidth + i * 2, Step(end.Width));
            table.Set(LineStartWidth + i * 2 + 1, Step(end.Length));
            table.Flags(OfficeArtProperties.LineBooleans, (4, true));
        }
        table.Flags(OfficeArtProperties.LineBooleans, (3, true));
    }

    // ───────────────────────── Text ─────────────────────────

    /// <summary>
    /// The text of a shape with its fonts, and its insets, wrapping and direction in the shape's properties; null for none.
    /// An assumption, which [MS-XLS] doesn't settle: the alignments of turned text are along and across its own lines.
    /// </summary>
    private static XlsObjectText? Text(Workbook book, ShapeText text, OfficeArtPropertyTable table, Context context)
    {
        var pieces = new List<CellRun>();
        foreach (var (i, paragraph) in text.Paragraphs.Index())
        {
            if (i > 0)
                pieces.Add((pieces.LastOrDefault() ?? new CellRun("")) with { Text = "\n" });
            if (paragraph.Bullet is { Text.Length: > 0 } bullet)
                pieces.Add(bullet with { Text = bullet.Text + " " });
            pieces.AddRange(paragraph.Runs.Select(run => run with { Text = run.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n') }));
        }
        var all = string.Concat(pieces.Select(p => p.Text));
        if (string.IsNullOrWhiteSpace(all))
            return null;
        var runs = context.TextRuns(new SheetCell(all, text.Font) { Runs = pieces });
        if (all.Length > MaxText || runs.Count > MaxTextRuns)
        {
            context.Clipped = true;
            all = all[..Math.Min(all.Length, char.IsHighSurrogate(all[Math.Min(all.Length, MaxText) - 1]) ? MaxText - 1 : MaxText)];
            runs = [.. runs.Where(run => run.Start < all.Length).Take(MaxTextRuns)];
        }

        // One alignment for all paragraphs: that of most of the text.
        var written = text.Paragraphs.Where(p => p.Runs.Any(run => run.Text.Length > 0)).ToList();
        var aligns = written.GroupBy(p => p.Align is CellAlign.Center or CellAlign.Right ? p.Align : CellAlign.Left).ToList();
        var align = aligns.MaxBy(g => g.Sum(p => p.Runs.Sum(run => run.Text.Length)))?.Key ?? CellAlign.Left;
        if (aligns.Count > 1 || written.Exists(p => p.Bullet is not null || p.Left != 0 || p.Indent != 0 || p.LineHeight is not null || Math.Abs(p.LineSpacing - 1) > 0.001))
            book.LeaveOut(SheetDrawingLosses.DetailsPart);

        var (left, top, right, bottom) = text.Insets;
        foreach (var (i, inset) in new[] { left, top, right, bottom }.Index())
            table.Set(OfficeArtProperties.TextLeft + i, (int)Math.Round(Math.Clamp(Finite(inset), 0, 1584) * 12700));
        table.Flags(TextBooleans, (3, false)); // the insets are the shape's own
        if (!text.Wrap)
            table.Set(WrapText, 2);
        var (anchor, across) = (text.Anchor switch { CellVerticalAlign.Top => 1, CellVerticalAlign.Bottom => 3, _ => 2 }, align switch { CellAlign.Center => 2, CellAlign.Right => 3, _ => 1 });
        table.Set(AnchorText, anchor - 1);
        var (rotation, flow) = text.Flow switch
        {
            ShapeTextFlow.Stacked => (1, 5),
            ShapeTextFlow.Up => (2, 2),
            ShapeTextFlow.Down => (3, 3),
            ShapeTextFlow.EastAsian => (3, 1),
            _ => (0, 0),
        };
        if (flow != 0)
            table.Set(TextFlow, flow);
        return new XlsObjectText(all, runs, 0x0200 | across << 1 | anchor << 4, rotation);
    }
}
