// Standard MIDI File (SMF, formats 0 and 1, plus RIFF RMID wrappers) reader (#382).
//
// Reads MThd and MTrk chunks, variable-length quantities, running status, channel note events (including note-on
// velocity 0 as note-off) and tempo, time-signature, key-signature, track-name and end-of-track meta events.
// Format 2, SMPTE timecode divisions, non-MIDI files, truncated chunks and oversized files are refused with
// localized error keys.

using System.Buffers.Binary;
using System.Text;
using Filee.Core.Conversion;

namespace Filee.Engines.Music;

/// <summary>A single note extracted from a MIDI track.</summary>
/// <param name="TrackIndex">Zero-based index of the MTrk chunk the note came from.</param>
/// <param name="Channel">Zero-based MIDI channel (0–15; 9 is General MIDI percussion).</param>
/// <param name="Pitch">MIDI note number (0–127; 60 is middle C).</param>
/// <param name="StartTick">Absolute start time in ticks.</param>
/// <param name="EndTick">Absolute end time in ticks (always greater than <paramref name="StartTick"/>).</param>
/// <param name="Velocity">Note-on velocity (1–127).</param>
internal readonly record struct MidiNote(int TrackIndex, int Channel, int Pitch, long StartTick, long EndTick, int Velocity);

/// <summary>A Set Tempo (0x51) meta event.</summary>
/// <param name="Tick">Absolute time in ticks.</param>
/// <param name="MicrosecondsPerQuarter">Duration of one quarter note in microseconds.</param>
internal readonly record struct MidiTempoEvent(long Tick, int MicrosecondsPerQuarter);

/// <summary>A Time Signature (0x58) meta event.</summary>
/// <param name="Tick">Absolute time in ticks.</param>
/// <param name="Numerator">Beats per measure.</param>
/// <param name="Denominator">Note value representing one beat (power of two, e.g. 4 for quarter note).</param>
internal readonly record struct MidiTimeSignatureEvent(long Tick, int Numerator, int Denominator);

/// <summary>A Key Signature (0x59) meta event.</summary>
/// <param name="Tick">Absolute time in ticks.</param>
/// <param name="Fifths">Number of sharps (positive, 1..7) or flats (negative, -7..-1), or 0 for C major / A minor.</param>
/// <param name="IsMinor">True for minor mode, false for major mode.</param>
internal readonly record struct MidiKeySignatureEvent(long Tick, int Fifths, bool IsMinor);

/// <summary>A parsed MTrk chunk.</summary>
/// <param name="Index">Zero-based MTrk index.</param>
/// <param name="Name">First non-empty Sequence/Track Name (0x03) meta event, or null.</param>
/// <param name="Notes">Notes played in this track.</param>
internal sealed record MidiTrack(int Index, string? Name, IReadOnlyList<MidiNote> Notes);

/// <summary>A parsed Standard MIDI File.</summary>
internal sealed class MidiFile
{
    /// <summary>Maximum input file size read (32 MB), checked before loading into memory.</summary>
    public const long MaxFileBytes = 32 * 1024 * 1024;

    /// <summary>Maximum number of MTrk chunks allowed in one file.</summary>
    public const int MaxTracks = 256;

    /// <summary>Maximum total MIDI events parsed across the entire file.</summary>
    public const int MaxEvents = 2_000_000;

    /// <summary>Maximum total notes accepted across the entire file.</summary>
    public const int MaxNotes = 200_000;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private MidiFile(
        int format,
        int ticksPerQuarter,
        IReadOnlyList<MidiTrack> tracks,
        IReadOnlyList<MidiTempoEvent> tempos,
        IReadOnlyList<MidiTimeSignatureEvent> timeSignatures,
        IReadOnlyList<MidiKeySignatureEvent> keySignatures)
    {
        Format = format;
        TicksPerQuarter = ticksPerQuarter;
        Tracks = tracks;
        Tempos = tempos;
        TimeSignatures = timeSignatures;
        KeySignatures = keySignatures;
    }

    /// <summary>SMF format (0 or 1).</summary>
    public int Format { get; }

    /// <summary>Musical timing resolution in ticks per quarter note.</summary>
    public int TicksPerQuarter { get; }

    /// <summary>Tracks parsed from the file in order.</summary>
    public IReadOnlyList<MidiTrack> Tracks { get; }

    /// <summary>Tempo changes across all tracks, ordered by tick.</summary>
    public IReadOnlyList<MidiTempoEvent> Tempos { get; }

    /// <summary>Time-signature changes across all tracks, ordered by tick.</summary>
    public IReadOnlyList<MidiTimeSignatureEvent> TimeSignatures { get; }

    /// <summary>Key-signature changes across all tracks, ordered by tick.</summary>
    public IReadOnlyList<MidiKeySignatureEvent> KeySignatures { get; }

    /// <summary>Reads and parses a Standard MIDI File from <paramref name="path"/>.</summary>
    public static MidiFile Read(string path, CancellationToken ct = default) =>
        Parse(ReadBytes(path, ct), ct);

