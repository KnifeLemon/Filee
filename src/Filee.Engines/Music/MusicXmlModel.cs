// Data model shared by the MusicXML parser and the MIDI score builder.

using System.Numerics;

namespace Filee.Engines.Music;

/// <summary>Exact rational quarter-note position or duration.</summary>
internal readonly record struct Fraction
{
    public static readonly Fraction Zero = new(BigInteger.Zero, BigInteger.One);

    public BigInteger Numerator { get; }
    public BigInteger Denominator { get; }

    public Fraction(BigInteger numerator, BigInteger denominator)
    {
        if (denominator.Sign == 0)
            throw new DivideByZeroException();
        if (denominator.Sign < 0)
        {
            numerator = -numerator;
            denominator = -denominator;
        }
        var gcd = BigInteger.GreatestCommonDivisor(BigInteger.Abs(numerator), denominator);
        Numerator = numerator / gcd;
        Denominator = denominator / gcd;
    }

    public static Fraction operator +(Fraction left, Fraction right) =>
        new(left.Numerator * right.Denominator + right.Numerator * left.Denominator, left.Denominator * right.Denominator);

    public static Fraction operator -(Fraction left, Fraction right) =>
        new(left.Numerator * right.Denominator - right.Numerator * left.Denominator, left.Denominator * right.Denominator);

    public static bool operator <(Fraction left, Fraction right) => left.Numerator * right.Denominator < right.Numerator * left.Denominator;
    public static bool operator >(Fraction left, Fraction right) => left.Numerator * right.Denominator > right.Numerator * left.Denominator;

    public bool IsZero => Numerator.IsZero;

    public int CompareTo(Fraction other) => (Numerator * other.Denominator).CompareTo(other.Numerator * Denominator);

    public bool SameAs(Fraction other) => CompareTo(other) == 0;
}

/// <summary>MIDI program and percussion mapping of one MusicXML <c>midi-instrument</c> element.</summary>
internal sealed record MidiInstrumentInfo(int? Program, int? UnpitchedPitch, bool HasBank);

/// <summary>One <c>score-part</c> definition from the part list, with its instruments.</summary>
internal sealed class PartDefinition(string id, string name)
{
    public string Id { get; } = id;
    public string Name { get; set; } = name;
    public Dictionary<string, MidiInstrumentInfo> Instruments { get; } = new(StringComparer.Ordinal);
    public string? DefaultInstrumentId { get; set; }
    public MidiInstrumentInfo? DefaultInstrument =>
        DefaultInstrumentId is not null && Instruments.TryGetValue(DefaultInstrumentId, out var info) ? info : null;
}

internal sealed class PartState(string id, string name, PartDefinition? definition)
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public PartDefinition? Definition { get; } = definition;
    public List<MeasureData> Measures { get; } = [];
    public BigInteger? Divisions { get; set; }
    public int TransposeSemitones { get; set; }
    public MusicXmlTimeSignature? CurrentTime { get; set; }

    public MidiInstrumentInfo? InstrumentOf(string? id)
    {
        if (Definition is not { } definition)
            return null;
        if (!string.IsNullOrEmpty(id) && definition.Instruments.TryGetValue(id, out var info))
            return info;
        return definition.DefaultInstrument;
    }
}

internal readonly record struct MusicXmlTimeSignature(long Beats, long BeatType);

internal sealed class MeasureData
{
    public string Number { get; init; } = "";
    public int Index { get; set; }
    public Fraction Start { get; set; }
    public Fraction Length { get; set; }
    public bool RepeatForward { get; set; }
    public bool RepeatBackward { get; set; }
    public int RepeatTimes { get; set; } = 2;
    public List<int> EndingStart { get; } = [];
    public List<int> EndingNumbers { get; set; } = [];
    public bool EndingStop { get; set; }
    public List<RawNote> Notes { get; } = [];
}

internal sealed class RawNote
{
    public Fraction StartOffset { get; init; }
    public Fraction EndOffset { get; init; }
    public string Voice { get; init; } = "";
    public int Pitch { get; init; }
    public bool Drum { get; init; }
    public int? Program { get; init; }
    public bool TieStart { get; init; }
    public bool TieStop { get; init; }
    public int Order { get; init; }
}

internal enum MetaKind { Tempo, TimeSignature, KeySignature }

internal sealed record RawMeta(MetaKind Kind, MeasureData Measure, Fraction Offset, int Value, int Extra, int Order);

internal sealed class MeasureState
{
    public Fraction Cursor { get; set; } = Fraction.Zero;
    public Fraction Length { get; set; } = Fraction.Zero;
    public ChordBase? Chord { get; set; }
}

internal readonly record struct ChordBase(Fraction Start, Fraction End, string Voice, string? InstrumentId);

internal sealed class MergedNote
{
    public int Part { get; init; }
    public string Voice { get; init; } = "";
    public int Pitch { get; init; }
    public bool Drum { get; init; }
    public int? Program { get; init; }
    public Fraction Start { get; init; }
    public Fraction End { get; set; }
    public int Order { get; init; }
    public bool TieStart { get; init; }
    public bool TieStop { get; init; }
}
