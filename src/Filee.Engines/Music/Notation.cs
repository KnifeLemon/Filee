// Deterministic MIDI-to-notation guessing (#382).
//
// Quantizes MIDI notes onto a 16th-note grid (divisions = 4 per quarter note), groups tracks/channels into parts,
// detects percussion (channel 10), chooses one or two staves and clefs, groups equal onset+duration notes into chords,
// assigns up to two voices per staff (truncating further overlaps), splits notes across barlines and non-standard
// durations with ties, fills gaps with rests, and spells pitches according to the active key signature.

using Filee.Core.Conversion;

namespace Filee.Engines.Music;

/// <summary>Clef sign rendered on a staff.</summary>
internal enum ClefKind
{
    Treble,
    Bass,
    Percussion,
}

/// <summary>Spelled musical pitch or unpitched percussion display position.</summary>
/// <param name="Step">Diatonic letter name ('A'..'G').</param>
/// <param name="Alter">Chromatic alteration (-1 flat, 0 natural, +1 sharp).</param>
/// <param name="Octave">Scientific pitch octave (middle C is C4).</param>
internal readonly record struct SpelledPitch(char Step, int Alter, int Octave);

/// <summary>One MusicXML note or rest element inside a measure voice.</summary>
/// <param name="IsRest">True for a rest; false for a pitched or unpitched note.</param>
/// <param name="IsWholeMeasureRest">True for a full-measure rest (<c>&lt;rest measure="yes"/&gt;</c>).</param>
/// <param name="IsChord">True for the 2nd and subsequent notes of a chord (<c>&lt;chord/&gt;</c>).</param>
/// <param name="IsPercussion">True for unpitched percussion (<c>&lt;unpitched&gt;</c>).</param>
/// <param name="Pitch">Spelled pitch (or percussion display position); default when <paramref name="IsRest"/> is true.</param>
/// <param name="Duration">Duration in score divisions (16th-note units).</param>
/// <param name="Type">MusicXML note type (<c>whole</c>, <c>half</c>, <c>quarter</c>, <c>eighth</c>, <c>16th</c>), or null for whole-measure rests.</param>
/// <param name="Dots">Number of augmentation dots (0 or 1).</param>
/// <param name="TieStop">True when tied from the previous note.</param>
/// <param name="TieStart">True when tied to the following note.</param>
/// <param name="Voice">MusicXML voice number (1, 2 on staff 1; 5, 6 on staff 2).</param>
/// <param name="Staff">1-based staff number (1 or 2).</param>
internal readonly record struct ScoreElement(
    bool IsRest,
    bool IsWholeMeasureRest,
    bool IsChord,
    bool IsPercussion,
    SpelledPitch Pitch,
    int Duration,
    string? Type,
    int Dots,
    bool TieStop,
    bool TieStart,
    int Voice,
    int Staff);

/// <summary>Time signature of a measure.</summary>
internal readonly record struct TimeSignature(int Beats, int BeatType)
{
    /// <summary>Duration of one measure in 16th-note divisions (divisions = 4).</summary>
    public int DurationInDivisions => Math.Max(1, (int)Math.Round(Beats * (double)(Notation.Divisions * 4) / BeatType));
}

/// <summary>Key signature of a measure.</summary>
internal readonly record struct KeySignature(int Fifths, bool IsMinor);

/// <summary>One measure of one part.</summary>
internal sealed record ScoreMeasure(
    int Number,
    int Duration,
    TimeSignature? TimeChange,
    KeySignature? KeyChange,
    double? TempoBpm,
    IReadOnlyList<IReadOnlyList<ScoreElement>> Voices);

/// <summary>One instrumental or percussion part in the score.</summary>
internal sealed record ScorePart(
    string Id,
    string Name,
    bool IsPercussion,
    int StaffCount,
    ClefKind Staff1Clef,
    ClefKind? Staff2Clef,
    IReadOnlyList<ScoreMeasure> Measures);

/// <summary>Complete quantized score ready for MusicXML export.</summary>
internal sealed record Score(
    string Title,
    int Divisions,
    IReadOnlyList<ScorePart> Parts);

