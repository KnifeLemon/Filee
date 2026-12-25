// Builds small AP214 solids and an assembly to test tessellation without shipping sample files.

using System.Numerics;

namespace Filee.Engines.Tests;

internal sealed class StepBuilder
{
    private readonly List<string> _entities = [];
    private static readonly Vector3 X = Vector3.UnitX;
    private static readonly Vector3 Z = Vector3.UnitZ;

    /// <summary>Writes a box, a cylinder, or a deliberately empty part, with an optional second instance of the part.</summary>
    internal static void Write(string path, string shape = "box", bool inches = false, bool assembly = false)
    {
        var b = new StepBuilder();
        var application = b.Add("APPLICATION_CONTEXT('automotive design')");
        b.Add($"APPLICATION_PROTOCOL_DEFINITION('international standard','automotive_design',2000,{application})");
        var productContext = b.Add($"PRODUCT_CONTEXT('',{application},'mechanical')");
        var definitionContext = b.Add($"PRODUCT_DEFINITION_CONTEXT('part definition',{application},'design')");
        var millimetre = b.Add("(LENGTH_UNIT()NAMED_UNIT(*)SI_UNIT(.MILLI.,.METRE.))");
        var unit = millimetre;
        if (inches)
        {
            var dimensions = b.Add("DIMENSIONAL_EXPONENTS(1.,0.,0.,0.,0.,0.,0.)");
            var scale = b.Add($"LENGTH_MEASURE_WITH_UNIT(LENGTH_MEASURE(25.4),{millimetre})");
            unit = b.Add($"(CONVERSION_BASED_UNIT('INCH',{scale})LENGTH_UNIT()NAMED_UNIT({dimensions}))");
        }
        var radian = b.Add("(NAMED_UNIT(*)PLANE_ANGLE_UNIT()SI_UNIT($,.RADIAN.))");
        var steradian = b.Add("(NAMED_UNIT(*)SI_UNIT($,.STERADIAN.)SOLID_ANGLE_UNIT())");
        var tolerance = b.Add($"UNCERTAINTY_MEASURE_WITH_UNIT(LENGTH_MEASURE(1.E-05),{unit},'distance_accuracy_value','')");
        var context = b.Add($"(GEOMETRIC_REPRESENTATION_CONTEXT(3)GLOBAL_UNCERTAINTY_ASSIGNED_CONTEXT(({tolerance}))GLOBAL_UNIT_ASSIGNED_CONTEXT(({unit},{radian},{steradian}))REPRESENTATION_CONTEXT('',''))");
        var origin = b.Axis(Vector3.Zero, Z, X);
        var (part, partShape) = Product("Part");
        var partRepresentation = shape == "empty"
            ? b.Add($"SHAPE_REPRESENTATION('',({origin}),{context})")
            : b.Add($"ADVANCED_BREP_SHAPE_REPRESENTATION('',({origin},{(shape == "cylinder" ? b.Cylinder() : b.Box(inches ? new(2, 3, 4) : new(20, 30, 40)))}),{context})");
        b.Add($"SHAPE_DEFINITION_REPRESENTATION({partShape},{partRepresentation})");

        if (assembly)
        {
            var (group, groupShape) = Product("Assembly");
            var placed = b.Axis(new(100, 50, 25), Z, X);
            var representation = b.Add($"SHAPE_REPRESENTATION('',({origin},{placed}),{context})");
            b.Add($"SHAPE_DEFINITION_REPRESENTATION({groupShape},{representation})");
            Instance(1, origin);
            Instance(2, placed);

            void Instance(int index, string placement)
            {
                var occurrence = b.Add($"NEXT_ASSEMBLY_USAGE_OCCURRENCE('{index}','Part {index}','',{group},{part},$)");
                var instanceShape = b.Add($"PRODUCT_DEFINITION_SHAPE('','',{occurrence})");
                var transform = b.Add($"ITEM_DEFINED_TRANSFORMATION('','',{origin},{placement})");
                var relation = b.Add($"(REPRESENTATION_RELATIONSHIP('','',{partRepresentation},{representation})REPRESENTATION_RELATIONSHIP_WITH_TRANSFORMATION({transform})SHAPE_REPRESENTATION_RELATIONSHIP())");
                b.Add($"CONTEXT_DEPENDENT_SHAPE_REPRESENTATION({relation},{instanceShape})");
            }
        }

        File.WriteAllLines(path,
        [
            "ISO-10303-21;", "HEADER;", "FILE_DESCRIPTION((''),'2;1');",
            "FILE_NAME('test','2026-01-01T00:00:00',(''),(''),'','','');",
            "FILE_SCHEMA(('AUTOMOTIVE_DESIGN { 1 0 10303 214 1 1 1 1 }'));", "ENDSEC;", "DATA;",
            .. b._entities, "ENDSEC;", "END-ISO-10303-21;",
        ]);

        (string Definition, string Shape) Product(string name)
        {
            var product = b.Add($"PRODUCT('{name}','{name}','',({productContext}))");
            var formation = b.Add($"PRODUCT_DEFINITION_FORMATION('','',{product})");
            b.Add($"PRODUCT_RELATED_PRODUCT_CATEGORY('part',$,({product}))");
            var definition = b.Add($"PRODUCT_DEFINITION('design','',{formation},{definitionContext})");
            return (definition, b.Add($"PRODUCT_DEFINITION_SHAPE('','',{definition})"));
        }
    }

