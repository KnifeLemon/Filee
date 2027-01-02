// Tessellates Rhino NURBS surfaces, Brep faces and SubD control nets into Filee's MeshPart when a .3dm file has no
// cached render mesh. Trim curves are sampled into the UV grid so faces with holes keep their shape, and SubD control
// nets are refined with Catmull-Clark subdivision. All geometry stays in Rhino's coordinate system here.

using System.Numerics;
using Filee.Core.Presets;
using Rhino.Geometry;

namespace Filee.Engines.Models3D;

internal static class RhinoSurfaceTessellator
{
    private const int MaxBreaksPerAxis = 256;
    private const double TinyArea = 1e-12;

    /// <summary>Meshes one Brep face, using its 2D trim loops to decide which UV cells belong to the face.</summary>
    public static MeshPart TessellateFace(BrepFace face, MeshQuality quality, float scale, CancellationToken cancellationToken)
    {
        var u = face.Domain(0);
        var v = face.Domain(1);
        var loops = TrimLoops(face, quality, cancellationToken);
        var normals = face.OrientationIsReversed;
        var part = Tessellate(face, u, v, loops, normals, quality, scale, cancellationToken);
        part.Name = "Face " + face.FaceIndex;
        return part;
    }

    /// <summary>Meshes an untrimmed analytic or NURBS surface over its parameter domain.</summary>
    public static MeshPart TessellateSurface(Surface surface, MeshQuality quality, float scale, CancellationToken cancellationToken)
    {
        var part = Tessellate(surface, surface.Domain(0), surface.Domain(1), [], false, quality, scale, cancellationToken);
        part.Name = "Surface";
        return part;
    }

    /// <summary>Refines a SubD control net with Catmull-Clark subdivision into a smooth quad mesh.</summary>
    public static MeshPart TessellateSubD(SubD subd, MeshQuality quality, CancellationToken cancellationToken)
    {
        var net = Mesh.CreateFromSubDControlNet(subd);
        var part = new MeshPart { Name = "SubD" };
        if (net is null)
            return part;
        var positions = new List<Vector3>(net.Vertices.Count);
        for (var i = 0; i < net.Vertices.Count; i++)
        {
            var p = net.Vertices.Point3dAt(i);
            positions.Add(new Vector3((float)p.X, (float)p.Y, (float)p.Z));
        }
        var faces = new List<int[]>();
        for (var i = 0; i < net.Faces.Count; i++)
        {
            var face = net.Faces.GetFace(i);
            faces.Add(face.IsQuad ? [face.A, face.B, face.C, face.D] : [face.A, face.B, face.C]);
        }
        var iterations = quality switch { MeshQuality.Coarse => 1, MeshQuality.Fine => 3, _ => 2 };
        for (var i = 0; i < iterations; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (positions, faces) = Refine(positions, faces);
        }
        // The refined vertices are shared, so area-weighted normals smooth the limit surface across all quads.
        foreach (var position in positions)
            part.AddVertex(position);
        foreach (var face in faces)
            for (var i = 1; i + 1 < face.Length; i++)
                part.AddTriangle(face[0], face[i], face[i + 1]);
        part.ComputeNormals();
        return part;
    }

