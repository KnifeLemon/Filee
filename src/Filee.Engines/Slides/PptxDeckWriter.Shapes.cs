// The elements of a slide as PresentationML. The model places them as DrawingML does (a box, a turn, mirroring, groups with
// a child space), so they are written as they are:
//
// - Shapes (p:sp): the preset the reader knows the shape by where it draws the same outlines (PresetMatch), else the
//   outlines as custom geometry in the box's own coordinates, with the text area as guides so it grows with the shape.
//   Where a preset's text area is another than the shape's, the insets make up for it.
// - Straight lines are p:cxnSp between their two ends; connectors with elbows or curves are the preset connector that runs
//   the same way (turned or mirrored as needed), else a shape with their path. A connector is joined to the shapes at its ends
//   when the end is at one of their connection sites.
// - Pictures are p:pic with crop, fill rectangle and recolouring; shapes filled with a picture keep it as their fill.
// - Tables are a:tbl in a graphic frame, in the plain table style, every cell with its own fill, borders and margins.
//   PowerPoint has no tables in groups: one in a group goes on the slide, over the group.
// - Charts are chart parts with their workbook (OoxmlChartWriter); those of Office 2016's kinds are their picture.
//
// Elements with broken numbers, and shapes that show nothing, are left out.

using System.Text;
using Filee.Engines.Charts;
using Filee.Engines.Documents;
using Filee.Engines.Odf;
using SkiaSharp;
using static Filee.Engines.Hwp.Hwpx.Pptx.PresentationPackage;

namespace Filee.Engines.Slides;

internal sealed partial class PptxDeckWriter
{
    private const string TableUri = "http://schemas.openxmlformats.org/drawingml/2006/table";
    private const string ChartNamespace = "http://schemas.openxmlformats.org/drawingml/2006/chart";

    /// <summary>PowerPoint's "No Style, No Grid", which every table written names: its cells say everything themselves.</summary>
    private const string PlainTable = "{2D5ABB26-0587-4C30-8999-92F81FD0307C}";

    private static readonly string PlainTableStyle =
        $"<a:tblStyle styleId=\"{PlainTable}\" styleName=\"No Style, No Grid\"><a:wholeTbl><a:tcTxStyle><a:fontRef idx=\"minor\"><a:scrgbClr r=\"0\" g=\"0\" b=\"0\"/></a:fontRef><a:schemeClr val=\"tx1\"/></a:tcTxStyle>" +
        "<a:tcStyle><a:tcBdr>" + string.Concat(new[] { "left", "right", "top", "bottom", "insideH", "insideV" }.Select(side => $"<a:{side}><a:ln><a:noFill/></a:ln></a:{side}>")) +
        "</a:tcBdr><a:fill><a:noFill/></a:fill></a:tcStyle></a:wholeTbl></a:tblStyle>";

    /// <summary>Presets whose connection sites are the middles of their box's sides: top, left, bottom, right.</summary>
    private static readonly HashSet<string> FourSites = ["rect", "roundRect", "diamond", "flowChartProcess", "flowChartAlternateProcess", "flowChartDecision", "flowChartTerminator"];

    private bool _tables;
    private int _charts;

    /// <summary>Tables met in the group being written, to go after it, with where they are on the slide.</summary>
    private readonly List<(SlideTable Table, SKMatrix Matrix)> _hoisted = [];

    /// <param name="parent">The coordinates the element is in → the slide's (for tables in groups).</param>
    private void Element(StringBuilder sb, SlideElement element, SKMatrix parent, int depth)
    {
        _token.ThrowIfCancellationRequested();
        if (depth > _limits.MaxNestingDepth)
            throw DocumentLimits.Exceeded($"The slide's groups are nested more than {_limits.MaxNestingDepth} deep.");
        if (Box(element.Bounds) is null || !float.IsFinite(element.Rotation))
            return;
        switch (element)
        {
            case SlideGroup group:
                Group(sb, group, parent, depth);
                break;
            case SlideShape shape:
                Shape(sb, shape);
                break;
            case SlideTable table when depth > 0:
                _hoisted.Add((table, parent));
                break;
            case SlideTable table:
                Table(sb, table, table.Bounds);
                break;
        }
    }

    // ───────────────────────── Groups and placement ─────────────────────────

