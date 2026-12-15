// Title-block frames drawn side by side in model space (#535): with no layouts of its own, a drawing whose model space
// holds several sheet frames prints one PDF page per frame, each like a viewport onto model space at 1:1.

using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using ACadSharp.Types.Units;

namespace Filee.Engines.Cad;

internal sealed partial class CadSceneBuilder
{
    /// <summary>Standard sheets in millimetres, short side first: ISO A4–A0 and ANSI A–E.</summary>
    private static readonly (double Short, double Long)[] Sheets =
    [
        (210, 297), (297, 420), (420, 594), (594, 841), (841, 1189),
        (215.9, 279.4), (279.4, 431.8), (431.8, 558.8), (558.8, 863.6), (863.6, 1117.6),
    ];

    /// <summary>
    /// Drawing scales a frame may be drawn at (model units per sheet unit): metric ones and the imperial architectural
    /// ones (1/4" = 1'-0" is 48).
    /// </summary>
    private static readonly double[] FrameScales =
    [
        1, 2, 2.5, 4, 5, 8, 10, 12, 16, 20, 24, 25, 32, 40, 48, 50, 64, 75, 96, 100, 125, 128, 150, 192, 200, 250, 300,
        384, 400, 500, 600, 1000, 1250, 2000, 2500, 5000, 10000,
    ];

    /// <summary>How far a size may be off a sheet or a scale and still count as one.</summary>
    private const double FrameTolerance = 0.01;

    /// <summary>
    /// More frames than this are pieces of a drawing (a panel layout), not sheets; each page would draw all of model
    /// space again.
    /// </summary>
    private const int MaxFrames = 500;

    /// <summary>
    /// One sheet per sheet frame in model space, in reading order (top row first, then left to right). A frame is a
    /// closed rectangle, or a block reference whose largest closed rectangle is, the size of a standard sheet at a
    /// common drawing scale in the drawing's units; one inside another is part of it. Empty with fewer than two
    /// frames, or with more than <see cref="MaxFrames"/>, so the whole of model space stays one page.
    /// </summary>
    public static List<LayoutSheet> BuildFrames(CadDocument document, CancellationToken cancellationToken)
    {
        var millimetres = UnitMillimetres(document.Header?.InsUnits ?? UnitsType.Unitless);
        var frames = new List<Box2>();
        foreach (var entity in document.ModelSpace.Entities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entity.IsInvisible || entity.Layer is { } layer && !IsShown(layer))
                continue;
            var box = entity switch
            {
                LwPolyline polyline => RectangleOf(polyline, Affine3.Identity),
                Insert insert => FrameOf(insert),
                _ => null,
            };
            if (box is { } b && IsSheet(b, millimetres) && !frames.Any(f => Same(f, b)))
                frames.Add(b);
            if (frames.Count > MaxFrames)
                return [];
        }
        frames.RemoveAll(inner => frames.Any(outer => !Same(outer, inner) && Contains(outer, inner)));
        if (frames.Count < 2)
            return [];

