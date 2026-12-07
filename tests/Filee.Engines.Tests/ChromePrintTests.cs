// Chrome for Testing: route selection, pinned platform downloads, safe page preparation and real headless PDF output.

using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Text;
using ImageMagick;
using UglyToad.PdfPig;

namespace Filee.Engines.Tests;

public sealed class ChromePrintTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly string[] Others = ["rhwp", "pandoc", "libreoffice", "calibre", "weasyprint"];
    private bool HasChrome => fx.Catalog.StatusOf(fx.Converters.Single(c => c.Id == "chrome")).IsAvailable;

    private const string NotInstalled = "Chrome for Testing not found (install it from Settings > Engines)";

    private static IEnumerable<string> Ids(Route? route) => route?.Steps.Select(s => s.Converter.Id) ?? [];

    [Fact]
    public void Chrome_printing_serves_html_family_sources_only()
    {
        var planner = fx.Catalog.CreatePlanner([.. Others, "chrome"]);

        Assert.Equal(["chrome"], Ids(planner.Plan("html", "pdf")));
        Assert.Equal(["markdown", "chrome"], Ids(planner.Plan("md", "pdf")));
        foreach (var from in new[] { "eml", "msg", "mhtml" })
            Assert.Equal(["email", "chrome"], Ids(planner.Plan(from, "pdf")));
        var withoutChrome = new ConverterCatalog(fx.Converters.Where(c => c.Id != "chrome")) { Priority = fx.Catalog.Priority }
            .CreatePlanner(Others);
        Assert.Equal(Ids(withoutChrome.Plan("html", "png")), Ids(planner.Plan("html", "png")));
        Assert.Equal(["chrome"], Ids(planner.Plan("html", "pdf", shaping: true)));
        Assert.Equal(["markdown", "chrome"], Ids(planner.Plan("md", "pdf", shaping: true)));
    }

    [Fact]
    public void Chrome_does_not_change_routes_from_other_formats()
    {
        var with = fx.Catalog.CreatePlanner([.. Others, "chrome"]);
        var without = new ConverterCatalog(fx.Converters.Where(c => c.Id != "chrome")) { Priority = fx.Catalog.Priority }
            .CreatePlanner(Others);

        foreach (var from in FormatRegistry.Known.Select(f => f.Id).Where(id => !ChromePrintConverter.Sources.Contains(id)))
            foreach (var to in new[] { "pdf", "png", "jpg", "docx", "hwpx", "txt", "html" })
                Assert.True(Ids(without.Plan(from, to)).SequenceEqual(Ids(with.Plan(from, to))), $"{from} → {to}");
        foreach (var from in ChromePrintConverter.Sources)
            foreach (var to in FormatRegistry.Known.Select(f => f.Id).Where(id => id != "pdf"))
                Assert.True(Ids(without.Plan(from, to)).SequenceEqual(Ids(with.Plan(from, to))), $"{from} → {to}");
    }

    [Fact]
    public void Chrome_is_an_optional_pinned_download_for_every_supported_runtime()
    {
        var expected = new Dictionary<string, string>
        {
            ["win-x64"] = "win64/chrome-win64.zip",
            ["linux-x64"] = "linux64/chrome-linux64.zip",
            ["linux-arm64"] = "linux-arm64/chrome-linux-arm64.zip",
            ["osx-x64"] = "mac-x64/chrome-mac-x64.zip",
            ["osx-arm64"] = "mac-arm64/chrome-mac-arm64.zip",
        };

        foreach (var (runtime, asset) in expected)
        {
            var component = EngineDownloads.ComponentsForRuntime(runtime)["chrome"];
            Assert.Equal("158.0.8127.107", component.Version);
            Assert.EndsWith("/158.0.8127.107/" + asset, component.Url, StringComparison.Ordinal);
            Assert.Equal("zip", component.Kind);
            Assert.Matches("^[A-Fa-f0-9]{64}$", component.Sha256);
        }

        var package = EngineDownloads.Packages.Single(p => p.Id == "chrome");
        Assert.Equal(["chrome"], package.ConverterIds);
        Assert.True(EngineDownloads.CanDownload(package));
        Assert.False(EngineDownloads.IsSuggested(package));
    }

    [Fact]
    public void Chrome_archive_layout_is_located_and_the_main_program_is_executable()
    {
        var staging = fx.NewFolder();
        string root;
        string folder;
        if (OperatingSystem.IsMacOS())
        {
            root = staging;
            folder = Path.Combine(staging, "Google Chrome for Testing.app", "Contents", "MacOS");
        }
        else
        {
            root = Path.Combine(staging, OperatingSystem.IsWindows() ? "chrome-win64" : "chrome-linux64");
            folder = root;
        }
        Directory.CreateDirectory(folder);
        var program = Path.Combine(folder, ChromePrintConverter.ProgramName);
        File.WriteAllText(program, "");

        Assert.Equal(folder, EngineInstaller.RequiredProgramFolder("chrome", root, OperatingSystem.IsWindows()));
        EngineInstaller.EnsureExecutablePrograms("chrome", root);
        if (!OperatingSystem.IsWindows())
            Assert.NotEqual(UnixFileMode.None, File.GetUnixFileMode(program) & UnixFileMode.UserExecute);
    }

    [Fact]
    public void Chrome_zip_extraction_keeps_helper_programs_executable()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix executable modes are not used on Windows");
            return;
        }
        var staging = fx.NewFolder();
        var archive = Path.Combine(staging, "chrome.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("chrome-linux64/chrome_crashpad_handler");
            entry.ExternalAttributes = (int)(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute) << 16;
            using var writer = new StreamWriter(entry.Open());
            writer.Write("helper");
        }

        var extracted = Path.Combine(staging, "extracted");
        ZipFile.ExtractToDirectory(archive, extracted);
        var helper = Path.Combine(extracted, "chrome-linux64", "chrome_crashpad_handler");

        Assert.NotEqual(UnixFileMode.None, File.GetUnixFileMode(helper) & UnixFileMode.UserExecute);
    }

    [Fact]
    public void Chrome_launch_keeps_print_defaults_and_blocks_network_access()
    {
        var arguments = ChromePrintConverter.Arguments("/tmp/page.html", "/tmp/page.pdf", "/tmp/profile");

        Assert.Contains("--headless=new", arguments);
        Assert.Contains("--print-to-pdf=/tmp/page.pdf", arguments);
        Assert.Contains("--host-resolver-rules=MAP * ~NOTFOUND", arguments);
        Assert.Contains("--proxy-server=http://127.0.0.1:9", arguments);
        Assert.Contains("--proxy-bypass-list=<-loopback>", arguments);
        Assert.DoesNotContain("--no-sandbox", arguments);
    }

    [Fact]
    public void Chrome_receives_a_page_with_only_embedded_local_pictures()
    {
        var root = fx.NewFolder();
        var inbox = Path.Combine(root, "inbox");
        var page = Path.Combine(inbox, "page.html");
        var inside = Path.Combine(inbox, "inside.png");
        var outside = Path.Combine(root, "outside.png");
        Directory.CreateDirectory(inbox);
        File.WriteAllBytes(inside, EbookBuilders.Png(4, 4, MagickColors.Teal));
        File.WriteAllBytes(outside, EbookBuilders.Png(6, 6, MagickColors.Red));
        File.WriteAllText(page, $$"""
            <html><head><link rel="stylesheet" href="https://example.test/page.css"></head>
            <body><img src="inside.png"><img src="{{outside}}">
            <img src="https://example.test/pixel.png">
            <script>document.body.innerHTML = "script ran";</script>
            <iframe srcdoc="<script>parent.alert('active')</script>"></iframe>
            <meta http-equiv="refresh" content="0;url=file:///etc/passwd">
            <div onclick="alert('active')">static</div>
            <style>body { background: url("../outside.png"); }</style></body></html>
            """);

        var copy = File.ReadAllText(ChromePrintConverter.PreparePage(page, fx.NewFolder(), page));

        Assert.Contains("data:image/png;base64,", copy, StringComparison.Ordinal);
        Assert.DoesNotContain("example.test", copy, StringComparison.Ordinal);
        Assert.DoesNotContain(outside, copy, StringComparison.Ordinal);
        Assert.DoesNotContain("outside.png", copy, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", copy, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<iframe", copy, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("http-equiv", copy, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", copy, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Chrome_prints_html_and_does_not_contact_a_local_web_server()
    {
        Assert.SkipUnless(HasChrome, NotInstalled);
        var root = fx.NewFolder();
        var page = Path.Combine(root, "page.html");
        var picture = Path.Combine(root, "picture.png");
        File.WriteAllBytes(picture, EbookBuilders.Png(4, 4, MagickColors.Teal));
        using var listener = new Listener();
        File.WriteAllText(page, $$"""
            <!doctype html>
            <html><head><meta charset="utf-8">
            <style>@page { size: 4in 4in; margin: 0 } h1 { color: #146b5d; }</style>
            </head><body><h1>CHROME_PRINT_OUTPUT</h1><img src="picture.png">
            <img src="http://127.0.0.1:{{listener.Port}}/pixel.png">
            <script>fetch("http://127.0.0.1:{{listener.Port}}/script").catch(() => {});</script>
            </body></html>
            """);

        var chrome = fx.Converters.Single(c => c.Id == "chrome");
        var catalog = new ConverterCatalog([chrome]);
        var job = await fx.ConvertAsync([page], new Preset { TargetFormat = "pdf" }, catalog);

        Assert.Equal(JobState.Completed, job.State);
        var output = job.Outputs.Single();
        using var pdf = PdfDocument.Open(output);
        Assert.Single(pdf.GetPages());
        Assert.Contains("CHROME_PRINT_OUTPUT", string.Concat(pdf.GetPages().Select(p => p.Text)), StringComparison.Ordinal);
        Assert.Equal([(4, 4)], pdf.GetPages().SelectMany(p => p.GetImages()).Select(i => (i.WidthInSamples, i.HeightInSamples)).ToList());
        Assert.False(listener.Contacted);
    }

    private sealed class Listener : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public Listener() => _listener.Start();

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public bool Contacted => _listener.Pending();

        public void Dispose() => _listener.Stop();
    }
}