    private void Group(StringBuilder sb, SlideGroup group, SKMatrix parent, int depth)
    {
        var (box, child) = (group.Bounds, group.ChildBounds);
        if (Box(child) is null)
            return;
        var id = _part.Id(group);
        var children = new StringBuilder();
        var inner = parent.PreConcat(SlideRenderer.Local(group))
            .PreConcat(SKMatrix.CreateScale(child.Width > 0 ? box.Width / child.Width : 1, child.Height > 0 ? box.Height / child.Height : 1))
            .PreConcat(SKMatrix.CreateTranslation(-child.Left, -child.Top));
        foreach (var item in group.Children)
            Element(children, item, inner, depth + 1);
        if (children.Length > 0)
        {
            sb.Append($"<p:grpSp><p:nvGrpSpPr>{NonVisual(id, group, "Group")}<p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm{Turned(group)}>{Offset(box)}")
              .Append($"<a:chOff x=\"{N(Emu(child.Left))}\" y=\"{N(Emu(child.Top))}\"/><a:chExt cx=\"{N(Size(child.Width))}\" cy=\"{N(Size(child.Height))}\"/></a:xfrm>{Effects(group.Effects)}</p:grpSpPr>")
              .Append(children).Append("</p:grpSp>");
        }
        if (depth > 0 || _hoisted.Count == 0)
            return;
        // The tables that were in the group, where they stood on the slide (PowerPoint has no turned tables either).
        foreach (var (table, matrix) in _hoisted)
        {
            var center = matrix.MapPoint(table.Bounds.MidX, table.Bounds.MidY);
            var (width, height) = (table.Bounds.Width * matrix.MapVector(1, 0).Length, table.Bounds.Height * matrix.MapVector(0, 1).Length);
            var place = SKRect.Create(center.X - width / 2, center.Y - height / 2, width, height);
            if (Box(place) is not null)
                Table(sb, table, place);
        }
        _hoisted.Clear();
    }

    /// <summary>A size in EMU: never negative.</summary>
    private long Size(float points) => Math.Max(0, Emu(points));

    private string Offset(SKRect box) => $"<a:off x=\"{N(Emu(box.Left))}\" y=\"{N(Emu(box.Top))}\"/><a:ext cx=\"{N(Size(box.Width))}\" cy=\"{N(Size(box.Height))}\"/>";

    private string Xfrm(SKRect box) => $"<a:xfrm>{Offset(box)}</a:xfrm>";

    private static string Turned(SlideElement element) => Turned(Angle(element.Rotation), element.FlipHorizontal, element.FlipVertical);

    private static string Turned(long rotation, bool flipHorizontal, bool flipVertical) =>
        (rotation == 0 ? "" : $" rot=\"{N(rotation)}\"") + (flipHorizontal ? " flipH=\"1\"" : "") + (flipVertical ? " flipV=\"1\"" : "");

    /// <summary>An element's p:cNvPr: its id, name, description and link.</summary>
    private string NonVisual(int id, SlideElement element, string kind)
    {
        var name = element.Name is { } own ? OdfXml.Escape(own) : $"{kind} {N(id - 1)}";
        var description = element.Description is { } text ? $" descr=\"{OdfXml.Escape(text)}\"" : "";
        var link = Click(element.Link);
        return $"<p:cNvPr id=\"{N(id)}\" name=\"{name}\"{description}" + (link.Length == 0 ? "/>" : $">{link}</p:cNvPr>");
    }

    private static bool Near(SKRect a, SKRect? b) =>
        b is { } o && Math.Abs(a.Left - o.Left) < 0.1f && Math.Abs(a.Top - o.Top) < 0.1f && Math.Abs(a.Right - o.Right) < 0.1f && Math.Abs(a.Bottom - o.Bottom) < 0.1f;

    // ───────────────────────── Shapes ─────────────────────────

    private void Shape(StringBuilder sb, SlideShape shape)
    {
        var slot = _slots.GetValueOrDefault(shape);
        var text = shape.Text is { IsEmpty: false } frame ? frame : null;
        if (slot is null && shape.Fill is null && shape.Line is null && text is null)
            return;
        if (shape.Chart is { } chart && Chart(sb, shape, chart))
            return;
        if (shape.IsPicture && text is null && shape.Fill is PictureFill { Tile: null } picture)
        {
            if (BlipFill("p:blipFill", picture) is { Length: > 0 } blip)
            {
                var id = _part.Id(shape);
                sb.Append($"<p:pic><p:nvPicPr>{NonVisual(id, shape, "Picture")}<p:cNvPicPr><a:picLocks noChangeAspect=\"1\"/></p:cNvPicPr><p:nvPr/></p:nvPicPr>{blip}")
                  .Append($"<p:spPr><a:xfrm{Turned(shape)}>{Offset(shape.Bounds)}</a:xfrm>{Geometry(shape, null).Xml}{Line(shape.Line)}{Effects(shape.Effects)}{ThreeD(shape.ThreeD)}</p:spPr></p:pic>");
            }
            return;
        }
        if (text is null && slot is null && shape.Line is not null && (shape.Fill is null || shape.Paths.All(p => p.Fill == PathFill.None)) && Connector(sb, shape))
            return;

        var hasMath = text is not null && HasMath(text);
        if (!hasMath)
        {
            sb.Append(ShapeXml(shape, slot, text, math: false, null));
            return;
        }
        // Equations as Office Math for readers that have it; for others a picture of the text, or its linear form.
        var choice = ShapeXml(shape, slot, text, math: true, null);
        var drawn = shape.Fill is null && shape.Line is null ? TextPicture(shape) : null;
        sb.Append(Hwp.Hwpx.Pptx.PptxWriter.Alternate(choice, ShapeXml(shape, slot, drawn is null ? text : null, math: false, drawn)));
    }

