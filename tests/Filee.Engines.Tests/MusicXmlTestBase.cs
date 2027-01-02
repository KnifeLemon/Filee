// Shared MusicXML / MXL test fixtures, conversion helpers and an independent MIDI reader.

using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;

namespace Filee.Engines.Tests;

public abstract class MusicXmlTestBase(EngineFixture fixture)
{
    protected const int Tpq = 960;
    protected readonly EngineFixture fx = fixture;

    protected static string Score(string parts, string partList = "<part-list><score-part id=\"P1\"><part-name>Piano</part-name></score-part></part-list>", string root = "score-partwise")
    {
        return $"""
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE score-partwise PUBLIC "-//Recordare//DTD MusicXML 4.0 Partwise//EN" "http://www.musicxml.org/dtds/partwise.dtd">
<{root} version="4.0">
  {partList}
  {parts}
</{root}>
""";
    }

    protected static string Part(string id, string measures) => $"<part id=\"{id}\">{measures}</part>";

    protected static string Measure(string content, string number = "1") => $"<measure number=\"{number}\">{content}</measure>";

    protected static string Attributes(string divisions, string time = "<time><beats>4</beats><beat-type>4</beat-type></time>", string extra = "") =>
        $"<attributes><divisions>{divisions}</divisions>{time}{extra}</attributes>";

    protected static string Pitch(int pitch)
    {
        const string steps = "CDEFGAB";
        int[] semitones = [0, 2, 4, 5, 7, 9, 11];
        var octave = pitch / 12 - 1;
        var pc = pitch % 12;
        var index = Array.FindLastIndex(semitones, s => s <= pc);
        var alter = pc - semitones[index];
        return $"<pitch><step>{steps[index]}</step>{(alter != 0 ? $"<alter>{alter}</alter>" : "")}<octave>{octave}</octave></pitch>";
    }

    protected static string Note(int pitch, int duration, string voice = "1", string extra = "") =>
        $"<note>{Pitch(pitch)}<duration>{duration}</duration><voice>{voice}</voice>{extra}</note>";

    protected static string Chord(int pitch, int duration, string voice = "1", string extra = "") =>
        $"<note><chord/>{Pitch(pitch)}<duration>{duration}</duration><voice>{voice}</voice>{extra}</note>";

    protected static string Rest(int duration, string voice = "1") =>
        $"<note><rest/><duration>{duration}</duration><voice>{voice}</voice></note>";

