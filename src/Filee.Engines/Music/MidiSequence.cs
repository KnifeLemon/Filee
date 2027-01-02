// Playback event stream of a Standard MIDI File (#2314): channel voice messages, tempo map, control changes,
// program changes, pitch bend, pressure, SysEx skipped by length and non-standard loop markers.
//
// MidiFile extracts paired notes for MusicXML notation; this reader keeps the full chronological event order so
// the built-in synthesizer can honor tempo changes, controllers, sustain, drums and bounded loop repeats.

using System.Buffers.Binary;
using Filee.Core.Conversion;

namespace Filee.Engines.Music;

/// <summary>Kind of a playback event.</summary>
internal enum MidiEventKind : byte
{
    NoteOn,
    NoteOff,
    ProgramChange,
    ControlChange,
    PitchBend,
    ChannelPressure,
    PolyPressure,
    Tempo,
    LoopStart,
    LoopEnd,
    AllNotesOff,
    AllSoundOff,
}

/// <summary>One MIDI event at an absolute tick.</summary>
internal readonly record struct MidiPlaybackEvent(
    long Tick, int Track, int Order, MidiEventKind Kind, int Channel, int Data1, int Data2)
{
    /// <summary>Same event placed on an audio timeline in seconds.</summary>
    public ScheduledMidiEvent At(double seconds, int sequence) =>
        new(seconds, sequence, Track, Order, Kind, Channel, Data1, Data2);
}

/// <summary>One MIDI event placed on the rendered audio timeline.</summary>
internal readonly record struct ScheduledMidiEvent(
    double Time, int Sequence, int Track, int Order, MidiEventKind Kind, int Channel, int Data1, int Data2);

/// <summary>A parsed MIDI playback sequence with its tempo map and rendered timeline.</summary>
internal sealed class MidiSequence
{
    /// <summary>Default tempo when the file has no Set Tempo meta event (120 BPM).</summary>
    public const int DefaultTempoUs = 500_000;

    /// <summary>Longest audio track Filee synthesizes from one MIDI file (15 minutes).</summary>
    public const int MaxRenderSeconds = 900;

    /// <summary>Maximum passes over a loop region (the first pass plus two repeats).</summary>
    public const int MaxLoopPasses = 3;

    private MidiSequence(int ticksPerQuarter, List<MidiPlaybackEvent> events, List<MidiTempoEvent> tempos,
        List<ScheduledMidiEvent> timeline, double totalSeconds, int noteCount)
    {
        TicksPerQuarter = ticksPerQuarter;
        Events = events;
        Tempos = tempos;
        Timeline = timeline;
        TotalSeconds = totalSeconds;
        NoteCount = noteCount;
    }

    public int TicksPerQuarter { get; }

    /// <summary>Events in chronological tick order, with original track and event order preserved.</summary>
    public IReadOnlyList<MidiPlaybackEvent> Events { get; }

    /// <summary>Set Tempo events in tick order (includes the implicit 120 BPM at tick 0 when none was present).</summary>
    public IReadOnlyList<MidiTempoEvent> Tempos { get; }

    /// <summary>Events placed on the audio timeline, including bounded loop repeats and boundary note releases.</summary>
    public IReadOnlyList<ScheduledMidiEvent> Timeline { get; }

    /// <summary>Time of the last scheduled event in seconds.</summary>
    public double TotalSeconds { get; }

    /// <summary>Number of note-on events in the file, before loop expansion.</summary>
    public int NoteCount { get; }

    /// <summary>Reads and parses a Standard MIDI File for playback.</summary>
    public static MidiSequence Read(string path, CancellationToken ct = default) =>
        Parse(MidiFile.ReadBytes(path, ct), ct);