    private string Box(Vector3 size)
    {
        Vector3[] corners =
        [
            Vector3.Zero, new(size.X, 0, 0), new(size.X, size.Y, 0), new(0, size.Y, 0),
            new(0, 0, size.Z), new(size.X, 0, size.Z), size, new(0, size.Y, size.Z),
        ];
        var vertices = corners.Select(Vertex).ToArray();
        var curves = new Dictionary<(int, int), string>();
        return Solid(
            Face([0, 3, 2, 1], -Z, X), Face([4, 5, 6, 7], Z, X),
            Face([0, 1, 5, 4], -Vector3.UnitY, X), Face([3, 7, 6, 2], Vector3.UnitY, X),
            Face([0, 4, 7, 3], -X, Vector3.UnitY), Face([1, 2, 6, 5], X, Vector3.UnitY));

        string Face(int[] loop, Vector3 normal, Vector3 x)
        {
            var edges = loop.Select((start, i) => Edge(start, loop[(i + 1) % loop.Length])).ToArray();
            return FaceOn(Add($"PLANE('',{Axis(corners[loop[0]], normal, x)})"), true, edges);
        }

        string Edge(int start, int end)
        {
            if (curves.TryGetValue((end, start), out var reverse))
                return Oriented(reverse, false);
            if (!curves.TryGetValue((start, end), out var forward))
            {
                forward = Curve(vertices[start], vertices[end], Line(corners[start], Vector3.Normalize(corners[end] - corners[start])));
                curves.Add((start, end), forward);
            }
            return Oriented(forward, true);
        }
    }

    private string Cylinder()
    {
        var height = new Vector3(0, 0, 30);
        var rim = new Vector3(10, 0, 0);
        var baseAxis = Axis(Vector3.Zero, Z, X);
        var topAxis = Axis(height, Z, X);
        var bottom = Vertex(rim);
        var top = Vertex(rim + height);
        var lowerCircle = Curve(bottom, bottom, Add($"CIRCLE('',{baseAxis},10.)"));
        var upperCircle = Curve(top, top, Add($"CIRCLE('',{topAxis},10.)"));
        var seam = Curve(bottom, top, Line(rim, Z));
        var wall = FaceOn(Add($"CYLINDRICAL_SURFACE('',{baseAxis},10.)"), true,
            Oriented(lowerCircle, true), Oriented(seam, true), Oriented(upperCircle, false), Oriented(seam, false));
        var cap1 = FaceOn(Add($"PLANE('',{baseAxis})"), false, Oriented(lowerCircle, false));
        var cap2 = FaceOn(Add($"PLANE('',{topAxis})"), true, Oriented(upperCircle, true));
        return Solid(wall, cap1, cap2);
    }

    private string Add(string entity)
    {
        var id = $"#{_entities.Count + 1}";
        _entities.Add($"{id}={entity};");
        return id;
    }

    private static string Components(Vector3 v) => FormattableString.Invariant($"{v.X:0.0},{v.Y:0.0},{v.Z:0.0}");
    private string Point(Vector3 point) => Add($"CARTESIAN_POINT('',({Components(point)}))");
    private string Direction(Vector3 direction) => Add($"DIRECTION('',({Components(direction)}))");
    private string Axis(Vector3 point, Vector3 z, Vector3 x) => Add($"AXIS2_PLACEMENT_3D('',{Point(point)},{Direction(z)},{Direction(x)})");
    private string Vertex(Vector3 point) => Add($"VERTEX_POINT('',{Point(point)})");
    private string Line(Vector3 point, Vector3 direction) =>
        Add($"LINE('',{Point(point)},{Add($"VECTOR('',{Direction(direction)},1.)")})");
    private string Curve(string from, string to, string geometry) => Add($"EDGE_CURVE('',{from},{to},{geometry},.T.)");
    private string Oriented(string curve, bool forward) => Add($"ORIENTED_EDGE('',*,*,{curve},{Sense(forward)})");
    private string FaceOn(string surface, bool forward, params string[] edges)
    {
        var loop = Add($"EDGE_LOOP('',({string.Join(",", edges)}))");
        var bound = Add($"FACE_OUTER_BOUND('',{loop},.T.)");
        return Add($"ADVANCED_FACE('',({bound}),{surface},{Sense(forward)})");
    }

    private string Solid(params string[] faces)
    {
        var shell = Add($"CLOSED_SHELL('',({string.Join(",", faces)}))");
        return Add($"MANIFOLD_SOLID_BREP('Part',{shell})");
    }

    private static string Sense(bool forward) => forward ? ".T." : ".F.";
}
