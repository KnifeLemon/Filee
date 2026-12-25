// Font conversion between TTF, OTF, WOFF, WOFF2 and EOT, entirely in managed code (zlib and Brotli come with .NET).
// CFF (PostScript) outlines are converted to TrueType when the target needs them (TTF, EOT). See docs/ENGINES.md.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Fonts;

/// <summary>Converts web and desktop font formats into each other.</summary>
public sealed class FontConverter : IConverter
{
    public string Id => "font";
    public string DisplayName => "Fonts (built-in)";
    public int MaxParallelism => 0;

    /// <summary>Every format to every other one, directly, plus read-only Windows bitmap FON and TTC collections to each of them.</summary>
    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        .. from source in FontFile.Formats from target in FontFile.Formats where source != target select new ConversionEdge(source, target),
        .. FontFile.Formats.Select(target => new ConversionEdge("fon", target)),
        .. FontFile.Formats.Select(target => new ConversionEdge("ttc", target)),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available(
        "TTF, OTF, WOFF, WOFF2, EOT; TTC, FON (Windows bitmap fonts) read",
        EngineVersions.BuiltIn);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            if (step.From == "fon")
                return ConvertFon(step, progress, cancellationToken);
            var bytes = File.ReadAllBytes(step.InputPath);
            // By content too: a collection named .ttf would otherwise lose all fonts but the first without a word.
            if (SfntFont.IsCollection(bytes))
                return ConvertCollection(step, bytes, progress, cancellationToken);
            var font = FontFile.Load(bytes, cancellationToken);
            progress?.Report(0.2);
            var outlines = progress is null ? null : new SubProgress(progress, 0.2, 0.6);
            var data = FontFile.Save(font, step.To, cancellationToken, outlines);
            progress?.Report(0.9);

            var output = step.Output.Allocate(step.To);
            if (output is null)
                return [];
            File.WriteAllBytes(output, data);
            progress?.Report(1);
            return [output];
        }, cancellationToken);

    /// <summary>
    /// One output per RT_FONT resource. Every resource is parsed and every output is built in memory before the first
    /// path is allocated, so a failure or cancellation before writing leaves no new file and no existing file changed.
    /// </summary>
    private static IReadOnlyList<string> ConvertFon(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var strikes = FonReader.Read(File.ReadAllBytes(step.InputPath), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(0.1);

        // Same-height, same-style ordinals and the resource count are fixed now, so skipped outputs never rename the others.
        var ordinals = new int[strikes.Count];
        var counts = new Dictionary<(int Height, int Weight, bool Italic), int>();
        for (var i = 0; i < strikes.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var strike = strikes[i];
            var key = (strike.PixelHeight, strike.Weight, strike.Italic);
            ordinals[i] = counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        var results = new byte[strikes.Count][];
        for (var i = 0; i < strikes.Count; i++)
        {
            var font = FonOutlineBuilder.Build(strikes[i], cancellationToken, strikes.Count, ordinals[i]);
            results[i] = FontFile.Save(font, step.To, cancellationToken);
            progress?.Report(i == 0 ? 0.85 : 0.85 + 0.05 * i / strikes.Count);
            cancellationToken.ThrowIfCancellationRequested();
        }
        cancellationToken.ThrowIfCancellationRequested();

        var outputs = new List<string>();
        for (var i = 0; i < strikes.Count; i++)
        {
            var strike = strikes[i];
            var style = (strike.Weight, strike.Italic) switch
            {
                (400, false) => "",
                (700, false) => "-Bold",
                (400, true) => "-Italic",
                (700, true) => "-BoldItalic",
                (_, false) => $"-Weight{strike.Weight}",
                (_, true) => $"-Weight{strike.Weight}Italic",
            };
            var suffix = strikes.Count == 1 ? null
                : $"-{strike.PixelHeight}px{style}{(ordinals[i] > 1 ? $"-{ordinals[i]}" : "")}";
            if (step.Output.Allocate(step.To, suffix) is not { } output)
                continue;
            File.WriteAllBytes(output, results[i]);
            outputs.Add(output);
        }
        progress?.Report(1);
        return outputs;
    }

    /// <summary>All fonts of a collection together. The largest in use, CJK families in every weight, need about 1 GB.</summary>
    private const long MaxCollectionBytes = 4L << 30;

    /// <summary>
    /// One output per font of a TTC / OTC collection, named after the font ("msyh-Microsoft YaHei UI.ttf"). They are
    /// converted and written one at a time: the fonts of a CJK collection take tens of megabytes each.
    /// </summary>
    private static IReadOnlyList<string> ConvertCollection(ConversionStep step, byte[] data, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var offsets = SfntFont.CollectionOffsets(data);
        // Read all of them once before the first file is written, so a damaged collection leaves nothing behind.
        var total = 0L;
        var suffixes = CollectionSuffixes(offsets.Select(offset =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var font = SfntFont.Read(data, offset);
            // The fonts share tables, so a small file can claim to unpack to any size.
            if ((total += font.Tables.Values.Sum(t => (long)t.Length)) > MaxCollectionBytes)
                throw new InvalidDataException("The fonts of this collection are too large to take apart.");
            return FaceName(NameTable.Read(font["name"]));
        }));

        var outputs = new List<string>();
        for (var i = 0; i < offsets.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var outlines = progress is null ? null : new SubProgress(progress, (double)i / offsets.Count, 0.9 / offsets.Count);
            var converted = FontFile.Save(SfntFont.Read(data, offsets[i]), step.To, cancellationToken, outlines);
            if (step.Output.Allocate(step.To, offsets.Count == 1 ? null : suffixes[i]) is { } output)
            {
                File.WriteAllBytes(output, converted);
                outputs.Add(output);
            }
            progress?.Report((i + 1.0) / offsets.Count);
        }
        return outputs;
    }

    /// <summary>The font's full name ("Microsoft YaHei UI Bold"), else its family and style, else empty.</summary>
    private static string FaceName(NameTable names) =>
        names.Get(4) is { Length: > 0 } full ? full : $"{names.Get(1)} {names.Get(2)}".Trim();

    /// <summary>File name endings that tell the fonts apart: their names where they differ, else their numbers.</summary>
    internal static IReadOnlyList<string> CollectionSuffixes(IEnumerable<string> names)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return [.. names.Select((name, i) =>
        {
            var safe = OutputPathResolver.Shortened(OutputPathResolver.Sanitize(name, ""), 80);
            return used.Add(safe) && safe.Length > 0 ? $"-{safe}" : $"-{(safe.Length > 0 ? safe + "-" : "")}{i + 1}";
        })];
    }

    /// <summary>Maps 0–1 progress of one phase onto a slice of the step's progress, synchronously.</summary>
    private sealed class SubProgress(IProgress<double> parent, double start, double length) : IProgress<double>
    {
        public void Report(double value) => parent.Report(start + length * value);
    }
}
