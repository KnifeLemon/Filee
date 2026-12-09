// Built-in MIDI (.mid, .midi) → MusicXML (.musicxml) converter (#382).
//
// Reads Standard MIDI Files (format 0 and 1, or RIFF RMID) directly in-process, quantizes note timings and guesses
// notation (time signature, key signature, staves, chords, voices, rests and barline ties), and writes uncompressed
// MusicXML 4.0 partwise. DirectOnly keeps the planner from chaining MusicXML into unrelated routes.

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Music;

/// <summary>Converts Standard MIDI Files to MusicXML 4.0 partwise notation without external tools.</summary>
public sealed class MidiConverter : IConverter
{
    public string Id => "midi";
    public string DisplayName => "MIDI (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        new("mid", "musicxml", DirectOnly: true),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available(version: EngineVersions.BuiltIn);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            progress?.Report(0.1);
            var midi = MidiFile.Read(step.InputPath, cancellationToken);
            progress?.Report(0.4);
            var title = FormatRegistry.NameWithoutExtension(step.InputPath);
            var score = Notation.FromMidi(midi, title, cancellationToken);
            progress?.Report(0.8);

            var output = step.Output.Allocate("musicxml");
            if (output is null)
                return [];

            MusicXmlWriter.WriteAtomically(score, output, cancellationToken);
            progress?.Report(1);
            return [output];
        }, cancellationToken);
}