    /// <summary>Parses Standard MIDI File bytes (or a RIFF RMID wrapper) into a playback timeline.</summary>
    internal static MidiSequence Parse(ReadOnlySpan<byte> rawData, CancellationToken ct = default,
        int maxTracks = MidiFile.MaxTracks, int maxEvents = MidiFile.MaxEvents, int maxNotes = MidiFile.MaxNotes)
    {
        ct.ThrowIfCancellationRequested();
        var data = MidiFile.UnwrapRiffIfNeeded(rawData);

        if (data.Length < 14 || !data[..4].SequenceEqual("MThd"u8))
            throw new ConversionRefusedException("error.midi_not_midi");

        var headerLength = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4, 4));
        if (headerLength < 6 || headerLength > (uint)(data.Length - 8))
            throw new ConversionRefusedException("error.midi_damaged");

        var format = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(8, 2));
        var declaredTracks = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(10, 2));
        var division = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(12, 2));

        if (format is not (0 or 1))
            throw new ConversionRefusedException("error.midi_format_unsupported", $"format {format}");
        if (declaredTracks > maxTracks)
            throw new ConversionRefusedException("error.midi_too_large", $"{declaredTracks} tracks");
        if ((division & 0x8000) != 0)
            throw new ConversionRefusedException("error.midi_smpte_unsupported");
        if (division == 0)
            throw new ConversionRefusedException("error.midi_damaged");

        var events = new List<MidiPlaybackEvent>();
        var pos = 8 + (int)headerLength;
        var tracks = 0;
        var totalEvents = 0;
        var noteCount = 0;

        while (pos < data.Length)
        {
            ct.ThrowIfCancellationRequested();
            if (data.Length - pos < 8)
            {
                if (tracks > 0)
                    break;
                throw new ConversionRefusedException("error.midi_damaged");
            }

            var chunkId = data.Slice(pos, 4);
            var chunkLength = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos + 4, 4));
            pos += 8;
            if (chunkLength > (uint)(data.Length - pos))
                throw new ConversionRefusedException("error.midi_damaged");

            var chunkData = data.Slice(pos, (int)chunkLength);
            pos += (int)chunkLength;
            if (!chunkId.SequenceEqual("MTrk"u8))
                continue;
            if (tracks >= maxTracks)
                throw new ConversionRefusedException("error.midi_too_large", $">{maxTracks} tracks");

            ParseTrack(tracks++, chunkData, events, ref totalEvents, ref noteCount, maxEvents, maxNotes, ct);
        }

        if (tracks == 0)
            throw new ConversionRefusedException("error.midi_damaged");

        events.Sort(static (a, b) =>
        {
            var cmp = a.Tick.CompareTo(b.Tick);
            if (cmp != 0)
                return cmp;
            cmp = a.Track.CompareTo(b.Track);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });
        events.TrimExcess();

        var tempos = BuildTempos(events, division);
        var (timeline, totalSeconds) = BuildTimeline(events, tempos, division);
        return new MidiSequence(division, events, tempos, timeline, totalSeconds, noteCount);
    }

    private static void ParseTrack(int trackIndex, ReadOnlySpan<byte> chunk, List<MidiPlaybackEvent> events,
        ref int totalEvents, ref int noteCount, int maxEvents, int maxNotes, CancellationToken ct)
    {
        var pos = 0;
        long tick = 0;
        var order = 0;
        byte runningStatus = 0;

        while (pos < chunk.Length)
        {
            if ((totalEvents & 0xFFF) == 0)
                ct.ThrowIfCancellationRequested();

            var delta = MidiFile.ReadVlq(chunk, ref pos);
            tick += delta;
            if (++totalEvents > maxEvents)
                throw new ConversionRefusedException("error.midi_too_large", $">{maxEvents} events");
            if (pos >= chunk.Length)
                throw new ConversionRefusedException("error.midi_damaged");

            byte status;
            if ((chunk[pos] & 0x80) != 0)
            {
                status = chunk[pos++];
                if (status < 0xF0)
                    runningStatus = status;
            }
            else
            {
                if (runningStatus == 0)
                    throw new ConversionRefusedException("error.midi_damaged");
                status = runningStatus;
            }

            if (status == 0xFF)
            {
                if (pos >= chunk.Length)
                    throw new ConversionRefusedException("error.midi_damaged");
                var metaType = chunk[pos++];
                var metaLength = MidiFile.ReadVlq(chunk, ref pos);
                if (metaLength > (uint)(chunk.Length - pos))
                    throw new ConversionRefusedException("error.midi_damaged");

                var payload = chunk.Slice(pos, (int)metaLength);
                pos += (int)metaLength;

                if (metaType == 0x2F)
                    break;

                if (metaType == 0x51 && payload.Length == 3)
                {
                    var us = (payload[0] << 16) | (payload[1] << 8) | payload[2];
                    if (us > 0)
                        events.Add(new MidiPlaybackEvent(tick, trackIndex, order++, MidiEventKind.Tempo, 0, us, 0));
                }
                else if (metaType == 0x06)
                {
                    var marker = MidiFile.DecodeMetaText(payload).Trim();
                    if (marker.Equals("loopStart", StringComparison.OrdinalIgnoreCase)
                        || marker.Equals("loop(start)", StringComparison.OrdinalIgnoreCase))
                        events.Add(new MidiPlaybackEvent(tick, trackIndex, order++, MidiEventKind.LoopStart, 0, 0, 0));
                    else if (marker.Equals("loopEnd", StringComparison.OrdinalIgnoreCase)
                        || marker.Equals("loop(end)", StringComparison.OrdinalIgnoreCase))
                        events.Add(new MidiPlaybackEvent(tick, trackIndex, order++, MidiEventKind.LoopEnd, 0, 0, 0));
                }
            }
            else if (status is 0xF0 or 0xF7)
            {
                var sysexLength = MidiFile.ReadVlq(chunk, ref pos);
                if (sysexLength > (uint)(chunk.Length - pos))
                    throw new ConversionRefusedException("error.midi_damaged");
                pos += (int)sysexLength;
            }
            else if (status >= 0xF0)
            {
                throw new ConversionRefusedException("error.midi_damaged");
            }
            else
            {
                var kind = status & 0xF0;
                var channel = status & 0x0F;

                if (kind is 0xC0 or 0xD0)
                {
                    if (pos >= chunk.Length)
                        throw new ConversionRefusedException("error.midi_damaged");
                    var data1 = chunk[pos++] & 0x7F;
                    events.Add(new MidiPlaybackEvent(tick, trackIndex, order++,
                        kind == 0xC0 ? MidiEventKind.ProgramChange : MidiEventKind.ChannelPressure, channel, data1, 0));
                }
                else
                {
                    if (chunk.Length - pos < 2)
                        throw new ConversionRefusedException("error.midi_damaged");
                    var data1 = chunk[pos++] & 0x7F;
                    var data2 = chunk[pos++] & 0x7F;

                    switch (kind)
                    {
                        case 0x90 when data2 > 0:
                            if (++noteCount > maxNotes)
                                throw new ConversionRefusedException("error.midi_too_large", $">{maxNotes} notes");
                            events.Add(new MidiPlaybackEvent(tick, trackIndex, order++, MidiEventKind.NoteOn, channel, data1, data2));
                            break;
                        case 0x80:
                        case 0x90:
                            events.Add(new MidiPlaybackEvent(tick, trackIndex, order++, MidiEventKind.NoteOff, channel, data1, 0));
                            break;
                        case 0xB0:
                            events.Add(new MidiPlaybackEvent(tick, trackIndex, order++, MidiEventKind.ControlChange, channel, data1, data2));
                            break;
                        case 0xE0:
                            events.Add(new MidiPlaybackEvent(tick, trackIndex, order++, MidiEventKind.PitchBend, channel, data1, data2));
                            break;
                        case 0xA0:
                            events.Add(new MidiPlaybackEvent(tick, trackIndex, order++, MidiEventKind.PolyPressure, channel, data1, data2));
                            break;
                    }
                }
            }
        }
    }

    private static List<MidiTempoEvent> BuildTempos(IReadOnlyList<MidiPlaybackEvent> events, int ticksPerQuarter)
    {
        var tempos = new List<MidiTempoEvent> { new(0, DefaultTempoUs) };
        foreach (var e in events)
            if (e.Kind == MidiEventKind.Tempo)
                tempos.Add(new MidiTempoEvent(e.Tick, e.Data1));

        // An explicit tempo at tick 0 replaces the default. Last tempo on one tick wins.
        if (tempos.Count > 1 && tempos[1].Tick == 0)
            tempos.RemoveAt(0);
        for (var i = tempos.Count - 1; i > 0; i--)
            if (tempos[i].Tick == tempos[i - 1].Tick)
                tempos.RemoveAt(i - 1);

        var seconds = 0.0;
        var prevTick = 0L;
        for (var i = 1; i < tempos.Count; i++)
        {
            seconds += (tempos[i].Tick - prevTick) * (double)tempos[i - 1].MicrosecondsPerQuarter / (ticksPerQuarter * 1_000_000.0);
            prevTick = tempos[i].Tick;
        }

        var lastTick = events.Count > 0 ? events[^1].Tick : 0;
        var lastTime = seconds + (lastTick - prevTick) * (double)tempos[^1].MicrosecondsPerQuarter / (ticksPerQuarter * 1_000_000.0);
        if (lastTime > MaxRenderSeconds)
            throw new ConversionRefusedException("error.midi_too_large", $"{Math.Round(lastTime)} s of sound");

        return tempos;
    }

    private static (List<ScheduledMidiEvent> Timeline, double TotalSeconds) BuildTimeline(
        IReadOnlyList<MidiPlaybackEvent> events, IReadOnlyList<MidiTempoEvent> tempos, int ticksPerQuarter)
    {
        // Compute seconds at each tempo change once, then use the tempo active at a tick for the remainder.
        var segmentSeconds = new double[tempos.Count];
        for (var i = 1; i < tempos.Count; i++)
            segmentSeconds[i] = segmentSeconds[i - 1]
                + (tempos[i].Tick - tempos[i - 1].Tick) * (double)tempos[i - 1].MicrosecondsPerQuarter / (ticksPerQuarter * 1_000_000.0);

        double TickToSeconds(long tick)
        {
            var i = 0;
            while (i + 1 < tempos.Count && tempos[i + 1].Tick <= tick)
                i++;
            return segmentSeconds[i]
                + (tick - tempos[i].Tick) * (double)tempos[i].MicrosecondsPerQuarter / (ticksPerQuarter * 1_000_000.0);
        }

        // Convert every event's tick once so loop expansion doesn't rescan the tempo map per event.
        var eventSeconds = new double[events.Count];
        var tempoIndex = 0;
        for (var i = 0; i < events.Count; i++)
        {
            while (tempoIndex + 1 < tempos.Count && tempos[tempoIndex + 1].Tick <= events[i].Tick)
                tempoIndex++;
            eventSeconds[i] = segmentSeconds[tempoIndex]
                + (events[i].Tick - tempos[tempoIndex].Tick) * (double)tempos[tempoIndex].MicrosecondsPerQuarter / (ticksPerQuarter * 1_000_000.0);
        }

        var (loopStart, loopEnd, repeats) = FindLoop(events, TickToSeconds);
        var timeline = new List<ScheduledMidiEvent>(events.Count);
        var sequence = 0;
        var offset = 0.0;

        void AddRange(long fromTick, long toTick, double timeOffset)
        {
            var fromSeconds = TickToSeconds(fromTick);
            for (var i = 0; i < events.Count; i++)
            {
                var e = events[i];
                if (e.Tick < fromTick || e.Tick > toTick)
                    continue;
                if (e.Kind == MidiEventKind.LoopStart || e.Kind == MidiEventKind.LoopEnd)
                    continue;
                timeline.Add(e.At(timeOffset + eventSeconds[i] - fromSeconds, sequence++));
            }
        }

        if (loopStart is long start && loopEnd is long end && end > start)
        {
            var passSeconds = TickToSeconds(end) - TickToSeconds(start);
            AddRange(0, end, 0);
            for (var pass = 1; pass <= repeats && offset + passSeconds < MaxRenderSeconds; pass++)
            {
                // Release notes held over the loop boundary before jumping back.
                timeline.Add(new ScheduledMidiEvent(offset + passSeconds - 0.0001, sequence++, -1, -1,
                    MidiEventKind.AllNotesOff, -1, 0, 0));
                offset += passSeconds;
                AddRange(start, end, offset);
            }
            AddRange(end + 1, long.MaxValue, offset);
        }
        else
        {
            AddRange(0, long.MaxValue, 0);
        }

        // Release notes still held at End of Track so they ring out with a natural tail instead of stopping abruptly.
        timeline.Add(new ScheduledMidiEvent(timeline.Count > 0 ? timeline[^1].Time : 0, sequence++, -1, -1,
            MidiEventKind.AllNotesOff, -1, 0, 0));

        timeline.Sort(static (a, b) =>
        {
            var cmp = a.Time.CompareTo(b.Time);
            if (cmp != 0)
                return cmp;
            cmp = a.Sequence.CompareTo(b.Sequence);
            return cmp;
        });

        return (timeline, timeline.Count > 0 ? timeline[^1].Time : 0);
    }

    private static (long? Start, long? End, int Repeats) FindLoop(
        IReadOnlyList<MidiPlaybackEvent> events, Func<long, double> tickToSeconds)
    {
        long? start = null;
        long? end = null;
        var repeats = MaxLoopPasses - 1;
        foreach (var e in events)
        {
            if (start is null && e.Kind == MidiEventKind.LoopStart)
                start = e.Tick;
            if (start is not null && end is null && e.Kind == MidiEventKind.LoopEnd && e.Tick > start.Value)
                end = e.Tick;
            // EMIDI / XMI: CC116 loop start, CC117 loop end (data2 0 = default repeat count, 1..127 = repeats).
            if (start is null && e.Kind == MidiEventKind.ControlChange && e.Data1 == 116)
            {
                start = e.Tick;
                if (e.Data2 is > 0 and < 127)
                    repeats = Math.Min(e.Data2, MaxLoopPasses - 1);
            }
            if (start is not null && end is null && e.Kind == MidiEventKind.ControlChange && e.Data1 == 117 && e.Tick > start.Value)
                end = e.Tick;
            // RPG Maker: CC111 marks loop start back to end of sequence.
            if (start is null && e.Kind == MidiEventKind.ControlChange && e.Data1 == 111)
                start = e.Tick;
        }

        if (start is not { } from)
            return (null, null, 0);

        var to = end ?? (events.Count > 0 ? events[^1].Tick : from);
        if (to <= from)
            return (null, null, 0);

        // Cap repeats so a very long loop body still fits in MaxRenderSeconds.
        var passSeconds = tickToSeconds(to) - tickToSeconds(from);
        if (passSeconds > 0)
            repeats = Math.Min(repeats, Math.Max(0, (int)(MaxRenderSeconds / passSeconds) - 1));
        return (from, to, repeats);
    }
}
