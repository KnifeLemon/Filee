// Converts between every embroidery format Filee reads and writes on one shared stitch pipeline.

using Filee.Core.Conversion;
using Filee.Engines.Embroidery;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Vector;

/// <summary>Reads one embroidery format and writes another, keeping the stitches and thread colours.</summary>
public sealed class EmbroideryConverter : IConverter
{
    private static readonly IReadOnlyList<string> Formats = EmbroideryCatalog.AllIds;

    public string Id => "embroidery";
    public string DisplayName => "Embroidery (built-in)";
    public int MaxParallelism => 0;

    /// <summary>Every embroidery format to every other one: read any, write any.</summary>
    public IReadOnlyList<ConversionEdge> Edges { get; } = Formats
        .SelectMany(from => Formats.Where(to => to != from).Select(to => new ConversionEdge(from, to)))
        .ToList();

    public EngineStatus GetStatus() => EngineStatus.Available(version: EngineVersions.BuiltIn);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pattern = Read(step.From, File.ReadAllBytes(step.InputPath));
            pattern.Name = Path.GetFileName(step.InputPath);
            var bytes = Write(step.To, pattern);
            var output = step.Output.Allocate(step.To);
            if (output is null)
                return [];
            File.WriteAllBytes(output, bytes);
            if (step.From == "dst" && step.To is "jef" or "pes")
                step.Notice?.Invoke(HasSequins(pattern) ? "notice.dst_no_colors_or_sequins" : "notice.dst_no_colors");
            else if (step.To == "dst" && step.From is "jef" or "pes")
                step.Notice?.Invoke("notice.dst_drops_colors");
            progress?.Report(1);
            return [output];
        }, cancellationToken);

    private static bool HasSequins(EmbroideryPattern pattern)
    {
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var command = (EmbroideryCommand)pattern.Stitches[i * 3 + 2];
            if (command is EmbroideryCommand.SequinEject or EmbroideryCommand.SequinMode)
                return true;
        }
        return false;
    }

    private static EmbroideryPattern Read(string format, byte[] data) => EmbroideryCatalog.Read(format, data);

    private static byte[] Write(string format, EmbroideryPattern pattern) => EmbroideryCatalog.Write(format, pattern);
}