        // Rows: a frame whose centre is level with a row's first frame joins that row.
        var rows = new List<List<Box2>>();
        foreach (var frame in frames.OrderByDescending(f => (f.MinY + f.MaxY) / 2))
        {
            var centre = (frame.MinY + frame.MaxY) / 2;
            if (rows.Count > 0 && centre >= rows[^1][0].MinY && centre <= rows[^1][0].MaxY)
                rows[^1].Add(frame);
            else
                rows.Add([frame]);
        }
        return [.. rows.SelectMany(r => r.OrderBy(f => f.MinX)).Select((frame, i) =>
        {
            // A little room around the frame, so its own border isn't clipped to half its width.
            var margin = Math.Max(frame.Width, frame.Height) * 0.0025;
            var view = Box2.Empty;
            view.Add(new Vec2(frame.MinX - margin, frame.MinY - margin));
            view.Add(new Vec2(frame.MaxX + margin, frame.MaxY + margin));
            var centre = new Vec2((frame.MinX + frame.MaxX) / 2, (frame.MinY + frame.MaxY) / 2);
            return new LayoutSheet($"Frame {i + 1}", new CadScene(), [new ViewportView(view, centre, 1)]);
        })];
    }

    /// <summary>
    /// True when nearly everything drawn lies in one of <paramref name="frames"/>. Otherwise the rectangles are only part
    /// of one drawing (tables on a floor plan), and a page per frame would leave the rest of it out. A little beside the
    /// sheets (a stray note) may stay out: one thing, or a tenth of a larger drawing.
    /// </summary>
    public static bool FramesHoldTheDrawing(IReadOnlyList<LayoutSheet> frames, CadScene scene, CancellationToken cancellationToken)
    {
        var views = frames.SelectMany(f => f.Viewports).Select(v => v.Frame).ToArray();
        int outside = 0, all = 0;
        foreach (var item in scene.Items)
        {
            if ((all & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var box = BoundsOf(item);
            if (box.IsEmpty)
                continue;
            all++;
            var (x, y) = ((box.MinX + box.MaxX) / 2, (box.MinY + box.MaxY) / 2);
            if (!Array.Exists(views, f => x >= f.MinX && x <= f.MaxX && y >= f.MinY && y <= f.MaxY))
                outside++;
        }
        return all > 0 && outside <= Math.Max(1, all * 0.1) && outside * 5 <= all;
    }

    /// <summary>Where <paramref name="item"/> is drawn; empty for a line without ends (XLINE, RAY), which is everywhere.</summary>
    private static Box2 BoundsOf(ScenePrimitive item)
    {
        var box = Box2.Empty;
        switch (item)
        {
            case StrokePrimitive stroke:
                foreach (var figure in stroke.Figures)
                    figure.AddTo(ref box);
                break;
            case FillPrimitive fill:
                foreach (var figure in fill.Figures)
                    figure.AddTo(ref box);
                break;
            case HatchLinesPrimitive hatch:
                foreach (var figure in hatch.Boundary)
                    figure.AddTo(ref box);
                break;
            case TextPrimitive text:
                box.Add(text.Origin);
                break;
            case PointPrimitive point:
                box.Add(point.Location);
                break;
        }
        return box;
    }

    /// <summary>Millimetres per drawing unit, or null for a unitless drawing (tried as millimetres and as inches).</summary>
    private static double? UnitMillimetres(UnitsType units) => units switch
    {
        UnitsType.Millimeters => 1,
        UnitsType.Centimeters => 10,
        UnitsType.Decimeters => 100,
        UnitsType.Meters => 1000,
        UnitsType.Inches => 25.4,
        UnitsType.Feet => 304.8,
        _ => null,
    };

    private static bool IsSheet(Box2 box, double? millimetres)
    {
        var (shortSide, longSide) = (Math.Min(box.Width, box.Height), Math.Max(box.Width, box.Height));
        if (shortSide <= 0)
            return false;
        foreach (var unit in millimetres is { } mm ? new[] { mm } : new[] { 1, 25.4 })
        {
            foreach (var sheet in Sheets)
            {
                var scale = longSide * unit / sheet.Long;
                if (Math.Abs(shortSide * unit / sheet.Short - scale) <= scale * FrameTolerance
                    && FrameScales.Any(s => Math.Abs(scale - s) <= s * FrameTolerance))
                    return true;
            }
        }
        return false;
    }

    /// <summary>The frame of a block reference: its block's largest closed rectangle, placed like the reference.</summary>
    private static Box2? FrameOf(Insert insert)
    {
        if (insert.Block is not { } block || insert.RowCount > 1 || insert.ColumnCount > 1)
            return null;
        var basePoint = block.BlockEntity?.BasePoint ?? default;
        var placement = Affine3.Ocs(insert.Normal)
            .Multiply(Affine3.Translation(insert.InsertPoint))
            .Multiply(Affine3.RotationZ(insert.Rotation))
            .Multiply(Affine3.Scale(insert.XScale, insert.YScale, insert.ZScale))
            .Multiply(Affine3.Translation(new Vec3(-basePoint.X, -basePoint.Y, -basePoint.Z)));
        return block.Entities.OfType<LwPolyline>()
            .Where(p => !p.IsInvisible && (p.Layer is null || IsShown(p.Layer)))
            .Select(p => RectangleOf(p, placement))
            .Where(b => b is not null)
            .MaxBy(b => b!.Value.Width * b.Value.Height);
    }

    /// <summary>The box of a closed, straight, axis-aligned four-cornered polyline after <paramref name="transform"/>.</summary>
    private static Box2? RectangleOf(LwPolyline polyline, Affine3 transform)
    {
        var points = polyline.Vertices.Select(v => v.Location).ToList();
        if (points.Count == 5 && points[0].Equals(points[4]))
            points.RemoveAt(4);
        else if (!polyline.IsClosed)
            return null;
        if (points.Count != 4 || polyline.Vertices.Any(v => v.Bulge != 0))
            return null;
        var m = transform.Multiply(Affine3.Ocs(polyline.Normal));
        var corners = points.Select(p => m.Point(new Vec3(p.X, p.Y, polyline.Elevation))).ToList();
        var box = Box2.Empty;
        foreach (var corner in corners)
            box.Add(corner);
        var snap = Math.Max(box.Width, box.Height) * 1e-6;
        // Every corner sits on the box's corners: a rectangle, not a rhombus or a turned one.
        return box.Width > 0 && box.Height > 0
               && corners.All(c => (Math.Abs(c.X - box.MinX) <= snap || Math.Abs(c.X - box.MaxX) <= snap)
                                   && (Math.Abs(c.Y - box.MinY) <= snap || Math.Abs(c.Y - box.MaxY) <= snap))
               && corners.Distinct().Count() == 4
            ? box
            : null;
    }

    private static bool Same(Box2 a, Box2 b)
    {
        var snap = Math.Max(a.Width, a.Height) * 1e-6;
        return Math.Abs(a.MinX - b.MinX) <= snap && Math.Abs(a.MinY - b.MinY) <= snap
               && Math.Abs(a.MaxX - b.MaxX) <= snap && Math.Abs(a.MaxY - b.MaxY) <= snap;
    }

    private static bool Contains(Box2 outer, Box2 inner) =>
        inner.MinX >= outer.MinX && inner.MaxX <= outer.MaxX && inner.MinY >= outer.MinY && inner.MaxY <= outer.MaxY;
}
