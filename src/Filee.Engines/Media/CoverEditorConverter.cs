// The Cover art tool's same-format conversion, kept separate from FFmpeg so only CoverEditor writes the audio tags.

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Media;

/// <summary>Writes audio cover changes using <see cref="CoverEditor"/>.</summary>
public sealed class CoverEditorConverter : IConverter
{
    private static readonly string[] Formats = ["mp3", "m4a", "flac"];

    /// <inheritdoc />
    public string Id => "cover-editor";

    /// <inheritdoc />
    public string DisplayName => "Cover editor";

    /// <inheritdoc />
    public int MaxParallelism => 2;

    /// <inheritdoc />
    public IReadOnlyList<ConversionEdge> Edges { get; } = [.. Formats.Select(format => new ConversionEdge(format, format, Cover: true))];

    /// <inheritdoc />
    public EngineStatus GetStatus() => EngineStatus.Available(version: EngineVersions.BuiltIn);

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var edit = step.Preset.CoverEdit ?? throw new InvalidOperationException("No cover change was provided.");
        var extension = Path.GetExtension(step.InputPath).TrimStart('.');
        if (step.Output.Allocate(extension.Length == 0 ? step.To : extension) is not { } output)
            return [];
        try
        {
            if (edit.Bytes is null)
                await CoverEditor.RemoveAsync(step.InputPath, output, cancellationToken);
            else
                await CoverEditor.SetAsync(step.InputPath, output, new PreparedCover(edit.Bytes, edit.MimeType, edit.Width, edit.Height), cancellationToken);
            progress?.Report(1);
            return [output];
        }
        catch (InvalidDataException ex)
        {
            throw new ConversionRefusedException("error.cover_audio_unreadable", ex.Message);
        }
    }
}
