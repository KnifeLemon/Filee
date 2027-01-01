// MusicXML note, chord, rest, instrument, tempo and direction parsing.

using System.Globalization;
using System.Xml.Linq;

namespace Filee.Engines.Music;

internal sealed partial class MusicXmlParser
{
    private void ParseNote(XElement note, PartState part, MeasureData data, MeasureState state)
    {
        var chord = false;
        var rest = false;
        var measureRest = false;
        var unpitched = false;
        var grace = false;
        var cue = false;
        var tieStart = false;
        var tieStop = false;
        XElement? durationElement = null;
        XElement? pitchElement = null;
        string? voiceText = null;
        string? instrumentId = null;
        foreach (var child in note.Elements())
        {
            switch (child.Name.LocalName)
            {
                case "grace":
                    grace = true;
                    break;
                case "cue":
                    cue = true;
                    break;
                case "chord":
                    chord = true;
                    break;
                case "rest":
                    rest = true;
                    measureRest = string.Equals(child.Attribute("measure")?.Value, "yes", StringComparison.OrdinalIgnoreCase);
                    break;
                case "unpitched":
                    unpitched = true;
                    break;
                case "pitch":
                    pitchElement = child;
                    break;
                case "voice":
                    voiceText = child.Value.Trim();
                    break;
                case "duration":
                    durationElement = child;
                    break;
                case "instrument":
                    var id = child.Attribute("id")?.Value.Trim();
                    instrumentId = string.IsNullOrEmpty(id) ? null : id;
                    break;
                case "tie":
                    var type = child.Attribute("type")?.Value;
                    if (type == "start")
                        tieStart = true;
                    else if (type == "stop")
                        tieStop = true;
                    else
                        throw MusicXmlToMidi.Invalid($"tie has invalid type '{type}'");
                    break;
            }
        }
        if (grace)
            return;
        if (part.Divisions is not { } divisions)
            throw MusicXmlToMidi.Invalid("note comes before the part's divisions");
        if (chord && rest)
            throw MusicXmlToMidi.Invalid("a chord note can't be a rest");
        if ((pitchElement is not null ? 1 : 0) + (rest ? 1 : 0) + (unpitched ? 1 : 0) != 1)
            throw MusicXmlToMidi.Invalid("note must have exactly one of pitch, rest or unpitched");

        var voice = string.IsNullOrEmpty(voiceText)
            ? (chord && state.Chord is { } inherited ? inherited.Voice : "1")
            : voiceText;
        if (voice.Length > 64)
            throw MusicXmlToMidi.Invalid("voice id is too long");

        Fraction duration;
        if (durationElement is not null)
            duration = new Fraction(ParsePositive(durationElement.Value, "duration", limits.MaxAmount), divisions);
        else if (rest && measureRest && part.CurrentTime is { } time && time.Beats > 0 && time.BeatType > 0)
            duration = new Fraction(new System.Numerics.BigInteger(time.Beats) * 4, new System.Numerics.BigInteger(time.BeatType));
        else
            throw MusicXmlToMidi.Invalid("note has no duration");
        if (duration.CompareTo(Fraction.Zero) <= 0)
            throw MusicXmlToMidi.Invalid("note duration isn't positive");

        if (chord)
        {
            if (state.Chord is not { } baseNote)
                throw MusicXmlToMidi.Invalid("chord note has no preceding note");
            if (state.Cursor.CompareTo(baseNote.End) != 0)
                throw MusicXmlToMidi.Invalid("chord note isn't at the preceding note's position");
            if (!string.Equals(voice, baseNote.Voice, StringComparison.Ordinal))
                throw MusicXmlToMidi.Invalid("chord note has a different voice from its preceding note");
            var chordEnd = baseNote.Start + duration;
            CheckTime(chordEnd);
            if (chordEnd.CompareTo(state.Length) > 0)
                state.Length = chordEnd;
            var effectiveInstrument = instrumentId ?? baseNote.InstrumentId;
            if (cue || rest)
                return;
            if (unpitched)
            {
                AddUnpitchedNote(part, data, effectiveInstrument, baseNote.Start, chordEnd, voice, tieStart, tieStop);
                return;
            }
            AddPitchedNote(part, data, pitchElement, baseNote.Start, chordEnd, voice, tieStart, tieStop, effectiveInstrument);
            return;
        }

        var start = state.Cursor;
        var end = start + duration;
        CheckTime(end);
        if (rest)
        {
            state.Cursor = end;
            if (end.CompareTo(state.Length) > 0)
                state.Length = end;
            state.Chord = null;
            return;
        }
        if (cue)
        {
            Simplified = true;
            state.Cursor = end;
            if (end.CompareTo(state.Length) > 0)
                state.Length = end;
            state.Chord = new ChordBase(start, end, voice, instrumentId);
            return;
        }
        if (unpitched)
        {
            state.Cursor = end;
            if (end.CompareTo(state.Length) > 0)
                state.Length = end;
            state.Chord = new ChordBase(start, end, voice, instrumentId);
            AddUnpitchedNote(part, data, instrumentId, start, end, voice, tieStart, tieStop);
            return;
        }
        AddPitchedNote(part, data, pitchElement, start, end, voice, tieStart, tieStop, instrumentId);
        state.Cursor = end;
        if (end.CompareTo(state.Length) > 0)
            state.Length = end;
        state.Chord = new ChordBase(start, end, voice, instrumentId);
    }