/// <summary>Quantizes a <see cref="MidiFile"/> into a <see cref="Score"/>.</summary>
internal static class Notation
{
    /// <summary>MusicXML divisions per quarter note (4 = 16th-note quantization grid).</summary>
    public const int Divisions = 4;

    /// <summary>Maximum measures generated for one score to guard against hostile tick gaps.</summary>
    public const int MaxMeasures = 20_000;

    /// <summary>
    /// Maximum measures of all parts together (20 parts at the longest score). Every part gets every measure, silent
    /// ones too, so thousands of track and channel pairs and one late note would fill the memory from a tiny file.
    /// </summary>
    public const int MaxPartMeasures = 400_000;

    /// <summary>Middle C (C4), used as the grand-staff split point and single-staff clef threshold.</summary>
    private const int MiddleC = 60;

    /// <summary>C3 — lower bound for grand-staff (two staves) detection.</summary>
    private const int LowSplitThreshold = 48;

    /// <summary>C5 — upper bound for grand-staff (two staves) detection.</summary>
    private const int HighSplitThreshold = 72;

    private const int PercussionChannel = 9;

    // Standard representable durations in 16th-note units (single-dotted and plain whole..16th).
    private static readonly (int Units, string Type, int Dots)[] StandardDurations =
    [
        (16, "whole", 0),
        (12, "half", 1),
        (8, "half", 0),
        (6, "quarter", 1),
        (4, "quarter", 0),
        (3, "eighth", 1),
        (2, "eighth", 0),
        (1, "16th", 0),
    ];

    private static readonly (char Step, int Alter)[] SharpSpellings =
    [
        ('C', 0), ('C', 1), ('D', 0), ('D', 1), ('E', 0), ('F', 0),
        ('F', 1), ('G', 0), ('G', 1), ('A', 0), ('A', 1), ('B', 0),
    ];

    private static readonly (char Step, int Alter)[] FlatSpellings =
    [
        ('C', 0), ('D', -1), ('D', 0), ('E', -1), ('E', 0), ('F', 0),
        ('G', -1), ('G', 0), ('A', -1), ('A', 0), ('B', -1), ('B', 0),
    ];

    private static readonly SpelledPitch[] FallbackPercussionPositions =
    [
        new('F', 0, 4), new('A', 0, 4), new('C', 0, 5), new('E', 0, 5), new('G', 0, 5),
    ];

    /// <summary>Converts a parsed MIDI file into a quantized <see cref="Score"/>.</summary>
    public static Score FromMidi(MidiFile midi, string title, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var ticksPerStep = midi.TicksPerQuarter / (double)Divisions;

        // Collect all notes grouped by (trackIndex, channel) in stable order.
        var grouped = new List<(int TrackIndex, int Channel, string? TrackName, List<QuantizedNote> Notes)>();
        long lastEndGrid = 0;

        foreach (var track in midi.Tracks)
        {
            ct.ThrowIfCancellationRequested();
            if (track.Notes.Count == 0)
                continue;

            var byChannel = new SortedDictionary<int, List<QuantizedNote>>();
            foreach (var note in track.Notes)
            {
                var startGrid = Quantize(note.StartTick, ticksPerStep);
                var rawDur = Quantize(note.EndTick - note.StartTick, ticksPerStep);
                var durGrid = Math.Max(1L, rawDur);
                var endGrid = startGrid + durGrid;
                if (endGrid > lastEndGrid)
                    lastEndGrid = endGrid;

                if (!byChannel.TryGetValue(note.Channel, out var list))
                {
                    list = [];
                    byChannel[note.Channel] = list;
                }
                list.Add(new QuantizedNote(note.Pitch, startGrid, endGrid));
            }

            foreach (var (channel, notes) in byChannel)
                grouped.Add((track.Index, channel, track.Name, notes));
        }

        if (grouped.Count == 0)
            throw new ConversionRefusedException("error.midi_empty");

        // Build global measure timeline from time-signature and key-signature events.
        var measures = BuildMeasureGrid(midi, ticksPerStep, lastEndGrid, ct);
        if ((long)grouped.Count * measures.Count > MaxPartMeasures)
            throw new ConversionRefusedException("error.midi_too_large", $">{MaxPartMeasures} measures in all parts");
        var initialTempo = midi.Tempos.Count > 0
            ? Math.Round(60_000_000.0 / midi.Tempos[0].MicrosecondsPerQuarter, 2)
            : (double?)null;

        // Track how many channels each track produced so part naming stays unambiguous.
        var channelsPerTrack = grouped.GroupBy(g => g.TrackIndex).ToDictionary(g => g.Key, g => g.Count());
        var parts = new List<ScorePart>(grouped.Count);

        for (var i = 0; i < grouped.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (trackIndex, channel, trackName, notes) = grouped[i];
            var partName = NamePart(midi.Format, trackIndex, channel, trackName, channelsPerTrack[trackIndex]);
            var isPercussion = channel == PercussionChannel;
            var part = BuildPart(
                $"P{i + 1}",
                partName,
                isPercussion,
                notes,
                measures,
                i == 0 ? initialTempo : null,
                ct);
            parts.Add(part);
        }

        return new Score(title, Divisions, parts);
    }

