// The pictures and shapes over the cells of an Excel 97–2003 sheet ([MS-XLS] 2.1.7.20.5, [MS-ODRAW]): OfficeArt records
// spread over MSODRAWING records, each shape followed by the OBJ record that says what it is and, with text, by TXO; the
// pictures are in the globals' MSODRAWINGGROUP. Read like XlsxDrawing reads a drawing part, for the same two readers:
//  * the sheet printer takes what shows and prints, and names what it doesn't draw (gradients, arrowheads, metafiles,
//    form controls, embedded objects, turned groups, WordArt);
//  * for another spreadsheet (whole), gradients, arrowheads, metafiles, names and hidden objects are read too, and what is
//    lost is counted.
// Notes are XlsNotes', the charts' substreams BiffChartReader's; a chart is put between the shapes around it here.
//
//  * An object is anchored to the cells under its corners; a group's members have their share of the group's anchor. One
//    turned by 45–135° or 225–315° is anchored by the box it covers.
//  * Outlines: DrawingML's preset of the same name (PptToPptx.Presets) with the adjust values that can be translated
//    (OfficeArtPresets), or the shape's own vertices (OfficeArtOutline).
//  * Colours are RGB, the workbook's palette (a "scheme" index), a system colour, or another colour of the shape made
//    lighter or darker.
//
// Hostile input: records are read only inside the ones they are in, groups to a depth, objects, outline points and what
// pictures unpack to up to a limit.

using System.Buffers.Binary;
using System.Text;
using Filee.Engines.Charts;
using Filee.Engines.Documents;
using Filee.Engines.Office.OfficeArt;
using Filee.Engines.Office.Ppt;
using Filee.Engines.Slides;
using SkiaSharp;

namespace Filee.Engines.Office.Sheets;

/// <summary>What the drawings of all sheets share: the workbook's pictures, fonts and colours.</summary>
/// <param name="font">The look of a FONT index as a run without text.</param>
/// <param name="color">The palette's colours.</param>
internal sealed class XlsDrawings(byte[] group, Func<int, CellRun?> font, Func<int, string?> color, bool whole)
{
    private readonly Dictionary<int, (byte[] Data, bool Metafile)?> _pictures = [];
    private List<OfficeArtRecord>? _store;
    private long _unpacked;

    public bool Whole => whole;

    /// <summary>Vertices of freeform shapes that may still be read.</summary>
    public int Vertices { get; set; } = 1_000_000;

    public CellRun Font(int index) => font(index) ?? new CellRun("");

    /// <summary>A colour of the palette, or one of the two of the window.</summary>
    public SKColor? Palette(int index) => index switch
    {
        0x40 or 0x4D or 0x4F or 0x51 => SKColors.Black,
        0x41 or 0x4E => SKColors.White,
        0x50 => new SKColor(0xFF, 0xFF, 0xE1), // notes
        _ => color(index) is { } hex && SKColor.TryParse(hex, out var own) ? own : null,
    };

    /// <summary>The picture with a number of the store, from 1; null for one that isn't there or no one draws (PICT). A TIFF is given as PNG.</summary>
    public (byte[] Data, bool Metafile)? Picture(uint number)
    {
        _store ??= Store();
        if (number == 0 || number > _store.Count)
            return null;
        if (_pictures.TryGetValue((int)number, out var known))
            return known;
        var entry = _store[(int)number - 1];
        (byte[], bool)? picture = null;
        if ((entry.Type == OfficeArtRecords.Fbse ? OfficeArtBlips.FbseBlip(group, entry, [], out _) : entry) is { } blip && OfficeArtBlips.Read(group, blip, DocumentLimits.Default, Count) is var (data, extension))
            picture = extension == "tif" ? XlsxDrawing.Png(data) is { } png ? (png, false) : null : (data, extension is "emf" or "wmf");
        return _pictures[(int)number] = picture;
    }

    private void Count(long bytes)
    {
        _unpacked += bytes;
        if (_unpacked > DocumentLimits.Default.MaxPackageBytes)
            throw DocumentLimits.TooLarge("The workbook's pictures unpack to more than Filee reads.");
    }

    private List<OfficeArtRecord> Store() =>
        Open(group, 0) is { Type: OfficeArtRecords.DggContainer } all && OfficeArtRecords.Children(group, all) is var children
            && children.FirstOrDefault(c => c.Type == OfficeArtRecords.BStoreContainer) is { Length: > 0 } store ? OfficeArtRecords.Children(group, store) : [];

    /// <summary>A container at <paramref name="at"/> that may say it is longer than what there is of it.</summary>
    internal static OfficeArtRecord? Open(ReadOnlySpan<byte> bytes, int at)
    {
        if (at < 0 || at + OfficeArtRecords.HeaderSize > bytes.Length)
            return null;
        var first = BinaryPrimitives.ReadUInt16LittleEndian(bytes[at..]);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 4)..]);
        return new OfficeArtRecord(first & 0xF, first >> 4, BinaryPrimitives.ReadUInt16LittleEndian(bytes[(at + 2)..]), at + OfficeArtRecords.HeaderSize,
            (int)Math.Min(length, (uint)(bytes.Length - at - OfficeArtRecords.HeaderSize)));
    }
}

