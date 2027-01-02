// MusicXML measure alignment, repeat playback expansion and MIDI score building (parts, voices, drums, programs).

namespace Filee.Engines.Music;

internal static class MusicXmlScoreBuilder
{
    private readonly record struct TieKey(int Part, string Voice, int Pitch, bool Drum);

    internal static MidiScore Build(MusicXmlParser parser, MusicXmlLimits limits, CancellationToken ct, out bool simplified)
    {
        ct.ThrowIfCancellationRequested();
        var simplifiedLocal = parser.Simplified;
        simplified = simplifiedLocal;
        var parts = parser.Parts;
        if (parts.Count == 0)
            throw new Filee.Core.Conversion.ConversionRefusedException(MusicXmlToMidi.EmptyKey);
        AlignMeasures(parts, limits, ct);

        List<int>? playOrder = null;
        List<Fraction>? playStarts = null;
        if (HasPlaybackMarkers(parts))
        {
            if (TryBuildPlayback(parts, limits, ct, out var fallback, out var order, out var starts))
            {
                playOrder = order;
                playStarts = starts;
            }
            else if (fallback)
                simplifiedLocal = true;
        }

        var byTie = new Dictionary<TieKey, List<MergedNote>>();
        var noteOrder = 0;
        void AddRaw(int partIndex, MeasureData measure, Fraction measureStart, RawNote note)
        {
            var start = measureStart + note.StartOffset;
            var end = measureStart + note.EndOffset;
            CheckTime(start, limits);
            CheckTime(end, limits);
            var key = new TieKey(partIndex, note.Voice, note.Pitch, note.Drum);
            if (!byTie.TryGetValue(key, out var group))
                byTie[key] = group = [];
            group.Add(new MergedNote
            {
                Part = partIndex,
                Voice = note.Voice,
                Pitch = note.Pitch,
                Drum = note.Drum,
                Program = note.Program,
                Start = start,
                End = end,
                Order = noteOrder++,
                TieStart = note.TieStart,
                TieStop = note.TieStop,
            });
        }
        if (playOrder is not null && playStarts is not null)
        {
            for (var k = 0; k < playOrder.Count; k++)
            {
                ct.ThrowIfCancellationRequested();
                var index = playOrder[k];
                for (var p = 0; p < parts.Count; p++)
                {
                    var measure = parts[p].Measures[index];
                    foreach (var note in measure.Notes)
                        AddRaw(p, measure, playStarts[k], note);
                }
            }
        }
        else
        {
            for (var p = 0; p < parts.Count; p++)
            {
                var part = parts[p];
                for (var m = 0; m < part.Measures.Count; m++)
                {
                    ct.ThrowIfCancellationRequested();
                    var measure = part.Measures[m];
                    foreach (var note in measure.Notes)
                        AddRaw(p, measure, measure.Start, note);
                }
            }
        }

        var partNotes = new List<MergedNote>[parts.Count];
        for (var i = 0; i < partNotes.Length; i++)
            partNotes[i] = [];
        foreach (var (key, rawGroup) in byTie)
        {
            rawGroup.Sort((a, b) =>
            {
                var byStart = a.Start.CompareTo(b.Start);
                return byStart != 0 ? byStart : a.Order.CompareTo(b.Order);
            });
            var mergedNotes = new List<MergedNote>();
            MergedNote? open = null;
            foreach (var note in rawGroup)
            {
                // TieStop only matches when the source note is exactly at the previous segment's end.
                if (note.TieStop && open is not null && open.End.SameAs(note.Start))
                {
                    open.End = note.End;
                    if (!note.TieStart)
                        open = null;
                    continue;
                }
                mergedNotes.Add(note);
                open = note.TieStart ? note : null;
            }
            for (var i = 1; i < mergedNotes.Count; i++)
            {
                var previous = mergedNotes[i - 1];
                var current = mergedNotes[i];
                if (current.Start.CompareTo(previous.End) >= 0)
                    continue;
                if (current.Start.SameAs(previous.Start))
                {
                    // Duplicate same pitch at one onset in a voice: keep the longer note.
                    if (current.End.CompareTo(previous.End) > 0)
                        previous.End = current.End;
                    mergedNotes.RemoveAt(i);
                    i--;
                }
                else
                {
                    // Legacy scores can carry chord/tuplet durations that overlap the next same-pitch note;
                    // clip the earlier note at the next onset instead of refusing the whole score.
                    previous.End = current.Start;
                }
                simplifiedLocal = true;
            }
            partNotes[key.Part].AddRange(mergedNotes);
        }

        foreach (var notes in partNotes)
            notes.Sort((a, b) =>
            {
                var byStart = a.Start.CompareTo(b.Start);
                if (byStart != 0)
                    return byStart;
                var byPitch = a.Pitch.CompareTo(b.Pitch);
                return byPitch != 0 ? byPitch : a.Order.CompareTo(b.Order);
            });

        var streams = partNotes.SelectMany(notes => notes.Select(n => (n.Part, n.Voice, n.Drum))).Distinct()
            .OrderBy(s => s.Part).ThenBy(s => s.Voice, StringComparer.Ordinal).ThenBy(s => s.Drum).ToList();
        if (streams.Count == 0)
            throw new Filee.Core.Conversion.ConversionRefusedException(MusicXmlToMidi.EmptyKey);
        var pitchedStreams = streams.Where(s => !s.Drum).ToList();
        if (pitchedStreams.Count > limits.MaxVoices)
            throw MusicXmlToMidi.TooLarge($"over {limits.MaxVoices} pitched voices");
        var channelPool = new int[15];
        var poolIndex = 0;
        for (var c = 0; c < 16; c++)
        {
            if (c != 9)
                channelPool[poolIndex++] = c;
        }
        var channels = new Dictionary<(int Part, string Voice, bool Drum), int>();
        foreach (var stream in streams)
        {
            if (stream.Drum)
                channels[stream] = 9;
        }
        if (pitchedStreams.Count <= 15)
        {
            for (var i = 0; i < pitchedStreams.Count; i++)
                channels[pitchedStreams[i]] = channelPool[i];
        }
        else
        {
            // Once every melodic channel is in use, voices of one part share that part's channel.
            var partsWithNotes = pitchedStreams.Select(s => s.Part).Distinct().OrderBy(p => p).ToList();
            if (partsWithNotes.Count > 15)
                throw MusicXmlToMidi.Unsupported("over 15 separate parts with pitched notes need shared MIDI channels");
            var partChannel = new Dictionary<int, int>();
            for (var i = 0; i < partsWithNotes.Count; i++)
                partChannel[partsWithNotes[i]] = channelPool[i];
            foreach (var stream in pitchedStreams)
                channels[stream] = partChannel[stream.Part];
        }

        var tracks = new List<MidiPartTrack>();
        for (var p = 0; p < parts.Count; p++)
        {
            ct.ThrowIfCancellationRequested();
            if (partNotes[p].Count == 0)
                continue;
            var events = new List<MidiNoteEvent>();
            var lastEndByPitch = new Dictionary<(int Channel, int Pitch), long>();
            var programChanges = new SortedDictionary<(long Tick, int Channel), int>();
            var currentProgram = new Dictionary<int, int>();
            var defaultProgram = parts[p].Definition?.DefaultInstrument?.Program;
            if (defaultProgram is { } initialProgram)
            {
                foreach (var channel in partNotes[p].Select(n => channels[(p, n.Voice, n.Drum)]).Distinct())
                {
                    currentProgram[channel] = initialProgram;
                    programChanges[(0, channel)] = initialProgram;
                }
            }
            foreach (var note in partNotes[p])
            {
                ct.ThrowIfCancellationRequested();
                var startTick = ToTick(note.Start, limits);
                var endTick = ToTick(note.End, limits);
                if (endTick <= startTick)
                {
                    if (startTick == long.MaxValue)
                        throw MusicXmlToMidi.TooLarge("MIDI time is too long");
                    endTick = startTick + 1;
                }
                var channel = channels[(p, note.Voice, note.Drum)];
                if (lastEndByPitch.TryGetValue((channel, note.Pitch), out var previousEnd) && startTick < previousEnd)
                    throw MusicXmlToMidi.Unsupported($"notes of pitch {note.Pitch} in part {p + 1}, voice {note.Voice} overlap after MIDI quantization on one MIDI channel");
                lastEndByPitch[(channel, note.Pitch)] = endTick;
                events.Add(new MidiNoteEvent(channel, note.Pitch, startTick, endTick, MusicXmlToMidi.Velocity));
                var program = note.Program ?? defaultProgram;
                if (program is { } value && (!currentProgram.TryGetValue(channel, out var previous) || previous != value))
                {
                    currentProgram[channel] = value;
                    programChanges[(startTick, channel)] = value;
                }
            }
            var changes = programChanges.Count == 0
                ? null
                : programChanges.Select(pair => new MidiProgramChange(pair.Key.Tick, pair.Key.Channel, pair.Value)).ToList();
            tracks.Add(new MidiPartTrack(LimitTrackName(parts[p].Name), events, changes));
        }
        if (tracks.Count == 0)
            throw new Filee.Core.Conversion.ConversionRefusedException(MusicXmlToMidi.EmptyKey);

        var tempos = new SortedDictionary<long, int>();
        var timeSignatures = new SortedDictionary<long, (int Numerator, int Denominator)>();
        var keySignatures = new SortedDictionary<long, (int Fifths, bool IsMinor)>();
        Dictionary<int, List<Fraction>>? startsByMeasure = null;
        if (playOrder is not null && playStarts is not null)
        {
            startsByMeasure = [];
            for (var k = 0; k < playOrder.Count; k++)
            {
                var index = playOrder[k];
                if (!startsByMeasure.TryGetValue(index, out var list))
                    startsByMeasure[index] = list = [];
                list.Add(playStarts[k]);
            }
        }
        void AddMetaAt(RawMeta meta, Fraction baseTime)
        {
            var time = baseTime + meta.Offset;
            CheckTime(time, limits);
            var tick = ToTick(time, limits);
            switch (meta.Kind)
            {
                case MetaKind.Tempo:
                    if (tempos.TryGetValue(tick, out var existingTempo) && existingTempo != meta.Value)
                        simplifiedLocal = true;
                    tempos[tick] = meta.Value; // the last event on a tick wins
                    break;
                case MetaKind.TimeSignature:
                    var timeSignature = (meta.Value, meta.Extra);
                    if (timeSignatures.TryGetValue(tick, out var existingTime) && existingTime != timeSignature)
                        simplifiedLocal = true;
                    timeSignatures[tick] = timeSignature;
                    break;
                case MetaKind.KeySignature:
                    var keySignature = (meta.Value, meta.Extra != 0);
                    if (keySignatures.TryGetValue(tick, out var existingKey) && existingKey != keySignature)
                        simplifiedLocal = true;
                    keySignatures[tick] = keySignature;
                    break;
            }
        }
        foreach (var meta in parser.Meta)
        {
            ct.ThrowIfCancellationRequested();
            if (startsByMeasure is not null)
            {
                if (startsByMeasure.TryGetValue(meta.Measure.Index, out var occurrences))
                    foreach (var occurrenceStart in occurrences)
                        AddMetaAt(meta, occurrenceStart);
            }
            else
                AddMetaAt(meta, meta.Measure.Start);
        }

        simplified = simplifiedLocal;
        return new MidiScore(
            [.. tempos.Select(pair => new MidiTempo(pair.Key, pair.Value))],
            [.. timeSignatures.Select(pair => new MidiTimeSignature(pair.Key, pair.Value.Numerator, pair.Value.Denominator))],
            [.. keySignatures.Select(pair => new MidiKeySignature(pair.Key, pair.Value.Fifths, pair.Value.IsMinor))],
            tracks);
    }

