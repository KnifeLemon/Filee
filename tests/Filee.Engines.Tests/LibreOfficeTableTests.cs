// Which conversions LibreOffice still does when it is installed, worked out from every format and the planner, not from
// a list: the routes that pick it for every file, the ones no other engine offers, and the ones where the built-in engine
// looks at the file first and leaves it to LibreOffice when it finds something it doesn't draw. The only-LibreOffice
// sources are named here, so a new one has to be put on the list by hand.
// FILEE_LIBREOFFICE_TABLE names a file the whole table is written to.

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Settings;
using Filee.Engines.Infrastructure;
using Filee.Engines.Office;
using Filee.Engines.Typesetting;

namespace Filee.Engines.Tests;

[Collection("EngineEnvironment")] // FileeRenderer is process-wide; the table is about an app with it on, the default
public sealed class LibreOfficeTableTests : IClassFixture<EngineFixture>, IDisposable
{
    private readonly EngineFixture _fx;

    public LibreOfficeTableTests(EngineFixture fx)
    {
        _fx = fx;
        EngineEnvironment.FileeRenderer = true;
    }

    public void Dispose() => EngineEnvironment.FileeRenderer = false;

    /// <summary>Engines that are downloads or belong to the system: the table is about Filee's own code and LibreOffice.</summary>
    private static readonly HashSet<string> Optional =
        ["pandoc", "calibre", "weasyprint", "ghostscript", "ffmpeg", "tesseract", "whisper", "vision", "windows", "wic", "upscaler", "translator", "exiftool", "image3d"];

    private RoutePlanner Planner(bool libreOffice)
    {
        var converters = _fx.Converters.Where(c => c.Id != "libreoffice" && !Optional.Contains(c.Id))
            .Select(c => c.Id == "layout" ? new FileeRendererConverter(() => libreOffice) : c).ToList();
        if (libreOffice)
            converters.Add(new Installed(LibreOfficeConverter.BuildEdges()));
        var priority = new AppSettings().EnginePriority;
        return new RoutePlanner(converters, c => Math.Min(priority.IndexOf(c.Id) is >= 0 and var i ? i : priority.Count, 9));
    }

    /// <param name="Picked">The route every file takes with LibreOffice installed.</param>
    /// <param name="BuiltIn">The route without it; null when there is none.</param>
    /// <param name="Handed">The route of a file whose check names something; null when the built-in engine keeps every file.</param>
    /// <param name="Shaped">The route of a file with text that needs shaping.</param>
    private sealed record Row(string From, string To, Route Picked, Route? BuiltIn, Route? Handed, Route? Shaped)
    {
        public bool Always => Uses(Picked);
    }

    private static bool Uses(Route? route) => route?.Steps.Any(s => s.Converter.Id == "libreoffice") == true;

    private static string Text(Route? route) =>
        route is null ? "none" : string.Join(", ", route.Steps.Select(s => $"{s.Converter.Id} → {s.To}"));

    private List<Row> Table()
    {
        var (with, without) = (Planner(true), Planner(false));
        var rows = new List<Row>();
        foreach (var from in FormatRegistry.Known)
        {
            foreach (var to in FormatRegistry.Known.Where(t => t.Writable && t.Id != from.Id))
            {
                if (with.Plan(from.Id, to.Id) is not { } picked)
                    continue;
                var handed = picked.Steps[0].Checked ? with.Plan(from.Id, to.Id, withoutChecked: true) : null;
                var shaped = with.Plan(from.Id, to.Id, shaping: true);
                if (Uses(picked) || Uses(handed) || Uses(shaped))
                    rows.Add(new Row(from.Id, to.Id, picked, without.Plan(from.Id, to.Id), handed, shaped));
            }
        }
        if (Environment.GetEnvironmentVariable("FILEE_LIBREOFFICE_TABLE") is { Length: > 0 } file)
        {
            var text = new StringBuilder("from\tto\talways LibreOffice\tpicked\tbuilt-in\tfiles the check names\ttext that needs shaping\n");
            foreach (var row in rows)
                text.AppendLine($"{row.From}\t{row.To}\t{(row.Always ? "yes" : "no")}\t{Text(row.Picked)}\t{Text(row.BuiltIn)}\t{Text(row.Handed)}\t{Text(row.Shaped)}");
            File.WriteAllText(file, text.ToString());
        }
        return rows;
    }

