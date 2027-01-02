// Built-in music notation engine: MIDI (.mid, .midi) → MusicXML (.musicxml) or compressed MXL (.mxl), and
// MusicXML (.musicxml, .xml) or compressed MusicXML (.mxl) → MIDI (.mid), MusicXML or MXL packages.
//
// Reads Standard MIDI Files (format 0 and 1, or RIFF RMID) directly in-process, quantizes note timings and guesses
// notation (time signature, key signature, staves, chords, voices, rests and barline ties), and writes uncompressed
// MusicXML 4.0 partwise or an MXL package. The reverse direction reads partwise MusicXML or MXL directly, keeps
// chords, backup/forward, voices, parts, divisions changes, ties, instruments/programs and percussion, and writes a
// format 1 Standard MIDI File. MXL can also be unpacked to plain MusicXML or XML. DirectOnly keeps the planner from
// chaining these notation conversions into unrelated routes.

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Music;

/// <summary>Converts among Standard MIDI Files, MusicXML 4.0 partwise and compressed MusicXML without external tools.</summary>
public sealed class MidiConverter : IConverter
{
    public string Id => "midi";
    public string DisplayName => "MIDI (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        new("mid", "musicxml", DirectOnly: true),
        new("mid", "mxl", DirectOnly: true),
        new("musicxml", "mid", DirectOnly: true),
        new("musicxml", "mxl", DirectOnly: true),
        new("mxl", "mid", DirectOnly: true),
        new("mxl", "musicxml", DirectOnly: true),
        new("mxl", "xml", DirectOnly: true),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available(version: EngineVersions.BuiltIn);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            if (step.From == "mid" && step.To == "musicxml")
                return MidiToMusicXml(step, progress, cancellationToken);
            if (step.From == "mid" && step.To == "mxl")
                return MidiToMxl(step, progress, cancellationToken);
            if (step.To == "mid" && step.From is "musicxml" or "mxl")
                return MusicXmlToMidiFile(step, progress, cancellationToken);
            if (step.From == "mxl" && step.To is "musicxml" or "xml")
                return ExtractMxl(step, progress, cancellationToken);
            if (step.From == "musicxml" && step.To == "mxl")
                return MusicXmlToMxl(step, progress, cancellationToken);
            throw new NotSupportedException($"MIDI engine can't convert '{step.From}' to '{step.To}'.");
        }, cancellationToken);

    private static Score ReadMidiScore(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(0.1);
        var midi = MidiFile.Read(step.InputPath, cancellationToken);
        progress?.Report(0.4);
        var title = FormatRegistry.NameWithoutExtension(step.InputPath);
        var score = Notation.FromMidi(midi, title, cancellationToken);
        progress?.Report(0.8);
        return score;
    }

    private static IReadOnlyList<string> MidiToMusicXml(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var score = ReadMidiScore(step, progress, cancellationToken);
        var output = step.Output.Allocate("musicxml");
        if (output is null)
            return [];

        MusicXmlWriter.WriteAtomically(score, output, cancellationToken);
        progress?.Report(1);
        return [output];
    }

    private static IReadOnlyList<string> MidiToMxl(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var score = ReadMidiScore(step, progress, cancellationToken);
        var output = step.Output.Allocate("mxl");
        if (output is null)
            return [];

        MxlWriter.WriteAtomically(score, output, cancellationToken);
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

    private static IReadOnlyList<string> ExtractMxl(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(0.1);
        var output = step.Output.Allocate(step.To);
        if (output is null)
            return [];

        var bytes = MusicXmlPackage.ExtractMxlRootfile(step.InputPath, MusicXmlLimits.Default, cancellationToken);
        progress?.Report(0.7);
        MxlWriter.WriteBytesAtomically(bytes, output, cancellationToken);
        progress?.Report(1);
        return [output];
    }

    private static IReadOnlyList<string> MusicXmlToMxl(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(0.1);
        var output = step.Output.Allocate("mxl");
        if (output is null)
            return [];

        var bytes = MusicXmlPackage.ReadMusicXmlBytes(step.InputPath, MusicXmlLimits.Default, cancellationToken);
        progress?.Report(0.7);
        MxlWriter.WriteAtomically(bytes, output, cancellationToken);
        progress?.Report(1);
        return [output];
    }
}
