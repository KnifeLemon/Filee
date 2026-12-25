// Built-in Audacity project (.aup4, .aup3) → WAV converter (#1767).
//
// The clips are placed and the tracks mixed down at the project's rate; FFmpeg takes the WAV on to the other audio
// formats. Realtime effects aren't applied. The old .aup (XML beside a _data folder) isn't read.

using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Media.Audacity;

/// <summary>Mixes an Audacity project down to a 32-bit float WAV without external tools.</summary>
public sealed class AudacityConverter : IConverter
{
    public string Id => "audacity";
    public string DisplayName => "Audacity projects (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } = [new("aup4", "wav")];

    public EngineStatus GetStatus() => EngineStatus.Available(version: EngineVersions.BuiltIn);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            using var file = AudacityFile.Open(step.InputPath, cancellationToken);
            var project = file.Project;
            if (project.Voices.Count == 0)
                throw new ConversionRefusedException(project.Stretched > 0 ? "error.audacity_only_stretched" : "error.audacity_no_audio");

            var mixed = Path.Combine(step.WorkDirectory, $"audacity-{Guid.NewGuid():N}.wav");
            AudacityMixer.Write(file, mixed, progress, cancellationToken);
            var output = step.Output.Allocate("wav");
            if (output is null)
                return [];
            File.Move(mixed, output, overwrite: true);

            var left = new List<NoticeCount>();
            void Count(string key, int count)
            {
                if (count > 0)
                    left.Add(new NoticeCount(key, count));
            }
            Count("notice.audacity_count.stretched", project.Stretched);
            Count("notice.audacity_count.effects", project.Effects);
            Count("notice.audacity_count.time_track", project.Warped ? 1 : 0);
            Count("notice.audacity_count.autosave", file.AutosaveLost ? 1 : 0);
            if (left.Count > 0)
                step.CountedNotice?.Invoke("notice.audacity_left_out", left);
            return [output];
        }, cancellationToken);
}
