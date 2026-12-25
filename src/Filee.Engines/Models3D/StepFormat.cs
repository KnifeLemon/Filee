// STEP (ISO 10303-21, AP214 "automotive_design"), the writing side (#793; MayoConverter reads it). Every triangle becomes a flat ADVANCED_FACE on a
// PLANE, bounded by three straight EDGE_CURVEs; vertices and edges are shared between the faces of a part (welded by
// position), so CAD programs see one connected body. A part whose edges all meet exactly two faces is a closed solid
// (MANIFOLD_SOLID_BREP); if any part is open, every part goes into one SHELL_BASED_SURFACE_MODEL instead, so a mesh
// with holes still opens. Millimetres, Z up. About 1 KB per triangle: the faces stay triangles.

using System.Globalization;
using System.Numerics;
using System.Text;
using Filee.Core.Conversion;

namespace Filee.Engines.Models3D;

internal static class StepFormat
{
    /// <summary>About 500 MB of STEP. CAD programs give up on far smaller meshes.</summary>
    internal const int MaxTriangles = 500_000;

    public static void Write(Model3D model, Stream output, string name, CancellationToken cancellationToken)
    {
        if (model.TriangleCount > MaxTriangles)
            throw new ConversionRefusedException("error.step_too_many_triangles", $"{model.TriangleCount} triangles");

        using var writer = new StreamWriter(output, new UTF8Encoding(false), 1 << 20) { NewLine = "\n" };
        var step = new Writer(writer);
        var productName = Text(name.Length > 0 ? name : "model");

        writer.WriteLine("ISO-10303-21;");
        writer.WriteLine("HEADER;");
        writer.WriteLine("FILE_DESCRIPTION(('Filee 3D model'),'2;1');");
        writer.WriteLine($"FILE_NAME({productName},'{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss}',(''),(''),'Filee','Filee','');");
        writer.WriteLine("FILE_SCHEMA(('AUTOMOTIVE_DESIGN { 1 0 10303 214 1 1 1 1 }'));");
        writer.WriteLine("ENDSEC;");
        writer.WriteLine("DATA;");

        var app = step.Add("APPLICATION_CONTEXT('automotive design')");
        step.Add($"APPLICATION_PROTOCOL_DEFINITION('international standard','automotive_design',2000,{app})");
        var productContext = step.Add($"PRODUCT_CONTEXT('',{app},'mechanical')");
        var product = step.Add($"PRODUCT({productName},{productName},'',({productContext}))");
        var formation = step.Add($"PRODUCT_DEFINITION_FORMATION('','',{product})");
        var definitionContext = step.Add($"PRODUCT_DEFINITION_CONTEXT('part definition',{app},'design')");
        var definition = step.Add($"PRODUCT_DEFINITION('design','',{formation},{definitionContext})");
        var shape = step.Add($"PRODUCT_DEFINITION_SHAPE('','',{definition})");
        var length = step.Add("(LENGTH_UNIT()NAMED_UNIT(*)SI_UNIT(.MILLI.,.METRE.))");
        var angle = step.Add("(NAMED_UNIT(*)PLANE_ANGLE_UNIT()SI_UNIT($,.RADIAN.))");
        var solidAngle = step.Add("(NAMED_UNIT(*)SI_UNIT($,.STERADIAN.)SOLID_ANGLE_UNIT())");
        var uncertainty = step.Add($"UNCERTAINTY_MEASURE_WITH_UNIT(LENGTH_MEASURE(1.E-06),{length},'distance_accuracy_value','confusion accuracy')");
        var context = step.Add($"(GEOMETRIC_REPRESENTATION_CONTEXT(3)GLOBAL_UNCERTAINTY_ASSIGNED_CONTEXT(({uncertainty}))" +
            $"GLOBAL_UNIT_ASSIGNED_CONTEXT(({length},{angle},{solidAngle}))REPRESENTATION_CONTEXT('',''))");
        var origin = step.Add("CARTESIAN_POINT('',(0.,0.,0.))");
        var axis = step.Add($"AXIS2_PLACEMENT_3D('',{origin},{step.Add("DIRECTION('',(0.,0.,1.))")},{step.Add("DIRECTION('',(1.,0.,0.))")})");

        var shells = new List<(string Name, string Faces, bool Closed)>();
        foreach (var part in model.Parts)
        {
            if (WritePart(step, part, cancellationToken) is { } shell)
                shells.Add((Text(part.Name), shell.Faces, shell.Closed));
        }
        if (shells.Count == 0)
            throw new InvalidDataException("The model has no triangle with an area, so there is nothing to write as STEP.");

        string representation;
        if (shells.All(s => s.Closed))
        {
            var solids = shells.Select(s => step.Add($"MANIFOLD_SOLID_BREP({s.Name},{step.Add($"CLOSED_SHELL('',{s.Faces})")})")).ToList();
            representation = step.Add($"ADVANCED_BREP_SHAPE_REPRESENTATION({productName},({axis},{string.Join(',', solids)}),{context})");
        }
        else
        {
            var parts = shells.Select(s => step.Add($"{(s.Closed ? "CLOSED_SHELL" : "OPEN_SHELL")}({s.Name},{s.Faces})")).ToList();
            var model3D = step.Add($"SHELL_BASED_SURFACE_MODEL('',({string.Join(',', parts)}))");
            representation = step.Add($"MANIFOLD_SURFACE_SHAPE_REPRESENTATION({productName},({axis},{model3D}),{context})");
        }
        step.Add($"SHAPE_DEFINITION_REPRESENTATION({shape},{representation})");

        writer.WriteLine("ENDSEC;");
        writer.WriteLine("END-ISO-10303-21;");
    }