    /// <summary>Reads a MIDI file into memory under <see cref="MaxFileBytes"/>.</summary>
    internal static byte[] ReadBytes(string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (info.Length > MaxFileBytes)
            throw new ConversionRefusedException("error.midi_too_large", $"{info.Length} bytes");

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var buffer = new byte[(int)info.Length + 1];
        var total = 0;
        while (total < buffer.Length)
        {
            ct.ThrowIfCancellationRequested();
            var read = stream.Read(buffer, total, buffer.Length - total);
            if (read == 0)
                break;
            total += read;
            if (total > MaxFileBytes)
                throw new ConversionRefusedException("error.midi_too_large", $">{MaxFileBytes} bytes");
        }

        return buffer[..total];
    }

    /// <summary>Parses Standard MIDI File bytes (or a RIFF-wrapped RMID container).</summary>
    internal static MidiFile Parse(
        ReadOnlySpan<byte> rawData,
        CancellationToken ct = default,
        int maxTracks = MaxTracks,
        int maxEvents = MaxEvents,
        int maxNotes = MaxNotes)
    {
        ct.ThrowIfCancellationRequested();
        var data = UnwrapRiffIfNeeded(rawData);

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

        var tracks = new List<MidiTrack>(Math.Min(declaredTracks, maxTracks));
        var tempos = new List<(MidiTempoEvent Event, int Order)>();
        var timeSignatures = new List<(MidiTimeSignatureEvent Event, int Order)>();
        var keySignatures = new List<(MidiKeySignatureEvent Event, int Order)>();

        var pos = 8 + (int)headerLength;
        var totalEvents = 0;
        var totalNotes = 0;
        var metaOrder = 0;

        while (pos < data.Length)
        {
            ct.ThrowIfCancellationRequested();
            if (data.Length - pos < 8)
            {
                // A few padding bytes after the last track, as some programs write: everything was read.
                if (tracks.Count > 0)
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

            if (tracks.Count >= maxTracks)
                throw new ConversionRefusedException("error.midi_too_large", $">{maxTracks} tracks");

            var track = ParseTrack(
                tracks.Count,
                chunkData,
                division,
                tempos,
                timeSignatures,
                keySignatures,
                ref totalEvents,
                ref totalNotes,
                ref metaOrder,
                maxEvents,
                maxNotes,
                ct);
            tracks.Add(track);
        }

        if (tracks.Count == 0)
            throw new ConversionRefusedException("error.midi_damaged");

        return new MidiFile(
            format,
            division,
            tracks,
            [.. tempos.OrderBy(t => t.Event.Tick).ThenBy(t => t.Order).Select(t => t.Event)],
            [.. timeSignatures.OrderBy(t => t.Event.Tick).ThenBy(t => t.Order).Select(t => t.Event)],
            [.. keySignatures.OrderBy(k => k.Event.Tick).ThenBy(k => k.Order).Select(k => k.Event)]);
    }

    internal static ReadOnlySpan<byte> UnwrapRiffIfNeeded(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < 12 || !raw[..4].SequenceEqual("RIFF"u8))
            return raw;

        if (!raw.Slice(8, 4).SequenceEqual("RMID"u8))
            throw new ConversionRefusedException("error.midi_not_midi");

        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(4, 4));
        var end = (int)Math.Min((long)raw.Length, 8L + riffSize);
        var pos = 12;

        while (pos + 8 <= end)
        {
            var id = raw.Slice(pos, 4);
            var len = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(pos + 4, 4));
            pos += 8;
            if (len > (uint)(end - pos))
                throw new ConversionRefusedException("error.midi_damaged");

            if (id.SequenceEqual("data"u8))
                return raw.Slice(pos, (int)len);

