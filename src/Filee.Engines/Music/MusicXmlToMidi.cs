// MusicXML (.musicxml, .xml) and compressed MusicXML (.mxl) to Standard MIDI File conversion.
//
// Reads uncompressed or META-INF/container.xml-selected compressed partwise MusicXML with bounded XML
// parsing, converts exact rational quarter-note positions to 960-tick MIDI events (chords, backup,
// forward, voices, parts, divisions changes, ties, instruments/programs and unpitched percussion), and
// writes format 1 MIDI through MidiWriter. score-timewise scores, complex repeat/dacapo layouts and
// unrepresentable MIDI overlaps are refused or simplified with a user-visible notice.

using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Music;

internal static partial class MusicXmlToMidi
{
    internal const string InvalidKey = "error.musicxml_invalid";
    internal const string UnsupportedKey = "error.musicxml_unsupported";
    internal const string EmptyKey = "error.musicxml_empty";
    internal const string TooLargeKey = "error.musicxml_too_large";
    internal const int Velocity = 80;

    /// <summary>Reads a MusicXML file (or MXL package) and builds a MIDI score.</summary>
    public static MidiScore Read(string path, string from, MusicXmlLimits limits, CancellationToken ct, out bool simplified)
    {
        ct.ThrowIfCancellationRequested();
        var document = from == "mxl" ? MusicXmlPackage.LoadMxl(path, limits, ct) : MusicXmlPackage.LoadMusicXml(path, limits, ct);
        ct.ThrowIfCancellationRequested();
        var parser = new MusicXmlParser(limits, ct);
        parser.Parse(document);
        return MusicXmlScoreBuilder.Build(parser, limits, ct, out simplified);
    }

    internal static ConversionRefusedException Invalid(string detail) => new(InvalidKey, detail);

    internal static ConversionRefusedException Unsupported(string detail) => new(UnsupportedKey, detail);

    internal static ConversionRefusedException TooLarge(string detail) => new(TooLargeKey, detail);
}