    private static long Quantize(long ticks, double ticksPerStep) =>
        Math.Max(0L, (long)Math.Round(ticks / ticksPerStep, MidpointRounding.AwayFromZero));

    private static string NamePart(int format, int trackIndex, int channel, string? trackName, int channelsInTrack)
    {
        if (!string.IsNullOrWhiteSpace(trackName))
            return channelsInTrack > 1 ? $"{trackName} (Ch {channel + 1})" : trackName;

        if (channel == PercussionChannel)
            return "Percussion";

        if (format == 0 || channelsInTrack > 1)
            return $"Channel {channel + 1}";

        return $"Track {trackIndex + 1}";
    }

    private static List<MeasureSpan> BuildMeasureGrid(MidiFile midi, double ticksPerStep, long lastEndGrid, CancellationToken ct)
    {
        // Map time-signature events onto the quantized grid; last event at the same grid position wins.
        var tsAtGrid = new SortedDictionary<long, TimeSignature>();
        foreach (var ts in midi.TimeSignatures)
        {
            var g = Quantize(ts.Tick, ticksPerStep);
            tsAtGrid[g] = new TimeSignature(ts.Numerator, ts.Denominator);
        }

        var ksAtGrid = new SortedDictionary<long, KeySignature>();
        foreach (var ks in midi.KeySignatures)
        {
            var g = Quantize(ks.Tick, ticksPerStep);
            ksAtGrid[g] = new KeySignature(ks.Fifths, ks.IsMinor);
        }

        var currentTs = tsAtGrid.TryGetValue(0, out var ts0) ? ts0 : new TimeSignature(4, 4);
        var currentKs = ksAtGrid.TryGetValue(0, out var ks0) ? ks0 : new KeySignature(0, false);

        var tsChanges = tsAtGrid.Where(kv => kv.Key > 0).ToList();
        var ksChanges = ksAtGrid.Where(kv => kv.Key > 0).ToList();
        var tsIdx = 0;
        var ksIdx = 0;

        var result = new List<MeasureSpan>();
        long cursor = 0;
        var number = 1;

        while (cursor < lastEndGrid || result.Count == 0)
        {
            if ((number & 0xFF) == 0)
                ct.ThrowIfCancellationRequested();

            if (number > MaxMeasures)
                throw new ConversionRefusedException("error.midi_too_large", $">{MaxMeasures} measures");

            TimeSignature? tsChange = number == 1 ? currentTs : null;
            if (tsIdx < tsChanges.Count && tsChanges[tsIdx].Key <= cursor)
            {
                var nextTs = tsChanges[tsIdx++].Value;
                if (nextTs != currentTs)
                {
                    currentTs = nextTs;
                    tsChange = currentTs;
                }
            }

            KeySignature? ksChange = number == 1 ? currentKs : null;
            while (ksIdx < ksChanges.Count && ksChanges[ksIdx].Key <= cursor)
            {
                var nextKs = ksChanges[ksIdx++].Value;
                if (nextKs != currentKs)
                {
                    currentKs = nextKs;
                    ksChange = currentKs;
                }
            }

            var length = currentTs.DurationInDivisions;
            var end = cursor + length;

            // If a time-signature change falls inside this measure, end this measure at the change so the new
            // time signature starts cleanly on a new measure boundary.
            if (tsIdx < tsChanges.Count && tsChanges[tsIdx].Key > cursor && tsChanges[tsIdx].Key < end)
                end = tsChanges[tsIdx].Key;

            var actualDuration = (int)(end - cursor);
            result.Add(new MeasureSpan(number, cursor, end, actualDuration, currentTs, currentKs, tsChange, ksChange));
            cursor = end;
            number++;
        }

        return result;
    }