    /// <param name="math">Equations as Office Math; else their linear text.</param>
    /// <param name="picture">A picture that stands for the text (its relationship); null for none.</param>
    private string ShapeXml(SlideShape shape, Slot? slot, SlideTextFrame? text, bool math, string? picture)
    {
        var id = _part.Id(shape);
        var sb = new StringBuilder("<p:sp><p:nvSpPr>");
        var plain = slot is null && shape.Fill is null && shape.Line is null && text is not null && Whole(shape.Paths, shape.Bounds);
        sb.Append(NonVisual(id, shape, slot is not null ? PlaceholderName(slot.Kind) : plain ? "TextBox" : "Shape"));
        sb.Append(slot is not null ? $"<p:cNvSpPr><a:spLocks noGrp=\"1\"/></p:cNvSpPr><p:nvPr>{slot.Tag(_layout is not null && IsTitleSlide(_layout))}</p:nvPr>"
            : plain ? "<p:cNvSpPr txBox=\"1\"/><p:nvPr/>" : "<p:cNvSpPr/><p:nvPr/>");
        sb.Append("</p:nvSpPr><p:spPr>");

        var geometry = Geometry(shape, text);
        // A placeholder in its layout's box, a plain rectangle without fill or line, says nothing of it again.
        if (slot is null || Inherited(slot) is not { } box || !Near(shape.Bounds, box) || Turned(shape).Length > 0)
            sb.Append($"<a:xfrm{Turned(shape)}>{Offset(shape.Bounds)}</a:xfrm>");
        if (slot is null || !Whole(shape.Paths, shape.Bounds) && shape.Paths.Count > 0)
            sb.Append(geometry.Xml);
        if (picture is not null)
            sb.Append($"<a:blipFill><a:blip r:embed=\"{picture}\"/><a:stretch><a:fillRect/></a:stretch></a:blipFill>");
        else if (shape.Paths.Count > 0)
            sb.Append(shape.Fill is null ? slot is null ? "<a:noFill/>" : "" : Fill(shape.Fill));
        sb.Append(shape.Paths.Count > 0 ? Line(shape.Line, inherited: slot is not null || plain) : "").Append(Effects(shape.Effects)).Append(ThreeD(shape.ThreeD)).Append("</p:spPr>");
        if (text is not null)
            sb.Append(TextBody("p:txBody", text, slot, Bent(geometry.Frame ?? text, shape.Bounds), math));
        else if (picture is not null)
            sb.Append("<p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:rPr lang=\"en-US\"><a:noFill/></a:rPr><a:t> </a:t></a:r></a:p></p:txBody>");
        else if (slot is not null)
            sb.Append("<p:txBody><a:bodyPr/><a:lstStyle/><a:p/></p:txBody>");
        return sb.Append("</p:sp>").ToString();
    }

    /// <summary>The box a slide's placeholder inherits: its layout's.</summary>
    private SKRect? Inherited(Slot slot) =>
        _layout?.Slots.FirstOrDefault(s => s.Kind == slot.Kind && s.Index == slot.Index)?.Bounds
        ?? (slot.Kind is PlaceholderKind.DateTime or PlaceholderKind.Footer or PlaceholderKind.SlideNumber ? _master.Placeholders.FirstOrDefault(p => p.Kind == slot.Kind)?.Bounds : null);

    // ───────────────────────── Geometry ─────────────────────────

    /// <summary>A single filled and stroked outline that is the shape's whole box.</summary>
    private static bool Whole(IReadOnlyList<SlidePath> paths, SKRect box) =>
        paths is [{ Fill: PathFill.Normal, Stroke: true } only] && only.Path.IsRect && Near(only.Path.Bounds, new SKRect(0, 0, box.Width, box.Height));

