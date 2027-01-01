// Built-in SILK v3 voice converter: reads WeChat / QQ .silk files and decodes them to 24 kHz mono 16-bit WAV, which
// the FFmpeg engine turns into MP3, FLAC, OGG and the other audio targets. The decoder itself is original C#.

using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Media.Silk;

/// <summary>Decodes SILK v3 speech streams to a 24 kHz mono 16-bit PCM WAV without external tools.</summary>
public sealed class SilkConverter : IConverter
{
    public string Id => "silk";
    public string DisplayName => "SILK voice (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } = [new("silk", "wav")];

    public EngineStatus GetStatus() => EngineStatus.Available(version: EngineVersions.BuiltIn);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            var temporary = Path.Combine(step.WorkDirectory, $"silk-{Guid.NewGuid():N}.wav");
            try
            {
                Convert(step, temporary, progress, cancellationToken);
                var output = step.Output.Allocate("wav");
                if (output is null)
                    return [];
                File.Move(temporary, output, overwrite: true);
                progress?.Report(1);
                return [output];
            }
            finally
            {
                try
                {
                    if (File.Exists(temporary))
                        File.Delete(temporary);
                }
                catch (IOException) { }
            }
        }, cancellationToken);

    private static void Convert(ConversionStep step, string temporary, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        using var reader = new SilkReader(step.InputPath);
        var decoder = new SilkDecoder();
        var resampler = new SilkTo24kResampler();
        var frames = 0;
        using (var wav = new SilkWavWriter(temporary))
        {
            while (reader.Next() is { } payload)
            {
                cancellationToken.ThrowIfCancellationRequested();
                decoder.DecodePacket(payload, frame =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    frames++;
                    if (decoder.SampleRateHz == 24000)
                    {
                        var tail = resampler.Finish();
                        if (tail is not null)
                            wav.Write(tail);
                        wav.Write(frame);
                    }
                    else
                    {
                        var output = resampler.Add(frame, decoder.SampleRateHz);
                        if (output is not null)
                            wav.Write(output);
                    }
                });
                progress?.Report(reader.Progress * 0.98);
            }

            var last = resampler.Finish();
            if (last is not null)
                wav.Write(last);
            if (frames == 0)
                throw new ConversionRefusedException(reader.Truncated ? "error.silk_damaged" : "error.no_audio");
            if (reader.Truncated)
                step.Notice?.Invoke("notice.silk_truncated");
            wav.Finish();
        }
    }
}
