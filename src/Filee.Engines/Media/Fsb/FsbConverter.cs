// Built-in FMOD sound bank (.fsb) → WAV converter (#2706).
//
// Each subsound becomes its own WAV (one file for the source's name when a bank holds one sound, otherwise the source's
// name with the subsound's name appended). FFmpeg then turns each WAV into MP3 and the other audio targets.

using System.Globalization;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Media.Fsb;

/// <summary>Reads FSB1 to FSB5 banks with Filee's own parser and decoders, one WAV per subsound.</summary>
public sealed class FsbConverter : IConverter
{
    public string Id => "fsb";
    public string DisplayName => "FMOD sound banks (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } = [new("fsb", "wav")];

    public EngineStatus GetStatus() => EngineStatus.Available(version: EngineVersions.BuiltIn);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            using var bank = FsbFile.Open(step.InputPath);
            foreach (var sample in bank.Samples)
            {
                if (!FsbDecoder.Supports(sample.Codec))
                    throw FsbErrors.Unsupported(sample.Codec);
            }
            if (bank.Samples.Any(sample => sample.Codec == FsbCodec.Mpeg) && FfmpegConverter.Locate() is null)
                throw FsbErrors.NeedsFfmpeg();

            var suffixes = Suffixes(bank.Samples);
            var outputs = new List<string>(bank.Samples.Count);
            for (var i = 0; i < bank.Samples.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sample = bank.Samples[i];
                var output = step.Output.Allocate("wav", suffixes[i]);
                if (output is not null)
                {
                    var temp = Path.Combine(step.WorkDirectory, $"fsb-{Guid.NewGuid():N}.wav");
                    using (var writer = new FsbWavWriter(temp, sample.Channels, sample.Rate, sample.SampleCount,
                               sample.LoopStart, sample.LoopEnd, sample.LoopType))
                    {
                        if (sample.Codec == FsbCodec.Mpeg)
                            await FsbMpeg.DecodeAsync(bank, sample, writer, step.WorkDirectory, cancellationToken).ConfigureAwait(false);
                        else
                            FsbDecoder.Decode(bank, sample, writer, cancellationToken);
                        writer.Complete();
                    }
                    File.Move(temp, output, overwrite: true);
                    outputs.Add(output);
                }
                progress?.Report((i + 1) / (double)bank.Samples.Count);
            }
            return (IReadOnlyList<string>)outputs;
        }, cancellationToken);

    private static string?[] Suffixes(IReadOnlyList<FsbSample> samples)
    {
        var suffixes = new string?[samples.Count];
        if (samples.Count == 1)
            return suffixes;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < samples.Count; i++)
        {
            var baseSuffix = "_" + TrackLabel(samples[i], i);
            var suffix = baseSuffix;
            for (var n = 2; !used.Add(suffix); n++)
                suffix = $"{baseSuffix}_{n}";
            suffixes[i] = suffix;
        }
        return suffixes;
    }

    private static string TrackLabel(FsbSample sample, int index)
    {
        var name = sample.Name.Trim().Replace('\\', '_').Replace('/', '_');
        var trimmed = Path.GetFileNameWithoutExtension(name);
        if (string.IsNullOrWhiteSpace(trimmed))
            trimmed = (index + 1).ToString("0000", CultureInfo.InvariantCulture);
        var safe = OutputPathResolver.Sanitize(trimmed, "sound");
        if (safe.Length > 48)
            safe = safe[..48].TrimEnd(' ', '.', '_');
        return safe.Length == 0 ? "sound" : safe;
    }
}