/// <summary>The drawing of one sheet: its records are added in the order of the file, then read together.</summary>
/// <param name="read">False when only what isn't drawn is asked for.</param>
internal sealed class XlsSheetDrawing(XlsDrawings book, bool read)
{
    private const int MaxGroupDepth = 32;
    private const int MaxText = 32_767;
    private const double PointsPerEmu = 1 / 12700.0;

    // Properties ([MS-ODRAW] 2.3).
    private const int WrapText = 0x85, TextFlow = 0x88, TextBooleans = 0xBF, Gtext = 0xC0, GtextSize = 0xC3, GtextFont = 0xC5, GtextBooleans = 0xFF;
    private const int Inscribe = 0x157, FillBackOpacity = 0x184, FillAngle = 0x18B, FillFocus = 0x18C, FillToLeft = 0x18D, FillShadeColors = 0x197;
    private const int LineOpacity = 0x1C1, LineBackColor = 0x1C2, LineDashing = 0x1CE, LineStartArrow = 0x1D0, LineStartWidth = 0x1D2;
    private const int ShadowBooleans = 0x23F, ShapeName = 0x380, ShapeDescription = 0x381, Hyperlink = 0x382;
    private const uint OleShape = 0x10, Connector = 0x100;

    private readonly MemoryStream _data = new();

    /// <summary>The objects by where the shape's client data ends in the drawing's records: at the record OBJ came after.</summary>
    private readonly Dictionary<long, SheetObject> _objects = [];
    private readonly List<(long At, SheetObject Object)> _all = []; // in the file's order
    private SheetObject? _last;

    /// <summary>What an OBJ record says, and the text of the TXO after it.</summary>
    private sealed class SheetObject
    {
        public int Kind { get; init; }
        public bool Prints { get; init; }

        /// <summary>An arrow of a filter or a drop-down list, which belongs to Excel's window.</summary>
        public bool OfWindow { get; init; }
        public bool Control { get; init; }
        public bool Embedded { get; init; }
        public string Text { get; set; } = "";
        public List<(int Start, int Font)> Runs { get; } = [];
        public int TextFlags { get; set; }
        public int TextRotation { get; set; }
        public (Chart Chart, XlsAnchor Anchor)? Chart { get; set; }
        public bool Found { get; set; }
    }

    /// <summary>What is over the cells, from back to front, with the adjust values that wait for the shape's size.</summary>
    public List<(SheetDrawing Drawing, IReadOnlyDictionary<int, int>? Adjust)> Drawings { get; } = [];

    /// <summary>What was left out, by the names the printer has for it, in order.</summary>
    public List<string> LeftOut { get; } = [];

    /// <summary>Details lost on the way to another spreadsheet, by what <see cref="Workbook.LeaveOut"/> counts them under.</summary>
    public List<string> Lost { get; } = [];

    // ───────────────────────── Records ─────────────────────────

    /// <summary>MSODRAWING's data, or that of the CONTINUE records after it.</summary>
    public void Add(byte[] data) => _data.Write(data);

