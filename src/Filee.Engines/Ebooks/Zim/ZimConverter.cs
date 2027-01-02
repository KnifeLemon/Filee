// Kiwix ZIM archives (.zim, #1902) → self-contained HTML. From there Filee's routes give PDF, TXT, Markdown, DOCX,
// EPUB, HWPX and pictures with the same options and engines as any other web page.

using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Ebooks.Zim;

/// <summary>Reads OpenZIM archives into one HTML document with its articles, metadata, links and assets.</summary>
public sealed class ZimConverter : IConverter
{
    public string Id => "zim";
    public string DisplayName => "Kiwix ZIM (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } = [new("zim", "html")];

    public EngineStatus GetStatus() => EngineStatus.Available("ZIM → HTML (→ PDF, TXT, Markdown, EPUB, …)", EngineVersions.BuiltIn);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            progress?.Report(0.02);
            using var archive = ZimArchive.Open(step.InputPath, cancellationToken);
            var result = new ZimHtmlBuilder(archive).Render(step.InputPath, progress, cancellationToken, step.Notice);
            var output = step.Output.Allocate("html");
            if (output is null)
                return [];
            File.WriteAllText(output, result.Html, new UTF8Encoding(false));
            progress?.Report(1);
            return [output];
        }, cancellationToken);
}