    private static ScorePart BuildPart(
        string id,
        string name,
        bool isPercussion,
        List<QuantizedNote> notes,
        List<MeasureSpan> measureGrid,
        double? initialTempo,
        CancellationToken ct)
    {
        int staffCount;
        ClefKind staff1Clef;
        ClefKind? staff2Clef;

        if (isPercussion)
        {
            staffCount = 1;
            staff1Clef = ClefKind.Percussion;
            staff2Clef = null;
        }
        else
        {
            var pitches = notes.Select(n => n.Pitch).OrderBy(p => p).ToArray();
            var minPitch = pitches[0];
            var maxPitch = pitches[^1];
            var medianPitch = pitches[pitches.Length / 2];

            if (minPitch < LowSplitThreshold && maxPitch > HighSplitThreshold)
            {
                staffCount = 2;
                staff1Clef = ClefKind.Treble;
                staff2Clef = ClefKind.Bass;
            }
            else
            {
                staffCount = 1;
                staff1Clef = medianPitch < MiddleC ? ClefKind.Bass : ClefKind.Treble;
                staff2Clef = null;
            }
        }

        // Partition notes onto staff 1 (and staff 2 for grand-staff parts).
        var staff1Notes = staffCount == 2 ? notes.Where(n => n.Pitch >= MiddleC).ToList() : notes;
        var staff2Notes = staffCount == 2 ? notes.Where(n => n.Pitch < MiddleC).ToList() : [];

        var (s1v1, s1v2) = AssignVoices(staff1Notes);
        var (s2v1, s2v2) = staffCount == 2 ? AssignVoices(staff2Notes) : ([], []);

        var measures = new List<ScoreMeasure>(measureGrid.Count);
        for (var m = 0; m < measureGrid.Count; m++)
        {
            if ((m & 0xFF) == 0)
                ct.ThrowIfCancellationRequested();

            var span = measureGrid[m];
            var voices = new List<IReadOnlyList<ScoreElement>>();

            // Primary voice on staff 1 is always emitted (whole-measure rest when empty).
            voices.Add(RenderVoiceInMeasure(s1v1, span, voice: 1, staff: 1, isPercussion));
            if (HasContentInMeasure(s1v2, span))
                voices.Add(RenderVoiceInMeasure(s1v2, span, voice: 2, staff: 1, isPercussion));

            if (staffCount == 2)
            {
                voices.Add(RenderVoiceInMeasure(s2v1, span, voice: 5, staff: 2, isPercussion));
                if (HasContentInMeasure(s2v2, span))
                    voices.Add(RenderVoiceInMeasure(s2v2, span, voice: 6, staff: 2, isPercussion));
            }

            measures.Add(new ScoreMeasure(
                span.Number,
                span.Duration,
                span.TimeChange,
                isPercussion ? null : span.KeyChange,
                m == 0 ? initialTempo : null,
                voices));
        }

        return new ScorePart(id, name, isPercussion, staffCount, staff1Clef, staff2Clef, measures);
    }

