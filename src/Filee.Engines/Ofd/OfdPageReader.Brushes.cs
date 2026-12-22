// Colours (GB/T 33190-2016 §8.3) as brushes: plain colours in the grey, RGB and CMYK colour spaces of the resources
// (through their ICC profile when they name one Filee reads, by palette index too), tiled patterns, axial and radial
// shadings, and the two Gouraud shadings. A plain colour is a solid brush, a shading a gradient brush with its stops
// (a side it doesn't extend to is clear), a pattern a tile of the objects in its cell. Gouraud shadings, which PDF
// output through Skia can't write as vectors, are a picture of their triangles.

using System.Globalization;
using System.Xml.Linq;
using Filee.Engines.Xps;
using SkiaSharp;

namespace Filee.Engines.Ofd;

internal sealed partial class OfdPageReader
{
    /// <summary>Segments of a shading, and copies of them along a repeated one drawn as stops of their own.</summary>
    private const int MaxSegments = 4096, MaxRepeats = 64;

    /// <summary>Largest side, in pixels, of the picture of a Gouraud shading.</summary>
    private const int MaxMeshPixels = 1024;

    /// <summary>
    /// The brush of a colour element. <paramref name="toPage"/> maps the object's coordinates to the page's,
    /// <paramref name="area"/> is what the object covers in its own.
    /// </summary>
    private XpsBrush? Brush((XElement Element, OfdResources Resources) color, SKMatrix toPage, SKRect area)
    {
        var (element, resources) = color;
        var opacity = OfdReader.Number(OfdReader.Attr(element, "Alpha")) is { } alpha ? (float)Math.Clamp(alpha / 255, 0, 1) : 1;
        foreach (var child in element.Elements())
        {
            switch (child.Name.LocalName)
            {
                case "Pattern":
                    return Pattern(child, resources, toPage, opacity);
                case "AxialShd":
                    return Shading(child, resources, opacity, radial: false);
                case "RadialShd":
                    return Shading(child, resources, opacity, radial: true);
                case "GouraudShd":
                    return Mesh(child, resources, Triangles(child, resources), area, opacity);
                case "LaGouraudShd" or "LaGourandShd":
                    return Mesh(child, resources, Lattice(child, resources), area, opacity);
            }
        }
        return new XpsSolidBrush(Color(element, resources));
    }

    // ───────────────────────── Plain colours ─────────────────────────

    /// <summary>A plain colour with its alpha; black when it gives no value.</summary>
    private static SKColor Color(XElement element, OfdResources resources)
    {
        var alpha = OfdReader.Number(OfdReader.Attr(element, "Alpha")) is { } a ? (byte)Math.Clamp(Math.Round(a), 0, 255) : (byte)255;
        var space = (OfdReader.Attr(element, "ColorSpace")?.Trim() ?? resources.DefaultColorSpace) is { Length: > 0 } id ? resources.ColorSpace(id) : null;
        var value = OfdReader.Attr(element, "Value");
        if (value is null && space is not null && OfdReader.Number(OfdReader.Attr(element, "Index")) is { } index && index >= 0 && index < space.Palette.Length)
            value = space.Palette[(int)index];
        return Color(value, space).WithAlpha(alpha);
    }

