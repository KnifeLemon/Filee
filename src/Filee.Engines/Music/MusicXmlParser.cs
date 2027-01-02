// Partwise MusicXML parser: part list, instruments, measures, attributes, barlines, divisions and timing limits.

using System.Globalization;
using System.Numerics;
using System.Xml.Linq;

namespace Filee.Engines.Music;

internal sealed partial class MusicXmlParser(MusicXmlLimits limits, CancellationToken ct)
{
    private int _elementCount;
    private int _metaOrder;
    private int _noteOrder;
    private int _totalNotes;
    private int _totalMeasures;

    public List<PartState> Parts { get; } = [];
    public List<RawMeta> Meta { get; } = [];
    public bool Simplified { get; private set; }

    public void Parse(XDocument document)
    {
        ct.ThrowIfCancellationRequested();
        var root = document.Root ?? throw MusicXmlToMidi.Invalid("the document is empty");
        if (root.Name.LocalName == "score-timewise")
            throw MusicXmlToMidi.Unsupported("score-timewise MusicXML isn't supported; save the score as partwise MusicXML");
        if (root.Name.LocalName != "score-partwise")
            throw MusicXmlToMidi.Invalid($"root element is <{root.Name.LocalName}>, not <score-partwise>");

        // Count elements and reject score-level features whose playback semantics we can't faithfully express.
        foreach (var element in root.DescendantsAndSelf())
        {
            ct.ThrowIfCancellationRequested();
            if (++_elementCount > limits.MaxElements)
                throw MusicXmlToMidi.TooLarge($"over {limits.MaxElements} XML elements");
            var name = element.Name.LocalName;
            if (name is "grace" or "cue" or "dynamics" or "fermata" or "ornaments" or "articulations" or "instrument-change")
                Simplified = true;
            if (name == "sound" && HasSoundJump(element))
                Simplified = true;
        }

        var partList = root.Elements().FirstOrDefault(e => e.Name.LocalName == "part-list");
        var definitions = new Dictionary<string, PartDefinition>(StringComparer.Ordinal);
        if (partList is not null)
        {
            foreach (var scorePart in partList.Elements().Where(e => e.Name.LocalName == "score-part"))
            {
                var id = scorePart.Attribute("id")?.Value;
                if (string.IsNullOrWhiteSpace(id))
                    throw MusicXmlToMidi.Invalid("score-part has no id");
                if (definitions.ContainsKey(id))
                    throw MusicXmlToMidi.Invalid($"duplicate score-part id '{id}'");
                var partName = scorePart.Elements().FirstOrDefault(e => e.Name.LocalName == "part-name")?.Value.Trim();
                var definition = new PartDefinition(id, LimitName(partName));
                ParsePartInstruments(scorePart, definition);
                definitions[id] = definition;
            }
        }

        var seenParts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var partElement in root.Elements().Where(e => e.Name.LocalName == "part"))
        {
            ct.ThrowIfCancellationRequested();
            var id = partElement.Attribute("id")?.Value;
            if (string.IsNullOrWhiteSpace(id))
                throw MusicXmlToMidi.Invalid("part has no id");
            if (!seenParts.Add(id))
                throw MusicXmlToMidi.Invalid($"duplicate part id '{id}'");
            if (Parts.Count >= limits.MaxParts)
                throw MusicXmlToMidi.TooLarge($"over {limits.MaxParts} parts");
            var definition = definitions.GetValueOrDefault(id);
            var name = definition is { Name.Length: > 0 } ? definition.Name : id;
            var part = new PartState(id, name, definition);
            var measures = partElement.Elements().Where(e => e.Name.LocalName == "measure").ToList();
            if (measures.Count == 0)
                throw MusicXmlToMidi.Invalid($"part '{id}' has no measures");
            if (measures.Count > limits.MaxMeasuresPerPart)
                throw MusicXmlToMidi.TooLarge($"part '{id}' has over {limits.MaxMeasuresPerPart} measures");
            _totalMeasures += measures.Count;
            if (_totalMeasures > limits.MaxPartMeasures)
                throw MusicXmlToMidi.TooLarge($"over {limits.MaxPartMeasures} measures in all parts");

            for (var m = 0; m < measures.Count; m++)
            {
                ct.ThrowIfCancellationRequested();
                if (string.Equals(measures[m].Attribute("non-controlling")?.Value, "yes", StringComparison.OrdinalIgnoreCase))
                    throw MusicXmlToMidi.Unsupported("non-controlling measures aren't supported");
                var number = measures[m].Attribute("number")?.Value.Trim();
                if (string.IsNullOrEmpty(number))
                    throw MusicXmlToMidi.Invalid($"measure in part '{id}' has no number");
                part.Measures.Add(ParseMeasure(part, number, measures[m]));
            }
            var activeEnding = new List<int>();
            foreach (var measure in part.Measures)
            {
                if (measure.EndingStart.Count > 0)
                    activeEnding = measure.EndingStart;
                measure.EndingNumbers = activeEnding.Count > 0 ? [.. activeEnding] : [];
                if (measure.EndingStop)
                    activeEnding = [];
            }
            Parts.Add(part);
        }
        if (Parts.Count == 0)
            throw new Filee.Core.Conversion.ConversionRefusedException(MusicXmlToMidi.EmptyKey);
    }

    private void ParsePartInstruments(XElement scorePart, PartDefinition definition)
    {
        var scoreInstrumentIds = new List<string>();
        foreach (var child in scorePart.Elements())
        {
            ct.ThrowIfCancellationRequested();
            if (child.Name.LocalName == "score-instrument")
            {
                var id = child.Attribute("id")?.Value;
                if (!string.IsNullOrWhiteSpace(id) && !scoreInstrumentIds.Contains(id))
                    scoreInstrumentIds.Add(id);
            }
        }

        foreach (var child in scorePart.Elements().Where(e => e.Name.LocalName == "midi-instrument"))
        {
            ct.ThrowIfCancellationRequested();
            var id = child.Attribute("id")?.Value;
            if (string.IsNullOrWhiteSpace(id))
                throw MusicXmlToMidi.Invalid("midi-instrument has no id");
            if (definition.Instruments.ContainsKey(id))
                throw MusicXmlToMidi.Invalid($"duplicate midi-instrument id '{id}'");
            int? program = null;
            int? unpitched = null;
            var hasBank = false;
            foreach (var setting in child.Elements())
            {
                switch (setting.Name.LocalName)
                {
                    case "midi-program":
                        var rawProgram = ParseSigned(setting.Value, "midi-program", limits.MaxAmount);
                        program = (int)Math.Clamp(rawProgram, 1, 128) - 1;
                        break;
                    case "midi-unpitched":
                        var rawUnpitched = ParseSigned(setting.Value, "midi-unpitched", limits.MaxAmount);
                        if (rawUnpitched is >= 1 and <= 128)
                            unpitched = (int)rawUnpitched - 1;
                        else
                            Simplified = true;
                        break;
                    case "midi-bank":
                        var bankText = setting.Value.Trim();
                        if (bankText.Length > 0)
                        {
                            _ = ParseSigned(bankText, "midi-bank", limits.MaxAmount);
                            hasBank = true;
                            // Bank select isn't written to MIDI; the score plays with the channel's default bank.
                            Simplified = true;
                        }
                        break;
                }
            }
            definition.Instruments[id] = new MidiInstrumentInfo(program, unpitched, hasBank);
        }

        definition.DefaultInstrumentId = scoreInstrumentIds.FirstOrDefault(definition.Instruments.ContainsKey)
            ?? definition.Instruments.Keys.FirstOrDefault();
    }

    private static bool HasSoundJump(XElement sound)
    {
        foreach (var attribute in sound.Attributes())
        {
            if (attribute.Name.LocalName is "dacapo" or "dalsegno" or "tocoda" or "coda" or "segno" or "fine" or "forward-repeat"
                && !string.IsNullOrWhiteSpace(attribute.Value))
                return true;
        }
        return false;
    }

    private static string LimitName(string? name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name))
            return "";
        return name.Length <= 256 ? name : name[..256];
    }

    private MeasureData ParseMeasure(PartState part, string number, XElement measureElement)
    {
        var data = new MeasureData { Number = number, Index = part.Measures.Count };
        var state = new MeasureState();
        foreach (var child in measureElement.Elements())
        {
            ct.ThrowIfCancellationRequested();
            switch (child.Name.LocalName)
            {
                case "attributes":
                    ParseAttributes(child, part, data, state);
                    break;
                case "barline":
                    ParseBarline(child, data);
                    break;
                case "backup":
                    MoveCursor(child, part, data, state, backwards: true);
                    break;
                case "forward":
                    MoveCursor(child, part, data, state, backwards: false);
                    break;
                case "note":
                    ParseNote(child, part, data, state);
                    break;
                case "direction":
                    ParseDirection(child, part, data, state);
                    break;
                case "sound":
                    ParseSound(child, part, data, state);
                    break;
            }
        }
        data.Length = state.Length;
        return data;
    }

    private void ParseBarline(XElement barline, MeasureData data)
    {
        foreach (var child in barline.Elements())
        {
            ct.ThrowIfCancellationRequested();
            if (child.Name.LocalName == "repeat")
            {
                var direction = child.Attribute("direction")?.Value.Trim();
                if (direction == "forward")
                    data.RepeatForward = true;
                else if (direction == "backward")
                {
                    data.RepeatBackward = true;
                    var times = child.Attribute("times")?.Value;
                    if (!string.IsNullOrWhiteSpace(times))
                        data.RepeatTimes = (int)ParsePositive(times, "repeat times", limits.MaxRepeatTimes);
                }
                else
                    throw MusicXmlToMidi.Invalid("repeat direction must be forward or backward");
            }
            else if (child.Name.LocalName == "ending")
            {
                var type = child.Attribute("type")?.Value.Trim();
                if (type is not ("start" or "stop" or "discontinue"))
                    throw MusicXmlToMidi.Invalid("ending type must be start, stop or discontinue");
                if (type == "start")
                {
                    var numbers = child.Attribute("number")?.Value;
                    if (string.IsNullOrWhiteSpace(numbers))
                        throw MusicXmlToMidi.Invalid("ending has no number");
                    foreach (var piece in numbers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var number = ParsePositive(piece, "ending number", limits.MaxRepeatTimes);
                        if (!data.EndingStart.Contains((int)number))
                            data.EndingStart.Add((int)number);
                    }
                    if (data.EndingStart.Count == 0)
                        throw MusicXmlToMidi.Invalid("ending has no number");
                }
                else
                    data.EndingStop = true;
            }
        }
    }

    private void ParseAttributes(XElement attributes, PartState part, MeasureData data, MeasureState state)
    {
        // Transposition applies to the whole attributes element, including a key signature that precedes it.
        foreach (var child in attributes.Elements().Where(e => e.Name.LocalName == "transpose"))
            ParseTranspose(child, part);
        foreach (var child in attributes.Elements())
        {
            switch (child.Name.LocalName)
            {
                case "transpose":
                    break;
                case "divisions":
                    var divisions = ParsePositive(child.Value, "divisions", limits.MaxAmount);
                    part.Divisions = divisions;
                    break;
                case "time":
                    ParseTime(child, part, data, state);
                    break;
                case "key":
                    ParseKey(child, part, data, state);
                    break;
            }
        }
    }

    private void ParseTranspose(XElement child, PartState part)
    {
        if (child.Attribute("number") is not null)
            throw MusicXmlToMidi.Unsupported("per-staff transposition isn't supported");
        long chromatic = 0;
        long octave = 0;
        foreach (var t in child.Elements())
        {
            if (t.Name.LocalName == "chromatic")
                chromatic = ParseSigned(t.Value, "transpose chromatic", 127);
            else if (t.Name.LocalName == "octave-change")
                octave = ParseSigned(t.Value, "transpose octave-change", 8);
            else if (t.Name.LocalName == "double")
                throw MusicXmlToMidi.Unsupported("octave doubling in transposition isn't supported");
        }
        var semitones = chromatic + octave * 12;
        if (semitones is < -127 or > 127)
            throw MusicXmlToMidi.Unsupported("transpose is outside the MIDI pitch range");
        part.TransposeSemitones = (int)semitones;
    }

    private void ParseTime(XElement time, PartState part, MeasureData data, MeasureState state)
    {
        var beatsElements = time.Elements().Where(e => e.Name.LocalName == "beats").ToList();
        var beatTypeElements = time.Elements().Where(e => e.Name.LocalName == "beat-type").ToList();
        if (beatsElements.Count == 0 && beatTypeElements.Count == 0)
            return;
        if (beatsElements.Count == 0 || beatTypeElements.Count == 0)
            throw MusicXmlToMidi.Invalid("time signature has only one of beats and beat-type");
        if (beatsElements.Count != 1 || beatTypeElements.Count != 1)
            throw MusicXmlToMidi.Unsupported("composite time signatures with multiple beat groups aren't supported");
        var beatsElement = beatsElements[0];
        var beatTypeElement = beatTypeElements[0];
        long beats = 0;
        foreach (var piece in beatsElement.Value.Split('+', StringSplitOptions.TrimEntries))
        {
            if (piece.Length == 0)
                throw MusicXmlToMidi.Invalid("time signature has an empty beat group");
            var value = ParsePositive(piece, "time beats", limits.MaxAmount);
            beats = beats > limits.MaxAmount - value ? limits.MaxAmount + 1 : beats + value;
            if (beats > limits.MaxAmount)
                throw MusicXmlToMidi.TooLarge("time signature has too many beats");
        }
        var beatType = ParsePositive(beatTypeElement.Value, "time beat-type", limits.MaxAmount);
        part.CurrentTime = new MusicXmlTimeSignature(beats, beatType);
        if (beats is >= 1 and <= 255 && beatType is >= 1 and <= 64 && (beatType & (beatType - 1)) == 0)
            AddMeta(MetaKind.TimeSignature, data, state.Cursor, (int)beats, (int)beatType);
    }

    private void ParseKey(XElement key, PartState part, MeasureData data, MeasureState state)
    {
        var fifthsElement = DirectChild(key, "fifths");
        if (fifthsElement is null)
            return;
        var fifths = ParseSigned(fifthsElement.Value, "key fifths", 7);
        var mode = DirectChild(key, "mode")?.Value.Trim();
        var isMinor = string.Equals(mode, "minor", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(mode) && !isMinor && !string.Equals(mode, "major", StringComparison.OrdinalIgnoreCase))
        {
            Simplified = true;
            return;
        }
        var concertFifths = ConcertFifths((int)fifths, part.TransposeSemitones);
        AddMeta(MetaKind.KeySignature, data, state.Cursor, concertFifths, isMinor ? 1 : 0);
    }

    /// <summary>Moves a written key signature to concert pitch, choosing the simplest spelling in MIDI's -7..7 range.</summary>
    private static int ConcertFifths(int fifths, int semitones)
    {
        var majorPitchClass = ((fifths * 7 + semitones) % 12 + 12) % 12;
        var best = fifths;
        var bestAbs = int.MaxValue;
        var bestDistance = int.MaxValue;
        for (var candidate = -7; candidate <= 7; candidate++)
        {
            if (((candidate * 7) % 12 + 12) % 12 != majorPitchClass)
                continue;
            var abs = Math.Abs(candidate);
            var distance = Math.Abs(candidate - fifths);
            if (abs < bestAbs || (abs == bestAbs && distance < bestDistance))
            {
                best = candidate;
                bestAbs = abs;
                bestDistance = distance;
            }
        }
        return best;
    }

    private void MoveCursor(XElement element, PartState part, MeasureData data, MeasureState state, bool backwards)
    {
        var durationElement = DirectChild(element, "duration");
        if (durationElement is null)
            throw MusicXmlToMidi.Invalid($"<{element.Name.LocalName}> has no duration");
        if (part.Divisions is not { } divisions)
            throw MusicXmlToMidi.Invalid($"<{element.Name.LocalName}> comes before the part's divisions");
        var amount = new Fraction(ParsePositive(durationElement.Value, "duration", limits.MaxAmount), divisions);
        var cursor = backwards ? state.Cursor - amount : state.Cursor + amount;
        if (cursor.CompareTo(Fraction.Zero) < 0)
            throw MusicXmlToMidi.Invalid("backup moves before the start of the measure");
        CheckTime(cursor);
        state.Cursor = cursor;
        state.Chord = null;
        if (!backwards && cursor.CompareTo(state.Length) > 0)
            state.Length = cursor;
    }

    private static XElement? DirectChild(XElement parent, string localName) =>
        parent.Elements().FirstOrDefault(e => e.Name.LocalName == localName);

    private long ParsePositive(string? text, string what, long max)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 18)
            throw MusicXmlToMidi.Invalid($"{what} isn't a positive integer");
        foreach (var ch in text)
            if (ch is < '0' or > '9')
                throw MusicXmlToMidi.Invalid($"{what} isn't a positive integer");
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0)
            throw MusicXmlToMidi.Invalid($"{what} isn't a positive integer");
        if (value > max)
            throw MusicXmlToMidi.TooLarge($"{what} is too large");
        return value;
    }

    private long ParseSigned(string? text, string what, long maxAbs)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 18)
            throw MusicXmlToMidi.Invalid($"{what} isn't an integer");
        if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
            throw MusicXmlToMidi.Invalid($"{what} isn't an integer");
        if (BigInteger.Abs(value) > maxAbs)
            throw MusicXmlToMidi.TooLarge($"{what} is out of range");
        return value;
    }

    private void CheckTime(Fraction time)
    {
        if (time.Numerator.Sign < 0)
            throw MusicXmlToMidi.Invalid("music position is before the start of the score");
        if (time.Numerator.GetBitLength() > limits.MaxTimingBits || time.Denominator.GetBitLength() > limits.MaxTimingBits)
            throw MusicXmlToMidi.TooLarge("timing resolution is too complex");
    }

    private void AddMeta(MetaKind kind, MeasureData measure, Fraction offset, int value, int extra)
    {
        CheckTime(offset);
        Meta.Add(new RawMeta(kind, measure, offset, value, extra, _metaOrder++));
    }
}
