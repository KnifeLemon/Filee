// Routes with LibreOffice installed: the built-in route keeps what it can do, and HWP and HWPX never need it. Files the
// renderer names something in: LibreOfficeHandOverTests.

using Filee.Core.Conversion;
using Filee.Core.Settings;
using Filee.Engines.Office;

namespace Filee.Engines.Tests;

public class LibreOfficeRouteTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>The built-in engines with a LibreOffice that is installed, whatever this PC has.</summary>
    /// <param name="without">An engine left out, as if it weren't installed.</param>
    private RoutePlanner Planner(string? without = null)
    {
        var libreOffice = new InstalledLibreOffice(LibreOfficeConverter.BuildEdges());
        // WeasyPrint, which takes HTML, Markdown and e-mails to PDF when installed, has its own tests (WeasyPrintTests).
        var converters = fx.Converters.Where(c => c.Id is not ("libreoffice" or "weasyprint") && c.Id != without).Append(libreOffice).ToList();
        var priority = new AppSettings().EnginePriority;
        return new RoutePlanner(converters, c => Math.Min(priority.IndexOf(c.Id) is >= 0 and var i ? i : priority.Count, 9));
    }

    [Theory]
    [InlineData("hwp")]
    [InlineData("hwpx")]
    public void Hwp_routes_never_need_libreoffice(string from)
    {
        // With every optional engine there.
        var planner = Planner();
        Assert.DoesNotContain(fx.Converters.Single(c => c.Id == "libreoffice").Edges, e => e.From is "hwp" or "hwpx");
        Assert.Equal("layout", Assert.Single(planner.Plan(from, "pdf")!.Steps).Converter.Id);
        Assert.Equal("docx-writer", Assert.Single(planner.Plan(from, "docx")!.Steps).Converter.Id);
        Assert.Equal("odt-writer", Assert.Single(planner.Plan(from, "odt")!.Steps).Converter.Id);
        foreach (var to in new[] { "pdf", "png", "docx", "odt", "hwp", "hwpx", "txt", "md", "html", "epub" }.Where(to => to != from))
            Assert.DoesNotContain(planner.Plan(from, to)!.Steps, s => s.Converter.Id == "libreoffice");

        // RTF comes from the built-in writer, with or without Pandoc.
        Assert.Equal("rtf-writer", Assert.Single(planner.Plan(from, "rtf")!.Steps).Converter.Id);
        var withoutPandoc = Planner(without: "pandoc");
        Assert.Equal("rtf-writer", Assert.Single(withoutPandoc.Plan(from, "rtf")!.Steps).Converter.Id);
    }

    [Theory]
    [InlineData("docx", "layout")]
    [InlineData("pptx", "layout")]
    [InlineData("md", "layout")]
    [InlineData("tsv", "layout")]
    [InlineData("xlsx", "sheet-print")]
    [InlineData("xls", "sheet-print")]
    [InlineData("ods", "sheet-print")]
    [InlineData("xlsb", "sheet-print")]
    public void Office_files_go_the_built_in_way_with_libreoffice_installed(string from, string builtIn) =>
        Assert.Equal(builtIn, Assert.Single(Planner().Plan(from, "pdf")!.Steps).Converter.Id);

    [Fact]
    public void Rtf_goes_to_txt_through_the_built_in_reader()
    {
        // Issue #1204: through Markdown, code copied from an IDE came out full of backticks. LibreOffice took it until
        // the built-in RTF reader wrote the text line for line as LibreOffice does; now that reader keeps it.
        var planner = Planner();

        Assert.Equal("hwp-text", Assert.Single(planner.Plan("rtf", "txt")!.Steps).Converter.Id);
        // RTF → Markdown is built in too: one step through the document model, which keeps equations as math.
        Assert.Equal("hwp-text", Assert.Single(planner.Plan("rtf", "md")!.Steps).Converter.Id);
        Assert.DoesNotContain(planner.Plan("rtf", "epub")!.Steps, s => s.From == "rtf" && s.To == "txt"); // not a hop
    }

    private sealed class InstalledLibreOffice(IReadOnlyList<ConversionEdge> edges) : IConverter
    {
        public string Id => "libreoffice";
        public string DisplayName => "LibreOffice";
        public IReadOnlyList<ConversionEdge> Edges => edges;
        public int MaxParallelism => 1;
        public EngineStatus GetStatus() => EngineStatus.Available("test");

        public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
