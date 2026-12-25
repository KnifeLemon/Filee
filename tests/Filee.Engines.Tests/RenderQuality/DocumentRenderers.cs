// The renderers the render quality harness measures. rhwp is the reference: an independent renderer of HWP and HWPX,
// fetched for the tests only (Rhwp). It is a yardstick, not a goal: where it is known to be wrong, the compare with it is
// reported and never fails (render-thresholds.json, "allow").
//
// Filee's own layout engine plugs in at one place, Candidate below: a renderer takes a document (HWPX or HWP, with
// its layout model read on demand) and returns a PDF. Each layout milestone registers what it can render there, and
// the differential compare and the read-back checks pick it up without other changes.

using Filee.Engines.Hwp.Binary;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Typesetting;

namespace Filee.Engines.Tests.RenderQuality;

/// <summary>A document to render: the file, its format and (read when first asked for) its layout model.</summary>
internal sealed class RenderInput(string path, string workDirectory)
{
    private HDocument? _document;

    public string Path { get; } = path;

    /// <summary>"hwpx" or "hwp".</summary>
    public string Format { get; } = System.IO.Path.GetExtension(path).TrimStart('.').ToLowerInvariant();

    /// <summary>A folder of this input's own for temporary files.</summary>
    public string WorkDirectory { get; } = workDirectory;

    /// <summary>The document read for layout, from an HWPX or a binary HWP.</summary>
    public HDocument Document => _document ??= Format switch
    {
        "hwpx" => HwpxReader.ReadForLayout(Path, System.IO.Path.Combine(WorkDirectory, "media")),
        "hwp" => HwpReader.ReadForLayout(Path, System.IO.Path.Combine(WorkDirectory, "media")),
        _ => throw new NotSupportedException($"{Format} documents aren't read for layout."),
    };
}

/// <summary>Renders a document to PDF bytes.</summary>
internal delegate Task<byte[]> RenderDocument(RenderInput input, CancellationToken cancellationToken);

/// <param name="Formats">Input formats the renderer takes ("hwpx", "hwp").</param>
internal sealed record DocumentRenderer(string Name, IReadOnlySet<string> Formats, RenderDocument Render);

internal static class DocumentRenderers
{
    /// <summary>
    /// Filee's layout engine, measured against <see cref="Reference"/>: the page composer and paragraph layout
    /// (Typesetting/FileeRenderer.cs, PageComposer.cs). Null would skip the compare.
    /// </summary>
    public static DocumentRenderer? Candidate =>
        new("filee", HwpxAndHwp, (input, ct) => Task.FromResult(FileeRenderer.ToPdf(input.Document, ct)));

    /// <summary>Why the differential compare doesn't run while <see cref="Candidate"/> is null.</summary>
    public const string NoCandidate =
        "Filee's layout engine has no renderer registered in DocumentRenderers.Candidate";

    public static readonly IReadOnlySet<string> HwpxAndHwp = new HashSet<string>(["hwpx", "hwp"]);

    /// <summary>rhwp, or null when it isn't there (<see cref="Rhwp.Missing"/>).</summary>
    public static DocumentRenderer? Reference => Rhwp.Executable is null ? null : new DocumentRenderer("rhwp", HwpxAndHwp, RhwpPdfAsync);

    private static async Task<byte[]> RhwpPdfAsync(RenderInput input, CancellationToken cancellationToken)
    {
        var pdf = Path.Combine(input.WorkDirectory, $"rhwp-{Guid.NewGuid():N}.pdf");
        await Rhwp.ToPdfAsync(input.Path, pdf, cancellationToken);
        return await File.ReadAllBytesAsync(pdf, cancellationToken);
    }

    /// <summary>A binary HWP made from <paramref name="hwpx"/> by rhwp (inputs for the HWP reader).</summary>
    public static async Task<string> ConvertToHwpAsync(string hwpx, CancellationToken cancellationToken)
    {
        var hwp = Path.ChangeExtension(hwpx, ".hwp");
        await Rhwp.ToHwpAsync(hwpx, hwp, cancellationToken);
        return hwp;
    }
}
