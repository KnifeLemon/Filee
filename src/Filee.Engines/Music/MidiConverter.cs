// Built-in music notation engine: MIDI (.mid, .midi) → MusicXML (.musicxml), and MusicXML (.musicxml) or
// compressed MusicXML (.mxl) → MIDI (.mid).
//
// Reads Standard MIDI Files (format 0 and 1, or RIFF RMID) directly in-process, quantizes note timings and guesses
// notation (time signature, key signature, staves, chords, voices, rests and barline ties), and writes uncompressed
// MusicXML 4.0 partwise. The reverse direction reads partwise MusicXML or MXL directly, keeps chords, backup/forward,
// voices, parts, divisions changes and ties, and writes a format 1 Standard MIDI File. DirectOnly keeps the planner
// from chaining these notation conversions into unrelated routes.

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Music;

/// <summary>Converts between Standard MIDI Files and MusicXML 4.0 partwise / compressed MusicXML without external tools.</summary>
public sealed class MidiConverter : IConverter
{
    public string Id => "midi";
    public string DisplayName => "MIDI (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        new("mid", "musicxml", DirectOnly: true),
        new("musicxml", "mid", DirectOnly: true),
        new("mxl", "mid", DirectOnly: true),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available(version: EngineVersions.BuiltIn);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            if (step.From == "mid" && step.To == "musicxml")
                return MidiToMusicXml(step, progress, cancellationToken);
            if (step.To == "mid" && step.From is "musicxml" or "mxl")
                return MusicXmlToMidiFile(step, progress, cancellationToken);
            throw new NotSupportedException($"MIDI engine can't convert '{step.From}' to '{step.To}'.");
        }, cancellationToken);

    private static IReadOnlyList<string> MidiToMusicXml(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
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
    }

    private static IReadOnlyList<string> MusicXmlToMidiFile(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(0.1);
        var output = step.Output.Allocate("mid");
        if (output is null)
            return [];

        var score = MusicXmlToMidi.Read(step.InputPath, step.From, MusicXmlLimits.Default, cancellationToken, out var simplified);
        progress?.Report(0.7);
        MidiWriter.WriteAtomically(score, output, cancellationToken);
        if (simplified)
            step.Notice?.Invoke("notice.musicxml_simplified");
        progress?.Report(1);
        return [output];
    }
}
