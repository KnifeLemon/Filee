// Entry point for Mermaid rendering: parses the source, lays out the diagram, and writes standalone SVG or PNG with
// SkiaSharp. No browser, script runtime or network access is used.

using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Vector;

namespace Filee.Engines.Vector.Mermaid;

/// <summary>Original C# Mermaid layout and rendering engine (#1309, #2206).</summary>
internal static class MermaidEngine
{
    /// <summary>Upper bound for a diagram's canvas in either direction (also guards against NaN / infinity).</summary>
    public const double MaxCanvasSide = 100_000;

    /// <summary>Renders Mermaid source to standalone SVG.</summary>
    public static string RenderSvg(string source, CancellationToken ct = default)
    {
        var parsed = MermaidParser.Parse(source, ct);
        MermaidCanvas canvas;
        switch (parsed.Kind)
        {
            case MermaidKind.Flowchart:
                {
                    var diagram = MermaidFlowchart.Build(parsed, ct);
                    canvas = Check(new MermaidCanvas(diagram.Width, diagram.Height, parsed.Title));
                    diagram.Draw(canvas);
                    break;
                }
            case MermaidKind.Sequence:
                {
                    var diagram = MermaidSequence.Build(parsed, ct);
                    canvas = Check(new MermaidCanvas(diagram.Width, diagram.Height, parsed.Title));
                    diagram.Draw(canvas);
                    break;
                }
            case MermaidKind.Class:
                {
                    var diagram = MermaidClass.Build(parsed, ct);
                    canvas = Check(new MermaidCanvas(diagram.Width, diagram.Height, parsed.Title));
                    diagram.Draw(canvas);
                    break;
                }
            case MermaidKind.State:
                {
                    var diagram = MermaidState.Build(parsed, ct);
                    canvas = Check(new MermaidCanvas(diagram.Width, diagram.Height, parsed.Title));
                    diagram.Draw(canvas);
                    break;
                }
            case MermaidKind.Er:
                {
                    var diagram = MermaidEr.Build(parsed, ct);
                    canvas = Check(new MermaidCanvas(diagram.Width, diagram.Height, parsed.Title));
                    diagram.Draw(canvas);
                    break;
                }
            case MermaidKind.Pie:
                {
                    var diagram = MermaidPie.Build(parsed, ct);
                    canvas = Check(new MermaidCanvas(diagram.Width, diagram.Height, parsed.Title));
                    diagram.Draw(canvas);
                    break;
                }
            case MermaidKind.Gantt:
                {
                    var diagram = MermaidGantt.Build(parsed, ct);
                    canvas = Check(new MermaidCanvas(diagram.Width, diagram.Height, parsed.Title));
                    diagram.Draw(canvas);
                    break;
                }
            default:
                throw new ConversionRefusedException("error.mermaid_unsupported", parsed.KindName);
        }
        ct.ThrowIfCancellationRequested();
        return canvas.Finish();
    }

    /// <summary>
    /// Renders Mermaid source to a PNG at <paramref name="scale"/> CSS pixels per SVG unit. The default is 220 dpi,
    /// the resolution document writers use for diagrams.
    /// </summary>
    public static void WritePng(string source, string outputPath, float scale = 220f / SvgRenderer.CssDpi,
        CancellationToken ct = default)
    {
        var svg = RenderSvg(source, ct);
        using var drawing = SvgRenderer.LoadBytes(new UTF8Encoding(false).GetBytes(svg), outputPath + ".svg");
        ct.ThrowIfCancellationRequested();
        using var image = SvgRenderer.Rasterize(drawing, scale);
        image.Write(outputPath);
    }

    private static MermaidCanvas Check(MermaidCanvas canvas)
    {
        if (!double.IsFinite(canvas.Width) || !double.IsFinite(canvas.Height)
            || canvas.Width > MaxCanvasSide || canvas.Height > MaxCanvasSide)
            throw new ConversionRefusedException("error.mermaid_too_large",
                Math.Max(canvas.Width, canvas.Height).ToString("0", CultureInfo.InvariantCulture));
        return canvas;
    }
}
