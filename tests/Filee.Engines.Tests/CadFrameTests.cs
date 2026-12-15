// CAD → PDF with one page per title-block frame in model space (#535): a drawing without layouts of its own whose
// model space holds several sheet frames side by side prints each frame as a page, in reading order.

using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Objects;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Cad;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

public class CadFrameTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static LwPolyline Rectangle(double x, double y, double width, double height) =>
        new(new LwPolyline.Vertex(x, y), new LwPolyline.Vertex(x + width, y), new LwPolyline.Vertex(x + width, y + height),
            new LwPolyline.Vertex(x, y + height))
        { IsClosed = true };

    /// <summary>
    /// A millimetre drawing with three A3 frames: two in the top row, one below the first. The second holds an A4 frame
    /// of its own (a detail, not a sheet), and every frame has a line inside.
    /// </summary>
    private static CadDocument ThreeA3Frames()
    {
        var doc = new CadDocument();
        doc.Header.InsUnits = UnitsType.Millimeters;
        var layer = new Layer("Frames") { Color = CadBuilder.Visible };
        doc.Layers.Add(layer);
        foreach (var (x, y) in new[] { (0.0, 297.0), (420.0, 297.0), (0.0, 0.0) })
        {
            CadBuilder.Add(doc, layer, Rectangle(x, y, 420, 297));
            CadBuilder.Add(doc, layer, new Line(new XYZ(x + 20, y + 20, 0), new XYZ(x + 200, y + 150, 0)));
        }
        CadBuilder.Add(doc, layer, Rectangle(440, 310, 297, 210)); // A4 landscape, inside the second frame
        return doc;
    }

    private static (double, double, double, double) Frame(LayoutSheet sheet)
    {
        var view = Assert.Single(sheet.Viewports);
        Assert.Equal(1, view.Scale);
        return (Math.Round(view.ViewCenter.X, 3), Math.Round(view.ViewCenter.Y, 3), Math.Round(view.Frame.Width, 3), Math.Round(view.Frame.Height, 3));
    }

    [Fact]
    public void Each_frame_is_a_sheet_in_reading_order_and_one_inside_another_is_not()
    {
        var sheets = CadSceneBuilder.BuildFrames(ThreeA3Frames(), TestContext.Current.CancellationToken);

        // Top row left to right, then the row below; each view is the frame with a hair of room around it.
        Assert.Equal([(210.0, 445.5), (630.0, 445.5), (210.0, 148.5)], sheets.Select(s => (Frame(s).Item1, Frame(s).Item2)));
        Assert.All(sheets, s => Assert.Equal((422.1, 299.1), (Frame(s).Item3, Frame(s).Item4)));
        Assert.All(sheets, s => Assert.Empty(s.Paper.Items));
    }

    [Fact]
    public async Task A_model_space_drawing_with_an_empty_layout_prints_a_page_per_frame()
    {
        // Layout1 holds only the viewport AutoCAD added when its tab was first opened: still no layouts of its own.
        var doc = ThreeA3Frames();
        var layout = doc.Layouts.Single(l => l.Name == "Layout1");
        layout.AssociatedBlock.Entities.Add(new Viewport
        {
            Center = new XYZ(210, 148.5, 0),
            Width = 200,
            Height = 150,
            ViewCenter = new XY(50, 50),
            ViewHeight = 150,
        });
        Assert.Empty(CadSceneBuilder.BuildLayouts(doc, TestContext.Current.CancellationToken));

        var dxf = CadBuilder.SaveDxf(doc, fx.NewFolder(), "frames.dxf");
        var job = await fx.ConvertAsync([dxf], new Preset { TargetFormat = "pdf" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        using var document = PdfReader.Open(job.Outputs.Single(), PdfDocumentOpenMode.Import);
        Assert.Equal(3, document.PageCount);
        foreach (var page in document.Pages)
        {
            // A3 landscape, the preset's default page.
            Assert.Equal(420 / 25.4 * 72, page.Width.Point, 0.5);
            Assert.Equal(297 / 25.4 * 72, page.Height.Point, 0.5);
        }
        // Each page shows its frame's own line, low on the left, and nothing of the frames next to it up on the right.
        for (var page = 0; page < 3; page++)
        {
            Assert.True(CadLayoutTests.Blue(job.Outputs.Single(), page, 0.1, 0.5, 0.45, 0.9) > 20, $"page {page + 1}: the frame's line");
            Assert.Equal(0, CadLayoutTests.Blue(job.Outputs.Single(), page, 0.6, 0.05, 0.95, 0.2));
        }
    }

    private async Task<int> PagesOf(CadDocument doc, string name)
    {
        var dxf = CadBuilder.SaveDxf(doc, fx.NewFolder(), name);
        var job = await fx.ConvertAsync([dxf], new Preset { TargetFormat = "pdf" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        using var document = PdfReader.Open(job.Outputs.Single(), PdfDocumentOpenMode.Import);
        return document.PageCount;
    }

    [Fact]
    public async Task Sheet_sized_rectangles_that_are_part_of_one_drawing_leave_one_page()
    {
        // A floor plan in millimetres with two 594 × 841 tables on it: a page per table would lose the plan.
        var doc = new CadDocument();
        doc.Header.InsUnits = UnitsType.Millimeters;
        var layer = new Layer("Plan") { Color = CadBuilder.Visible };
        doc.Layers.Add(layer);
        CadBuilder.Add(doc, layer, Rectangle(1000, 1000, 594, 841));
        CadBuilder.Add(doc, layer, Rectangle(5000, 1000, 594, 841));
        for (var i = 0; i < 20; i++)
            CadBuilder.Add(doc, layer, new Line(new XYZ(i * 400, 3000, 0), new XYZ(i * 400, 6000, 0)));
        Assert.Equal(2, CadSceneBuilder.BuildFrames(doc, TestContext.Current.CancellationToken).Count);

        Assert.Equal(1, await PagesOf(doc, "plan.dxf"));
    }

    [Fact]
    public async Task The_outline_of_a_plan_around_two_sheet_sized_rectangles_is_not_left_out()
    {
        var doc = new CadDocument();
        doc.Header.InsUnits = UnitsType.Millimeters;
        var layer = new Layer("Plan") { Color = CadBuilder.Visible };
        doc.Layers.Add(layer);
        CadBuilder.Add(doc, layer, Rectangle(1000, 1000, 594, 841));
        CadBuilder.Add(doc, layer, Rectangle(5000, 1000, 594, 841));
        CadBuilder.Add(doc, layer, Rectangle(0, 0, 8000, 5000)); // the walls, one polyline

        Assert.Equal(1, await PagesOf(doc, "outline.dxf"));
    }

    [Fact]
    public async Task A_stray_note_beside_the_frames_still_gives_a_page_per_frame()
    {
        var doc = ThreeA3Frames();
        CadBuilder.Add(doc, doc.Layers["Frames"], new TextEntity("Note") { InsertPoint = new XYZ(1200, 100, 0), Height = 5 });

        Assert.Equal(3, await PagesOf(doc, "note.dxf"));
    }

    [Fact]
    public void Invisible_rectangles_are_no_frames()
    {
        var doc = new CadDocument();
        doc.Header.InsUnits = UnitsType.Millimeters;
        var layer = new Layer("Frames") { Color = CadBuilder.Visible };
        doc.Layers.Add(layer);
        CadBuilder.Add(doc, layer, Rectangle(0, 0, 420, 297));
        var hidden = Rectangle(500, 0, 420, 297);
        hidden.IsInvisible = true;
        CadBuilder.Add(doc, layer, hidden);
        // A block whose only rectangle is invisible, placed like a title block.
        var inBlock = Rectangle(0, 0, 420, 297);
        inBlock.IsInvisible = true;
        var block = new BlockRecord("TITLE-HIDDEN");
        block.Entities.Add(inBlock);
        doc.BlockRecords.Add(block);
        CadBuilder.Add(doc, layer, new Insert(block) { InsertPoint = new XYZ(1000, 0, 0) });

        Assert.Empty(CadSceneBuilder.BuildFrames(doc, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Cancel_stops_the_search_and_the_pages_and_hundreds_of_rectangles_are_no_sheets()
    {
        var doc = ThreeA3Frames();
        var sheets = CadSceneBuilder.BuildFrames(doc, TestContext.Current.CancellationToken);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => CadSceneBuilder.BuildFrames(doc, cancelled.Token));
        using var pdf = new MemoryStream();
        Assert.Throws<OperationCanceledException>(() => CadRenderer.WritePdf(sheets, new CadScene(), new PdfOptions(),
            new CadPalette(new Preset().Cad.Colors), "frames", pdf, cancelled.Token));

        // A panel layout of separate A4 sized pieces, not a set of sheets.
        for (var i = 0; i < 500; i++)
            CadBuilder.Add(doc, doc.Layers["Frames"], Rectangle(i * 300, -1000, 210, 297));
        Assert.Empty(CadSceneBuilder.BuildFrames(doc, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Rectangles_that_are_no_sheet_leave_one_page()
    {
        var doc = new CadDocument();
        doc.Header.InsUnits = UnitsType.Millimeters;
        var layer = new Layer("Rooms") { Color = CadBuilder.Visible };
        doc.Layers.Add(layer);
        CadBuilder.Add(doc, layer, Rectangle(0, 0, 100, 37));
        CadBuilder.Add(doc, layer, Rectangle(200, 0, 250, 80));
        CadBuilder.Add(doc, layer, Rectangle(500, 0, 420 * 3.3, 297 * 3.3)); // A3's shape at no drawing scale
        CadBuilder.Add(doc, layer, Rectangle(0, 2000, 297 * 3.3, 420 * 3.3));
        // One real frame alone is one page as before.
        CadBuilder.Add(doc, layer, Rectangle(0, -1000, 420, 297));

        Assert.Empty(CadSceneBuilder.BuildFrames(doc, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Title_block_references_in_an_inch_drawing_are_frames()
    {
        // ANSI B (17 × 11 in) title blocks placed twice: at 1:1, and turned a quarter and at 1/4" = 1'-0" (48).
        var doc = new CadDocument();
        doc.Header.InsUnits = UnitsType.Inches;
        var layer = new Layer("Title") { Color = CadBuilder.Visible };
        doc.Layers.Add(layer);
        var block = new BlockRecord("TITLE-B");
        block.Entities.Add(Rectangle(0, 0, 17, 11));
        block.Entities.Add(Rectangle(12, 0, 5, 2)); // the title box: smaller, so not the frame
        doc.BlockRecords.Add(block);
        CadBuilder.Add(doc, layer, new Insert(block) { InsertPoint = new XYZ(0, 0, 0) });
        CadBuilder.Add(doc, layer, new Insert(block) { InsertPoint = new XYZ(1000, 0, 0), XScale = 48, YScale = 48, Rotation = Math.PI / 2 });

        var sheets = CadSceneBuilder.BuildFrames(doc, TestContext.Current.CancellationToken);

        Assert.Equal(2, sheets.Count);
        var big = sheets.Single(s => s.Viewports[0].Frame.Width < s.Viewports[0].Frame.Height).Viewports[0];
        Assert.Equal((1000 - 11 * 48 / 2.0, 17 * 48 / 2.0), (Math.Round(big.ViewCenter.X, 6), Math.Round(big.ViewCenter.Y, 6)));
        // In millimetres the same frames are 17 × 11 mm, which is no sheet.
        doc.Header.InsUnits = UnitsType.Millimeters;
        Assert.Empty(CadSceneBuilder.BuildFrames(doc, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_unitless_drawing_matches_iso_sheets_in_millimetres_at_a_scale()
    {
        var doc = new CadDocument();
        doc.Header.InsUnits = UnitsType.Unitless;
        var layer = new Layer("Frames") { Color = CadBuilder.Visible };
        doc.Layers.Add(layer);
        // Two A1 frames at 1:100.
        CadBuilder.Add(doc, layer, Rectangle(0, 0, 84100, 59400));
        CadBuilder.Add(doc, layer, Rectangle(90000, 0, 84100, 59400));

        Assert.Equal(2, CadSceneBuilder.BuildFrames(doc, TestContext.Current.CancellationToken).Count);
    }
}
