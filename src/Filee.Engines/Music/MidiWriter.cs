// Standard MIDI File (SMF, format 1) writer for the built-in music notation engine.
//
// Writes one conductor track (tempo, time and key signatures), one track per MusicXML part, channel
// note events and an End of Track meta event. Outputs are written to a temporary file and moved into
// place, so a failed or cancelled conversion never overwrites or removes an existing file.

using System.Buffers.Binary;
using Filee.Core.Conversion;

namespace Filee.Engines.Music;

/// <summary>One note event for <see cref="MidiWriter"/>.</summary>
/// <param name="Channel">MIDI channel (0–15).</param>
/// <param name="Pitch">MIDI note number (0–127).</param>
/// <param name="StartTick">Absolute note-on tick.</param>
/// <param name="EndTick">Absolute note-off tick (greater than <paramref name="StartTick"/>).</param>
/// <param name="Velocity">Note-on velocity (1–127).</param>
internal readonly record struct MidiNoteEvent(int Channel, int Pitch, long StartTick, long EndTick, int Velocity);

/// <summary>A Set Tempo (0x51) meta event.</summary>
internal readonly record struct MidiTempo(long Tick, int MicrosecondsPerQuarter);

/// <summary>A Time Signature (0x58) meta event.</summary>
internal readonly record struct MidiTimeSignature(long Tick, int Numerator, int Denominator);

/// <summary>A Key Signature (0x59) meta event.</summary>
internal readonly record struct MidiKeySignature(long Tick, int Fifths, bool IsMinor);

/// <summary>A MIDI Program Change (0xC0) event.</summary>
internal readonly record struct MidiProgramChange(long Tick, int Channel, int Program);

/// <summary>One track of note events; <see cref="Name"/> becomes a Track Name (0x03) meta event.</summary>
/// <param name="Name">Track name, written as a UTF-8 Track Name meta event when non-empty.</param>
/// <param name="Notes">Note events played by this track.</param>
/// <param name="ProgramChanges">Optional Program Change events for this track's channels.</param>
internal sealed record MidiPartTrack(string? Name, IReadOnlyList<MidiNoteEvent> Notes, IReadOnlyList<MidiProgramChange>? ProgramChanges = null);

/// <summary>A complete format 1 score ready to serialize.</summary>
internal sealed record MidiScore(
    IReadOnlyList<MidiTempo> Tempos,
    IReadOnlyList<MidiTimeSignature> TimeSignatures,
    IReadOnlyList<MidiKeySignature> KeySignatures,
    IReadOnlyList<MidiPartTrack> Tracks)
{
    public int TrackCount => 1 + Tracks.Count;
}

/// <summary>Writes format 1 Standard MIDI Files without running status.</summary>
internal static class MidiWriter
{
    /// <summary>Ticks per quarter note: 960 divides into common binary, ternary and fifth-based tuplets.</summary>
    public const int TicksPerQuarter = 960;

    private const int MaxVlq = 0x0FFFFFFF;

    /// <summary>Writes <paramref name="score"/> to a temporary file beside <paramref name="outputPath"/> and moves it into place.</summary>
    public static void WriteAtomically(MidiScore score, string outputPath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = Path.Combine(
            string.IsNullOrEmpty(directory) ? "." : directory,
            $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                Write(score, stream, ct);
                stream.Flush();
            }

            ct.ThrowIfCancellationRequested();
            File.Move(tempPath, outputPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (IOException)
            {
                // Best-effort cleanup of the scratch file.
            }
            throw;
        }
    }

