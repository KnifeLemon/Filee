// Static COLLADA meshes (#2639). Build small SketchUp-style scenes, including the separate material bindings
// and texture coordinates, without checking any model files into the repository.

using System.Numerics;
using Filee.Core.Conversion;
using Filee.Engines.Models3D;

namespace Filee.Engines.Tests;

public class ColladaTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory();

    public void Dispose() => _folder.Delete(recursive: true);

    private const string Instance = """<instance_geometry url="#square"/>""";

    internal static string Scene(string instances = Instance, string? libraries = null, string? faces = null) => $$"""
        <COLLADA xmlns="http://www.collada.org/2005/11/COLLADASchema" version="1.4.1">
          <asset><unit meter="0.01"/><up_axis>Z_UP</up_axis></asset>
          <library_geometries><geometry id="square"><mesh>
            <source id="points">
              <float_array id="xyz" count="17">9 0 0 0 9 1 0 0 9 1 1 0 9 0 1 0 9</float_array>
              <technique_common><accessor source="#xyz" offset="1" count="4" stride="4">
                <param name="X"/><param name="Y"/><param name="Z"/><param/>
              </accessor></technique_common>
            </source>
            <source id="normals">
              <float_array id="n" count="12">0 0 1 0 0 1 0 0 1 0 0 1</float_array>
              <technique_common><accessor source="#n" count="4" stride="3">
                <param name="X"/><param name="Y"/><param name="Z"/>
              </accessor></technique_common>
            </source>
            <source id="uv">
              <float_array id="st" count="8">0 0 1 0 1 1 0 1</float_array>
              <technique_common><accessor source="#st" count="4" stride="2">
                <param name="S"/><param name="T"/>
              </accessor></technique_common>
            </source>
            <vertices id="v">
              <input semantic="POSITION" source="#points"/><input semantic="NORMAL" source="#normals"/>
            </vertices>
            {{faces ?? Triangles}}
          </mesh></geometry></library_geometries>
          {{libraries}}
          <library_visual_scenes>
            <visual_scene id="unused"><node><instance_geometry url="#square"/></node></visual_scene>
            <visual_scene id="active"><node>{{instances}}</node></visual_scene>
          </library_visual_scenes>
          <scene><instance_visual_scene url="#active"/></scene>
        </COLLADA>
        """;

    private const string Triangles = """
        <triangles material="paint" count="2">
          <input semantic="VERTEX" offset="0" source="#v"/>
          <input semantic="TEXCOORD" offset="1" source="#uv"/>
          <p>0 0 1 1 2 2 0 1 2 2 3 3</p>
        </triangles>
        """;

    private Model3D Read(string xml, bool cancelled = false)
    {
        var path = Path.Combine(_folder.FullName, "model.dae");
        File.WriteAllText(path, xml);
        var token = cancelled ? new CancellationToken(canceled: true) : TestContext.Current.CancellationToken;
        var model = ColladaFormat.Read(path, null, token);
        model.Validate();
        return model;
    }

    [Fact]
    public void SketchUp_components_keep_their_transforms_normals_and_uv_seams()
    {
        const string library = """
            <library_nodes><node id="component">
              <matrix>1 0 0 2  0 1 0 0  0 0 1 3  0 0 0 1</matrix>
              <instance_geometry url="#square"/>
            </node></library_nodes>
            """;
        var model = Read(Scene("""
            <node><instance_node url="#component"/></node>
            <node><translate>10 0 0</translate><scale>-2 1 1</scale><instance_node url="#component"/></node>
            """, library));
        Assert.Equal(2, model.Parts.Count);
        var first = model.Parts[0];
        Assert.Equal(5, first.VertexCount);
        Assert.Equal(new Vector3(20, 30, 0), first.Position(0));
        Assert.Equal(new Vector3(30, 30, -10), first.Position(2));
        Assert.Equal(first.Position(0), first.Position(3));
        Assert.Equal(Vector2.Zero, first.TexCoord(0));
        Assert.Equal(Vector2.UnitX, first.TexCoord(3));
        var mirror = model.Parts[1];
        Assert.Equal(new Vector3(60, 30, 0), mirror.Position(0));
        Assert.Equal(Vector3.UnitY, mirror.Normal(0));
        Assert.Equal(Vector3.UnitY, mirror.FaceNormal(0));
    }

    [Theory]
    [InlineData("polylist", "<vcount>4</vcount>")]
    [InlineData("polygons", "")]
    public void Quads_without_normals_are_triangulated(string kind, string counts)
    {
        var xml = Scene(faces: $"""
            <{kind} count="1"><input semantic="VERTEX" offset="0" source="#v"/>{counts}<p>0 1 2 3</p></{kind}>
            """).Replace("""<input semantic="NORMAL" source="#normals"/>""", "");
        var part = Assert.Single(Read(xml).Parts);
        Assert.Equal(2, part.TriangleCount);
        Assert.Equal(Vector3.UnitY, part.Normal(0));
    }

    private static string Painted(string texture)
    {
        static string InstanceOf(string id) => $"""
            <instance_geometry url="#square"><bind_material><technique_common>
              <instance_material symbol="paint" target="#{id}"/>
            </technique_common></bind_material></instance_geometry>
            """;
        return Scene(InstanceOf("red") + InstanceOf("brick"), $"""
            <library_images><image id="photo"><init_from>{texture}</init_from></image></library_images>
            <library_effects>
              <effect id="solid"><profile_COMMON>
                <technique sid="common"><lambert><diffuse><color>1 0 0 1</color></diffuse></lambert></technique>
              </profile_COMMON></effect>
              <effect id="pattern"><profile_COMMON>
                <newparam sid="surface"><surface type="2D"><init_from>photo</init_from></surface></newparam>
                <newparam sid="sample"><sampler2D><source>surface</source></sampler2D></newparam>
                <technique sid="common"><lambert><diffuse><texture texture="sample" texcoord="UVSET0"/></diffuse></lambert></technique>
              </profile_COMMON></effect>
            </library_effects>
            <library_materials>
              <material id="red"><instance_effect url="#solid"/></material>
              <material id="brick"><instance_effect url="#pattern"/></material>
            </library_materials>
            """);
    }

    [Fact]
    public void Materials_bind_per_instance_and_textures_stay_inside_the_model_folder()
    {
        var images = _folder.CreateSubdirectory("images");
        var path = Path.Combine(images.FullName, "front wall.png");
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
        File.WriteAllBytes(path, png);
        var model = Read(Painted("images/front%20wall.png"));
        Assert.Equal(new Vector4(1, 0, 0, 1), model.MaterialOf(model.Parts[0])!.BaseColor);
        Assert.Equal(png, model.MaterialOf(model.Parts[1])!.BaseColorTexture!.Data);

        foreach (var reference in new[] { path, "missing.jpg", $"%2e%2e/{_folder.Name}/images/front%20wall.png" })
        {
            model = Read(Painted(reference));
            Assert.Null(model.MaterialOf(model.Parts[1])!.BaseColorTexture);
            Assert.Equal(4, model.TriangleCount);
        }
    }

    [Fact]
    public void Missing_materials_do_not_hide_the_geometry()
    {
        var xml = Painted("missing.png")
            .Replace("#red", "#absent")
            .Replace("#pattern", "#unknown");
        var model = Read(xml);
        Assert.Equal(4, model.TriangleCount);
        Assert.Null(model.MaterialOf(model.Parts[0]));
        Assert.Equal(Vector4.One, model.MaterialOf(model.Parts[1])!.BaseColor);
    }

    [Fact]
    public void The_default_is_metres_with_y_up()
    {
        var xml = Scene("<rotate>0 1 0 90</rotate>" + Instance)
            .Replace("""<asset><unit meter="0.01"/><up_axis>Z_UP</up_axis></asset>""", "");
        var part = Assert.Single(Read(xml).Parts);
        Assert.True(Vector3.Distance(new Vector3(0, 1000, -1000), part.Position(2)) < 0.001f);
        Assert.True(Vector3.Distance(Vector3.UnitX, part.Normal(2)) < 0.001f);
    }

    [Theory]
    [InlineData("0 0 1 1 2 2", "0 0 4 1 2 2")]
    [InlineData("0 0 1 1 2 2", "0 -1 1 1 2 2")]
    [InlineData("0 0 1 1 2 2", "0 1")]
    [InlineData("0 0 1 1 2 2", "0 0 NaN 1 2 2")]
    [InlineData("0.01", "Infinity")]
    [InlineData("#active", "#absent")]
    public void Damaged_meshes_and_scene_references_are_refused(string before, string after) =>
        Assert.Throws<ConversionRefusedException>(() => Read(Scene().Replace(before, after)));

    [Fact]
    public void Recursive_instances_and_doctypes_are_refused_and_reading_can_be_cancelled()
    {
        const string loop = """<node id="loop"><instance_node url="#loop"/></node>""";
        Assert.Throws<ConversionRefusedException>(() => Read(Scene(loop)));
        Assert.Throws<ConversionRefusedException>(() => Read("<!DOCTYPE COLLADA>" + Scene()));
        Assert.Throws<OperationCanceledException>(() => Read(Scene(), cancelled: true));
    }
}
