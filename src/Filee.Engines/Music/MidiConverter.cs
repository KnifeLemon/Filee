// Built-in music engine: MIDI (.mid, .midi) → WAV (built-in synthesizer) or MusicXML (.musicxml), and
// MusicXML (.musicxml) or compressed MusicXML (.mxl) → MIDI (.mid).
//
// Reads Standard MIDI Files (format 0 and 1, or RIFF RMID) directly in-process, quantizes note timings and guesses
// notation (time signature, key signature, staves, chords, voices, rests and barline ties), and writes uncompressed
// MusicXML 4.0 partwise. The reverse direction reads partwise MusicXML or MXL directly, keeps chords, backup/forward,
// voices, parts, divisions changes and ties, and writes a format 1 Standard MIDI File. Audio playback renders the
// full MIDI event stream through the built-in General MIDI style synthesizer to stereo PCM WAV; FFmpeg takes that WAV
// on to MP3, M4A, FLAC, OGG, OPUS and the other audio targets. DirectOnly on the notation edges keeps the planner
// from chaining those conversions into unrelated routes.

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Music;

/// <summary>Converts between Standard MIDI Files, MusicXML 4.0 partwise / compressed MusicXML, and synthesized WAV.</summary>
public sealed class MidiConverter : IConverter
{
    public string Id => "midi";
    public string DisplayName => "MIDI (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        new("mid", "wav"),
        new("mid", "musicxml", DirectOnly: true),
        new("musicxml", "mid", DirectOnly: true),
        new("mxl", "mid", DirectOnly: true),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available(version: EngineVersions.BuiltIn);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            if (step.From == "mid" && step.To == "wav")
                return MidiToWav(step, progress, cancellationToken);
            if (step.From == "mid" && step.To == "musicxml")
                return MidiToMusicXml(step, progress, cancellationToken);
            if (step.To == "mid" && step.From is "musicxml" or "mxl")
                return MusicXmlToMidiFile(step, progress, cancellationToken);
            throw new NotSupportedException($"MIDI engine can't convert '{step.From}' to '{step.To}'.");
        }, cancellationToken);

    private static IReadOnlyList<string> MidiToWav(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(0.05);
        var sequence = MidiSequence.Read(step.InputPath, cancellationToken);
        progress?.Report(0.2);

        var output = step.Output.Allocate("wav");
        if (output is null)
            return [];

        var directory = Path.GetDirectoryName(output);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var temp = Path.Combine(string.IsNullOrEmpty(directory) ? "." : directory,
            $".{Path.GetFileName(output)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                MidiSynth.Render(sequence, stream, progress, cancellationToken);
                stream.Flush();
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, output, overwrite: true);
            progress?.Report(1);
            return [output];
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { }
            throw;
        }
    }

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