    private void AddPitchedNote(PartState part, MeasureData data, XElement? pitchElement, Fraction start, Fraction end,
        string voice, bool tieStart, bool tieStop, string? instrumentId)
    {
        if (pitchElement is null)
            throw MusicXmlToMidi.Invalid("pitched note has no pitch");
        var stepText = DirectChild(pitchElement, "step")?.Value.Trim().ToUpperInvariant();
        var semitone = stepText switch
        {
            "C" => 0,
            "D" => 2,
            "E" => 4,
            "F" => 5,
            "G" => 7,
            "A" => 9,
            "B" => 11,
            _ => throw MusicXmlToMidi.Invalid("pitch step must be A–G"),
        };
        var octave = ParseSigned(DirectChild(pitchElement, "octave")?.Value ?? "", "pitch octave", limits.MaxAmount);
        if (octave is < 0 or > 9)
            throw MusicXmlToMidi.Invalid("pitch octave must be 0–9");
        var alterElement = DirectChild(pitchElement, "alter");
        var alter = alterElement is null ? 0 : ParseAlter(alterElement.Value);
        var pitch = (octave + 1) * 12 + semitone + alter + part.TransposeSemitones;
        if (pitch is < 0 or > 127)
            throw MusicXmlToMidi.Invalid("pitch is outside the MIDI range 0–127");
        AddRawNote(part, data, (int)pitch, start, end, voice, tieStart, tieStop, drum: false,
            part.InstrumentOf(instrumentId)?.Program);
    }

    private void AddUnpitchedNote(PartState part, MeasureData data, string? instrumentId, Fraction start, Fraction end,
        string voice, bool tieStart, bool tieStop)
    {
        var info = part.InstrumentOf(instrumentId);
        if (info?.UnpitchedPitch is not { } pitch)
        {
            Simplified = true;
            return;
        }
        AddRawNote(part, data, pitch, start, end, voice, tieStart, tieStop, drum: true, info.Program);
    }

    private void AddRawNote(PartState part, MeasureData data, int pitch, Fraction start, Fraction end, string voice,
        bool tieStart, bool tieStop, bool drum, int? program)
    {
        if (++_totalNotes > limits.MaxNotes)
            throw MusicXmlToMidi.TooLarge($"over {limits.MaxNotes} notes");
        data.Notes.Add(new RawNote
        {
            StartOffset = start,
            EndOffset = end,
            Voice = voice,
            Pitch = pitch,
            Drum = drum,
            Program = program,
            TieStart = tieStart,
            TieStop = tieStop,
            Order = _noteOrder++,
        });
    }

    private int ParseAlter(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || text.Length > 18
            || !decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
            throw MusicXmlToMidi.Invalid("pitch alter isn't a number");
        if (value != decimal.Truncate(value))
            throw MusicXmlToMidi.Unsupported("microtonal pitch alterations aren't supported");
        if (value is < -24 or > 24)
            throw MusicXmlToMidi.Invalid("pitch alter is outside the supported range");
        return (int)value;
    }