    /// <summary>
    /// A shape's geometry, and the text frame with the insets it needs in it (null: its own): the preset that draws its
    /// outlines, else the outlines themselves.
    /// </summary>
    private (string Xml, SlideTextFrame? Frame) Geometry(SlideShape shape, SlideTextFrame? text)
    {
        var (w, h) = (shape.Bounds.Width, shape.Bounds.Height);
        if (shape.Paths.Count == 0 || Whole(shape.Paths, shape.Bounds) && (text?.Area is not { } area || Near(area, new SKRect(0, 0, w, h))))
            return (Preset(new SlidePreset("rect")), null);
        var candidate = shape.Preset ?? (shape.Paths is [{ Fill: PathFill.Normal } only] && only.Path.IsOval ? new SlidePreset("ellipse") : new SlidePreset("rect"));
        if (PresetMatch.Of(candidate, shape.Paths, w, h) is { } match)
        {
            if (text is null)
                return (Preset(candidate), null);
            if (Refit(text, text.Area ?? new SKRect(0, 0, w, h), match.TextRect ?? new SKRect(0, 0, w, h)) is { } frame)
                return (Preset(candidate), frame);
        }
        return (Custom(shape.Paths, w, h, text?.Area, _scale), null);
    }

    private static string Preset(SlidePreset preset) => $"<a:prstGeom prst=\"{preset.Name}\">{AdjustValues(preset)}</a:prstGeom>";

    private static string AdjustValues(SlidePreset preset)
    {
        var adjust = string.Concat((preset.Adjust ?? new Dictionary<string, double>()).Select(a => $"<a:gd name=\"{OdfXml.Escape(a.Key)}\" fmla=\"val {N((long)Math.Round(a.Value))}\"/>"));
        return adjust.Length == 0 ? "<a:avLst/>" : $"<a:avLst>{adjust}</a:avLst>";
    }

    /// <summary>
    /// The frame whose insets put the text where <paramref name="own"/> has it in a shape whose text area is
    /// <paramref name="preset"/>; null when it can't be. Text centred both ways may have less room at the sides, since it
    /// stays where it is.
    /// </summary>
    private static SlideTextFrame? Refit(SlideTextFrame text, SKRect own, SKRect preset)
    {
        if (Near(own, preset))
            return text;
        var insets = new SKRect(text.InsetLeft + own.Left - preset.Left, text.InsetTop + own.Top - preset.Top, text.InsetRight + preset.Right - own.Right, text.InsetBottom + preset.Bottom - own.Bottom);
        if (insets.Left < 0 || insets.Top < 0 || insets.Right < 0 || insets.Bottom < 0)
        {
            var centred = text is { Anchor: TextAnchor.Middle, Direction: TextDirection.Horizontal, Columns: <= 1 } && text.Paragraphs.All(p => p.Format.Align == Hwp.Hwpx.HAlign.Center)
                          && Math.Abs(insets.Left - insets.Right) < 0.5f && Math.Abs(insets.Top - insets.Bottom) < 0.5f;
            if (!centred)
                return null;
        }
        return With(text, Math.Max(0, insets.Left), Math.Max(0, insets.Top), Math.Max(0, insets.Right), Math.Max(0, insets.Bottom));
    }

    /// <summary>A frame's settings (not its paragraphs) with other insets.</summary>
    private static SlideTextFrame With(SlideTextFrame frame, float left, float top, float right, float bottom) => new()
    {
        InsetLeft = left,
        InsetTop = top,
        InsetRight = right,
        InsetBottom = bottom,
        Anchor = frame.Anchor,
        AnchorCenter = frame.AnchorCenter,
        Wrap = frame.Wrap,
        Direction = frame.Direction,
        Upright = frame.Upright,
        Columns = frame.Columns,
        ColumnGap = frame.ColumnGap,
        Rotation = frame.Rotation,
        Warp = frame.Warp,
        ThreeD = frame.ThreeD,
    };

    /// <summary>The settings of a frame bent between edges of its own, as those of the warp that has them; as they are when none does.</summary>
    private static SlideTextFrame Bent(SlideTextFrame settings, SKRect box)
    {
        if (settings.Edges is not { } edges || Warp(edges, box) is not var (warp, room))
            return settings;
        var frame = With(settings, Math.Max(0, room.Left), Math.Max(0, room.Top), Math.Max(0, box.Width - room.Right), Math.Max(0, box.Height - room.Bottom));
        frame.Warp = warp;
        return frame;
    }

    /// <summary>The warp of DrawingML that bends text into these edges in a shape's box.</summary>
    private static (SlidePreset Warp, SKRect Room)? Warp(SlideTextEdges edges, SKRect box) =>
        TextWarps.Match(edges) is var (warp, room) && room.Left > -1 && room.Top > -1 && room.Right < box.Width + 1 && room.Bottom < box.Height + 1 ? (warp, room) : null;

