// Which engine makes the PDF of a document, a deck or a workbook, converted through the job queue with LibreOffice
// installed or not: only a file the built-in engine's own check names something in goes to LibreOffice. LibreOffice and
// rhwp are stand-ins with their real edges that write their name, so the tests need neither.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Infrastructure;
using Filee.Engines.Office;
using Filee.Engines.Typesetting;

namespace Filee.Engines.Tests;

[Collection("EngineEnvironment")] // FileeRenderer is process-wide
public sealed class LibreOfficeHandOverTests : IClassFixture<EngineFixture>, IDisposable
{
    private const string DocxObject = "<w:p><w:r><w:object><o:OLEObject xmlns:o=\"urn:schemas-microsoft-com:office:office\" Type=\"Embed\" ProgID=\"Package\"/></w:object></w:r></w:p>";
    private const string OdfObject = "<draw:frame svg:width=\"5cm\" svg:height=\"5cm\"><draw:object-ole xlink:href=\"./Object 2\"/></draw:frame>";
    private const string SlideWarp = "<p:sp><p:spPr/><p:txBody><a:bodyPr><a:prstTxWarp prst=\"textArchUp\"/></a:bodyPr></p:txBody></p:sp>";

    private readonly EngineFixture _fx;

    public LibreOfficeHandOverTests(EngineFixture fx)
    {
        _fx = fx;
        EngineEnvironment.FileeRenderer = true;
    }

    public void Dispose() => EngineEnvironment.FileeRenderer = false;

    /// <summary>A file of <paramref name="format"/>, with something the built-in engine can't draw when <paramref name="refused"/>.</summary>
    private string Make(string format, bool refused)
    {
        var path = Path.Combine(_fx.NewFolder(), "file." + format);
        switch (format)
        {
            case "docx" or "docm":
                var word = new DocxBuilder();
                word.Paragraph(DocxBuilder.P(DocxBuilder.R("Text")));
                if (refused)
                    word.Paragraph(DocxObject);
                return word.Save(path);
            case "odt":
                return new OdtBuilder { Body = "<text:p>Text</text:p>" + (refused ? $"<text:p>{OdfObject}</text:p>" : "") }.Save(path);
            case "pptx" or "ppsx":
                var deck = new SlideDeckBuilder();
                deck.Slide(refused ? SlideWarp : "<p:sp><p:spPr><a:prstGeom prst=\"rect\"/></p:spPr></p:sp>");
                return deck.Save(path);
            case "odp":
                return new OdpBuilder { Pages = OdpBuilder.Page(refused ? OdfObject : "<draw:rect svg:width=\"5cm\" svg:height=\"5cm\"/>") }.Save(path);
            default:
                var book = new XlsxBuilder();
                book.Sheet("Data", $"<row r=\"1\">{book.Text("A1", "Text")}</row>", after: refused ? "<drawing r:id=\"rIdD\"/>" : "");
                if (refused)
                {
                    book.SheetRelationships[1] = [("rIdD", "drawing", "../drawings/drawing1.xml")];
                    book.Parts["xl/drawings/drawing1.xml"] =
                        "<xdr:wsDr xmlns:xdr=\"http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
                        "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><xdr:absoluteAnchor><xdr:pos x=\"0\" y=\"0\"/><xdr:ext cx=\"900000\" cy=\"900000\"/>" +
                        "<xdr:graphicFrame macro=\"\"><xdr:nvGraphicFramePr><xdr:cNvPr id=\"4\" name=\"Chart 1\"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr>" +
                        "<xdr:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/></xdr:xfrm><a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/chart\">" +
                        "<c:chart xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" r:id=\"rIdC\"/></a:graphicData></a:graphic></xdr:graphicFrame><xdr:clientData/></xdr:absoluteAnchor></xdr:wsDr>";
                }
                return book.Save(path);
        }
    }

    private ConverterCatalog Catalog(bool installed, bool rhwp = true)
    {
        var office = new StandIn("libreoffice", LibreOfficeConverter.BuildEdges(slides: false));
        var converters = _fx.Converters.Where(c => c.Id is not ("libreoffice" or "rhwp" or "pandoc" or "weasyprint" or "calibre")).Select(c => c.Id switch
        {
            "layout" => new FileeRendererConverter(() => installed),
            "sheet-print" => new SheetPrintConverter { Fallback = (step, progress, token) => installed ? office.ConvertAsync(step, progress, token) : null },
            _ => c,
        }).ToList();
        if (rhwp)
            converters.Add(new StandIn("rhwp", [new("hwpx", "pdf", Unshaped: true), new("hwp", "pdf", Unshaped: true)]));
        if (installed)
            converters.Add(office);
        return new ConverterCatalog(converters) { Priority = new AppSettings().EnginePriority };
    }

