// Converts between the embroidery formats Filee reads and writes: DST, JEF and PES.

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Vector;

/// <summary>Reads one embroidery format and writes another, keeping the stitches and thread colours.</summary>
public sealed class EmbroideryConverter : IConverter
{
    private static readonly string[] Formats = ["dst", "jef", "pes"];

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
            var (source, hasSequins) = Read(step.From, File.ReadAllBytes(step.InputPath));
            // A machine file without a stitch helps nobody (a DST may hold nothing but sequins, which JEF and PES don't have).
            if (!source.Threads.Any(t => t.Any(run => run.Count > 1)))
                throw new InvalidDataException($"The {step.From.ToUpperInvariant()} file has no stitches.");
            source = source with { Name = FormatRegistry.NameWithoutExtension(step.InputPath) };
            var bytes = Write(step.To, source);
            var output = step.Output.Allocate(step.To);
            if (output is null)
                return [];
            File.WriteAllBytes(output, bytes);
            if (step.From == "dst" && step.To is "jef" or "pes")
                step.Notice?.Invoke(hasSequins ? "notice.dst_no_colors_or_sequins" : "notice.dst_no_colors");
            else if (step.To == "dst" && step.From is "jef" or "pes")
                step.Notice?.Invoke("notice.dst_drops_colors");
            progress?.Report(1);
            return [output];
        }, cancellationToken);

    private static (EmbroiderySource Source, bool HasSequins) Read(string format, byte[] data)
    {
        switch (format)
        {
            case "dst":
                {
                    var (threads, sequins) = DstEmbroidery.ReadDesign(data);
                    return (new(threads, [.. threads.Select((_, t) => EmbroiderySvg.Fallback(t))], ""), sequins.Count > 0);
                }
            case "jef":
                {
                    var (threads, numbers) = JefEmbroidery.Read(data);
                    return (new(threads, [.. threads.Select((_, t) => JefEmbroidery.ColorOf(t < numbers.Count ? numbers[t] : 0, t))], ""), false);
                }
            case "pes":
                {
                    var (threads, numbers) = PesEmbroidery.Read(data);
                    return (new(threads, [.. threads.Select((_, t) => PesEmbroidery.ColorOf(t < numbers.Count ? numbers[t] : 0, t))], ""), false);
                }
            default:
                throw new InvalidDataException($"Can't read {format} as an embroidery design.");
        }
    }

    private static byte[] Write(string format, EmbroiderySource source) => format switch
    {
        "dst" => DstWriter.Write(source),
        "jef" => JefWriter.Write(source),
        "pes" => PesWriter.Write(source),
        _ => throw new InvalidDataException($"Can't write {format} as an embroidery design."),
    };
}