    private static (List<NoteCluster> Primary, List<NoteCluster> Secondary) AssignVoices(List<QuantizedNote> staffNotes)
    {
        if (staffNotes.Count == 0)
            return ([], []);

        // Group notes with identical quantized onset AND duration into chords.
        var bySpan = new Dictionary<(long Start, long End), SortedSet<int>>();
        foreach (var note in staffNotes)
        {
            var key = (note.Start, note.End);
            if (!bySpan.TryGetValue(key, out var pitches))
            {
                pitches = [];
                bySpan[key] = pitches;
            }
            pitches.Add(note.Pitch);
        }

        // Order by onset ascending; at equal onset put the higher top pitch first (voice 1), then longer duration.
        var clusters = bySpan
            .Select(kv => new NoteCluster(kv.Key.Start, kv.Key.End, [.. kv.Value]))
            .OrderBy(c => c.Start)
            .ThenByDescending(c => c.Pitches[^1])
            .ThenByDescending(c => c.End - c.Start)
            .ToList();

        var voice1 = new List<NoteCluster>();
        var voice2 = new List<NoteCluster>();
        long end1 = 0;
        long end2 = 0;

        foreach (var cluster in clusters)
        {
            if (cluster.Start >= end1)
            {
                voice1.Add(cluster);
                end1 = cluster.End;
            }
            else if (cluster.Start >= end2)
            {
                voice2.Add(cluster);
                end2 = cluster.End;
            }
            else if (voice2.Count > 0 && voice2[^1].Start < cluster.Start)
            {
                // Both voices are busy: cut the overlapping voice-2 note at the new onset.
                voice2[^1] = voice2[^1] with { End = cluster.Start };
                voice2.Add(cluster);
                end2 = cluster.End;
            }
            else if (voice1.Count > 0 && voice1[^1].Start < cluster.Start)
            {
                voice1[^1] = voice1[^1] with { End = cluster.Start };
                voice1.Add(cluster);
                end1 = cluster.End;
            }
            else
            {
                // 3+ distinct durations starting on the exact same grid tick: merge into voice 2 at the shorter duration.
                var merged = voice2[^1];
                var combined = new SortedSet<int>(merged.Pitches);
                foreach (var p in cluster.Pitches)
                    combined.Add(p);
                var shorterEnd = Math.Min(merged.End, cluster.End);
                voice2[^1] = new NoteCluster(merged.Start, shorterEnd, [.. combined]);
                end2 = shorterEnd;
            }
        }

        return (voice1, voice2);
    }

    private static bool HasContentInMeasure(List<NoteCluster> clusters, MeasureSpan span)
    {
        foreach (var c in clusters)
        {
            if (c.Start >= span.End)
                break;
            if (c.End > span.Start)
                return true;
        }
        return false;
    }

    private static List<ScoreElement> RenderVoiceInMeasure(
        List<NoteCluster> clusters,
        MeasureSpan span,
        int voice,
        int staff,
        bool isPercussion)
    {
        var segments = new List<(long Start, long End, int[] Pitches, bool TieStop, bool TieStart)>();
        foreach (var c in clusters)
        {
            if (c.Start >= span.End)
                break;
            if (c.End <= span.Start)
                continue;

            var segStart = Math.Max(c.Start, span.Start);
            var segEnd = Math.Min(c.End, span.End);
            segments.Add((segStart, segEnd, c.Pitches, c.Start < span.Start, c.End > span.End));
        }

        if (segments.Count == 0)
        {
            return
            [
                new ScoreElement(
                    IsRest: true,
                    IsWholeMeasureRest: true,
                    IsChord: false,
                    IsPercussion: isPercussion,
                    Pitch: default,
                    Duration: span.Duration,
                    Type: null,
                    Dots: 0,
                    TieStop: false,
                    TieStart: false,
                    Voice: voice,
                    Staff: staff),
            ];
        }

        var elements = new List<ScoreElement>();
        var cursor = span.Start;

        foreach (var (segStart, segEnd, pitches, tieStop, tieStart) in segments)
        {
            if (segStart > cursor)
                EmitRests(elements, (int)(segStart - cursor), voice, staff, isPercussion);

            EmitNoteSegment(elements, (int)(segEnd - segStart), pitches, tieStop, tieStart, span.Key.Fifths, voice, staff, isPercussion);
            cursor = segEnd;
        }

        if (cursor < span.End)
            EmitRests(elements, (int)(span.End - cursor), voice, staff, isPercussion);

        return elements;
    }