    /// <summary>The engine that wrote the PDF: a stand-in's name, or "Filee" for a real PDF of Filee's own.</summary>
    private async Task<(string Engine, FileResult File)> ConvertAsync(string source, ConverterCatalog catalog)
    {
        var job = await _fx.ConvertAsync([source], new Preset { TargetFormat = "pdf" }, catalog);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var written = await File.ReadAllBytesAsync(Assert.Single(job.Outputs), TestContext.Current.CancellationToken);
        return (written.AsSpan().StartsWith("%PDF"u8) ? "Filee" : System.Text.Encoding.UTF8.GetString(written), job.Files.Single());
    }

    [Theory]
    [InlineData("docx", "rhwp")]
    [InlineData("docm", "rhwp")]
    [InlineData("odt", "rhwp")]
    [InlineData("pptx", "rhwp")]
    [InlineData("ppsx", "rhwp")]
    [InlineData("odp", "rhwp")]
    [InlineData("xlsx", "Filee")]
    [InlineData("xlsm", "Filee")]
    public async Task Only_a_file_the_check_names_goes_to_libreoffice(string format, string without)
    {
        var (fine, refused) = (Make(format, refused: false), Make(format, refused: true));

        Assert.Equal("Filee", (await ConvertAsync(fine, Catalog(installed: true))).Engine);
        Assert.Equal("libreoffice", (await ConvertAsync(refused, Catalog(installed: true))).Engine);
        Assert.Equal("Filee", (await ConvertAsync(fine, Catalog(installed: false))).Engine);
        Assert.Equal(without, (await ConvertAsync(refused, Catalog(installed: false))).Engine);
    }

    [Theory]
    [InlineData("docx")]
    [InlineData("pptx")]
    [InlineData("odp")]
    public async Task Without_libreoffice_and_rhwp_the_renderer_draws_the_file_and_says_what_it_left_out(string format)
    {
        var (engine, file) = await ConvertAsync(Make(format, refused: true), Catalog(installed: false, rhwp: false));

        Assert.Equal("Filee", engine);
        Assert.Equal("notice.renderer_left_out_libreoffice", file.LeftOut?.Key);
    }

    [Theory]
    [InlineData("hwpx")]
    [InlineData("hwp")]
    public void Hwp_files_stay_with_rhwp_wherever_the_engines_stand_in_the_list(string format)
    {
        // Through DOCX LibreOffice would get the document without the object the renderer named.
        foreach (var priority in new[] { new AppSettings().EnginePriority, ["libreoffice", "docx-writer", "ooxml", .. new AppSettings().EnginePriority.Where(id => id is not ("rhwp" or "libreoffice" or "docx-writer" or "ooxml")), "rhwp"] })
        {
            var catalog = Catalog(installed: true);
            catalog.Priority = priority;
            Assert.Equal(["rhwp"], catalog.CreatePlanner().Plan(format, "pdf", withoutChecked: true)!.Steps.Select(s => s.Converter.Id));
        }
    }

    [Fact]
    public void The_hand_over_edges_are_no_part_of_an_ordinary_route()
    {
        var planner = Catalog(installed: true).CreatePlanner();
        foreach (var from in new[] { "docx", "docm", "odt", "sxw", "ott", "fodt", "pptx", "potm", "odp", "sxi", "otp", "fodp", "rtf", "csv" })
            Assert.Equal("layout", Assert.Single(planner.Plan(from, "pdf")!.Steps).Converter.Id);
        // Pages as pictures come from LibreOffice's PDF for a file the check names.
        Assert.Equal(["libreoffice", "pdfium"], planner.Plan("docx", "png", withoutChecked: true)!.Steps.Select(s => s.Converter.Id));
        Assert.Equal(["libreoffice", "pdfium"], planner.Plan("pptx", "png", withoutChecked: true)!.Steps.Select(s => s.Converter.Id));
    }

    [Theory]
    [InlineData("xlsm")]
    [InlineData("xltx")]
    [InlineData("sxc")]
    public void Workbooks_the_sheet_printer_hands_over_are_exported_by_calc(string format) =>
        Assert.Equal("pdf:calc_pdf_Export", LibreOfficeConverter.FilterFor(format, "pdf", pdfA: false));

    /// <summary>An engine that is installed and writes its name as the file.</summary>
    private sealed class StandIn(string id, IReadOnlyList<ConversionEdge> edges) : IConverter
    {
        public string Id => id;
        public string DisplayName => id;
        public IReadOnlyList<ConversionEdge> Edges => edges;
        public int MaxParallelism => 1;
        public EngineStatus GetStatus() => EngineStatus.Available("test");

        public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            var target = step.Output.Allocate(step.To)!;
            await File.WriteAllTextAsync(target, id, cancellationToken);
            return [target];
        }
    }
}
