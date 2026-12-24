// Which engine makes the PDF of a document, a deck or a workbook, converted through the job queue with LibreOffice
// installed or not: only a file the built-in engine's own check names something in goes to LibreOffice; without it, or
// when it fails, Filee's renderer converts the file and says what it left out, and rhwp gets none of them. LibreOffice
// and rhwp are stand-ins with their real edges that write their name, so the tests need neither.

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
            case "doc":
                var old = new DocBuilder();
                old.Paragraph(refused
                    ? [DocBuilder.R("Text"), new DocBuilder.Run("\u0001", [.. DocBuilder.Sprm(0x0855, (byte)1), .. DocBuilder.Sprm(0x080A, (byte)1), .. DocBuilder.Sprm(0x6A03, 0x7FFFFFF0)])]
                    : [DocBuilder.R("Text")]);
                File.WriteAllBytes(path, old.Build());
                return path;
            case "hwp":
                var hwp = new HwpBuilder().PlainDocInfo().SectionStart().Paragraph("Text");
                if (refused)
                {
                    hwp.Section.Add(HwpBuilder.Record(66, 0, HwpBuilder.Bytes(9, 0, (ushort)0, (byte)0, (byte)0, (ushort)1, (ushort)0, (ushort)0, 0, (ushort)0)));
                    hwp.Section.Add(HwpBuilder.Record(67, 1, HwpBuilder.Bytes(HwpBuilder.Control(11, "form"), (ushort)13)));
                    hwp.Section.Add(HwpBuilder.Record(71, 1, HwpBuilder.Bytes(HwpBuilder.Id("form"), new byte[44])));
                }
                File.WriteAllBytes(path, hwp.Build());
                return path;
            case "hwpx":
                // Its chart has no part to draw, and the OLE object 한글 writes beside it no picture.
                return HwpxReaderTests.HangulStylePackage(Path.GetDirectoryName(path)!);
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

    private ConverterCatalog Catalog(bool installed, bool rhwp = true, Exception? failure = null)
    {
        var office = new StandIn("libreoffice", LibreOfficeConverter.BuildEdges(), failure);
        var converters = _fx.Converters.Where(c => c.Id is not ("libreoffice" or "rhwp" or "pandoc" or "weasyprint" or "calibre")).Select(c => c.Id switch
        {
            "layout" => new FileeRendererConverter(() => installed),
            "sheet-print" => new SheetPrintConverter { Fallback = (step, progress, token) => installed ? office.ConvertAsync(step, progress, token) : null },
            _ => c,
        }).ToList();
        if (rhwp)
            converters.Add(new StandIn("rhwp", new Hwp.RhwpConverter().Edges));
        if (installed)
            converters.Add(office);
        return new ConverterCatalog(converters) { Priority = new AppSettings().EnginePriority };
    }

    /// <summary>The engine that wrote the file: a stand-in's name, or "Filee" for a real PDF or PNG of Filee's own.</summary>
    private async Task<(string Engine, FileResult File)> ConvertAsync(string source, ConverterCatalog catalog, string target = "pdf")
    {
        var job = await _fx.ConvertAsync([source], new Preset { TargetFormat = target }, catalog);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var written = await File.ReadAllBytesAsync(Assert.Single(job.Outputs), TestContext.Current.CancellationToken);
        return (written.AsSpan().StartsWith("%PDF"u8) || written.AsSpan(1).StartsWith("PNG"u8) ? "Filee" : System.Text.Encoding.UTF8.GetString(written), job.Files.Single());
    }

    [Theory]
    [InlineData("docx")]
    [InlineData("docm")]
    [InlineData("odt")]
    [InlineData("doc")]
    [InlineData("pptx")]
    [InlineData("ppsx")]
    [InlineData("odp")]
    [InlineData("xlsx")]
    [InlineData("xlsm")]
    public async Task Only_a_file_the_check_names_goes_to_libreoffice(string format)
    {
        var (fine, refused) = (Make(format, refused: false), Make(format, refused: true));

        Assert.Equal("Filee", (await ConvertAsync(fine, Catalog(installed: true))).Engine);
        Assert.Equal("libreoffice", (await ConvertAsync(refused, Catalog(installed: true))).Engine);
        Assert.Equal("Filee", (await ConvertAsync(fine, Catalog(installed: false))).Engine);
        Assert.Equal("Filee", (await ConvertAsync(refused, Catalog(installed: false))).Engine);
    }

    [Theory]
    [InlineData("docx", "pdf")]
    [InlineData("docx", "png")]
    [InlineData("odt", "pdf")]
    [InlineData("doc", "pdf")]
    [InlineData("pptx", "pdf")]
    [InlineData("pptx", "png")]
    [InlineData("odp", "pdf")]
    [InlineData("odp", "png")]
    [InlineData("hwp", "pdf")]
    [InlineData("hwpx", "pdf")]
    public async Task Without_libreoffice_the_renderer_draws_the_file_and_says_what_it_left_out(string format, string target)
    {
        foreach (var rhwp in new[] { true, false })
        {
            var (engine, file) = await ConvertAsync(Make(format, refused: true), Catalog(installed: false, rhwp), target);

            Assert.Equal("Filee", engine);
            // Nothing to install for HWP and HWPX, which LibreOffice doesn't read.
            Assert.Equal(format.StartsWith("hwp", StringComparison.Ordinal) ? "notice.renderer_left_out" : "notice.renderer_left_out_libreoffice", file.LeftOut?.Key);
        }
    }

    [Theory]
    [InlineData("docx", "pdf")]
    [InlineData("docm", "pdf")]
    [InlineData("odt", "png")]
    [InlineData("doc", "pdf")]
    [InlineData("pptx", "png")]
    [InlineData("odp", "pdf")]
    public async Task When_libreoffice_fails_the_renderer_draws_the_file_and_says_what_it_left_out(string format, string target)
    {
        var (engine, file) = await ConvertAsync(Make(format, refused: true), Catalog(installed: true, failure: new InvalidOperationException("LibreOffice stopped")), target);

        Assert.Equal("Filee", engine);
        Assert.Equal("notice.renderer_left_out", file.LeftOut?.Key); // LibreOffice is there: no advice to install it
        Assert.Null(file.ErrorKey);
    }

    [Theory]
    [InlineData("doc")]
    [InlineData("ppt")]
    public async Task A_file_only_libreoffice_reads_fails_with_its_reason(string format)
    {
        // Word 6.0 and PowerPoint 95: with LibreOffice failing on it the advice to install LibreOffice would be wrong.
        var path = Path.Combine(_fx.NewFolder(), "old." + format);
        await File.WriteAllBytesAsync(path, format == "doc"
            ? HwpBuilder.Cfb([("WordDocument", [0xDC, 0xA5, 0x65, 0x00, .. new byte[600]])])
            : HwpBuilder.Cfb([("PP40", new byte[600])]), TestContext.Current.CancellationToken);

        var failing = await _fx.ConvertAsync([path], new Preset { TargetFormat = "pdf" }, Catalog(installed: true, failure: new InvalidOperationException("LibreOffice stopped")));
        Assert.Equal("LibreOffice stopped", failing.Files.Single().ErrorDetail);
        Assert.Equal("libreoffice", (await ConvertAsync(path, Catalog(installed: true))).Engine);

        var without = (await _fx.ConvertAsync([path], new Preset { TargetFormat = "pdf" }, Catalog(installed: false))).Files.Single();
        Assert.Equal(FileState.Failed, without.State);
        Assert.True(without.ErrorKey == "error.old_ppt_needs_libreoffice" || without.ErrorDetail!.Contains("Install LibreOffice", StringComparison.Ordinal), without.ErrorKey);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_damaged_file_and_one_with_a_password_keep_their_reason(bool installed)
    {
        var folder = _fx.NewFolder();
        var locked = Path.Combine(folder, "locked.hwp");
        await File.WriteAllBytesAsync(locked, new HwpBuilder { Flags = 2 }.PlainDocInfo().SectionStart().Build(), TestContext.Current.CancellationToken);
        var damaged = Path.Combine(folder, "damaged.docx");
        await File.WriteAllTextAsync(damaged, "not a package", TestContext.Current.CancellationToken);

        var encrypted = Path.Combine(folder, "encrypted.doc");
        await File.WriteAllBytesAsync(encrypted, HwpBuilder.Cfb([("EncryptionInfo", new byte[600]), ("EncryptedPackage", new byte[600])]), TestContext.Current.CancellationToken);

        foreach (var path in new[] { locked, damaged, encrypted })
        {
            var file = (await _fx.ConvertAsync([path], new Preset { TargetFormat = "pdf" }, Catalog(installed, failure: new InvalidOperationException("LibreOffice stopped")))).Files.Single();
            Assert.Equal(FileState.Failed, file.State);
            Assert.NotEqual("LibreOffice stopped", file.ErrorDetail);
            Assert.Empty(file.Outputs);
        }
    }

    [Theory]
    [InlineData("json", "{\"name\": \"Filee\"}")]
    [InlineData("geojson", "{\"type\":\"FeatureCollection\",\"features\":[{\"type\":\"Feature\",\"properties\":{\"name\":\"Filee\"},\"geometry\":{\"type\":\"Point\",\"coordinates\":[1,2]}}]}")]
    [InlineData("eml", "From: a@example.com\r\nTo: b@example.com\r\nSubject: Filee\r\nContent-Type: text/plain\r\n\r\nHello\r\n")]
    public async Task A_file_another_engine_makes_a_document_of_is_drawn_by_the_renderer(string format, string content)
    {
        var path = Path.Combine(_fx.NewFolder(), "file." + format);
        await File.WriteAllTextAsync(path, content, TestContext.Current.CancellationToken);

        Assert.Equal("Filee", (await ConvertAsync(path, Catalog(installed: false))).Engine);
    }

    [Fact]
    public void With_the_renderer_on_no_file_reaches_rhwp()
    {
        // Every engine Filee knows, there or not: a new format that is made a document on its way to PDF joins
        // FileeRendererConverter.Intermediates.
        HashSet<string> optional = ["pandoc", "calibre", "weasyprint"];
        var priority = new AppSettings().EnginePriority;
        foreach (var office in new[] { false, true })
        {
            foreach (var others in new[] { false, true })
            {
                var engines = _fx.Converters.Where(c => c.Id is not ("libreoffice" or "rhwp") && (others || !optional.Contains(c.Id))).ToList();
                engines.Add(new StandIn("rhwp", new Hwp.RhwpConverter().Edges));
                if (office)
                    engines.Add(new StandIn("libreoffice", LibreOfficeConverter.BuildEdges()));
                var planner = new RoutePlanner(engines, c => Math.Min(priority.IndexOf(c.Id) is >= 0 and var i ? i : priority.Count, 9));
                Assert.Empty(from source in Core.Formats.FormatRegistry.Known
                             from target in new[] { "pdf", "png", "hwp", "hwpx", "odg", "docx" }
                             where source.Id != target && planner.Plan(source.Id, target)?.Steps.Any(s => s.Converter.Id == "rhwp") == true
                             select $"{source.Id} to {target}");
            }
        }
    }

    [Theory]
    [InlineData("hwpx")]
    [InlineData("hwp")]
    public void Hwp_files_are_handed_to_no_engine_wherever_the_engines_stand_in_the_list(string format)
    {
        // Through DOCX LibreOffice would get the document without the object the renderer named, so the renderer keeps it.
        foreach (var priority in new[] { new AppSettings().EnginePriority, ["libreoffice", "docx-writer", "ooxml", .. new AppSettings().EnginePriority.Where(id => id is not ("rhwp" or "libreoffice" or "docx-writer" or "ooxml")), "rhwp"] })
        {
            var catalog = Catalog(installed: true);
            catalog.Priority = priority;
            Assert.DoesNotContain(catalog.CreatePlanner().Plan(format, "pdf", withoutChecked: true)!.Steps, s => s.HandedOver);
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
        // DOC and PPT too, which LibreOffice still turns into the formats it writes itself without a PDF in between.
        foreach (var from in new[] { "doc", "dot", "wps", "ppt" })
            Assert.True(Assert.Single(planner.Plan(from, "pdf", withoutChecked: true)!.Steps).HandedOver);
        Assert.Equal(["libreoffice"], planner.Plan("doc", "docx", withoutChecked: true)!.Steps.Select(s => s.Converter.Id));
        Assert.Equal(["libreoffice"], planner.Plan("ppt", "pptx", withoutChecked: true)!.Steps.Select(s => s.Converter.Id));
    }

    [Theory]
    [InlineData("xlsm")]
    [InlineData("xltx")]
    [InlineData("sxc")]
    public void Workbooks_the_sheet_printer_hands_over_are_exported_by_calc(string format) =>
        Assert.Equal("pdf:calc_pdf_Export", LibreOfficeConverter.FilterFor(format, "pdf", pdfA: false));

    /// <summary>An engine that is installed and writes its name as the file, or fails with <paramref name="failure"/>.</summary>
    private sealed class StandIn(string id, IReadOnlyList<ConversionEdge> edges, Exception? failure = null) : IConverter
    {
        public string Id => id;
        public string DisplayName => id;
        public IReadOnlyList<ConversionEdge> Edges => edges;
        public int MaxParallelism => 1;
        public EngineStatus GetStatus() => EngineStatus.Available("test");

        public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            var target = step.Output.Allocate(step.To)!;
            if (failure is not null)
                throw failure;
            await File.WriteAllTextAsync(target, id, cancellationToken);
            return [target];
        }
    }
}
