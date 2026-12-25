// DWG → DXF (#2387): pictures stay links to their files, and what ACadSharp can't write back as it was (an OLE object
// read from a DWG) is left out with a notice that counts it, instead of being skipped without a word.

using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using CSMath;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Cad;

namespace Filee.Engines.Tests;

public class CadUnwrittenTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string PicturePath = @"..\pictures\plan photo.jpg";

    /// <summary>A picture as some programs' DWG files give it: no reactor to its definition, no clip boundary.</summary>
    private static CadDocument WithBarePicture()
    {
        var document = new CadDocument();
        var definition = new ImageDefinition("plan photo") { FileName = PicturePath, Size = new XY(640, 480) };
        document.ImageDefinitions.Add(definition);
        document.Entities.Add(new RasterImage(definition) { InsertPoint = new XYZ(10, 10, 0), UVector = new XYZ(0.1, 0, 0), VVector = new XYZ(0, 0.1, 0), Size = new XY(640, 480) });
        document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(50, 50, 0)));
        return document;
    }

    [Theory]
    [InlineData("dxf")]
    [InlineData("dwg")]
    public void A_picture_stays_a_link_to_its_file(string format)
    {
        var path = Path.Combine(fx.NewFolder(), "plan." + format);
        var unwritten = new List<NoticeCount>();

        CadFile.Write(WithBarePicture(), path, format, unwritten: unwritten);

        var picture = Assert.Single(CadFile.Read(path, format).Entities.OfType<RasterImage>());
        Assert.Equal(PicturePath, picture.Definition.FileName);
        Assert.Equal(new XYZ(10, 10, 0), picture.InsertPoint);
        Assert.Empty(unwritten);
    }

    [Fact]
    public async Task An_ole_object_of_a_dwg_is_left_out_of_the_dxf_with_a_counted_notice()
    {
        var document = new CadDocument();
        document.Entities.Add(new Ole2Frame { UpperLeftCorner = new XYZ(0, 50, 0), LowerRightCorner = new XYZ(40, 20, 0), BinaryData = new byte[300] });
        document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(50, 50, 0)));
        var dwg = Path.Combine(fx.NewFolder(), "sheet.dwg");
        DwgWriter.Write(dwg, document);
        Assert.Single(CadFile.Read(dwg, "dwg").Entities.OfType<Ole2Frame>());

        var job = await fx.ConvertAsync([dwg], new Preset { TargetFormat = "dxf" });

        Assert.Equal(JobState.Completed, job.State);
        var dxf = CadFile.Read(job.Outputs.Single(), "dxf");
        Assert.Empty(dxf.Entities.OfType<Ole2Frame>());
        Assert.Single(dxf.Entities.OfType<Line>());
        var file = Assert.Single(job.Files);
        Assert.Equal("notice.cad_left_out", file.NoticeKey);
        Assert.Equal([new NoticeCount("notice.cad_count.ole", 1)], file.NoticeCounts!.Counts);
    }

    [Fact]
    public async Task A_drawing_with_nothing_left_out_has_no_notice()
    {
        var dwg = Path.Combine(fx.NewFolder(), "plan.dwg");
        var document = WithBarePicture();
        document.UpdateImageReactors();
        foreach (var picture in document.Entities.OfType<RasterImage>())
            picture.ClipBoundaryVertices = [new(-0.5, -0.5), new(639.5, 479.5)];
        DwgWriter.Write(dwg, document);

        var job = await fx.ConvertAsync([dwg], new Preset { TargetFormat = "dxf" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Null(Assert.Single(job.Files).NoticeKey);
        Assert.Single(CadFile.Read(job.Outputs.Single(), "dxf").Entities.OfType<RasterImage>());
    }

    [Theory]
    [InlineData("dxf")]
    [InlineData("dwg")]
    public void A_picture_with_clipping_off_keeps_it_off(string format)
    {
        var path = Path.Combine(fx.NewFolder(), "plan." + format);
        var document = WithBarePicture();
        document.Entities.OfType<RasterImage>().Single().ClippingState = false;

        CadFile.Write(document, path, format);

        var picture = Assert.Single(CadFile.Read(path, format).Entities.OfType<RasterImage>());
        Assert.False(picture.ClippingState);
    }

    [Fact]
    public async Task An_old_version_names_both_newer_objects_and_an_ole_object()
    {
        var document = new CadDocument();
        document.Entities.Add(new Mesh());
        document.Entities.Add(new Ole2Frame { UpperLeftCorner = new XYZ(0, 50, 0), LowerRightCorner = new XYZ(40, 20, 0), BinaryData = new byte[300] });
        document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(50, 50, 0)));
        var dwg = Path.Combine(fx.NewFolder(), "sheet.dwg");
        DwgWriter.Write(dwg, document);
        var read = CadFile.Read(dwg, "dwg");
        Assert.Single(read.Entities.OfType<Mesh>());
        Assert.Single(read.Entities.OfType<Ole2Frame>());

        var job = await fx.ConvertAsync([dwg], new Preset { TargetFormat = "dxf", Cad = { Version = CadVersion.AutoCad2000 } });

        Assert.Equal(JobState.Completed, job.State);
        var dxf = CadFile.Read(job.Outputs.Single(), "dxf");
        Assert.Empty(dxf.Entities.OfType<Mesh>());
        Assert.Empty(dxf.Entities.OfType<Ole2Frame>());
        var file = Assert.Single(job.Files);
        Assert.Equal("notice.cad_left_out", file.NoticeKey);
        Assert.Equal([new NoticeCount("notice.cad_count.newer", 1), new NoticeCount("notice.cad_count.ole", 1)], file.NoticeCounts!.Counts);
    }
}
