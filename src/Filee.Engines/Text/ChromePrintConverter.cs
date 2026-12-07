// HTML → PDF with Chrome for Testing's unified headless browser. The page is copied through LinkedContent first so it
// can use pictures beside the document but cannot read other files or fetch resources from the network.

using System.Text;
using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;
using Filee.Engines.Office;

namespace Filee.Engines.Text;

/// <summary>Prints HTML pages through Chrome's headless print-to-PDF path.</summary>
public sealed class ChromePrintConverter : IConverter
{
    /// <summary>Formats whose routes may end with Chrome's HTML → PDF: all of them reach PDF through a page.</summary>
    internal static readonly string[] Sources = ["html", "md", "eml", "msg", "mhtml"];

    internal const int PdfCost = 1;
    internal static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(30);
    private static readonly Regex ActiveElements = new(
        @"<(script|iframe|frame|object|embed|applet)\b[^>]*>.*?</\1\s*>|<(?:script|iframe|frame|object|embed|applet)\b[^>]*/?>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex EventAttributes = new(
        @"\s+on[a-z][a-z0-9_-]*\s*=\s*(?:""[^""]*""|'[^']*'|[^\s>]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MetaRefresh = new(
        """<meta\b(?=[^>]*\bhttp-equiv\s*=\s*(['"]?)refresh\1)[^>]*>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private string? _executable;

    public string Id => "chrome";
    public string DisplayName => "Chrome for Testing";
    public int MaxParallelism => 1;

    public IReadOnlyList<ConversionEdge> Edges { get; } = [new("html", "pdf", PdfCost, Sources: Sources, Targets: ["pdf"])];

    public EngineStatus GetStatus()
    {
        _executable = Locate();
        return _executable is null
            ? EngineStatus.Unavailable("engine.reason.not_installed")
            : EngineStatus.Available(_executable, EngineEnvironment.UsesFileesCopy("chrome") ? EngineVersions.Component("chrome") : null);
    }

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var executable = _executable ?? Locate() ?? throw new InvalidOperationException("Chrome for Testing is not installed.");
        var output = step.Output.Allocate("pdf");
        if (output is null)
            return [];

        var work = Directory.CreateDirectory(Path.Combine(step.WorkDirectory, "chrome-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        var page = PreparePage(step.InputPath, work, step.OriginalSourcePath);
        var temp = Path.Combine(work, "output.pdf");
        var profile = Path.Combine(work, "profile");
        var defaultProfile = Directory.CreateDirectory(Path.Combine(profile, "Default")).FullName;
        File.WriteAllText(Path.Combine(defaultProfile, "Preferences"), """{"profile":{"default_content_setting_values":{"javascript":2}}}""");

        progress?.Report(0.02);
        var result = await ProcessRunner.RunAsync(executable, Arguments(page, temp, profile), MaxDuration, cancellationToken, workingDirectory: work);
        if (result.ExitCode != 0 || !File.Exists(temp))
            throw new InvalidOperationException($"Chrome for Testing failed (exit {result.ExitCode}). {LastLines(result.StandardError.Trim().Length > 0 ? result.StandardError : result.StandardOutput)}");

        File.Move(temp, output, overwrite: true);
        progress?.Report(1);
        return [output];
    }

    /// <summary>Headless Chrome's print defaults, with a temporary profile and network access disabled.</summary>
    internal static string[] Arguments(string page, string pdf, string profile) =>
    [
        "--headless=new",
        "--disable-background-networking",
        "--disable-component-update",
        "--disable-extensions",
        "--disable-sync",
        "--no-first-run",
        "--no-default-browser-check",
        "--host-resolver-rules=MAP * ~NOTFOUND",
        "--proxy-server=http://127.0.0.1:9",
        "--proxy-bypass-list=<-loopback>",
        $"--user-data-dir={profile}",
        $"--print-to-pdf={pdf}",
        new Uri(Path.GetFullPath(page)).AbsoluteUri,
    ];

    /// <summary>
    /// The page Chrome gets: pictures inside the document's folder (or the original document's folder for a page made
    /// from it) as data URIs, with every other linked resource removed.
    /// </summary>
    internal static string PreparePage(string input, string work, string? originalSource)
    {
        var page = Path.Combine(work, "page.html");
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(input));
        text = ActiveElements.Replace(text, "");
        text = EventAttributes.Replace(text, "");
        text = MetaRefresh.Replace(text, "");
        var html = Encoding.Latin1.GetBytes(text);
        File.WriteAllBytes(page, LinkedContent.StripHtml(html, LinkedContent.PagePictures(input, originalSource, svg: true)) ?? html);
        return page;
    }

    private static string LastLines(string output) =>
        string.Join(" ", output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(3));

    internal static string ProgramName => OperatingSystem.IsWindows() ? "chrome.exe"
        : OperatingSystem.IsMacOS() ? "Google Chrome for Testing"
        : "chrome";

    internal static string? Locate() =>
        EngineEnvironment.OwnProgram("chrome", ProgramName)
        ?? EngineEnvironment.BundledProgram("chrome", ProgramName);
}
