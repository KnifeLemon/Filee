// HWP / HWPX → plain text, Markdown or HTML with Unhwp (MIT, native library shipped in the NuGet package).
//
// Unhwp's Markdown links pictures as "assets/<id>" without writing them: Filee takes each picture from the document
// (GetResourceData) and puts it into a "<name>_files" folder next to the Markdown file (MarkdownPictures), or embeds
// it in the HTML page as a data: URI, so the page stays one file. Pictures it can't provide are left out instead of
// becoming broken links; "Leave out pictures" (DocumentOptions.LeaveOutPictures) leaves out all of them. Unhwp skips the
// line breaks inside HWPX paragraphs; UnhwpLineBreaks keeps them.
//
// Plain text has a line for each paragraph, so empty paragraphs are the blank lines between them (#2384). Unhwp keeps
// them in an HWPX but skips them in an HWP: an HWP is read through rhwp's HWPX copy of it, when that copy holds the same
// text with only its lines and spaces different, else as it is.

using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Engines.Ebooks;
using Filee.Engines.Infrastructure;
using Filee.Engines.Text;
using Markdig;
using Unhwp;

namespace Filee.Engines.Hwp;

/// <summary>Extracts the text content of HWP documents.</summary>
public sealed class UnhwpConverter : IConverter
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();

    /// <summary>A picture in Unhwp's Markdown: <c>![alt](assets/image1.jpg)</c>, the id being the resource's.</summary>
    private static readonly Regex AssetPicture = new(@"!\[([^\]\n]*)\]\(assets/([^)\s]+)\)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public string Id => "unhwp";
    public string DisplayName => "Unhwp";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        new("hwp", "txt"), new("hwpx", "txt"),
        new("hwp", "md"), new("hwpx", "md"),
        new("hwp", "html", 14), new("hwpx", "html", 14),
    ];

    public EngineStatus GetStatus() =>
        NativeLibraryUsable.Value
            ? EngineStatus.Available(version: EngineVersions.Library("Unhwp", typeof(UnhwpDocument)))
            : EngineStatus.Unavailable("engine.reason.unsupported_platform");

    /// <summary>
    /// Whether this process has Unhwp's native library. The package ships it for win-x64, linux-x64 and macOS; Filee's
    /// own build adds linux-arm64 and win-arm64 (build/build-native.py). Decided once, by loading it.
    /// </summary>
    private static readonly Lazy<bool> NativeLibraryUsable = new(() =>
        NativeLibraryLoads() || (OperatingSystem.IsWindows() && NativeLibraryShipped(NativeSearchDirectories())));

    /// <summary>Asks the library its version, through Unhwp's own P/Invoke and library resolver.</summary>
    private static bool NativeLibraryLoads()
    {
        try
        {
            _ = UnhwpDocument.Version;
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// True when unhwp.dll is in one of <paramref name="directories"/>. It is there but doesn't load when Windows lacks
    /// the C++ runtime it imports: the engine then stays listed and the conversion says what is missing (see
    /// <see cref="Parse"/>), as before the library was probed.
    /// </summary>
    internal static bool NativeLibraryShipped(IEnumerable<string> directories) =>
        directories.Any(directory => File.Exists(Path.Combine(directory, "unhwp.dll")));

    /// <summary>Where .NET looks for this app's native libraries: its folder and the deps.json native asset folders.</summary>
    private static IEnumerable<string> NativeSearchDirectories() =>
        ((AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string) ?? "")
        .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Append(AppContext.BaseDirectory);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(async () =>
        {
            if (step.To == "txt")
            {
                var text = step.From == "hwpx" ? HwpxText(step.InputPath, step.WorkDirectory) : await HwpTextAsync(step, cancellationToken);
                return Write(step, text, progress) is { } written ? [written] : [];
            }

            // Unhwp stops at a caption, a note, a text box or a page header nested in a paragraph and skips line breaks
            // inside HWPX paragraphs: it reads a copy with those moved out and the breaks as a character of the text.
            var captions = step.From == "hwpx" ? UnhwpCaptions.MoveOut(step.InputPath, step.WorkDirectory) : null;
            var marked = step.From == "hwpx" ? UnhwpLineBreaks.Mark(captions ?? step.InputPath, step.WorkDirectory) : null;
            using var document = Parse(marked?.Path ?? captions ?? step.InputPath);
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(0.5);

            var path = step.Output.Allocate(step.To);
            if (path is null)
                return [];
            var mark = marked?.Mark;
            var content = step.To switch
            {
                "md" => WriteMarkdown(document, step, path, mark),
                "html" => ToHtml(Pictures(LineBreaks(document.ToMarkdown(new MarkdownOptions()), mark, html: true), document, step.WorkDirectory, DataUri),
                    document.Title ?? Path.GetFileNameWithoutExtension(step.InputPath)),
                _ => throw new NotSupportedException(step.To),
            };
            File.WriteAllText(path, content, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            progress?.Report(1);
            return [path];
        }, cancellationToken);

    /// <summary>The plain text of an HWPX: its line breaks kept, and no blank lines from the edges of table cells.</summary>
    private static string HwpxText(string hwpx, string workDirectory, bool fromHwp = false)
    {
        var captions = UnhwpCaptions.MoveOut(hwpx, workDirectory, trimCells: true, fromHwp);
        var marked = UnhwpLineBreaks.Mark(captions ?? hwpx, workDirectory);
        using var document = Parse(marked?.Path ?? captions ?? hwpx);
        return marked is { } m ? UnhwpLineBreaks.Text(document.ToText(), m.Mark) : document.ToText();
    }

    /// <summary>
    /// The plain text of an HWP: that of rhwp's HWPX copy, which keeps the empty paragraphs, when it has the same
    /// characters but for spaces and line ends; else Unhwp's text of the HWP itself.
    /// </summary>
    private static async Task<string> HwpTextAsync(ConversionStep step, CancellationToken cancellationToken)
    {
        string own;
        using (var document = Parse(step.InputPath))
            own = document.ToText();
        if (await RhwpConverter.TryExportHwpxAsync(step.InputPath, step.WorkDirectory, cancellationToken) is not { } hwpx)
            return own;
        try
        {
            var copy = HwpxText(hwpx, step.WorkDirectory, fromHwp: true);
            return SameText(own, copy) ? copy : own;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Unhwp can't read rhwp's copy: the text of the HWP itself is there.
            return own;
        }
    }

    /// <summary>Whether two texts have the same characters, spaces and line ends left out.</summary>
    internal static bool SameText(string a, string b) =>
        a.Where(c => !char.IsWhiteSpace(c)).SequenceEqual(b.Where(c => !char.IsWhiteSpace(c)));

    private static string? Write(ConversionStep step, string text, IProgress<double>? progress)
    {
        var path = step.Output.Allocate(step.To);
        if (path is null)
            return null;
        File.WriteAllText(path, text, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        progress?.Report(1);
        return path;
    }

    /// <summary>
    /// Opens the document. unhwp.dll needs VCRUNTIME140.dll, which the Windows packages put next to it (see
    /// <see cref="AppLocalRuntime"/>); without it Windows cannot load the library.
    /// </summary>
    private static UnhwpDocument Parse(string path)
    {
        try
        {
            return UnhwpDocument.ParseFile(path);
        }
        catch (DllNotFoundException ex) when (OperatingSystem.IsWindows())
        {
            throw new ConversionRefusedException(AppLocalRuntime.ErrorKey, ex.Message);
        }
    }

    private static string LineBreaks(string markdown, char? mark, bool html) =>
        mark is { } m ? UnhwpLineBreaks.Markdown(markdown, m, html) : markdown;

    private static string WriteMarkdown(UnhwpDocument document, ConversionStep step, string output, char? mark)
    {
        var markdown = LineBreaks(document.ToMarkdown(new MarkdownOptions { IncludeFrontmatter = false }), mark, html: false);
        Func<string, string?> link = step.Preset.Document.LeaveOutPictures
            ? _ => null
            : new MarkdownPictures(output, step.Output, step.WorkDirectory).Add;
        return Pictures(markdown, document, step.WorkDirectory, link);
    }

    /// <summary>
    /// Points the "assets/…" pictures of Unhwp's Markdown at <paramref name="link"/>(file of the picture); a picture
    /// without a link is left out, with the empty paragraph it stood in.
    /// </summary>
    internal static string Pictures(string markdown, UnhwpDocument document, string workDirectory, Func<string, string?> link)
    {
        if (!AssetPicture.IsMatch(markdown))
            return markdown;
        var ids = document.GetResourceIds().ToHashSet(StringComparer.Ordinal);
        var folder = EbookFiles.NewFolder(workDirectory, "unhwp-pictures");
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var result = AssetPicture.Replace(markdown, match =>
        {
            var id = match.Groups[2].Value;
            if (!files.TryGetValue(id, out var target))
            {
                target = null;
                if (ids.Contains(id) && document.GetResourceData(id) is { Length: > 0 } data)
                {
                    var file = Path.Combine(folder, $"{files.Count + 1}-{Path.GetFileName(id)}");
                    File.WriteAllBytes(file, data);
                    target = link(file);
                }
                files[id] = target;
            }
            return target is null ? "" : $"![{match.Groups[1].Value}](<{target}>)";
        });
        // Paragraphs that held only a picture left behind: at most one empty line between blocks.
        return Regex.Replace(result, @"\n{3,}", "\n\n").Trim() + "\n";
    }

    private static string? DataUri(string file) =>
        EbookFiles.CommonImage(file, Path.GetDirectoryName(file)!, gifAndSvg: true) is ({ } common, { } mediaType)
            ? $"data:{mediaType};base64,{Convert.ToBase64String(File.ReadAllBytes(common))}"
            : null;

    private static string ToHtml(string markdown, string title) =>
        MarkdownConverter.HtmlPage(title, Markdown.ToHtml(markdown, Pipeline));
}
