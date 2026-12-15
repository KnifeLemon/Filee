// Converts Final Cut Pro X XML (.fcpxml) timelines into Final Cut Pro 7 XML (.xml) for Premiere Pro and DaVinci Resolve (#588).

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Media;

/// <summary>Converts Final Cut Pro X XML (.fcpxml) to Final Cut Pro 7 XML (.xml) in-process.</summary>
public sealed class FcpXmlConverter : IConverter
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public string Id => "fcpxml";
    public string DisplayName => "Final Cut Pro XML (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        new("fcpxml", "fcp7xml"),
    ];

    public EngineStatus GetStatus() =>
        EngineStatus.Available("Final Cut Pro XML (.fcpxml) → Final Cut Pro 7 XML (.xml) for Premiere Pro and DaVinci Resolve",
            EngineVersions.BuiltIn);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            progress?.Report(0.1);
            var xml = FcpXml.ConvertFile(step.InputPath, cancellationToken, step.Notice);
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(0.8);

            if (step.Output.Allocate(FormatRegistry.Get(step.To).PrimaryExtension) is not { } output)
                return [];

            WriteAtomically(output, xml, cancellationToken);
            progress?.Report(1);
            return [output];
        }, cancellationToken);

    private static void WriteAtomically(string outputPath, string text, CancellationToken cancellationToken)
    {
        var temp = outputPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllText(temp, text, Utf8);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, outputPath, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { }
            throw;
        }
    }
}