    /// <summary>What the deck's note names: what its reader left out, and Fontwork no text warp is like, whose text is written unbent.</summary>
    public static IReadOnlyList<Core.Conversion.LeftOutPart> LeftOut(SlideDeck deck)
    {
        var open = new Stack<SlideElement>(deck.Slides.SelectMany(s => s.Elements));
        while (open.Count > 0)
        {
            var element = open.Pop();
            foreach (var child in (element as SlideGroup)?.Children ?? [])
                open.Push(child);
            if (element is SlideShape { Text: { IsEmpty: false, Edges: { } edges } } shape && Warp(edges, shape.Bounds) is null)
                return SlideLeftOut.With(deck.LeftOut, "wordart");
        }
        return deck.LeftOut;
    }

    /// <summary>Outlines as custom geometry in a path space of the box's size, the text area as shares of it.</summary>
    /// <param name="scale">Points of the file to a point of the model.</param>
    internal static string Custom(IReadOnlyList<SlidePath> paths, float width, float height, SKRect? area, double scale)
    {
        long Emu(double points) => Emus(points, scale);
        var (w, h) = (Math.Max(1, Emu(width)), Math.Max(1, Emu(height)));
        var sb = new StringBuilder("<a:custGeom><a:avLst/>");
        if (area is { } a && float.IsFinite(a.Left) && float.IsFinite(a.Top) && float.IsFinite(a.Right) && float.IsFinite(a.Bottom))
        {
            string Guide(string name, string side, float value, long whole) => $"<a:gd name=\"{name}\" fmla=\"*/ {side} {N(Emu(value))} {N(whole)}\"/>";
            sb.Append($"<a:gdLst>{Guide("tl", "w", a.Left, w)}{Guide("tt", "h", a.Top, h)}{Guide("tr", "w", a.Right, w)}{Guide("tb", "h", a.Bottom, h)}</a:gdLst>")
              .Append("<a:ahLst/><a:cxnLst/><a:rect l=\"tl\" t=\"tt\" r=\"tr\" b=\"tb\"/>");
        }
        else
        {
            sb.Append("<a:gdLst/><a:ahLst/><a:cxnLst/><a:rect l=\"l\" t=\"t\" r=\"r\" b=\"b\"/>");
        }
        sb.Append("<a:pathLst>");
        foreach (var path in paths)
        {
            if (path.Fill == PathFill.None && !path.Stroke || Commands(path.Path, scale) is not { Length: > 0 } commands)
                continue;
            var fill = path.Fill switch
            {
                PathFill.None => " fill=\"none\"",
                PathFill.Lighten => " fill=\"lighten\"",
                PathFill.LightenLess => " fill=\"lightenLess\"",
                PathFill.Darken => " fill=\"darken\"",
                PathFill.DarkenLess => " fill=\"darkenLess\"",
                _ => "",
            };
            sb.Append($"<a:path w=\"{N(w)}\" h=\"{N(h)}\"{fill}{(path.Stroke ? "" : " stroke=\"0\"")}>{commands}</a:path>");
        }
        return sb.Append("</a:pathLst></a:custGeom>").ToString();
    }

    /// <summary>An outline's commands; empty when it draws nothing.</summary>
    private static string Commands(SKPath path, double scale)
    {
        long Emu(double points) => Emus(points, scale);
        var sb = new StringBuilder();
        var points = new SKPoint[4];
        var drawn = false;
        string Point(SKPoint p) => $"<a:pt x=\"{N(Emu(p.X))}\" y=\"{N(Emu(p.Y))}\"/>";
        using var iterator = path.CreateRawIterator();
        SKPathVerb verb;
        while ((verb = iterator.Next(points)) != SKPathVerb.Done)
        {
            switch (verb)
            {
                case SKPathVerb.Move:
                    sb.Append($"<a:moveTo>{Point(points[0])}</a:moveTo>");
                    continue;
                case SKPathVerb.Line:
                    sb.Append($"<a:lnTo>{Point(points[1])}</a:lnTo>");
                    break;
                case SKPathVerb.Quad:
                    sb.Append($"<a:quadBezTo>{Point(points[1])}{Point(points[2])}</a:quadBezTo>");
                    break;
                case SKPathVerb.Conic:
                    var quads = SKPath.ConvertConicToQuads(points[0], points[1], points[2], iterator.ConicWeight(), 2);
                    for (var i = 1; i + 1 < quads.Length; i += 2)
                        sb.Append($"<a:quadBezTo>{Point(quads[i])}{Point(quads[i + 1])}</a:quadBezTo>");
                    break;
                case SKPathVerb.Cubic:
                    sb.Append($"<a:cubicBezTo>{Point(points[1])}{Point(points[2])}{Point(points[3])}</a:cubicBezTo>");
                    break;
                case SKPathVerb.Close:
                    sb.Append("<a:close/>");
                    continue;
            }
            drawn = true;
        }
        return drawn ? sb.ToString() : "";
    }

    // ───────────────────────── Lines and connectors ─────────────────────────

    /// <summary>
    /// A line of one contour as a p:cxnSp: straight, or the preset connector that runs along it; false when it is
    /// neither (it is then written as a shape).
    /// </summary>
    private bool Connector(StringBuilder sb, SlideShape shape)
    {
        if (shape.Paths is not [{ Stroke: true } only] || PresetMatch.Flatten(only.Path) is not [var points])
            return false;
        var (start, end) = (points[0], points[^1]);
        if (points.Count == 2)
        {
            // Between its ends, mirrored to run the right way; the box is the line's own when it isn't the whole one.
            var line = new SKRect(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y), Math.Max(start.X, end.X), Math.Max(start.Y, end.Y));
            if (!Near(line, new SKRect(0, 0, shape.Bounds.Width, shape.Bounds.Height)))
            {
                if (Turned(shape).Length > 0)
                    return false;
                line.Offset(shape.Bounds.Left, shape.Bounds.Top);
            }
            else
            {
                line = shape.Bounds;
            }
            Connector(sb, shape, line, Angle(shape.Rotation), shape.FlipHorizontal ^ start.X > end.X, shape.FlipVertical ^ start.Y > end.Y,
                new SlidePreset(shape.Connection is null ? "line" : "straightConnector1"));
            return true;
        }
        if (Turned(shape).Length > 0)
            return false;

        // With bends: as the preset runs, from the box's top left to its bottom right, leaving across or (turned a quarter) down.
        var (across, down) = (Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y));
        if (across < 0.5f || down < 0.5f)
            return false;
        var center = new SKPoint(shape.Bounds.Left + (start.X + end.X) / 2, shape.Bounds.Top + (start.Y + end.Y) / 2);
        foreach (var turned in new[] { false, true })
        {
            // Turned a quarter, across goes down and down goes left.
            var (flipH, flipV) = turned ? (end.Y < start.Y, end.X > start.X) : (end.X < start.X, end.Y < start.Y);
            var (w, h) = turned ? (down, across) : (across, down);
            var placed = SKMatrix.CreateTranslation((start.X + end.X) / 2, (start.Y + end.Y) / 2)
                .PreConcat(SKMatrix.CreateRotationDegrees(turned ? 90 : 0)).PreConcat(SKMatrix.CreateScale(flipH ? -1 : 1, flipV ? -1 : 1))
                .PreConcat(SKMatrix.CreateTranslation(-w / 2, -h / 2));
            if (!placed.TryInvert(out var back))
                return false;
            using var own = new SKPath(only.Path);
            own.Transform(back);
            var bend = back.MapPoint(points[1]).X;
            var middle = Math.Round(Math.Clamp(bend / w, -100, 100) * 100_000);
            SlidePreset[] candidates =
            [
                new("bentConnector2"), new("bentConnector3", new Dictionary<string, double> { ["adj1"] = middle }),
                new("curvedConnector2"), new("curvedConnector3", new Dictionary<string, double> { ["adj1"] = 50_000 }),
            ];
            foreach (var candidate in candidates)
            {
                if (PresetMatch.Of(candidate, [new SlidePath(own, PathFill.None)], w, h) is null)
                    continue;
                Connector(sb, shape, SKRect.Create(center.X - w / 2, center.Y - h / 2, w, h), turned ? 5_400_000 : 0, flipH, flipV, candidate);
                return true;
            }
        }
        return false;
    }

    private void Connector(StringBuilder sb, SlideShape shape, SKRect box, long rotation, bool flipHorizontal, bool flipVertical, SlidePreset preset)
    {
        var id = _part.Id(shape);
        var joins = "";
        if (shape.Connection is { } connection && PresetMatch.Flatten(shape.Paths[0].Path) is [var points])
        {
            string Join(string name, SlideShape? target, SKPoint point) =>
                target is not null && Site(target, new SKPoint(shape.Bounds.Left + point.X, shape.Bounds.Top + point.Y)) is { } site ? $"<a:{name} id=\"{N(_part.Id(target))}\" idx=\"{N(site)}\"/>" : "";
            joins = Join("stCxn", connection.Start, points[0]) + Join("endCxn", connection.End, points[^1]);
        }
        sb.Append($"<p:cxnSp><p:nvCxnSpPr>{NonVisual(id, shape, "Connector")}{(joins.Length == 0 ? "<p:cNvCxnSpPr/>" : $"<p:cNvCxnSpPr>{joins}</p:cNvCxnSpPr>")}<p:nvPr/></p:nvCxnSpPr>")
          .Append($"<p:spPr><a:xfrm{Turned(rotation, flipHorizontal, flipVertical)}>{Offset(box)}</a:xfrm>{Preset(preset)}{Line(shape.Line)}{Effects(shape.Effects)}{ThreeD(shape.ThreeD)}</p:spPr></p:cxnSp>");
    }

    /// <summary>
    /// The connection site of an upright shape a point is at, for the shapes whose sites Filee knows: the middles of a
    /// box's sides, an ellipse's eight; null for others and when it is at none.
    /// </summary>
    private int? Site(SlideShape shape, SKPoint point)
    {
        if (Turned(shape).Length > 0 || Box(shape.Bounds) is not { } box || shape.Fill is null && shape.Line is null && shape.Text is null)
            return null;
        var name = Whole(shape.Paths, box) ? "rect" : shape.Preset?.Name;
        SKPoint[] sites;
        if (name is not null && FourSites.Contains(name))
        {
            sites = [new(box.MidX, box.Top), new(box.Left, box.MidY), new(box.MidX, box.Bottom), new(box.Right, box.MidY)];
        }
        else if (name == "ellipse")
        {
            var (dx, dy) = (box.Width / 2 * MathF.Sqrt(0.5f), box.Height / 2 * MathF.Sqrt(0.5f));
            sites =
            [
                new(box.MidX, box.Top), new(box.MidX - dx, box.MidY - dy), new(box.Left, box.MidY), new(box.MidX - dx, box.MidY + dy),
                new(box.MidX, box.Bottom), new(box.MidX + dx, box.MidY + dy), new(box.Right, box.MidY), new(box.MidX + dx, box.MidY - dy),
            ];
        }
        else
        {
            return null;
        }
        var nearest = Enumerable.Range(0, sites.Length).MinBy(i => SKPoint.Distance(sites[i], point));
        return SKPoint.Distance(sites[nearest], point) <= 2 ? nearest : null;
    }

    // ───────────────────────── Tables ─────────────────────────

    private void Table(StringBuilder sb, SlideTable table, SKRect box)
    {
        var columns = table.Columns.Length;
        if (columns == 0 || table.Rows.Count == 0)
            return;
        _tables = true;
        var (scaleX, scaleY) = (table.Bounds.Width > 0 ? box.Width / table.Bounds.Width : 1, table.Bounds.Height > 0 ? box.Height / table.Bounds.Height : 1);
        var id = _part.Id(table);
        sb.Append($"<p:graphicFrame><p:nvGraphicFramePr>{NonVisual(id, table, "Table")}<p:cNvGraphicFramePr><a:graphicFrameLocks noGrp=\"1\"/></p:cNvGraphicFramePr><p:nvPr/></p:nvGraphicFramePr>")
          .Append($"<p:xfrm>{Offset(box)}</p:xfrm><a:graphic><a:graphicData uri=\"{TableUri}\"><a:tbl><a:tblPr>{(table.Fill is null ? "" : Fill(table.Fill))}{Effects(table.Effects)}<a:tableStyleId>{PlainTable}</a:tableStyleId></a:tblPr><a:tblGrid>");
        foreach (var width in table.Columns)
            sb.Append($"<a:gridCol w=\"{N(Size(float.IsFinite(width) ? width * scaleX : 0))}\"/>");
        sb.Append("</a:tblGrid>");

        // Which cell covers each place: the first one spanning over it, reading by rows.
        var covering = new (int Row, int Column)?[table.Rows.Count, columns];
        var spans = new Dictionary<(int Row, int Column), (int Rows, int Across)>();
        for (var r = 0; r < table.Rows.Count; r++)
        {
            _token.ThrowIfCancellationRequested();
            sb.Append($"<a:tr h=\"{N(Size(float.IsFinite(table.Rows[r].Height) ? table.Rows[r].Height * scaleY : 0))}\">");
            for (var c = 0; c < columns; c++)
            {
                if (covering[r, c] is { } owner)
                {
                    // Under a merged cell: merged with the one to its left, above it, or both; the first of a row or column says how far.
                    var (top, left) = (r == owner.Row, c == owner.Column);
                    var (down, wide) = spans[owner];
                    var span = top && down > 1 ? $" rowSpan=\"{N(down)}\"" : left && wide > 1 ? $" gridSpan=\"{N(wide)}\"" : "";
                    sb.Append($"<a:tc{span}{(left ? "" : " hMerge=\"1\"")}{(top ? "" : " vMerge=\"1\"")}><a:txBody><a:bodyPr/><a:lstStyle/><a:p/></a:txBody><a:tcPr/></a:tc>");
                    continue;
                }
                var cell = c < table.Rows[r].Cells.Count ? table.Rows[r].Cells[c] : null;
                if (cell is null || cell.Covered)
                {
                    sb.Append("<a:tc><a:txBody><a:bodyPr/><a:lstStyle/><a:p/></a:txBody><a:tcPr/></a:tc>");
                    continue;
                }
                var (rows, across) = (Math.Clamp(cell.RowSpan, 1, table.Rows.Count - r), Math.Clamp(cell.ColumnSpan, 1, columns - c));
                // Not over a place another cell covers already.
                for (var i = 1; i < across; i++)
                {
                    if (covering[r, c + i] is not null)
                        across = i;
                }
                spans[(r, c)] = (rows, across);
                for (var i = 0; i < rows; i++)
                {
                    for (var j = 0; j < across; j++)
                        covering[r + i, c + j] ??= (r, c);
                }
                sb.Append("<a:tc").Append(rows > 1 ? $" rowSpan=\"{N(rows)}\"" : "").Append(across > 1 ? $" gridSpan=\"{N(across)}\"" : "").Append('>');
                sb.Append(TextBody("a:txBody", cell.Text, null, new SlideTextFrame(), math: false, cell: true)).Append(CellProperties(cell)).Append("</a:tc>");
            }
            sb.Append("</a:tr>");
        }
        sb.Append("</a:tbl></a:graphicData></a:graphic></p:graphicFrame>");
    }

    private string CellProperties(SlideTableCell cell)
    {
        var frame = cell.Text;
        var sb = new StringBuilder($"<a:tcPr marL=\"{N(Size(frame.InsetLeft))}\" marR=\"{N(Size(frame.InsetRight))}\" marT=\"{N(Size(frame.InsetTop))}\" marB=\"{N(Size(frame.InsetBottom))}\"");
        if (Vertical(frame) is { } vertical)
            sb.Append($" vert=\"{vertical}\"");
        if (frame.Anchor != TextAnchor.Top)
            sb.Append($" anchor=\"{Anchor(frame.Anchor)}\"");
        if (frame.AnchorCenter)
            sb.Append(" anchorCtr=\"1\"");
        sb.Append('>');
        foreach (var (name, line) in new[] { ("lnL", cell.Left), ("lnR", cell.Right), ("lnT", cell.Top), ("lnB", cell.Bottom), ("lnTlToBr", cell.DiagonalDown), ("lnBlToTr", cell.DiagonalUp) })
        {
            if (line is not null)
                sb.Append(Line(line, name: name));
        }
        if (cell.ThreeD is { BevelTop: { } bevel } three)
            sb.Append($"<a:cell3D prstMaterial=\"{Name(three.Material, "plastic")}\">{Bevel("bevel", bevel)}{LightRig(three.Light)}</a:cell3D>");
        return sb.Append(cell.Fill is null ? "<a:noFill/>" : Fill(cell.Fill)).Append("</a:tcPr>").ToString();
    }

    // ───────────────────────── Charts ─────────────────────────

    /// <summary>A chart as a chart part with its workbook; false for one that can't be written so (its picture is).</summary>
    private bool Chart(StringBuilder sb, SlideShape shape, Chart chart)
    {
        if (!OoxmlChartWriter.CanWrite(chart))
            return false;
        var number = N(++_charts);
        var name = $"ppt/charts/chart{number}.xml";
        Write(name, OoxmlChartWriter.Xml(chart, "rId1"), OoxmlChartWriter.ContentType);
        _package.Write($"ppt/charts/_rels/chart{number}.xml.rels", Rels(("rId1", "package", $"../embeddings/Microsoft_Excel_Sheet{number}.xlsx")));
        using (var workbook = _package.Create($"ppt/embeddings/Microsoft_Excel_Sheet{number}.xlsx", "xlsx", OoxmlChartWriter.WorkbookType, compress: false))
            workbook.Write(OoxmlChartWriter.Workbook(chart));
        var id = _part.Id(shape);
        sb.Append($"<p:graphicFrame><p:nvGraphicFramePr>{NonVisual(id, shape, "Chart")}<p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr><p:xfrm{Turned(shape)}>{Offset(shape.Bounds)}</p:xfrm>")
          .Append($"<a:graphic><a:graphicData uri=\"{ChartNamespace}\"><c:chart xmlns:c=\"{ChartNamespace}\" r:id=\"{_part.Relate("chart", $"../charts/chart{number}.xml")}\"/></a:graphicData></a:graphic></p:graphicFrame>");
        return true;
    }
}