    private void ParseDirection(XElement direction, PartState part, MeasureData data, MeasureState state)
    {
        var hadTempo = false;
        foreach (var sound in direction.Elements().Where(e => e.Name.LocalName == "sound"))
        {
            if (string.IsNullOrWhiteSpace(sound.Attribute("tempo")?.Value))
                continue;
            var soundTime = EventTime(sound, direction, part, state);
            if (ParseSoundTempo(sound, data, soundTime))
                hadTempo = true;
        }
        if (hadTempo)
            return;
        foreach (var directionType in direction.Elements().Where(e => e.Name.LocalName == "direction-type"))
        {
            foreach (var metronome in directionType.Elements().Where(e => e.Name.LocalName == "metronome"))
            {
                if (string.IsNullOrWhiteSpace(DirectChild(metronome, "per-minute")?.Value))
                    continue;
                var time = EventTime(direction, null, part, state);
                if (TryMetronomeTempo(metronome, data, time))
                {
                    hadTempo = true;
                    break;
                }
            }
            if (hadTempo)
                break;
        }
    }

    private void ParseSound(XElement sound, PartState part, MeasureData data, MeasureState state)
    {
        if (string.IsNullOrWhiteSpace(sound.Attribute("tempo")?.Value))
            return;
        var time = EventTime(sound, null, part, state);
        ParseSoundTempo(sound, data, time);
    }

    private Fraction EventTime(XElement element, XElement? fallbackOffset, PartState part, MeasureState state)
    {
        var offsetSource = DirectChild(element, "offset") is not null ? element : fallbackOffset;
        var offset = RelativeOffset(offsetSource, part);
        var time = state.Cursor + offset;
        if (time.Numerator.Sign < 0)
        {
            // Directions placed before the start of the measure (ritardando lead-ins, layout offsets)
            // start at the measure beginning instead of breaking playback.
            Simplified = true;
            return Fraction.Zero;
        }
        CheckTime(time);
        return time;
    }

    private Fraction RelativeOffset(XElement? element, PartState part)
    {
        if (element is null)
            return Fraction.Zero;
        var offsetElement = DirectChild(element, "offset");
        if (offsetElement is null)
            return Fraction.Zero;
        var offset = ParseSigned(offsetElement.Value, "offset", limits.MaxAmount);
        if (offset == 0)
            return Fraction.Zero;
        if (part.Divisions is not { } divisions)
            throw MusicXmlToMidi.Invalid("offset comes before the part's divisions");
        return new Fraction(offset, divisions);
    }

    private bool ParseSoundTempo(XElement sound, MeasureData data, Fraction time)
    {
        var text = sound.Attribute("tempo")?.Value;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var bpm) || !double.IsFinite(bpm) || bpm <= 0)
            throw MusicXmlToMidi.Invalid($"tempo '{text}' isn't a positive number");
        AddMeta(MetaKind.Tempo, data, time, BpmToMicroseconds(bpm), 0);
        return true;
    }

    private bool TryMetronomeTempo(XElement metronome, MeasureData data, Fraction time)
    {
        var perMinuteText = DirectChild(metronome, "per-minute")?.Value;
        if (string.IsNullOrWhiteSpace(perMinuteText))
            return false;
        if (!double.TryParse(perMinuteText, NumberStyles.Float, CultureInfo.InvariantCulture, out var perMinute) || !double.IsFinite(perMinute) || perMinute <= 0)
            throw MusicXmlToMidi.Invalid("metronome per-minute isn't a positive number");
        var unit = DirectChild(metronome, "beat-unit")?.Value.Trim() ?? "quarter";
        double quarters = unit switch
        {
            "whole" => 4,
            "half" => 2,
            "quarter" => 1,
            "eighth" => 0.5,
            "16th" => 0.25,
            "32nd" => 0.125,
            "64th" => 0.0625,
            "128th" => 0.03125,
            "256th" => 0.015625,
            "512th" => 0.0078125,
            "1024th" => 0.00390625,
            _ => 0,
        };
        if (quarters == 0)
            throw MusicXmlToMidi.Invalid($"metronome beat-unit '{unit}' isn't supported");
        var dots = metronome.Elements().Count(e => e.Name.LocalName == "beat-unit-dot");
        if (dots > 8)
            throw MusicXmlToMidi.Invalid("metronome has too many beat-unit-dot elements");
        if (dots > 0)
            quarters *= 2 - Math.Pow(2, -dots);
        AddMeta(MetaKind.Tempo, data, time, BpmToMicroseconds(perMinute * quarters), 0);
        return true;
    }

    private static int BpmToMicroseconds(double bpm)
    {
        var microseconds = (long)Math.Round(60_000_000.0 / bpm, MidpointRounding.AwayFromZero);
        if (microseconds is < 1 or > 0xFFFFFF)
            throw MusicXmlToMidi.Invalid("tempo is outside the MIDI range");
        return (int)microseconds;
    }
}