    /// <summary>The faces of one part, as "(#a,#b,…)", and whether every edge meets exactly two faces in opposite directions; null without faces.</summary>
    private static (string Faces, bool Closed)? WritePart(Writer step, MeshPart part, CancellationToken cancellationToken)
    {
        var vertices = new Dictionary<Vector3, (string Point, string Vertex)>();
        // Per edge (lower welded position first): its entity, and how often it was walked forwards and backwards.
        var edges = new Dictionary<(Vector3, Vector3), (string Edge, int Forward, int Backward)>();
        var faces = new StringBuilder("(");
        var indices = part.IndexSpan;
        for (var t = 0; t + 2 < indices.Length; t += 3)
        {
            if ((t & 0xFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            // -0 and 0 are the same point.
            var a = MeshMath.ToZUp(part.Position(indices[t])) + Vector3.Zero;
            var b = MeshMath.ToZUp(part.Position(indices[t + 1])) + Vector3.Zero;
            var c = MeshMath.ToZUp(part.Position(indices[t + 2])) + Vector3.Zero;
            var normal = Vector3.Cross(b - a, c - a);
            if (a == b || b == c || c == a || !(normal.LengthSquared() > 0) || !float.IsFinite(normal.LengthSquared()))
                continue; // no area, no face: CAD rejects those

            var plane = step.Add($"PLANE('',{step.Add($"AXIS2_PLACEMENT_3D('',{Vertex(a).Point},{Direction(step, normal)},{Direction(step, b - a)})")})");
            var loop = step.Add($"EDGE_LOOP('',({Side(a, b)},{Side(b, c)},{Side(c, a)}))");
            var face = step.Add($"ADVANCED_FACE('',({step.Add($"FACE_OUTER_BOUND('',{loop},.T.)")}),{plane},.T.)");
            faces.Append(faces.Length > 1 ? "," : "").Append(face);
        }
        if (faces.Length == 1)
            return null;
        var closed = edges.Values.All(e => e.Forward == 1 && e.Backward == 1);
        return (faces.Append(')').ToString(), closed);

        (string Point, string Vertex) Vertex(Vector3 p)
        {
            if (!vertices.TryGetValue(p, out var entry))
            {
                var point = step.Add($"CARTESIAN_POINT('',({Real(p.X)},{Real(p.Y)},{Real(p.Z)}))");
                entry = (point, step.Add($"VERTEX_POINT('',{point})"));
                vertices.Add(p, entry);
            }
            return entry;
        }

        // The oriented edge from p to q, sharing the edge with the face that walked it first.
        string Side(Vector3 p, Vector3 q)
        {
            var forward = Less(p, q);
            var key = forward ? (p, q) : (q, p);
            if (!edges.TryGetValue(key, out var edge))
            {
                var (start, end) = key;
                var line = step.Add($"LINE('',{Vertex(start).Point},{step.Add($"VECTOR('',{Direction(step, end - start)},{Real(Vector3.Distance(start, end))})")})");
                edge = (step.Add($"EDGE_CURVE('',{Vertex(start).Vertex},{Vertex(end).Vertex},{line},.T.)"), 0, 0);
            }
            edges[key] = forward ? edge with { Forward = edge.Forward + 1 } : edge with { Backward = edge.Backward + 1 };
            return step.Add($"ORIENTED_EDGE('',*,*,{edge.Edge},{(forward ? ".T." : ".F.")})");
        }
    }

    private static bool Less(Vector3 p, Vector3 q) =>
        p.X != q.X ? p.X < q.X : p.Y != q.Y ? p.Y < q.Y : p.Z < q.Z;

    private static string Direction(Writer step, Vector3 v)
    {
        var n = Vector3.Normalize(v);
        return step.Add($"DIRECTION('',({Real(n.X)},{Real(n.Y)},{Real(n.Z)}))");
    }

    /// <summary>A STEP real: always with a decimal point ("1.", "1.5E-05").</summary>
    internal static string Real(float value)
    {
        var text = ((double)value).ToString("G9", CultureInfo.InvariantCulture);
        if (text.Contains('.'))
            return text;
        var e = text.IndexOf('E');
        return e < 0 ? text + "." : text.Insert(e, ".");
    }

    /// <summary>A STEP string: quotes doubled, non-ASCII as \X2\ hex (ISO 10303-21 section 7.3.3).</summary>
    internal static string Text(string value)
    {
        var text = new StringBuilder("'");
        foreach (var ch in value)
        {
            if (ch == '\'')
                text.Append("''");
            else if (ch == '\\')
                text.Append("\\\\");
            else if (ch is >= ' ' and <= '~')
                text.Append(ch);
            else if (!char.IsControl(ch))
                text.Append("\\X2\\").Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture)).Append("\\X0\\");
        }
        return text.Append('\'').ToString();
    }

    /// <summary>Numbers the entities and writes each on its own line.</summary>
    private sealed class Writer(StreamWriter writer)
    {
        private int _next = 1;

        public string Add(string entity)
        {
            var id = "#" + _next++.ToString(CultureInfo.InvariantCulture);
            writer.Write(id);
            writer.Write('=');
            writer.Write(entity);
            writer.WriteLine(';');
            return id;
        }
    }
}