    /// <summary>Channel values, decimal or "#hex", in <paramref name="space"/> (null: told from their number, 8 bits each).</summary>
    private static SKColor Color(string? value, OfdColorSpace? space)
    {
        var parts = value?.Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries) ?? [];
        // "#RRGGBB" and "#AARRGGBB" in one piece, as some writers have it.
        if (parts is [{ Length: 7 or 9 } single] && single[0] == '#' && uint.TryParse(single.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var packed))
            return new SKColor(packed | 0xFF000000);
        if (parts.Length is not (1 or 3 or 4))
            return SKColors.Black;
        var maximum = space?.Maximum ?? 255;
        Span<double> channels = stackalloc double[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            double channel;
            if (parts[i][0] == '#')
            {
                if (!int.TryParse(parts[i].AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
                    return SKColors.Black;
                channel = hex;
            }
            else if (OfdReader.Number(parts[i]) is { } number)
            {
                channel = number;
            }
            else
            {
                return SKColors.Black;
            }
            channels[i] = Math.Clamp(channel / maximum, 0, 1);
        }
        if (space?.Profile is { } profile && profile.Channels == channels.Length)
        {
            Span<float> given = stackalloc float[channels.Length];
            for (var i = 0; i < channels.Length; i++)
                given[i] = (float)channels[i];
            return profile.Convert(1, given);
        }
        return channels switch
        {
            [var gray] => new SKColor(Byte(gray), Byte(gray), Byte(gray)),
            [var r, var g, var b] => new SKColor(Byte(r), Byte(g), Byte(b)),
            [var c, var m, var y, var k] => new SKColor(Byte((1 - c) * (1 - k)), Byte((1 - m) * (1 - k)), Byte((1 - y) * (1 - k))),
            _ => SKColors.Black,
        };

        static byte Byte(double channel) => (byte)Math.Round(channel * 255);
    }

    // ───────────────────────── Patterns ─────────────────────────

    private XpsVisualBrush? Pattern(XElement pattern, OfdResources resources, SKMatrix toPage, float opacity)
    {
        var width = Length(pattern, "Width", 0);
        var height = Length(pattern, "Height", 0);
        if (width <= 0 || height <= 0 || OfdReader.Child(pattern, "CellContent") is not { } content || Matrix(OfdReader.Attr(pattern, "CTM")) is not { } own)
            return null;
        // Relative to the object the pattern fills (its Boundary's corner), or to the page.
        if (OfdReader.Attr(pattern, "RelativeTo")?.Trim() == "Page")
        {
            if (!toPage.TryInvert(out var fromPage))
                return null;
            own = fromPage.PreConcat(own);
        }
        var cell = Group(content, new Scope(resources, null, toPage.PreConcat(own)));
        var step = SKRect.Create(Length(pattern, "XStep", 0) is > 0 and var x ? x : width, Length(pattern, "YStep", 0) is > 0 and var y ? y : height);
        var box = new SKPath();
        box.AddRect(SKRect.Create(width, height));
        cell.Clip = document.Track(new XpsGeometry(box, box));
        return document.Track(new XpsVisualBrush
        {
            Visual = cell,
            Viewbox = step,
            Viewport = step,
            Tile = OfdReader.Attr(pattern, "ReflectMethod")?.Trim() switch
            {
                "Column" => XpsTile.FlipX,
                "Row" => XpsTile.FlipY,
                "RowAndColumn" => XpsTile.FlipXY,
                _ => XpsTile.Tile,
            },
            Transform = own,
            Opacity = opacity,
        });
    }

    // ───────────────────────── Axial and radial shadings ─────────────────────────

    private static XpsBrush? Shading(XElement shading, OfdResources resources, float opacity, bool radial)
    {
        var stops = Stops(shading, resources);
        if (stops.Count == 0 || Point(shading, "StartPoint") is not { } start || Point(shading, "EndPoint") is not { } end)
            return null;
        var from = radial ? Length(shading, "StartRadius", 0) : 0;
        var to = radial ? Length(shading, "EndRadius", 0) : 0;
        var extend = (int)(OfdReader.Number(OfdReader.Attr(shading, "Extend")) ?? 0);
        var map = OfdReader.Attr(shading, "MapType")?.Trim();
        var spread = SKShaderTileMode.Clamp;
        if (map is "Repeat" or "Reflect")
        {
            // One mapping unit of the stops after the other, over the axis (the way between the circles).
            var length = SKPoint.Distance(start, end) + (radial ? Math.Abs(to - from) : 0);
            var unit = Length(shading, "MapUnit", length);
            var copies = unit > 0 && length > 0 ? Math.Ceiling(length / unit - 1e-3) : 1;
            if (extend == 3 || copies > MaxRepeats || copies * stops.Count > MaxSegments)
            {
                var part = unit > 0 && length > 0 ? unit / length : 1;
                end = start + new SKPoint((end.X - start.X) * part, (end.Y - start.Y) * part);
                to = from + (to - from) * part;
                spread = map == "Repeat" ? SKShaderTileMode.Repeat : SKShaderTileMode.Mirror;
            }
            else
            {
                stops = Repeated(stops, (int)copies, unit / length, map == "Reflect");
            }
        }
        if (spread == SKShaderTileMode.Clamp)
        {
            // Bit 1: goes on before the start; bit 2: past the end. A side it doesn't go on to is clear.
            if ((extend & 1) == 0)
                stops.InsertRange(0, [(0, stops[0].Color.WithAlpha(0)), (0, stops[0].Color)]);
            if ((extend & 2) == 0)
            {
                // The axis is made a little longer and its last piece clear: PDF viewers that sample a shading in 256
                // steps would otherwise go on with the last colour.
                const float tail = 1f / 64;
                stops = [.. stops.Select(s => (s.Position * (1 - tail), s.Color)), (1 - tail, stops[^1].Color), (1 - tail, stops[^1].Color.WithAlpha(0)), (1, stops[^1].Color.WithAlpha(0))];
                end = start + new SKPoint((end.X - start.X) / (1 - tail), (end.Y - start.Y) / (1 - tail));
                to = from + (to - from) / (1 - tail);
            }
        }

        var transform = SKMatrix.Identity;
        if (radial)
        {
            // Ellipses: circles squeezed by the eccentricity across the axis at Angle.
            var eccentricity = Math.Clamp(OfdReader.Number(OfdReader.Attr(shading, "Eccentricity")) ?? 0, 0, 0.9999);
            transform = SKMatrix.CreateRotationDegrees((float)(OfdReader.Number(OfdReader.Attr(shading, "Angle")) ?? 0) % 360)
                .PreConcat(SKMatrix.CreateScale(1, (float)Math.Sqrt(1 - eccentricity * eccentricity)));
            transform.TryInvert(out var back);
            start = back.MapPoint(start);
            end = back.MapPoint(end);
        }
        return new XpsGradientBrush
        {
            Colors = [.. stops.Select(s => s.Color)],
            Offsets = [.. stops.Select(s => s.Position)],
            Spread = spread,
            Start = start,
            End = end,
            Radius = radial ? new SKSize(to, to) : null,
            StartRadius = from,
            Transform = transform,
            Opacity = opacity,
        };
    }

    /// <summary>The colours of a shading's segments in order; ones without a position lie evenly between their neighbours.</summary>
    private static List<(float Position, SKColor Color)> Stops(XElement shading, OfdResources resources)
    {
        var read = OfdReader.Children(shading, "Segment").Take(MaxSegments)
            .Select(s => (Position: OfdReader.Number(OfdReader.Attr(s, "Position")), Color: OfdReader.Child(s, "Color") is { } color ? Color(color, resources) : SKColors.Black))
            .ToList();
        var stops = new List<(float Position, SKColor Color)>();
        for (var i = 0; i < read.Count; i++)
        {
            double position;
            if (read[i].Position is { } given)
            {
                position = given;
            }
            else if (i == 0)
            {
                position = 0;
            }
            else
            {
                var next = i;
                while (next < read.Count - 1 && read[next].Position is null)
                    next++;
                position = stops[^1].Position + ((read[next].Position ?? 1) - stops[^1].Position) / (next - i + 1);
            }
            stops.Add(((float)Math.Clamp(position, i == 0 ? 0 : stops[^1].Position, 1), read[i].Color));
        }
        return stops;
    }

    /// <summary><paramref name="copies"/> copies of <paramref name="stops"/>, each <paramref name="part"/> of the whole long, every second one reversed when reflected.</summary>
    private static List<(float Position, SKColor Color)> Repeated(List<(float Position, SKColor Color)> stops, int copies, float part, bool reflected)
    {
        var all = new List<(float Position, SKColor Color)>(copies * stops.Count);
        for (var copy = 0; copy < copies; copy++)
        {
            var turned = reflected && copy % 2 == 1;
            foreach (var (position, color) in turned ? stops.AsEnumerable().Reverse().Select(s => (1 - s.Position, s.Color)) : stops)
            {
                var at = (copy + position) * part;
                if (at > 1)
                {
                    // The axis ends inside this copy: with the colour it has there.
                    if (all.Count > 0 && all[^1].Position < 1)
                        all.Add((1, Mix(all[^1].Color, color, (1 - all[^1].Position) / (at - all[^1].Position))));
                    return all;
                }
                all.Add((at, color));
            }
        }
        return all;
    }

    private static SKColor Mix(SKColor a, SKColor b, float part)
    {
        byte Between(byte from, byte to) => (byte)Math.Round(from + (to - from) * part);
        return new SKColor(Between(a.Red, b.Red), Between(a.Green, b.Green), Between(a.Blue, b.Blue), Between(a.Alpha, b.Alpha));
    }

    private static SKPoint? Point(XElement element, string name) =>
        OfdReader.Numbers(OfdReader.Attr(element, name)) is [var x, var y] ? new SKPoint((float)x, (float)y) : null;

    // ───────────────────────── Gouraud shadings ─────────────────────────

    private static (SKPoint At, SKColor Color, int Edge) Vertex(XElement point, OfdResources resources) => (
        new SKPoint((float)(OfdReader.Number(OfdReader.Attr(point, "X")) ?? 0), (float)(OfdReader.Number(OfdReader.Attr(point, "Y")) ?? 0)),
        OfdReader.Child(point, "Color") is { } color ? Color(color, resources) : SKColors.Black,
        (int)(OfdReader.Number(OfdReader.Attr(point, "EdgeFlag")) ?? 0));

    /// <summary>
    /// Free triangles: a point with edge flag 0 starts a triangle of three points; 1 makes one with the last triangle's
    /// second and third point, 2 with its first and third.
    /// </summary>
    private List<(SKPoint At, SKColor Color)> Triangles(XElement shading, OfdResources resources)
    {
        var points = OfdReader.Children(shading, "Point").Select(p => Vertex(p, resources)).ToList();
        Budget.Points(points.Count * 3L);
        var triangles = new List<(SKPoint, SKColor)>();
        for (var i = 0; i < points.Count;)
        {
            var (at, color, edge) = points[i];
            if (edge is 1 or 2 && triangles.Count >= 3)
            {
                triangles.AddRange([triangles[edge == 1 ? ^2 : ^3], triangles[^1], (at, color)]);
                i++;
                continue;
            }
            if (i + 2 >= points.Count)
                break;
            triangles.AddRange([(at, color), (points[i + 1].At, points[i + 1].Color), (points[i + 2].At, points[i + 2].Color)]);
            i += 3;
        }
        return triangles;
    }

    /// <summary>A lattice of points in rows, two triangles to each of its cells.</summary>
    private List<(SKPoint At, SKColor Color)> Lattice(XElement shading, OfdResources resources)
    {
        var points = OfdReader.Children(shading, "Point").Select(p => Vertex(p, resources)).ToList();
        Budget.Points(points.Count * 6L);
        var row = (int)(OfdReader.Number(OfdReader.Attr(shading, "VerticesPerRow")) ?? 0);
        var triangles = new List<(SKPoint, SKColor)>();
        for (var i = 0; row >= 2 && i + row + 1 < points.Count; i++)
        {
            if (i % row == row - 1)
                continue;
            (SKPoint, SKColor) At(int index) => (points[index].At, points[index].Color);
            triangles.AddRange([At(i), At(i + 1), At(i + row), At(i + 1), At(i + row), At(i + row + 1)]);
        }
        return triangles;
    }

    /// <summary>A picture of the triangles, over the shading's background colour when it has one.</summary>
    private XpsImageBrush? Mesh(XElement shading, OfdResources resources, List<(SKPoint At, SKColor Color)> triangles, SKRect area, float opacity)
    {
        if (triangles.Count == 0)
            return null;
        var bounds = SKRect.Create(triangles[0].At, SKSize.Empty);
        foreach (var (at, _) in triangles)
            bounds = new SKRect(Math.Min(bounds.Left, at.X), Math.Min(bounds.Top, at.Y), Math.Max(bounds.Right, at.X), Math.Max(bounds.Bottom, at.Y));
        var back = OfdReader.Child(shading, "BackColor") is { } color ? Color(color, resources) : (SKColor?)null;
        // The background fills all of the object, the triangles only what they cover.
        if (back is not null)
            bounds = SKRect.Union(bounds, area);
        else if (!bounds.IntersectsWith(area))
            return null;
        else
            bounds = SKRect.Intersect(bounds, area);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return null;
        var scale = MaxMeshPixels / Math.Max(bounds.Width, bounds.Height);
        var info = new SKImageInfo(Math.Max(1, (int)MathF.Ceiling(bounds.Width * scale)), Math.Max(1, (int)MathF.Ceiling(bounds.Height * scale)), SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        if (surface is null)
            return null;
        surface.Canvas.Clear(back ?? SKColors.Transparent);
        surface.Canvas.Scale(info.Width / bounds.Width, info.Height / bounds.Height);
        surface.Canvas.Translate(-bounds.Left, -bounds.Top);
        using var vertices = SKVertices.CreateCopy(SKVertexMode.Triangles, [.. triangles.Select(t => t.At)], [.. triangles.Select(t => t.Color)]);
        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        surface.Canvas.DrawVertices(vertices, SKBlendMode.Dst, paint);
        return new XpsImageBrush
        {
            Image = new XpsImage(document.Track(surface.Snapshot()), info.Width, info.Height),
            Viewbox = SKRect.Create(info.Width, info.Height),
            Viewport = bounds,
            Opacity = opacity,
        };
    }
}