    private static void EmitRests(List<ScoreElement> target, int duration, int voice, int staff, bool isPercussion)
    {
        foreach (var (units, type, dots) in DecomposeDuration(duration))
        {
            target.Add(new ScoreElement(
                IsRest: true,
                IsWholeMeasureRest: false,
                IsChord: false,
                IsPercussion: isPercussion,
                Pitch: default,
                Duration: units,
                Type: type,
                Dots: dots,
                TieStop: false,
                TieStart: false,
                Voice: voice,
                Staff: staff));
        }
    }

    private static void EmitNoteSegment(
        List<ScoreElement> target,
        int duration,
        int[] pitches,
        bool tieStop,
        bool tieStart,
        int keyFifths,
        int voice,
        int staff,
        bool isPercussion)
    {
        var pieces = DecomposeDuration(duration);
        for (var pIdx = 0; pIdx < pieces.Count; pIdx++)
        {
            var (units, type, dots) = pieces[pIdx];
            var pieceTieStop = pIdx == 0 ? tieStop : true;
            var pieceTieStart = pIdx == pieces.Count - 1 ? tieStart : true;

            for (var nIdx = 0; nIdx < pitches.Length; nIdx++)
            {
                var spelled = isPercussion
                    ? SpellPercussion(pitches[nIdx])
                    : SpellPitch(pitches[nIdx], keyFifths);

                target.Add(new ScoreElement(
                    IsRest: false,
                    IsWholeMeasureRest: false,
                    IsChord: nIdx > 0,
                    IsPercussion: isPercussion,
                    Pitch: spelled,
                    Duration: units,
                    Type: type,
                    Dots: dots,
                    TieStop: pieceTieStop,
                    TieStart: pieceTieStart,
                    Voice: voice,
                    Staff: staff));
            }
        }
    }

    internal static List<(int Units, string Type, int Dots)> DecomposeDuration(int duration)
    {
        var pieces = new List<(int Units, string Type, int Dots)>();
        var remaining = duration;
        while (remaining > 0)
        {
            foreach (var candidate in StandardDurations)
            {
                if (candidate.Units <= remaining)
                {
                    pieces.Add(candidate);
                    remaining -= candidate.Units;
                    break;
                }
            }
        }
        return pieces;
    }

    internal static SpelledPitch SpellPitch(int midiPitch, int keyFifths)
    {
        var octave = (midiPitch / 12) - 1;
        var pitchClass = midiPitch % 12;
        var (step, alter) = keyFifths < 0 ? FlatSpellings[pitchClass] : SharpSpellings[pitchClass];
        return new SpelledPitch(step, alter, octave);
    }

    internal static SpelledPitch SpellPercussion(int midiPitch) => midiPitch switch
    {
        35 or 36 => new('F', 0, 4), // Acoustic / Bass Drum
        38 or 40 => new('C', 0, 5), // Snare Drum
        37 or 39 => new('C', 0, 5), // Side Stick / Hand Clap
        41 or 43 => new('A', 0, 4), // Low Floor / High Floor Tom
        45 or 47 => new('D', 0, 5), // Low / Low-Mid Tom
        48 or 50 => new('E', 0, 5), // Hi-Mid / High Tom
        42 or 44 or 46 => new('G', 0, 5), // Hi-Hat
        49 or 51 or 52 or 55 or 57 or 59 => new('A', 0, 5), // Cymbals
        _ => FallbackPercussionPositions[midiPitch % FallbackPercussionPositions.Length],
    };

    private readonly record struct QuantizedNote(int Pitch, long Start, long End);

    private sealed record NoteCluster(long Start, long End, int[] Pitches);

    private sealed record MeasureSpan(
        int Number,
        long Start,
        long End,
        int Duration,
        TimeSignature Time,
        KeySignature Key,
        TimeSignature? TimeChange,
        KeySignature? KeyChange);
}