    [Fact]
    public void Libreoffice_is_picked_only_for_what_is_on_this_list()
    {
        var always = Table().Where(r => r.Always).ToList();
        string[] From(IEnumerable<Row> rows) => [.. rows.Select(r => r.From).Distinct().Order(StringComparer.Ordinal)];

        // Formats only LibreOffice reads: Filee has no reader for them.
        var read = From(always.Where(r => r.Picked.Steps[0].Converter.Id == "libreoffice" && r.To == "pdf"));
        Assert.Equal(["602", "abw", "cdr", "cgm", "cwk", "dps", "et", "key", "lwp", "mcw", "numbers", "pages", "psw", "pub", "sda", "sdc", "sdw", "wpd"], read);

        // Formats only LibreOffice writes from what Filee reads: DOC and PPT; EMF, WMF, ODG's forms and ODP where the
        // built-in writers take only the file itself, not what another step made of it.
        var written = always.Where(r => r.BuiltIn is null && !read.Contains(r.From)).ToList();
        Assert.Equal(["doc", "emf", "fodg", "odp", "otg", "otp", "ppt", "wmf"],
            written.Where(r => !ThroughText.Contains(r.From) && r.From is not ("wbk" or "mdb")).Select(r => r.To).Distinct().Where(t => t != "dwg").Order(StringComparer.Ordinal));
        Assert.Equal(["emf", "wmf"], From(written.Where(r => r.To == "dwg")));
        // Their PDF and pictures are the Filee renderer's.
        Assert.Equal(["doc", "odp", "otp", "ppt"], written.Where(r => ThroughText.Contains(r.From)).Select(r => r.To).Distinct().Order(StringComparer.Ordinal));

        // Picked although there is a built-in route: HTML without Pandoc, and SVG or ODG over the PDF of a drawing.
        var beaten = always.Where(r => r.BuiltIn is not null).ToList();
        Assert.Equal(["dxf", "html", "odg", "svg", "svgz"], beaten.Select(r => r.To).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(["emf", "wmf"], From(beaten.Where(r => r.To is "svg" or "svgz" or "dxf")));
        Assert.Equal(["act", "canvas", "dst", "excalidraw", "gerber", "gpl", "jef", "pal", "pes", "plt"], From(beaten.Where(r => r.To == "odg")));
    }

    /// <summary>Data, maps and e-mails (a Word backup and an Access database, which are opened first, are like them): their slides, DOC and PPT go through a text that only LibreOffice makes them of.</summary>
    private static readonly HashSet<string> ThroughText =
    [
        "eml", "msg", "json", "jsonl", "yaml", "toml", "xml", "vcf", "har", "ics", "plist", "geojson", "kml", "kmz", "gpx", "shp", "fit", "osm", "gpkg", "rtz",
    ];

    [Fact]
    public void Whiteboards_decks_and_metafiles_need_no_libreoffice()
    {
        var (with, without) = (Planner(true), Planner(false));
        (string From, string To)[] pairs =
        [
            .. from board in new[] { "iwb", "notebook" } from to in new[] { "pptx", "ppsx", "potx", "odp", "pdf" } select (board, to),
            .. from deck in new[] { "pptx", "pptm", "potx", "potm", "ppsx", "ppsm", "ppt" } from to in new[] { "odp", "otp", "fodp", "pdf" } select (deck, to),
            ("emf", "wmf"), ("wmf", "emf"),
        ];
        foreach (var (from, to) in pairs)
        {
            Assert.False(Uses(with.Plan(from, to)), $"{from} → {to}");
            Assert.NotNull(without.Plan(from, to));
        }
    }

    [Fact]
    public void A_document_or_deck_the_check_names_goes_to_libreoffice_and_to_no_engine_without_it()
    {
        var (with, without) = (Planner(true), Planner(false));
        string[] Engines(Route? route) => [.. route!.Steps.Select(s => s.Converter.Id)];
        foreach (var from in new[] { "docx", "odt", "ott", "fodt", "pptx", "odp", "otp", "fodp" })
        {
            Assert.Equal(["libreoffice"], Engines(with.Plan(from, "pdf", withoutChecked: true)));
            // The route left (the HWPX writer and rhwp) takes no file over: the renderer keeps it.
            Assert.DoesNotContain(without.Plan(from, "pdf", withoutChecked: true)!.Steps, s => s.HandedOver);
        }
        // The variants as the plain package.
        foreach (var from in new[] { "docm", "dotx", "dotm", "pptm", "potx", "potm", "ppsx", "ppsm" })
            Assert.Equal(["ooxml", "libreoffice"], Engines(with.Plan(from, "pdf", withoutChecked: true)));
        foreach (var from in new[] { "sxw", "sxi" })
            Assert.Equal(["odf-variants", "libreoffice"], Engines(with.Plan(from, "pdf", withoutChecked: true)));
        // DOC and PPT have no other route once the check named something: without LibreOffice the renderer keeps them.
        foreach (var from in new[] { "doc", "dot", "wps", "ppt" })
        {
            Assert.Equal(["libreoffice"], Engines(with.Plan(from, "pdf", withoutChecked: true)));
            Assert.Null(without.Plan(from, "pdf", withoutChecked: true));
        }
        // The sheet printer hands a workbook over itself.
        foreach (var from in new[] { "xlsx", "xls", "xlsb", "ods" })
            Assert.Equal(["sheet-print"], Engines(with.Plan(from, "pdf")));
    }

    private sealed class Installed(IReadOnlyList<ConversionEdge> edges) : IConverter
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
