// Converts between the embroidery formats Filee reads and writes: DST, JEF and PES.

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
            var (source, hasSequins) = Read(step.From, File.ReadAllBytes(step.InputPath));
            source.Name = Path.GetFileName(step.InputPath);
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

    private static (EmbroideryPattern Pattern, bool HasSequins) Read(string format, byte[] data)
    {
        switch (format)
        {
            case "dst":
                {
                    var (threads, sequins) = DstEmbroidery.ReadDesign(data);
                    var colors = threads.Select((_, t) => EmbroiderySvg.Fallback(t)).ToList();
                    return (EmbroideryBridge.FromSource(new EmbroiderySource(threads, colors, "")), sequins.Count > 0);
                }
            case "jef":
                {
                    var (threads, numbers) = JefEmbroidery.Read(data);
                    var colors = Enumerable.Range(0, threads.Count)
                        .Select(t => JefEmbroidery.ColorOf(t < numbers.Count ? numbers[t] : 0, t)).ToList();
                    return (EmbroideryBridge.FromSource(new EmbroiderySource(threads, colors, "")), false);
                }
            case "pes":
                {
                    var (threads, numbers) = PesEmbroidery.Read(data);
                    var colors = Enumerable.Range(0, threads.Count)
                        .Select(t => PesEmbroidery.ColorOf(t < numbers.Count ? numbers[t] : 0, t)).ToList();
                    return (EmbroideryBridge.FromSource(new EmbroiderySource(threads, colors, "")), false);
                }
            default:
                if (EmbroideryCatalog.TryGet(format, out var codec))
                    return (codec.Read(data), false);
                throw new InvalidDataException($"Can't read {format} as an embroidery design.");
        }
    }

    private static byte[] Write(string format, EmbroideryPattern pattern) => format switch
    {
        "dst" => DstWriter.Write(EmbroideryBridge.ToSource(pattern)),
        "jef" => JefWriter.Write(EmbroideryBridge.ToSource(pattern)),
        "pes" => PesWriter.Write(EmbroideryBridge.ToSource(pattern)),
        _ => EmbroideryCatalog.TryGet(format, out var codec)
            ? codec.Write(pattern, format)
            : throw new InvalidDataException($"Can't write {format} as an embroidery design."),
    };
}