    private static MeshPart Tessellate(Surface surface, Interval uDomain, Interval vDomain,
        List<List<Point2d>> loops, bool reversed, MeshQuality quality, float scale, CancellationToken cancellationToken)
    {
        var part = new MeshPart { Normals = [] };
        if (uDomain.Length <= 0 || vDomain.Length <= 0 || !float.IsFinite((float)uDomain.Length) || !float.IsFinite((float)vDomain.Length))
            return part;
        var us = Breaks(uDomain, Steps(surface, uDomain, vDomain, 0, quality, scale), loops, true);
        var vs = Breaks(vDomain, Steps(surface, uDomain, vDomain, 1, quality, scale), loops, false);
        var grid = new int[us.Count * vs.Count];
        for (var i = 0; i < grid.Length; i++)
            grid[i] = -1;

        for (var j = 0; j + 1 < vs.Count; j++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var i = 0; i + 1 < us.Count; i++)
            {
                var uMid = (us[i] + us[i + 1]) / 2;
                var vMid = (vs[j] + vs[j + 1]) / 2;
                if (loops.Count > 0 && !Inside(new Point2d(uMid, vMid), loops))
                    continue;
                var a = Vertex(part, grid, surface, us, vs, i, j, reversed);
                var b = Vertex(part, grid, surface, us, vs, i + 1, j, reversed);
                var c = Vertex(part, grid, surface, us, vs, i + 1, j + 1, reversed);
                var d = Vertex(part, grid, surface, us, vs, i, j + 1, reversed);
                if (Area(part.Position(a), part.Position(b), part.Position(c)) > TinyArea)
                {
                    if (reversed)
                        part.AddTriangle(a, c, b);
                    else
                        part.AddTriangle(a, b, c);
                }
                if (Area(part.Position(a), part.Position(c), part.Position(d)) > TinyArea)
                {
                    if (reversed)
                        part.AddTriangle(a, d, c);
                    else
                        part.AddTriangle(a, c, d);
                }
            }
        }
        return part;
    }

    /// <summary>Evaluates each grid corner once and keeps its index so neighbouring cells share vertices.</summary>
    private static int Vertex(MeshPart part, int[] grid, Surface surface, List<double> us, List<double> vs,
        int i, int j, bool reversed)
    {
        var slot = j * us.Count + i;
        if (grid[slot] >= 0)
            return grid[slot];
        var u = us[i];
        var v = vs[j];
        var p = surface.PointAt(u, v);
        var normal = surface.NormalAt(u, v);
        var sign = reversed ? -1 : 1;
        var index = part.AddVertex(
            new Vector3((float)p.X, (float)p.Y, (float)p.Z),
            new Vector3((float)(normal.X * sign), (float)(normal.Y * sign), (float)(normal.Z * sign)),
            new Vector2((float)((u - us[0]) / (us[^1] - us[0])), (float)((v - vs[0]) / (vs[^1] - vs[0]))));
        grid[slot] = index;
        return index;
    }

    private static float Area(Vector3 a, Vector3 b, Vector3 c) => Vector3.Cross(b - a, c - a).LengthSquared();

    /// <summary>Samples a Brep face's 2D trim loops into UV polygons.</summary>
    private static List<List<Point2d>> TrimLoops(BrepFace face, MeshQuality quality, CancellationToken cancellationToken)
    {
        var loops = new List<List<Point2d>>();
        foreach (var loop in face.Loops)
        {
            var curve = loop.To2dCurve();
            if (curve is null)
                continue;
            var density = quality switch { MeshQuality.Coarse => 0.6, MeshQuality.Fine => 2, _ => 1 };
            var count = (int)Math.Clamp((12 + curve.SpanCount * 4) * density, 12, 72);
            var domain = curve.Domain;
            var polygon = new List<Point2d>(count);
            for (var k = 0; k < count; k++)
            {
                var t = domain.Min + domain.Length * k / count;
                var p = curve.PointAt(t);
                polygon.Add(new Point2d(p.X, p.Y));
            }
            if (polygon.Count >= 3)
                loops.Add(polygon);
        }
        return loops;
    }

    /// <summary>Chooses grid steps from the face's physical size in millimetres and its NURBS span count.</summary>
    private static int Steps(Surface surface, Interval uDomain, Interval vDomain, int direction,
        MeshQuality quality, float scale)
    {
        var (targetEdge, maxSteps) = quality switch
        {
            MeshQuality.Coarse => (10.0, 36),
            MeshQuality.Fine => (1.2, 96),
            _ => (3.5, 64),
        };
        var uMid = (uDomain.Min + uDomain.Max) / 2;
        var vMid = (vDomain.Min + vDomain.Max) / 2;
        // Follow the surface with several chords: a bent face can have nearby corners but a long curved interior.
        var length = 0.0;
        var previous = direction == 0 ? surface.PointAt(uDomain.Min, vMid) : surface.PointAt(uMid, vDomain.Min);
        for (var k = 1; k <= 8; k++)
        {
            var t = k / 8.0;
            var current = direction == 0
                ? surface.PointAt(uDomain.Min + uDomain.Length * t, vMid)
                : surface.PointAt(uMid, vDomain.Min + vDomain.Length * t);
            length += previous.DistanceTo(current);
            previous = current;
        }
        length *= scale;
        var spans = 1;
        try { spans = surface.SpanCount(direction); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { }
        return (int)Math.Clamp(Math.Max(Math.Ceiling(length / targetEdge), spans), 2, maxSteps);
    }

    /// <summary>Merges uniform samples with the trim curve coordinates so cell edges follow the trim boundary.</summary>
    private static List<double> Breaks(Interval domain, int steps, List<List<Point2d>> loops, bool u)
    {
        var span = domain.Length;
        var tolerance = Math.Max(span * 1e-7, 1e-9);
        var values = new List<double>(steps + 1);
        for (var k = 0; k <= steps; k++)
            values.Add(domain.Min + span * k / steps);
        foreach (var loop in loops)
            foreach (var p in loop)
            {
                var value = u ? p.X : p.Y;
                if (value > domain.Min + tolerance && value < domain.Max - tolerance)
                    values.Add(value);
            }
        values.Sort();
        var merged = new List<double> { domain.Min };
        foreach (var value in values)
            if (value - merged[^1] > tolerance && domain.Max - value > tolerance)
                merged.Add(value);
        merged.Add(domain.Max);
        if (merged.Count <= MaxBreaksPerAxis)
            return merged;
        // Thin evenly, but always keep the trim loops' extreme coordinates so narrow lobes are not lost.
        var extrema = new SortedSet<double>();
        foreach (var loop in loops)
            foreach (var p in loop)
                extrema.Add(u ? p.X : p.Y);
        var thinned = new SortedSet<double> { domain.Min, domain.Max };
        var stride = (int)Math.Ceiling((double)merged.Count / MaxBreaksPerAxis);
        for (var k = 0; k < merged.Count; k += stride)
            thinned.Add(merged[k]);
        foreach (var extreme in extrema)
            if (extreme >= domain.Min && extreme <= domain.Max && thinned.Count < MaxBreaksPerAxis)
                thinned.Add(extreme);
        return [.. thinned];
    }

    /// <summary>Even-odd point-in-polygon over every trim loop: outer loops include, inner loops cut holes.</summary>
    private static bool Inside(Point2d point, List<List<Point2d>> loops)
    {
        var inside = false;
        foreach (var loop in loops)
            if (Contains(point, loop))
                inside = !inside;
        return inside;
    }

    private static bool Contains(Point2d point, List<Point2d> polygon)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var (xi, yi) = (polygon[i].X, polygon[i].Y);
            var (xj, yj) = (polygon[j].X, polygon[j].Y);
            if ((yi > point.Y) != (yj > point.Y)
                && point.X < (xj - xi) * (point.Y - yi) / (yj - yi) + xi)
                inside = !inside;
        }
        return inside;
    }

    private static (List<Vector3>, List<int[]>) Refine(List<Vector3> vertices, List<int[]> faces)
    {
        var edgeFaces = new Dictionary<(int, int), List<int>>();
        for (var f = 0; f < faces.Count; f++)
        {
            var face = faces[f];
            for (var k = 0; k < face.Length; k++)
            {
                var key = Key(face[k], face[(k + 1) % face.Length]);
                if (!edgeFaces.TryGetValue(key, out var list))
                    edgeFaces[key] = list = [];
                list.Add(f);
            }
        }
        var facePoints = faces.Select(face => face.Aggregate(Vector3.Zero, (sum, i) => sum + vertices[i]) / face.Length).ToList();
        var edgePoints = new Dictionary<(int, int), int>();
        var edgeMidpoints = new Dictionary<(int, int), Vector3>();
        foreach (var (edge, adjacent) in edgeFaces)
        {
            var midpoint = (vertices[edge.Item1] + vertices[edge.Item2]) / 2;
            edgeMidpoints[edge] = midpoint;
            var point = adjacent.Count == 2
                ? (vertices[edge.Item1] + vertices[edge.Item2] + facePoints[adjacent[0]] + facePoints[adjacent[1]]) / 4
                : midpoint;
            edgePoints[edge] = vertices.Count;
            vertices.Add(point);
        }
        var facePointStart = vertices.Count;
        vertices.AddRange(facePoints);

        var updated = new Vector3[facePointStart];
        var incidentFaces = Enumerable.Range(0, facePointStart).Select(_ => new List<int>()).ToArray();
        var incidentEdges = Enumerable.Range(0, facePointStart).Select(_ => new List<(int, int)>()).ToArray();
        for (var f = 0; f < faces.Count; f++)
            foreach (var i in faces[f])
                incidentFaces[i].Add(f);
        foreach (var (edge, adjacent) in edgeFaces)
        {
            incidentEdges[edge.Item1].Add(edge);
            incidentEdges[edge.Item2].Add(edge);
        }
        for (var i = 0; i < facePointStart; i++)
        {
            var n = incidentFaces[i].Count;
            if (n == 0 || incidentEdges[i].Count == 0)
            {
                updated[i] = vertices[i];
                continue;
            }
            var boundary = incidentEdges[i].Where(e => edgeFaces[e].Count == 1).ToList();
            if (boundary.Count == 2)
            {
                updated[i] = (6 * vertices[i] + edgeMidpoints[boundary[0]] + edgeMidpoints[boundary[1]]) / 8;
                continue;
            }
            var fAvg = incidentFaces[i].Aggregate(Vector3.Zero, (sum, f) => sum + facePoints[f]) / n;
            var rAvg = incidentEdges[i].Aggregate(Vector3.Zero, (sum, e) => sum + edgeMidpoints[e]) / incidentEdges[i].Count;
            updated[i] = (fAvg + 2 * rAvg + (n - 3) * vertices[i]) / n;
        }
        for (var i = 0; i < facePointStart; i++)
            vertices[i] = updated[i];

        var nextFaces = new List<int[]>();
        for (var f = 0; f < faces.Count; f++)
        {
            var face = faces[f];
            for (var k = 0; k < face.Length; k++)
            {
                var i = face[k];
                var j = face[(k + 1) % face.Length];
                var previous = face[(k + face.Length - 1) % face.Length];
                nextFaces.Add([i, edgePoints[Key(i, j)], facePointStart + f, edgePoints[Key(previous, i)]]);
            }
        }
        return (vertices, nextFaces);
    }

    /// <summary>Undirected edge key shared by both adjacent faces of a SubD.</summary>
    private static (int, int) Key(int a, int b) => a < b ? (a, b) : (b, a);
}