    /// <summary>An OBJ record (BIFF8), which describes the shape before it.</summary>
    public void Object(byte[] data)
    {
        int U(int at) => at + 2 <= data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)) : 0;
        var (kind, flags) = (U(4), U(8));
        // After ftCmo a picture has its format (ftCf) and flags (ftPioGrbit); a formula after them names an embedded object.
        var embedded = false;
        var picture = kind == 8 && U(28) == 0x08 ? U(32) : 0;
        for (var at = 22; kind == 8 && at + 4 <= data.Length && U(at) != 0; at += 4 + U(at + 2))
            embedded |= U(at) == 0x09;
        _last = _objects[_data.Length] = new SheetObject
        {
            Kind = kind,
            Prints = (flags & 0x10) != 0,
            OfWindow = (flags & 0x100) != 0,
            Control = kind == 0x07 || kind is >= 0x0B and <= 0x14 || (picture & 0x10) != 0,
            Embedded = embedded && (picture & 0x80) == 0, // a camera's picture of cells is a picture
        };
        _all.Add((_data.Length, _last));
    }

    /// <summary>The text of the last object.</summary>
    /// <param name="data">TXO's data.</param>
    public void Text(XlsRecord record, byte[] data)
    {
        if (_last is not { Kind: not 0x19 } last || data.Length < 14)
            return;
        int U(int at) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
        (last.TextFlags, last.TextRotation) = (U(0), U(2));
        last.Runs.Clear();
        last.Text = new XlsText(record).TextObject(Math.Min(U(10), MaxText), last.Runs, U(12) / 8 - 1);
    }

    /// <summary>The chart of the last object, with the anchor of the shape before it.</summary>
    public void Chart(Chart chart, XlsAnchor anchor)
    {
        if (_last is { } last)
            last.Chart = (chart, anchor);
    }

    /// <summary>Whether a CONTINUE record starts with a shape or a group (their containers' headers).</summary>
    public static bool IsShape(ReadOnlySpan<byte> data) =>
        data.Length >= OfficeArtRecords.HeaderSize && data[0] == 0x0F && data[1] == 0 && data[2] is 0x03 or 0x04 && data[3] == 0xF0;

    // ───────────────────────── Shapes ─────────────────────────

    /// <summary>Reads the shapes. Charts without one come first.</summary>
    public void Read()
    {
        var bytes = _data.ToArray();
        if (XlsDrawings.Open(bytes, 0) is { Type: OfficeArtRecords.DgContainer } drawing)
        {
            for (var at = drawing.Start; XlsDrawings.Open(bytes, at) is { } child; at = child.End)
            {
                if (child.Type == OfficeArtRecords.SpgrContainer)
                    Group(bytes, child, default, 0);
            }
        }
        var charts = new List<(SheetDrawing, IReadOnlyDictionary<int, int>?)>();
        foreach (var (_, lost) in _all.Where(o => !o.Object.Found))
        {
            if (lost.Chart is { } chart)
                charts.Add((Placed(chart.Chart, At(chart.Anchor)), null));
            else if (lost is { Kind: not (0x00 or 0x05 or 0x19), OfWindow: false } && (book.Whole || lost.Prints))
                LeftOut.Add(Name(lost));
        }
        Drawings.InsertRange(0, charts);
    }

    /// <summary>The cells and offsets of an anchor, the offsets as shares of the cell (<see cref="XlsLayout.Sheet.Drawings"/>).</summary>
    private static SheetShape At(XlsAnchor at) => new("rect", at.Top, at.Left, at.Dx1 / 1024.0, at.Dy1 / 256.0, 0, 0)
    {
        To = (at.Bottom, at.Right, at.Dx2 / 1024.0, at.Dy2 / 256.0),
        KeepsSize = at.Moves != 0,
    };

    private static SheetChart Placed(Chart chart, SheetShape at) => new(chart, at.Row, at.Column, at.OffsetX, at.OffsetY, 0, 0) { To = at.To, KeepsSize = at.KeepsSize };

    /// <summary>What the printer calls an object that isn't read.</summary>
    private static string Name(SheetObject o) => o.Control ? "form controls" : o.Kind switch { 0x08 => "pictures", 0x06 => "text boxes", _ => "shapes" };

    /// <summary>Where a shape is: its anchor on the sheet and, in a group, the space of its box; and what the group says of all its members.</summary>
    private readonly record struct Place(SheetShape? Anchor, XlsxDrawing.Space? Space, bool Hidden, bool NotPrinted);

    private void Group(byte[] bytes, OfficeArtRecord container, Place place, int depth)
    {
        var children = OfficeArtRecords.Children(bytes, container);
        if (depth > 0)
        {
            // The first shape is the group itself.
            if (children.FirstOrDefault() is not { Type: OfficeArtRecords.SpContainer } first)
                return;
            children.RemoveAt(0);
            var group = OfficeArtShape.Read(bytes, first);
            var own = ObjectOf(group);
            place = place with { Hidden = place.Hidden || IsHidden(group), NotPrinted = place.NotPrinted || own is { Prints: false } };
            if ((group.Flags & OfficeArtShape.Deleted) != 0 || !book.Whole && (place.Hidden || place.NotPrinted))
            {
                Skip(container);
                return;
            }
            if (depth > MaxGroupDepth)
            {
                LeftOut.Add("grouped shapes");
                Skip(container);
                return;
            }
            if (Turn(group) != 0 || (group.Flags & (OfficeArtShape.FlipH | OfficeArtShape.FlipV)) != 0)
                LeftOut.Add("turned groups");
            if (Box(bytes, group, place) is not var (anchor, box) || group.Records.FirstOrDefault(r => r.Type == OfficeArtRecords.Fspgr) is not { Length: >= 16 } space)
                return;
            var inner = Rectangle(bytes, space);
            if (inner.Width <= 0 || inner.Height <= 0)
                return;
            var (left, top, right, bottom) = box ?? (0, 0, 1, 1);
            place = place with { Anchor = anchor, Space = new XlsxDrawing.Space(inner.Left, inner.Top, inner.Width, inner.Height, left, top, right, bottom) };
        }
        foreach (var child in children)
        {
            if (child.Type == OfficeArtRecords.SpgrContainer)
                Group(bytes, child, place, depth + 1);
            else if (child.Type == OfficeArtRecords.SpContainer)
                Shape(bytes, OfficeArtShape.Read(bytes, child), place);
        }
    }

    /// <summary>The objects of a container that isn't read were seen all the same.</summary>
    private void Skip(OfficeArtRecord container)
    {
        var (low, high) = (0, _all.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            (low, high) = _all[middle].At > container.Start ? (low, middle) : (middle + 1, high);
        }
        for (; low < _all.Count && _all[low].At <= container.End; low++)
            _all[low].Object.Found = true;
    }

    private SheetObject? ObjectOf(OfficeArtShape shape)
    {
        if (shape.Records.FirstOrDefault(r => r.Type == OfficeArtRecords.ClientData) is not { Type: not 0 } data || !_objects.TryGetValue(data.End, out var own))
            return null;
        own.Found = true;
        return own;
    }

    private static bool IsHidden(OfficeArtShape shape) => OfficeArtProperties.Flag(shape.Properties, OfficeArtProperties.GroupBooleans, 1, false);

    private static double Turn(OfficeArtShape shape) => ((int)shape.Properties.GetValueOrDefault(OfficeArtProperties.Rotation) / 65536.0 % 360 + 360) % 360;

    private static (double Left, double Top, double Width, double Height) Rectangle(byte[] bytes, OfficeArtRecord record)
    {
        double At(int at) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(record.Start + at));
        return (At(0), At(4), At(8) - At(0), At(12) - At(4));
    }

    /// <summary>The sheet anchor of a shape or of the group it is in, and its share of the group's; null for a shape without a place.</summary>
    private static (SheetShape Anchor, (double Left, double Top, double Right, double Bottom)? Part)? Box(byte[] bytes, OfficeArtShape shape, Place place)
    {
        if (place.Space is not { } space)
            return shape.Records.FirstOrDefault(r => r.Type == OfficeArtRecords.ClientAnchor) is { Length: >= 18 } own ? (At(Anchor(bytes.AsSpan(own.Start, 18))), null) : null;
        if (place.Anchor is not { } anchor || shape.Records.FirstOrDefault(r => r.Type == OfficeArtRecords.ChildAnchor) is not { Length: >= 16 } child)
            return null;
        var (left, top, width, height) = Rectangle(bytes, child);
        (width, height) = (Math.Max(0, width), Math.Max(0, height));
        // The box it covers turned: its own has the sides the other way round.
        if (SheetDrawingPlaces.IsQuarter(Turn(shape)))
            (left, top, width, height) = (left + (width - height) / 2, top + (height - width) / 2, height, width);
        return (anchor, space.Map(left, top, width, height));
    }

    /// <summary>An OfficeArtClientAnchorSheet: the cells under the corners and the offsets into them.</summary>
    public static XlsAnchor Anchor(ReadOnlySpan<byte> data)
    {
        static int U(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
        static int S(ReadOnlySpan<byte> data, int at) => Math.Clamp((int)BinaryPrimitives.ReadInt16LittleEndian(data[at..]), 0, 1024);
        static int Column(int column) => Math.Min(column, SheetPagination.MaxColumn);
        static int Row(int row) => Math.Min(row, SheetPagination.MaxRow);
        return new XlsAnchor(Column(U(data, 2)), S(data, 4), Row(U(data, 6)), S(data, 8), Column(U(data, 10)), S(data, 12), Row(U(data, 14)), S(data, 16), U(data, 0) & 0x03);
    }

    private void Shape(byte[] bytes, OfficeArtShape shape, Place place)
    {
        var own = ObjectOf(shape);
        if ((shape.Flags & (OfficeArtShape.Deleted | OfficeArtShape.Patriarch | OfficeArtShape.Background | OfficeArtShape.Group)) != 0 || own is { Kind: 0x19 } or { OfWindow: true })
            return;
        var properties = shape.Properties;
        var hidden = place.Hidden || IsHidden(shape);
        var printed = !place.NotPrinted && (own?.Prints ?? OfficeArtProperties.Flag(properties, OfficeArtProperties.GroupBooleans, 0, true));
        if (!book.Whole && (hidden || !printed))
            return;
        if (Drawings.Count >= XlsxDrawing.MaxDrawings)
        {
            LeftOut.Add("more drawings than Filee prints on one sheet");
            return;
        }
        SheetDrawing? drawing;
        IReadOnlyDictionary<int, int>? adjust = null;
        if (own is { Kind: 0x05 })
        {
            if (own.Chart is not { } chart)
                return; // named where it was read
            drawing = Placed(chart.Chart, At(chart.Anchor));
        }
        else if (own is { Control: true })
        {
            LeftOut.Add("form controls");
            return;
        }
        else
        {
            if (Box(bytes, shape, place) is not var (anchor, part))
            {
                LeftOut.Add(own is null ? "shapes" : Name(own));
                return;
            }
            if (own is { Embedded: true } || (shape.Flags & OleShape) != 0)
                LeftOut.Add("embedded objects");
            var to = anchor with { Rotation = Turn(shape), FlipH = (shape.Flags & OfficeArtShape.FlipH) != 0, FlipV = (shape.Flags & OfficeArtShape.FlipV) != 0, Part = part };
            if (shape.Type == 75 && properties.GetValueOrDefault(OfficeArtProperties.FillBlip) == 0 || properties.GetValueOrDefault(OfficeArtProperties.Pib) != 0)
                drawing = Picture(properties, to);
            else
                (drawing, adjust) = Outlined(bytes, shape, own, to);
        }
        if (drawing is null)
            return;
        if (book.Whole)
        {
            drawing = drawing with { Hidden = hidden, NotPrinted = !printed, Name = Words(bytes, shape, ShapeName), Description = Words(bytes, shape, ShapeDescription) };
            if (shape.Complex.ContainsKey(Hyperlink))
                Lost.Add(SheetLinks.Part);
            if (OfficeArtProperties.Flag(properties, ShadowBooleans, 1, false))
                LeftOut.Add("effects");
        }
        if (read)
            Drawings.Add((drawing, adjust));
    }

    /// <summary>A complex property's text, up to its null character; null for none.</summary>
    private static string? Words(byte[] bytes, OfficeArtShape shape, int pid)
    {
        if (!shape.Complex.TryGetValue(pid, out var at))
            return null;
        var text = Encoding.Unicode.GetString(bytes, at.Start, Math.Min(at.Length & ~1, MaxText * 2));
        text = text.IndexOf('\0') is >= 0 and var end ? text[..end] : text;
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private SheetPicture? Picture(Dictionary<int, uint> properties, SheetShape at)
    {
        if (properties.GetValueOrDefault(OfficeArtProperties.Pib) is 0)
        {
            LeftOut.Add("linked pictures");
            return null;
        }
        if (book.Picture(properties[OfficeArtProperties.Pib]) is not var (data, metafile))
        {
            LeftOut.Add("pictures");
            return null;
        }
        if (metafile && !book.Whole)
        {
            LeftOut.Add("EMF and WMF pictures");
            return null;
        }
        double Crop(int pid) => Math.Clamp((int)properties.GetValueOrDefault(pid) / 65536.0, -10, 1);
        return new SheetPicture(data, at.Row, at.Column, at.OffsetX, at.OffsetY, 0, 0)
        {
            To = at.To,
            KeepsSize = at.KeepsSize,
            Part = at.Part,
            Rotation = at.Rotation,
            FlipH = at.FlipH,
            FlipV = at.FlipV,
            Crop = (Crop(OfficeArtProperties.CropFromLeft), Crop(OfficeArtProperties.CropFromTop), Crop(OfficeArtProperties.CropFromRight), Crop(OfficeArtProperties.CropFromBottom)),
        };
    }

    private (SheetShape? Shape, IReadOnlyDictionary<int, int>? Adjust) Outlined(byte[] bytes, OfficeArtShape shape, SheetObject? own, SheetShape at)
    {
        var properties = shape.Properties;
        ArraySegment<byte>? Complex(int pid) => shape.Complex.TryGetValue(pid, out var data) ? new ArraySegment<byte>(bytes, data.Start, data.Length) : (ArraySegment<byte>?)null; // a plain null would become an empty one
        var isLine = shape.Type is 20 or (>= 32 and <= 40) || (shape.Flags & Connector) != 0;
        if (shape.Type is (>= 24 and <= 31) or (>= 136 and <= 175) || OfficeArtProperties.Flag(properties, GtextBooleans, 14, false) && shape.Complex.ContainsKey(Gtext))
        {
            LeftOut.Add("text along a path");
            if (Words(bytes, shape, Gtext) is not { } words)
                return (null, null);
            var look = new CellRun(words.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'))
            {
                FontName = Words(bytes, shape, GtextFont),
                FontSize = Math.Clamp((int)properties.GetValueOrDefault(GtextSize, 36u << 16) / 65536.0, 1, 409),
                Color = Hex(Color(properties, OfficeArtProperties.FillColor, 0xFFFFFF)),
            };
            return (at with { Preset = "rect", Text = new ShapeText([new ShapeParagraph([look], CellAlign.Center)]) }, null);
        }
        Func<double, double, GeometryResult>? geometry = null;
        IReadOnlyDictionary<int, int>? adjust = null;
        if (shape.Type != 0)
        {
            if (!PptToPptx.Presets.TryGetValue(shape.Type, out var preset) || !PresetShapes.Known(preset))
            {
                LeftOut.Add("shapes");
                return (null, null);
            }
            at = at with { Preset = preset };
            adjust = Enumerable.Range(0, 8).Where(i => properties.ContainsKey(OfficeArtPresets.Adjust + i)).ToDictionary(i => i, i => (int)properties[OfficeArtPresets.Adjust + i]);
            if (adjust.Count > 0 && !OfficeArtPresets.Reads(preset))
            {
                // Drawn with the preset's own proportions.
                if (book.Whole)
                    Lost.Add(SheetDrawingLosses.DetailsPart);
                else
                    LeftOut.Add("shapes");
            }
        }
        else
        {
            var most = Complex(OfficeArtProperties.Vertices) is { } vertices ? vertices.Count / 4 : 0;
            if (most > book.Vertices || OfficeArtOutline.Read(properties, Complex, () => { }) is not { } outline)
            {
                LeftOut.Add("freeform shapes");
                return (null, null);
            }
            book.Vertices -= most;
            geometry = Geometry(outline, Area(Complex(Inscribe), properties, outline));
        }
        var (line, width, dash, head, tail) = Line(properties);
        var (fill, gradient, picture) = isLine ? default : Fill(properties, Complex);
        return (at with
        {
            Geometry = geometry,
            Fill = fill,
            Gradient = gradient,
            Picture = picture,
            PictureUpright = picture is not null && !OfficeArtProperties.Flag(properties, OfficeArtProperties.FillBooleans, 5, false),
            Line = line,
            LineWidth = width,
            Dash = dash,
            Head = head,
            Tail = tail,
            Text = own is null ? null : Text(own, properties),
        }, adjust);
    }

    // ───────────────────────── Outlines ─────────────────────────

    /// <summary>The first rectangle for text a freeform shape gives, in its outline's space; null for none.</summary>
    private static SKRect? Area(ArraySegment<byte>? data, Dictionary<int, uint> properties, OfficeArtOutline outline)
    {
        if (data is not { } array || OfficeArtOutline.Elements(array) is not [{ Count: >= 16 } first, ..])
            return null;
        double At(int at) => BinaryPrimitives.ReadInt32LittleEndian(first.AsSpan(at));
        var (x, y) = ((int)properties.GetValueOrDefault(OfficeArtProperties.GeoLeft), (int)properties.GetValueOrDefault(OfficeArtProperties.GeoTop));
        var area = new SKRect((float)((At(0) - x) / outline.Width), (float)((At(4) - y) / outline.Height), (float)((At(8) - x) / outline.Width), (float)((At(12) - y) / outline.Height));
        // Values near the lowest number stand for formulas, which aren't read.
        return area.Left is > -2 and < 3 && area.Top is > -2 and < 3 && area.Right > area.Left && area.Bottom > area.Top && area.Right < 3 && area.Bottom < 3 ? area : null;
    }

    private static Func<double, double, GeometryResult> Geometry(OfficeArtOutline outline, SKRect? area) => (width, height) =>
    {
        var (sx, sy) = (width / outline.Width, height / outline.Height);
        SKPoint Point((double X, double Y) p) => new((float)(p.X * sx), (float)(p.Y * sy));
        var paths = new List<SlidePath>();
        foreach (var path in outline.Paths)
        {
            var drawn = new SKPath();
            foreach (var step in path.Steps)
            {
                switch (step.Command)
                {
                    case OutlineCommand.Move:
                        drawn.MoveTo(Point(step.A));
                        break;
                    case OutlineCommand.Line:
                        drawn.LineTo(Point(step.A));
                        break;
                    case OutlineCommand.Quad:
                        drawn.QuadTo(Point(step.A), Point(step.B));
                        break;
                    case OutlineCommand.Cubic:
                        drawn.CubicTo(Point(step.A), Point(step.B), Point(step.C));
                        break;
                    default:
                        drawn.Close();
                        break;
                }
            }
            paths.Add(new SlidePath(drawn, path.Filled ? PathFill.Normal : PathFill.None, path.Stroked));
        }
        return new GeometryResult(paths, area is { } share ? new SKRect((float)(share.Left * width), (float)(share.Top * height), (float)(share.Right * width), (float)(share.Bottom * height)) : null);
    };

    // ───────────────────────── Colours, fills and lines ─────────────────────────

    /// <summary>A colour property (OfficeArtCOLORREF, [MS-ODRAW] 2.2.2) with its opacity.</summary>
    private SKColor Color(Dictionary<int, uint> properties, int pid, uint fallback, int opacity = 0) =>
        Resolve(properties, properties.GetValueOrDefault(pid, fallback), fallback).WithAlpha((byte)Math.Round(Math.Clamp((int)properties.GetValueOrDefault(opacity, 0x10000u) / 65536.0, 0, 1) * 255));

    private SKColor Resolve(Dictionary<int, uint> properties, uint value, uint fallback, int depth = 0)
    {
        static SKColor Rgb(uint value) => new((byte)value, (byte)(value >> 8), (byte)(value >> 16));
        var flags = value >> 24;
        if (flags == 0xFF)
            return Rgb(fallback);
        if ((flags & 0x10) == 0)
            return (flags & 0x09) == 0 ? Rgb(value) : book.Palette((int)(value & 0xFF)) ?? Rgb(fallback);
        // A colour of the system, or another one of the shape's, changed by the amount in the blue byte.
        SKColor Other(int pid, uint none) => depth > 0 ? Rgb(none) : Resolve(properties, properties.GetValueOrDefault(pid, none), none, depth + 1);
        var color = (value & 0xFF) switch
        {
            0xF0 or 0xF7 => Other(OfficeArtProperties.FillColor, 0xFFFFFF),
            0xF1 or 0xF2 => Other(OfficeArtProperties.LineColor, 0),
            0xF5 => Other(OfficeArtProperties.FillBackColor, 0xFFFFFF),
            0xF6 => Other(LineBackColor, 0xFFFFFF),
            // GetSysColor's, as Windows has them.
            0x05 or 0x0E or 0x14 => SKColors.White,
            0x01 or 0x07 or 0x08 or 0x09 or 0x12 or 0x17 => SKColors.Black,
            0x0D => new SKColor(0x00, 0x78, 0xD7),
            0x0F => new SKColor(0xF0, 0xF0, 0xF0),
            0x10 => new SKColor(0xA0, 0xA0, 0xA0),
            0x11 => new SKColor(0x6D, 0x6D, 0x6D),
            0x18 => new SKColor(0xFF, 0xFF, 0xE1),
            _ => Rgb(fallback),
        };
        var amount = (int)(value >> 16 & 0xFF);
        if ((value & 0x8000) != 0)
        {
            var gray = (byte)((color.Red * 299 + color.Green * 587 + color.Blue * 114) / 1000);
            color = new SKColor(gray, gray, gray);
        }
        Func<int, int>? change = (value >> 8 & 0x0F) switch
        {
            1 => c => c * amount / 255,
            2 => c => 255 - (255 - c) * amount / 255,
            3 => c => c + amount,
            4 => c => c - amount,
            5 => c => amount - c,
            6 => c => c < amount ? 0 : 255,
            _ => null,
        };
        SKColor Each(Func<int, int> of) => new((byte)Math.Clamp(of(color.Red), 0, 255), (byte)Math.Clamp(of(color.Green), 0, 255), (byte)Math.Clamp(of(color.Blue), 0, 255));
        if (change is not null)
            color = Each(change);
        if ((value & 0x2000) != 0)
            color = Each(c => 255 - c);
        if ((value & 0x4000) != 0)
            color = Each(c => c ^ 0x80);
        return color;
    }

    private (SKColor? Color, GradientFill? Gradient, PictureFill? Picture) Fill(Dictionary<int, uint> properties, Func<int, ArraySegment<byte>?> complex)
    {
        if (!OfficeArtProperties.Flag(properties, OfficeArtProperties.FillBooleans, 4, true))
            return default;
        var color = Color(properties, OfficeArtProperties.FillColor, 0xFFFFFF, OfficeArtProperties.FillOpacity);
        var type = properties.GetValueOrDefault(OfficeArtProperties.FillType);
        switch (type)
        {
            case 1:
                LeftOut.Add("pattern fills");
                return (color, null, null);
            case 2 or 3:
                if (book.Picture(properties.GetValueOrDefault(OfficeArtProperties.FillBlip)) is var (data, _) && SlideImages.CanDraw(data, DocumentLimits.Default))
                {
                    return (null, null, new PictureFill(new SlideImage(data), SKRect.Empty, SKRect.Empty, type == 2 ? new PictureTile(0, 0, 1, 1, false, false, "tl") : null));
                }
                LeftOut.Add("picture fills");
                return (color, null, null);
            case >= 4 and <= 8:
                var gradient = Gradient(properties, type, complex(FillShadeColors));
                if (book.Whole)
                    return (color, gradient, null);
                LeftOut.Add("gradient fills");
                return (gradient.Stops[0].Color, null, null);
            case 9:
                return default;
            default:
                return (color, null, null);
        }
    }

    /// <summary>
    /// A gradient, by the rules of PptToPptx.Fills: along a vector that points up at angle 0, or outwards from a
    /// rectangle, with the last colour at the focus and the first at the ends.
    /// </summary>
    private GradientFill Gradient(Dictionary<int, uint> properties, uint type, ArraySegment<byte>? shades)
    {
        var focus = Math.Clamp((int)properties.GetValueOrDefault(FillFocus), -100, 100) / 100.0;
        var (first, last) = (Color(properties, OfficeArtProperties.FillColor, 0xFFFFFF, OfficeArtProperties.FillOpacity), Color(properties, OfficeArtProperties.FillBackColor, 0xFFFFFF, FillBackOpacity));
        if (focus < 0)
            (first, last, focus) = (last, first, -focus);
        List<(double Position, SKColor Color)> colors = [(0, first), (1, last)];
        if (shades is { } data && OfficeArtOutline.Elements(data) is { Count: >= 2 } elements && elements[0].Count >= 8)
        {
            colors = [.. elements.Take(1000).Select(e => (Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(e.AsSpan(4)) / 65536.0, 0, 1),
                Resolve(properties, BinaryPrimitives.ReadUInt32LittleEndian(e), 0xFFFFFF).WithAlpha(first.Alpha)))];
        }
        var radial = type is 5 or 6;
        var stops = new List<GradientStop>();
        void Stop(double at, SKColor color) => stops.Add(new GradientStop((float)(radial ? 1 - at : at), color));
        foreach (var (position, color) in colors)
        {
            if (focus > 0)
                Stop(focus * position, color);
            if (focus < 1)
                Stop(1 - (1 - focus) * position, color);
        }
        stops = [.. stops.OrderBy(s => s.Position).DistinctBy(s => s.Position)];
        if (stops.Count == 1)
            stops.Add(stops[0] with { Position = 1 });
        var turns = OfficeArtProperties.Flag(properties, OfficeArtProperties.FillBooleans, 5, false);
        if (!radial)
            return new GradientFill(stops, GradientShape.Linear, (float)(((270 + (int)properties.GetValueOrDefault(FillAngle) / 65536.0) % 360 + 360) % 360), type == 7, SKRect.Empty, turns);
        float Edge(int i) => (float)Math.Clamp((int)properties.GetValueOrDefault(FillToLeft + i) / 65536.0, 0, 1);
        var middle = type == 6 ? new SKRect(0.5f, 0.5f, 0.5f, 0.5f) : new SKRect(Edge(0), Edge(1), 1 - Edge(2), 1 - Edge(3));
        return new GradientFill(stops, GradientShape.Rectangle, 0, false, middle, turns);
    }

    private (SKColor? Color, double Width, float[]? Dash, LineEnd Head, LineEnd Tail) Line(Dictionary<int, uint> properties)
    {
        if (!OfficeArtProperties.Flag(properties, OfficeArtProperties.LineBooleans, 3, true))
            return default;
        LineEnd End(int i)
        {
            static float Step(uint size) => size switch { 0 => 2, 2 => 5, _ => 3 };
            var kind = properties.GetValueOrDefault(LineStartArrow + i) switch
            {
                1 => LineEndKind.Triangle,
                2 => LineEndKind.Stealth,
                3 => LineEndKind.Diamond,
                4 => LineEndKind.Oval,
                5 => LineEndKind.Arrow,
                _ => LineEndKind.None,
            };
            return kind == LineEndKind.None ? LineEnd.None
                : new LineEnd(kind, Step(properties.GetValueOrDefault(LineStartWidth + i * 2, 1u)), Step(properties.GetValueOrDefault(LineStartWidth + i * 2 + 1, 1u)));
        }
        var (head, tail) = (End(0), End(1));
        if (!book.Whole && (head.Kind != LineEndKind.None || tail.Kind != LineEndKind.None))
        {
            LeftOut.Add("arrowheads");
            (head, tail) = (LineEnd.None, LineEnd.None);
        }
        var dash = properties.GetValueOrDefault(LineDashing) is >= 1 and <= 10 and var kind ? XlsWriter.Dashes[kind - 1] : null;
        return (Color(properties, OfficeArtProperties.LineColor, 0, LineOpacity), Math.Clamp((int)properties.GetValueOrDefault(OfficeArtProperties.LineWidth, 9525u) * PointsPerEmu, 0, 1584), dash, head, tail);
    }

    // ───────────────────────── Text ─────────────────────────

    private static string Hex(SKColor color) => $"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}";

    /// <summary>The text of an object: a paragraph for each of its lines, all aligned alike.</summary>
    private ShapeText? Text(SheetObject own, Dictionary<int, uint> properties)
    {
        if (string.IsNullOrWhiteSpace(own.Text))
            return null;
        var align = (own.TextFlags >> 1 & 7) switch { 2 => CellAlign.Center, 3 => CellAlign.Right, _ => CellAlign.Left };
        var paragraphs = new List<ShapeParagraph>();
        var runs = new List<CellRun>();
        var next = 0;
        var look = book.Font(own.Runs.Count > 0 ? own.Runs[0].Font : 0);
        var font = look;
        for (var at = 0; at < own.Text.Length;)
        {
            while (next < own.Runs.Count && own.Runs[next].Start <= at)
                look = book.Font(own.Runs[next++].Font);
            var end = next < own.Runs.Count ? Math.Min(own.Runs[next].Start, own.Text.Length) : own.Text.Length;
            var piece = own.Text[at..end];
            at = end;
            foreach (var (i, line) in piece.Split('\n').Index())
            {
                if (i > 0)
                {
                    paragraphs.Add(new ShapeParagraph(runs, align));
                    runs = [];
                }
                if (line.Length > 0)
                    runs.Add(look with { Text = line });
            }
        }
        paragraphs.Add(new ShapeParagraph(runs, align));
        var inner = OfficeArtProperties.Flag(properties, TextBooleans, 3, false) ? [] : properties; // the margins are Excel's own
        double Inset(int i, uint usual) => Math.Clamp((int)inner.GetValueOrDefault(OfficeArtProperties.TextLeft + i, usual) * PointsPerEmu, 0, 1000);
        return new ShapeText(paragraphs)
        {
            Font = new CellStyle
            {
                FontName = font.FontName,
                FontSize = font.FontSize,
                Color = font.Color,
                Bold = font.Bold ?? false,
                Italic = font.Italic ?? false,
                Underline = font.Underline ?? false,
                Strike = font.Strike ?? false,
            },
            Anchor = (own.TextFlags >> 4 & 7) switch { 2 => CellVerticalAlign.Center, 3 => CellVerticalAlign.Bottom, _ => CellVerticalAlign.Top },
            Insets = (Inset(0, 91440), Inset(1, 45720), Inset(2, 91440), Inset(3, 45720)),
            Wrap = properties.GetValueOrDefault(WrapText) != 2,
            Flow = own.TextRotation switch
            {
                1 => ShapeTextFlow.Stacked,
                2 => ShapeTextFlow.Up,
                3 => properties.GetValueOrDefault(TextFlow) == 1 ? ShapeTextFlow.EastAsian : ShapeTextFlow.Down,
                _ => ShapeTextFlow.Across,
            },
        };
    }
}