    /// <summary>Writes <paramref name="score"/> as a format 1 Standard MIDI File to <paramref name="stream"/>.</summary>
    public static void Write(MidiScore score, Stream stream, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var trackCount = score.TrackCount;
        if (trackCount is < 1 or > ushort.MaxValue)
            throw new ConversionRefusedException("error.musicxml_too_large", $"{trackCount} MIDI tracks");

        Span<byte> header = stackalloc byte[14];
        "MThd"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], 6);
        BinaryPrimitives.WriteUInt16BigEndian(header[8..], 1); // format 1
        BinaryPrimitives.WriteUInt16BigEndian(header[10..], (ushort)trackCount);
        BinaryPrimitives.WriteUInt16BigEndian(header[12..], TicksPerQuarter);
        stream.Write(header);

        var conductor = new List<TrackEvent>();
        var order = 0;
        foreach (var tempo in score.Tempos)
        {
            ct.ThrowIfCancellationRequested();
            if (tempo.Tick < 0 || tempo.MicrosecondsPerQuarter is < 1 or > 0xFFFFFF)
                throw new InvalidOperationException("Invalid MIDI tempo event.");
            byte[] data = [(byte)(tempo.MicrosecondsPerQuarter >> 16), (byte)(tempo.MicrosecondsPerQuarter >> 8), (byte)tempo.MicrosecondsPerQuarter];
            conductor.Add(new TrackEvent(tempo.Tick, 1, order++, Meta(0x51, data)));
        }
        foreach (var time in score.TimeSignatures)
        {
            ct.ThrowIfCancellationRequested();
            if (time.Tick < 0 || time.Numerator is < 1 or > 255 || time.Denominator is < 1 or > 128 || (time.Denominator & (time.Denominator - 1)) != 0)
                throw new InvalidOperationException("Invalid MIDI time signature event.");
            var exponent = System.Numerics.BitOperations.Log2((uint)time.Denominator);
            conductor.Add(new TrackEvent(time.Tick, 1, order++, Meta(0x58, [(byte)time.Numerator, (byte)exponent, 24, 8])));
        }
        foreach (var key in score.KeySignatures)
        {
            ct.ThrowIfCancellationRequested();
            if (key.Tick < 0 || key.Fifths is < -7 or > 7)
                throw new InvalidOperationException("Invalid MIDI key signature event.");
            conductor.Add(new TrackEvent(key.Tick, 1, order++, Meta(0x59, [unchecked((byte)(sbyte)key.Fifths), (byte)(key.IsMinor ? 1 : 0)])));
        }
        WriteTrack(stream, conductor, ct);

        foreach (var track in score.Tracks)
        {
            ct.ThrowIfCancellationRequested();
            var events = new List<TrackEvent>();
            var trackOrder = 0;
            if (!string.IsNullOrWhiteSpace(track.Name))
            {
                var name = System.Text.Encoding.UTF8.GetBytes(track.Name.Trim());
                events.Add(new TrackEvent(0, 0, trackOrder++, Meta(0x03, name)));
            }
            if (track.ProgramChanges is not null)
            {
                foreach (var change in track.ProgramChanges)
                {
                    ct.ThrowIfCancellationRequested();
                    if (change.Channel is < 0 or > 15 || change.Program is < 0 or > 127 || change.Tick < 0)
                        throw new InvalidOperationException("Invalid MIDI program change event.");
                    events.Add(new TrackEvent(change.Tick, 0, trackOrder++, [(byte)(0xC0 | change.Channel), (byte)change.Program]));
                }
            }
            foreach (var note in track.Notes)
            {
                ct.ThrowIfCancellationRequested();
                if (note.Channel is < 0 or > 15 || note.Pitch is < 0 or > 127 || note.Velocity is < 1 or > 127
                    || note.StartTick < 0 || note.EndTick <= note.StartTick)
                    throw new InvalidOperationException("Invalid MIDI note event.");
                events.Add(new TrackEvent(note.StartTick, 2, trackOrder++,
                    [(byte)(0x90 | note.Channel), (byte)note.Pitch, (byte)note.Velocity]));
                events.Add(new TrackEvent(note.EndTick, 1, trackOrder++,
                    [(byte)(0x80 | note.Channel), (byte)note.Pitch, 0]));
            }
            WriteTrack(stream, events, ct);
        }
    }

    private readonly record struct TrackEvent(long Tick, int Priority, int Order, byte[] Bytes);

    private static byte[] Meta(byte type, byte[] data) => [0xFF, type, .. EncodeVlq((uint)data.Length), .. data];

    private static void WriteTrack(Stream output, List<TrackEvent> events, CancellationToken ct)
    {
        var endTick = events.Count == 0 ? 0 : events.Max(e => e.Tick);
        events.Add(new TrackEvent(endTick, 3, int.MaxValue, [0xFF, 0x2F, 0x00]));
        events.Sort((a, b) =>
        {
            var byTick = a.Tick.CompareTo(b.Tick);
            if (byTick != 0)
                return byTick;
            var byPriority = a.Priority.CompareTo(b.Priority);
            return byPriority != 0 ? byPriority : a.Order.CompareTo(b.Order);
        });

        using var body = new MemoryStream();
        long previous = 0;
        foreach (var item in events)
        {
            ct.ThrowIfCancellationRequested();
            var delta = item.Tick - previous;
            if (delta < 0 || delta > MaxVlq)
                throw new ConversionRefusedException("error.musicxml_too_large", $"MIDI event gap of {delta} ticks");
            body.Write(EncodeVlq((uint)delta));
            body.Write(item.Bytes);
            previous = item.Tick;
        }

        if (body.Length > uint.MaxValue)
            throw new ConversionRefusedException("error.musicxml_too_large", $"{body.Length} bytes in one MIDI track");

        output.Write("MTrk"u8);
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)body.Length);
        output.Write(length);
        body.Position = 0;
        body.CopyTo(output);
    }

    private static byte[] EncodeVlq(uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        var count = 0;
        buffer[count++] = (byte)(value & 0x7F);
        while ((value >>= 7) > 0)
            buffer[count++] = (byte)((value & 0x7F) | 0x80);
        var result = new byte[count];
        for (var i = 0; i < count; i++)
            result[i] = buffer[count - 1 - i];
        return result;
    }
}