    protected static string Container(string rootPath, string mediaType = "application/vnd.recordare.musicxml+xml", string? secondPath = null, string? secondMediaType = null)
    {
        var second = secondPath is null ? "" : $"<rootfile full-path=\"{secondPath}\"{(secondMediaType is null ? "" : $" media-type=\"{secondMediaType}\"")}/>";
        return $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><container><rootfiles><rootfile full-path=\"{rootPath}\" media-type=\"{mediaType}\"/>{second}</rootfiles></container>";
    }

    protected static byte[] MakeZip(params (string Name, string Text)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in entries)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                using var entryStream = entry.Open();
                var bytes = Encoding.UTF8.GetBytes(text);
                entryStream.Write(bytes);
            }
        }
        return stream.ToArray();
    }

    protected static byte[] MakeMxl(string rootName, string xml, string? container = null, params (string Name, string Text)[] extras)
    {
        var entries = new List<(string, string)> { ("META-INF/container.xml", container ?? Container(rootName)), (rootName, xml) };
        entries.AddRange(extras);
        return MakeZip([.. entries]);
    }

    protected async Task<byte[]> ConvertAsync(string name, byte[] content, string target = "mid")
    {
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, name);
        await File.WriteAllBytesAsync(input, content, TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        var errors = string.Join("; ", job.Files.Where(f => f.State == FileState.Failed).Select(f => $"{f.ErrorKey} {f.ErrorDetail}"));
        Assert.True(job.State == JobState.Completed, $"{job.State}: {errors}");
        var output = Assert.Single(job.Outputs);
        return await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
    }

    protected async Task<(string Output, FileResult Result)> ConvertToTargetPathAsync(string name, byte[] content, string target)
    {
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, name);
        await File.WriteAllBytesAsync(input, content, TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return (Assert.Single(job.Outputs), Assert.Single(job.Files));
    }

    protected async Task<FileResult> ExpectRefusedAsync(string name, byte[] content, string expectedKey, string target = "mid")
    {
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, name);
        await File.WriteAllBytesAsync(input, content, TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.Equal(JobState.Failed, job.State);
        var result = Assert.Single(job.Files);
        Assert.Equal(expectedKey, result.ErrorKey);
        return result;
    }

    protected Task<FileResult> ExpectRefusedTextAsync(string name, string content, string expectedKey, string target = "mid") =>
        ExpectRefusedAsync(name, Encoding.UTF8.GetBytes(content), expectedKey, target);

    // ───────────────────────── Independent MIDI reader (does not use MidiFile) ─────────────────────────

    protected static TestMidi ParseMidi(byte[] bytes)
    {
        Assert.True(bytes.Length >= 14);
        Assert.Equal("MThd", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(6, ReadU32(bytes, 4));
        var format = ReadU16(bytes, 8);
        var trackCount = ReadU16(bytes, 10);
        var division = ReadU16(bytes, 12);
        var pos = 14;
        var results = new List<TestNote>();
        var tempos = new List<TestTempo>();
        var timeSignatures = new List<TestTimeSignature>();
        var keySignatures = new List<TestKeySignature>();
        var programs = new List<TestProgram>();
        var trackNames = new List<string?>();
        var seq = 0;

        for (var track = 0; track < trackCount; track++)
        {
            Assert.Equal("MTrk", Encoding.ASCII.GetString(bytes, pos, 4));
            var length = ReadU32(bytes, pos + 4);
            pos += 8;
            var end = pos + (int)length;
            Assert.True(end <= bytes.Length);
            long tick = 0;
            byte running = 0;
            string? trackName = null;
            var eot = false;
            var active = new Dictionary<(int Channel, int Pitch), Queue<(long Start, int Velocity, int Order)>>();
            while (pos < end)
            {
                tick += ReadVlq(bytes, ref pos, end);
                var eventOrder = seq++;
                var first = bytes[pos++];
                byte status;
                if (first < 0x80)
                {
                    Assert.True(running != 0);
                    status = running;
                    pos--;
                }
                else
                {
                    status = first;
                    if (status < 0xF0)
                        running = status;
                }
                if (status == 0xFF)
                {
                    var metaType = bytes[pos++];
                    var len = (int)ReadVlq(bytes, ref pos, end);
                    Assert.True(pos + len <= end);
                    var data = bytes.AsSpan(pos, len);
                    pos += len;
                    switch (metaType)
                    {
                        case 0x2F:
                            Assert.Equal(0, len);
                            eot = true;
                            break;
                        case 0x51:
                            Assert.Equal(3, len);
                            tempos.Add(new TestTempo(tick, (data[0] << 16) | (data[1] << 8) | data[2]));
                            break;
                        case 0x58:
                            Assert.Equal(4, len);
                            timeSignatures.Add(new TestTimeSignature(tick, data[0], 1 << data[1]));
                            break;
                        case 0x59:
                            Assert.Equal(2, len);
                            keySignatures.Add(new TestKeySignature(tick, (sbyte)data[0], data[1] != 0));
                            break;
                        case 0x03:
                            trackName = Encoding.UTF8.GetString(data);
                            break;
                    }
                }
                else if (status is 0xF0 or 0xF7)
                {
                    var len = (int)ReadVlq(bytes, ref pos, end);
                    pos += len;
                }
                else if (status >= 0xF0)
                {
                    throw new InvalidDataException($"unexpected status {status:X2}");
                }
                else
                {
                    var kind = status & 0xF0;
                    var channel = status & 0x0F;
                    if (kind is 0xC0 or 0xD0)
                    {
                        var data1 = bytes[pos++] & 0x7F;
                        if (kind == 0xC0)
                            programs.Add(new TestProgram(track, tick, channel, data1, eventOrder));
                        continue;
                    }
                    var data1Note = bytes[pos++] & 0x7F;
                    var data2 = bytes[pos++] & 0x7F;
                    if (kind == 0x90 && data2 > 0)
                    {
                        var key = (channel, data1Note);
                        if (!active.TryGetValue(key, out var queue))
                            active[key] = queue = new Queue<(long, int, int)>();
                        queue.Enqueue((tick, data2, eventOrder));
                    }
                    else if (kind == 0x80 || (kind == 0x90 && data2 == 0))
                    {
                        var key = (channel, data1Note);
                        Assert.True(active.TryGetValue(key, out var queue) && queue.Count > 0);
                        var (start, velocity, startOrder) = queue.Dequeue();
                        results.Add(new TestNote(track, channel, data1Note, start, tick, velocity, startOrder, eventOrder));
                    }
                }
            }
            Assert.True(eot);
            Assert.Equal(end, pos);
            Assert.All(active.Values, q => Assert.Empty(q));
            trackNames.Add(trackName);
        }
        Assert.Equal(bytes.Length, pos);
        return new TestMidi(format, division, results, tempos, timeSignatures, keySignatures, trackNames, programs);
    }

    private static long ReadVlq(byte[] data, ref int pos, int end)
    {
        long value = 0;
        for (var i = 0; i < 4; i++)
        {
            Assert.True(pos < end);
            var b = data[pos++];
            value = (value << 7) | (uint)(b & 0x7F);
            if ((b & 0x80) == 0)
                return value;
        }
        throw new InvalidDataException("VLQ exceeds 4 bytes");
    }

    private static int ReadU16(byte[] data, int pos) => (data[pos] << 8) | data[pos + 1];

    private static int ReadU32(byte[] data, int pos) =>
        (data[pos] << 24) | (data[pos + 1] << 16) | (data[pos + 2] << 8) | data[pos + 3];

    protected sealed record TestNote(int Track, int Channel, int Pitch, long StartTick, long EndTick, int Velocity, int StartOrder, int EndOrder);

    protected sealed record TestTempo(long Tick, int MicrosecondsPerQuarter);

    protected sealed record TestTimeSignature(long Tick, int Numerator, int Denominator);

    protected sealed record TestKeySignature(long Tick, int Fifths, bool IsMinor);

    protected sealed record TestProgram(int Track, long Tick, int Channel, int Program, int Order);

    protected sealed record TestMidi(
        int Format,
        int TicksPerQuarter,
        IReadOnlyList<TestNote> Notes,
        IReadOnlyList<TestTempo> Tempos,
        IReadOnlyList<TestTimeSignature> TimeSignatures,
        IReadOnlyList<TestKeySignature> KeySignatures,
        IReadOnlyList<string?> TrackNames,
        IReadOnlyList<TestProgram> Programs);

    protected static void AssertNote(TestMidi midi, int track, int pitch, long start, long end, int? channel = null)
    {
        var matches = midi.Notes.Where(n => n.Track == track && n.Pitch == pitch && n.StartTick == start && n.EndTick == end).ToList();
        if (channel is { } expected)
        {
            matches = matches.Where(n => n.Channel == expected).ToList();
        }
        var note = Assert.Single(matches);
        Assert.True(note.EndOrder > note.StartOrder);
    }
}