    private static void AlignMeasures(List<PartState> parts, MusicXmlLimits limits, CancellationToken ct)
    {
        var first = parts[0];
        var sameSequences = true;
        foreach (var part in parts)
        {
            if (part.Measures.Count != first.Measures.Count)
            {
                sameSequences = false;
                break;
            }
            for (var m = 0; m < first.Measures.Count; m++)
            {
                if (!string.Equals(part.Measures[m].Number, first.Measures[m].Number, StringComparison.Ordinal))
                {
                    sameSequences = false;
                    break;
                }
            }
            if (!sameSequences)
                break;
        }

        if (sameSequences)
        {
            var start = Fraction.Zero;
            for (var m = 0; m < first.Measures.Count; m++)
            {
                ct.ThrowIfCancellationRequested();
                var length = Fraction.Zero;
                foreach (var part in parts)
                {
                    var measure = part.Measures[m];
                    measure.Start = start;
                    if (measure.Length.CompareTo(length) > 0)
                        length = measure.Length;
                }
                start += length;
                CheckTime(start, limits);
            }
            return;
        }

        var numberId = new Dictionary<string, int>(StringComparer.Ordinal);
        var nodeCount = 0;
        var edges = new List<List<int>>();
        var indegree = new List<int>();
        var seenEdges = new HashSet<(int From, int To)>();
        var parent = new int[parts.Count];
        for (var p = 0; p < parent.Length; p++)
            parent[p] = p;
        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }
        void Union(int a, int b)
        {
            a = Find(a);
            b = Find(b);
            if (a != b)
                parent[b] = a;
        }
        var firstPartOfNumber = new Dictionary<int, int>();
        for (var p = 0; p < parts.Count; p++)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var previous = -1;
            foreach (var measure in parts[p].Measures)
            {
                ct.ThrowIfCancellationRequested();
                if (!seen.Add(measure.Number))
                    throw MusicXmlToMidi.Unsupported($"measure number '{measure.Number}' is repeated in part {p + 1} while parts don't share the same measure sequence");
                if (!numberId.TryGetValue(measure.Number, out var id))
                {
                    id = nodeCount++;
                    numberId[measure.Number] = id;
                    edges.Add([]);
                    indegree.Add(0);
                }
                if (firstPartOfNumber.TryGetValue(id, out var owner))
                    Union(p, owner);
                else
                    firstPartOfNumber[id] = p;
                if (previous >= 0 && seenEdges.Add((previous, id)))
                {
                    edges[previous].Add(id);
                    indegree[id]++;
                }
                previous = id;
            }
        }
        var root = Find(0);
        for (var p = 1; p < parts.Count; p++)
        {
            if (Find(p) != root)
                throw MusicXmlToMidi.Unsupported("parts don't share enough measure numbers to align different measure layouts");
        }
        var ready = new PriorityQueue<int, int>();
        for (var id = 0; id < nodeCount; id++)
        {
            if (indegree[id] == 0)
                ready.Enqueue(id, id);
        }
        var order = new List<int>(nodeCount);
        while (ready.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var id = ready.Dequeue();
            order.Add(id);
            foreach (var next in edges[id])
            {
                if (--indegree[next] == 0)
                    ready.Enqueue(next, next);
            }
        }
        if (order.Count != nodeCount)
            throw MusicXmlToMidi.Unsupported("measure numbers conflict between parts");

        var lengths = new Fraction[nodeCount];
        Array.Fill(lengths, Fraction.Zero);
        foreach (var part in parts)
        {
            foreach (var measure in part.Measures)
            {
                var id = numberId[measure.Number];
                if (measure.Length.CompareTo(lengths[id]) > 0)
                    lengths[id] = measure.Length;
            }
        }
        var starts = new Fraction[nodeCount];
        var current = Fraction.Zero;
        foreach (var id in order)
        {
            ct.ThrowIfCancellationRequested();
            starts[id] = current;
            current += lengths[id];
            CheckTime(current, limits);
        }
        foreach (var part in parts)
        {
            foreach (var measure in part.Measures)
                measure.Start = starts[numberId[measure.Number]];
        }
    }

    private static bool HasPlaybackMarkers(IEnumerable<PartState> parts) =>
        parts.Any(p => p.Measures.Any(m => m.RepeatForward || m.RepeatBackward || m.EndingNumbers.Count > 0));

    private static string MarkerSignature(IReadOnlyList<MeasureData> measures) =>
        string.Join('|', measures.Select(m =>
            $"{m.RepeatForward},{m.RepeatBackward},{m.RepeatTimes},{string.Join(',', m.EndingNumbers)}"));

    /// <summary>
    /// Expands simple forward/backward repeats and numbered endings into one playback order shared by all parts.
    /// Returns false with fallback=false when the score has no repeat markers; returns false with fallback=true when
    /// the markers are complex or disagree between parts, so the caller plays the score once with a notice.
    /// </summary>
    private static bool TryBuildPlayback(List<PartState> parts, MusicXmlLimits limits, CancellationToken ct,
        out bool fallback, out List<int> order, out List<Fraction> starts)
    {
        fallback = false;
        order = [];
        starts = [];
        var first = parts[0];
        for (var p = 1; p < parts.Count; p++)
        {
            if (parts[p].Measures.Count != first.Measures.Count)
            {
                fallback = true;
                return false;
            }
            for (var m = 0; m < first.Measures.Count; m++)
                if (!string.Equals(parts[p].Measures[m].Number, first.Measures[m].Number, StringComparison.Ordinal))
                {
                    fallback = true;
                    return false;
                }
        }

        PartState? control = null;
        string? signature = null;
        foreach (var part in parts)
        {
            if (!HasPlaybackMarkers([part]))
                continue;
            var partSignature = MarkerSignature(part.Measures);
            if (control is null)
            {
                control = part;
                signature = partSignature;
            }
            else if (signature != partSignature)
            {
                fallback = true;
                return false;
            }
        }
        if (control is null)
            return false;

        // Endings without repeats and forward-only repeats are clearer as a linear performance with a notice.
        if (control.Measures.Any(m => m.EndingNumbers.Count > 0) &&
            !control.Measures.Any(m => m.RepeatBackward))
        {
            fallback = true;
            return false;
        }

        var lengths = new Fraction[first.Measures.Count];
        for (var m = 0; m < lengths.Length; m++)
        {
            lengths[m] = Fraction.Zero;
            foreach (var part in parts)
                if (part.Measures[m].Length.CompareTo(lengths[m]) > 0)
                    lengths[m] = part.Measures[m].Length;
        }

        var passes = new Dictionary<int, int>();
        int? activeStart = null;
        int? activeBackward = null;
        var activeTimes = 2;
        var afterRepeat = 0; // where a backward repeat without a forward one goes back to
        var i = 0;
        var visited = 0;
        var time = Fraction.Zero;
        while (i < control.Measures.Count)
        {
            ct.ThrowIfCancellationRequested();
            if (++visited > limits.MaxPlayedMeasures)
                throw MusicXmlToMidi.TooLarge($"repeat expansion exceeds {limits.MaxPlayedMeasures} played measures");
            var measure = control.Measures[i];
            var currentPass = activeStart.HasValue ? passes.GetValueOrDefault(activeStart.Value, 1) : 1;
            if (measure.EndingNumbers.Count > 0 && !measure.EndingNumbers.Contains(currentPass))
            {
                i++;
                continue;
            }
            // On a later pass over the same section its state stays.
            if (measure.RepeatForward && activeStart != i)
            {
                if (activeStart.HasValue)
                {
                    if (activeBackward is { } previousEnd && i > previousEnd
                        && passes.GetValueOrDefault(activeStart.Value, 1) >= activeTimes)
                    {
                        activeStart = null;
                        activeBackward = null;
                        activeTimes = 2;
                    }
                    else
                    {
                        fallback = true;
                        return false;
                    }
                }
                activeStart = i;
                activeBackward = null;
                activeTimes = 2;
            }

            order.Add(i);
            starts.Add(time);
            time += lengths[i];
            CheckTime(time, limits);

            if (measure.RepeatBackward)
            {
                var start = activeStart ?? afterRepeat;
                // Three endings need three passes, whatever the first barline says.
                var times = Math.Max(measure.RepeatTimes, HighestEnding(control.Measures, start, i));
                var pass = passes.GetValueOrDefault(start, 1);
                var endIndex = i;
                activeStart = start;
                activeBackward = endIndex;
                activeTimes = times;
                if (pass < times)
                {
                    passes[start] = pass + 1;
                    i = start;
                    continue;
                }
                // Without another ending to come, the repeated section is over.
                if (i + 1 >= control.Measures.Count || control.Measures[i + 1].EndingNumbers.Count == 0)
                {
                    activeStart = null;
                    activeBackward = null;
                    activeTimes = 2;
                    afterRepeat = i + 1;
                }
            }
            if (measure.EndingStop && activeStart.HasValue && activeBackward is { } back
                && i >= back && passes.GetValueOrDefault(activeStart.Value, 1) >= activeTimes)
            {
                activeStart = null;
                activeBackward = null;
                activeTimes = 2;
                afterRepeat = i + 1;
            }
            i++;
        }
        // Music that no pass reaches must not be lost: the score is played once from start to end instead.
        fallback = order.Distinct().Count() != control.Measures.Count;
        return !fallback;
    }

    /// <summary>The highest ending number of the section that starts at <paramref name="start"/> and repeats at <paramref name="backward"/>.</summary>
    private static int HighestEnding(IReadOnlyList<MeasureData> measures, int start, int backward)
    {
        var highest = 1;
        for (var m = start; m < measures.Count && (m <= backward || (measures[m].EndingNumbers.Count > 0 && !measures[m].RepeatForward)); m++)
            foreach (var number in measures[m].EndingNumbers)
                highest = Math.Max(highest, number);
        return highest;
    }

    private static string LimitTrackName(string name) => name.Length <= 256 ? name : name[..256];

    private static void CheckTime(Fraction time, MusicXmlLimits limits)
    {
        if (time.Numerator.Sign < 0)
            throw MusicXmlToMidi.Invalid("music position is before the start of the score");
        if (time.Numerator.GetBitLength() > limits.MaxTimingBits || time.Denominator.GetBitLength() > limits.MaxTimingBits)
            throw MusicXmlToMidi.TooLarge("timing resolution is too complex");
    }

    private static long ToTick(Fraction time, MusicXmlLimits limits)
    {
        CheckTime(time, limits);
        var ticks = (time.Numerator * MidiWriter.TicksPerQuarter * 2 + time.Denominator) / (time.Denominator * 2);
        if (ticks > long.MaxValue)
            throw MusicXmlToMidi.TooLarge("MIDI time is too long");
        return (long)ticks;
    }
}