            pos += (int)len;
            if ((len & 1) != 0 && pos < end)
                pos++;
        }

        throw new ConversionRefusedException("error.midi_damaged");
    }

    private static MidiTrack ParseTrack(
        int trackIndex,
        ReadOnlySpan<byte> chunk,
        int ticksPerQuarter,
        List<(MidiTempoEvent Event, int Order)> tempos,
        List<(MidiTimeSignatureEvent Event, int Order)> timeSignatures,
        List<(MidiKeySignatureEvent Event, int Order)> keySignatures,
        ref int totalEvents,
        ref int totalNotes,
        ref int metaOrder,
        int maxEvents,
        int maxNotes,
        CancellationToken ct)
    {
        var pos = 0;
        long tick = 0;
        byte runningStatus = 0;
        string? trackName = null;

        // Active note-on starts per (channel << 7 | pitch), FIFO for overlapping identical pitches.
        var active = new Dictionary<int, Queue<(long StartTick, int Velocity)>>();
        var notes = new List<MidiNote>();

        while (pos < chunk.Length)
        {
            if ((totalEvents & 0xFFF) == 0)
                ct.ThrowIfCancellationRequested();

            var delta = ReadVlq(chunk, ref pos);
            tick += delta;

            totalEvents++;
            if (totalEvents > maxEvents)
                throw new ConversionRefusedException("error.midi_too_large", $">{maxEvents} events");

            if (pos >= chunk.Length)
                throw new ConversionRefusedException("error.midi_damaged");

            byte status;
            if ((chunk[pos] & 0x80) != 0)
            {
                status = chunk[pos++];
                // The standard ends running status at a meta or SysEx event, but some writers carry it on past one.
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
                var metaLength = ReadVlq(chunk, ref pos);
                if (metaLength > (uint)(chunk.Length - pos))
                    throw new ConversionRefusedException("error.midi_damaged");

                var payload = chunk.Slice(pos, (int)metaLength);
                pos += (int)metaLength;

                switch (metaType)
                {
                    case 0x2F: // End of Track
                        pos = chunk.Length;
                        break;

                    case 0x03: // Sequence / Track Name
                        if (trackName is null && payload.Length > 0)
                        {
                            var decoded = DecodeMetaText(payload).Trim();
                            if (decoded.Length > 0)
                                trackName = decoded;
                        }
                        break;

                    case 0x51: // Set Tempo
                        if (payload.Length == 3)
                        {
                            var usPerQuarter = (payload[0] << 16) | (payload[1] << 8) | payload[2];
                            if (usPerQuarter > 0)
                                tempos.Add((new MidiTempoEvent(tick, usPerQuarter), metaOrder++));
                        }
                        break;

                    case 0x58: // Time Signature
                        if (payload.Length >= 2)
                        {
                            var numerator = payload[0];
                            var denomExp = payload[1];
                            if (numerator is >= 1 and <= 64 && denomExp <= 6)
                                timeSignatures.Add((new MidiTimeSignatureEvent(tick, numerator, 1 << denomExp), metaOrder++));
                        }
                        break;

                    case 0x59: // Key Signature
                        if (payload.Length == 2)
                        {
                            var fifths = (sbyte)payload[0];
                            var minor = payload[1];
                            if (fifths is >= -7 and <= 7 && minor is 0 or 1)
                                keySignatures.Add((new MidiKeySignatureEvent(tick, fifths, minor != 0), metaOrder++));
                        }
                        break;
                }
            }
            else if (status is 0xF0 or 0xF7)
            {
                var sysexLength = ReadVlq(chunk, ref pos);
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
                    pos++;
                }
                else
                {
                    if (chunk.Length - pos < 2)
                        throw new ConversionRefusedException("error.midi_damaged");
                    var data1 = chunk[pos++] & 0x7F;
                    var data2 = chunk[pos++] & 0x7F;

                    if (kind == 0x90 && data2 > 0)
                    {
                        var key = (channel << 7) | data1;
                        if (!active.TryGetValue(key, out var queue))
                        {
                            queue = new Queue<(long, int)>();
                            active[key] = queue;
                        }
                        queue.Enqueue((tick, data2));
                        totalNotes++;
                        if (totalNotes > maxNotes)
                            throw new ConversionRefusedException("error.midi_too_large", $">{maxNotes} notes");
                    }
                    else if (kind == 0x80 || (kind == 0x90 && data2 == 0))
                    {
                        var key = (channel << 7) | data1;
                        if (active.TryGetValue(key, out var queue) && queue.Count > 0)
                        {
                            var (startTick, velocity) = queue.Dequeue();
                            var endTick = tick > startTick ? tick : startTick + Math.Max(1, ticksPerQuarter / 4);
                            notes.Add(new MidiNote(trackIndex, channel, data1, startTick, endTick, velocity));
                        }
                    }
                }
            }
        }

        // Close any notes still held at End of Track so they are not silently dropped.
        var fallbackStep = Math.Max(1, ticksPerQuarter / 4);
        foreach (var (key, queue) in active)
        {
            var channel = key >> 7;
            var pitch = key & 0x7F;
            while (queue.Count > 0)
            {
                var (startTick, velocity) = queue.Dequeue();
                var endTick = tick > startTick ? tick : startTick + fallbackStep;
                notes.Add(new MidiNote(trackIndex, channel, pitch, startTick, endTick, velocity));
            }
        }

        notes.Sort(static (a, b) =>
        {
            var cmp = a.StartTick.CompareTo(b.StartTick);
            if (cmp != 0)
                return cmp;
            cmp = a.Channel.CompareTo(b.Channel);
            return cmp != 0 ? cmp : a.Pitch.CompareTo(b.Pitch);
        });

        return new MidiTrack(trackIndex, trackName, notes);
    }

    internal static uint ReadVlq(ReadOnlySpan<byte> data, ref int pos)
    {
        uint value = 0;
        for (var i = 0; i < 4; i++)
        {
            if (pos >= data.Length)
                throw new ConversionRefusedException("error.midi_damaged");

            var b = data[pos++];
            value = (value << 7) | (uint)(b & 0x7F);
            if ((b & 0x80) == 0)
                return value;
        }

        // More than 4 bytes with continuation bit set is a VLQ overflow per SMF spec.
        throw new ConversionRefusedException("error.midi_damaged");
    }

    internal static string DecodeMetaText(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }
}
