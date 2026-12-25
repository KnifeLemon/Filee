// XPS and OpenXPS documents (Windows' print-to-file formats, #613) → PDF with the built-in XpsRenderer. Pictures of the
// pages come from the PDF through the PDF engine. A DWFx (#999) is an XPS package too: its 2D sheets are XPS pages.

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Engines.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.Engines.Xps;

/// <summary>XPS / OXPS / DWFx → PDF.</summary>
public sealed class XpsConverter(ILogger? logger = null) : IConverter
{
    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    public string Id => "xps";
    public string DisplayName => "XPS (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        new("xps", "pdf"),
        new("oxps", "pdf"),
        new("dwfx", "pdf"),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available(version: EngineVersions.BuiltIn);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            using var renderer = new XpsRenderer(step.InputPath);
            _logger.LogInformation("{File}: {Count} XPS page(s)", step.InputPath, renderer.Pages.Count);
            if (step.Output.Allocate("pdf") is not { } output)
                return [];
            using (var stream = File.Create(output))
                renderer.WritePdf(stream, FormatRegistry.NameWithoutExtension(step.InputPath), step.Preset.Document.PdfA, progress, cancellationToken);
            if (renderer.LeftOut.Count > 0)
            {
                _logger.LogWarning("{File}: drawn as outlines or left out: {What}", step.InputPath, string.Join(", ", renderer.LeftOut));
                step.Notice?.Invoke("notice.xps_left_out");
            }
            return [output];
        }, cancellationToken);
}
