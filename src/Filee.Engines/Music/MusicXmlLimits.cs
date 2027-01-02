// Limits for one MusicXML / MXL conversion; tests use smaller instances.

using Filee.Engines.Infrastructure;

namespace Filee.Engines.Music;

/// <summary>Resource limits and caps for reading one MusicXML or compressed MXL score.</summary>
internal sealed record MusicXmlLimits
{
    public static readonly MusicXmlLimits Default = new();

    public long MaxXmlBytes { get; init; } = BoundedXml.MaxPartBytes;
    public int MaxParts { get; init; } = MidiFile.MaxTracks;
    public int MaxMeasuresPerPart { get; init; } = Notation.MaxMeasures;
    public int MaxPartMeasures { get; init; } = Notation.MaxPartMeasures;
    public int MaxNotes { get; init; } = MidiFile.MaxNotes;
    public int MaxElements { get; init; } = MidiFile.MaxEvents;
    public int MaxZipEntries { get; init; } = 100_000;
    public int MaxVoices { get; init; } = 64;
    public int MaxTimingBits { get; init; } = 256;
    public long MaxAmount { get; init; } = 1_000_000_000;
    public int MaxRepeatTimes { get; init; } = 32;
    public int MaxPlayedMeasures { get; init; } = 400_000;
}
