// MusicXML (.musicxml) and compressed MusicXML (.mxl) → MIDI (.mid) conversion tests.
// Every score and MXL package is generated in memory; MIDI events are read back with an independent parser
// in this test file, so the assertions cover pitches, starts, ends, channels, tempos and event order rather
// than just the output file existing.

using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Music;

namespace Filee.Engines.Tests;

public class MusicXmlToMidiTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const int Tpq = 960;

    private static string Score(string parts, string partList = "<part-list><score-part id=\"P1\"><part-name>Piano</part-name></score-part></part-list>", string root = "score-partwise")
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

    private static string Part(string id, string measures) => $"<part id=\"{id}\">{measures}</part>";

    private static string Measure(string content, string number = "1") => $"<measure number=\"{number}\">{content}</measure>";

    private static string Attributes(string divisions, string time = "<time><beats>4</beats><beat-type>4</beat-type></time>", string extra = "") =>
        $"<attributes><divisions>{divisions}</divisions>{time}{extra}</attributes>";

    private static string Pitch(int pitch)
    {
        const string steps = "CDEFGAB";
        int[] semitones = [0, 2, 4, 5, 7, 9, 11];
        var octave = pitch / 12 - 1;
        var pc = pitch % 12;
        var index = Array.FindLastIndex(semitones, s => s <= pc);
        var alter = pc - semitones[index];
        return $"<pitch><step>{steps[index]}</step>{(alter != 0 ? $"<alter>{alter}</alter>" : "")}<octave>{octave}</octave></pitch>";
    }

    private static string Note(int pitch, int duration, string voice = "1", string extra = "") =>
        $"<note>{Pitch(pitch)}<duration>{duration}</duration><voice>{voice}</voice>{extra}</note>";

    private static string Chord(int pitch, int duration, string voice = "1", string extra = "") =>
        $"<note><chord/>{Pitch(pitch)}<duration>{duration}</duration><voice>{voice}</voice>{extra}</note>";

    private static string Rest(int duration, string voice = "1") =>
        $"<note><rest/><duration>{duration}</duration><voice>{voice}</voice></note>";

    private static string Container(string rootPath, string mediaType = "application/vnd.recordare.musicxml+xml", string? secondPath = null, string? secondMediaType = null)
    {
        var second = secondPath is null ? "" : $"<rootfile full-path=\"{secondPath}\"{(secondMediaType is null ? "" : $" media-type=\"{secondMediaType}\"")}/>";
        return $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><container><rootfiles><rootfile full-path=\"{rootPath}\" media-type=\"{mediaType}\"/>{second}</rootfiles></container>";
    }

    private static byte[] MakeZip(params (string Name, string Text)[] entries)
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

    private static byte[] MakeMxl(string rootName, string xml, string? container = null, params (string Name, string Text)[] extras)
    {
        var entries = new List<(string, string)> { ("META-INF/container.xml", container ?? Container(rootName)), (rootName, xml) };
        entries.AddRange(extras);
        return MakeZip([.. entries]);
    }

    private async Task<byte[]> ConvertAsync(string name, byte[] content)
    {
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, name);
        await File.WriteAllBytesAsync(input, content, TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "mid" });
        var errors = string.Join("; ", job.Files.Where(f => f.State == FileState.Failed).Select(f => $"{f.ErrorKey} {f.ErrorDetail}"));
        Assert.True(job.State == JobState.Completed, $"{job.State}: {errors}");
        var output = Assert.Single(job.Outputs);
        Assert.Equal(".mid", Path.GetExtension(output));
        return await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
    }

    private async Task<FileResult> ExpectRefusedAsync(string name, byte[] content, string expectedKey)
    {
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, name);
        await File.WriteAllBytesAsync(input, content, TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "mid" });
        Assert.Equal(JobState.Failed, job.State);
        var result = Assert.Single(job.Files);
        Assert.Equal(expectedKey, result.ErrorKey);
        return result;
    }

    private Task<FileResult> ExpectRefusedTextAsync(string name, string content, string expectedKey) =>
        ExpectRefusedAsync(name, Encoding.UTF8.GetBytes(content), expectedKey);

    // ───────────────────────── Independent MIDI reader (does not use MidiFile) ─────────────────────────

    private static TestMidi ParseMidi(byte[] bytes)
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
                        pos++;
                        continue;
                    }
                    var data1 = bytes[pos++] & 0x7F;
                    var data2 = bytes[pos++] & 0x7F;
                    if (kind == 0x90 && data2 > 0)
                    {
                        var key = (channel, data1);
                        if (!active.TryGetValue(key, out var queue))
                            active[key] = queue = new Queue<(long, int, int)>();
                        queue.Enqueue((tick, data2, eventOrder));
                    }
                    else if (kind == 0x80 || (kind == 0x90 && data2 == 0))
                    {
                        var key = (channel, data1);
                        Assert.True(active.TryGetValue(key, out var queue) && queue.Count > 0);
                        var (start, velocity, startOrder) = queue.Dequeue();
                        results.Add(new TestNote(track, channel, data1, start, tick, velocity, startOrder, eventOrder));
                    }
                }
            }
            Assert.True(eot);
            Assert.Equal(end, pos);
            Assert.All(active.Values, q => Assert.Empty(q));
            trackNames.Add(trackName);
        }
        Assert.Equal(bytes.Length, pos);
        return new TestMidi(format, division, results, tempos, timeSignatures, keySignatures, trackNames);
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

    private sealed record TestNote(int Track, int Channel, int Pitch, long StartTick, long EndTick, int Velocity, int StartOrder, int EndOrder);

    private sealed record TestTempo(long Tick, int MicrosecondsPerQuarter);

    private sealed record TestTimeSignature(long Tick, int Numerator, int Denominator);

    private sealed record TestKeySignature(long Tick, int Fifths, bool IsMinor);

    private sealed record TestMidi(
        int Format,
        int TicksPerQuarter,
        IReadOnlyList<TestNote> Notes,
        IReadOnlyList<TestTempo> Tempos,
        IReadOnlyList<TestTimeSignature> TimeSignatures,
        IReadOnlyList<TestKeySignature> KeySignatures,
        IReadOnlyList<string?> TrackNames);

    private static void AssertNote(TestMidi midi, int track, int pitch, long start, long end, int? channel = null)
    {
        var matches = midi.Notes.Where(n => n.Track == track && n.Pitch == pitch && n.StartTick == start && n.EndTick == end).ToList();
        if (channel is { } expected)
        {
            matches = matches.Where(n => n.Channel == expected).ToList();
        }
        var note = Assert.Single(matches);
        Assert.True(note.EndOrder > note.StartOrder);
    }

    // ───────────────────────── Core conversion tests ─────────────────────────

    [Fact]
    public async Task Single_part_notes_rest_tempo_and_doctype_are_converted()
    {
        var xml = Score(Part("P1", Measure(
            Attributes("4") +
            """
            <direction placement="above"><direction-type><metronome><beat-unit>quarter</beat-unit><per-minute>120</per-minute></metronome></direction-type><sound tempo="120"/></direction>
            """ +
            Note(60, 4) + Rest(4) + Note(62, 4) + Note(64, 4))));

        var midi = ParseMidi(await ConvertAsync("simple.musicxml", Encoding.UTF8.GetBytes(xml)));

        Assert.Equal(1, midi.Format);
        Assert.Equal(Tpq, midi.TicksPerQuarter);
        Assert.Equal(2, midi.TrackNames.Count);
        Assert.Equal("Piano", midi.TrackNames[1]);
        Assert.Equal([new TestTempo(0, 500000)], midi.Tempos);
        Assert.Equal([new TestTimeSignature(0, 4, 4)], midi.TimeSignatures);
        Assert.Equal(3, midi.Notes.Count);
        AssertNote(midi, 1, 60, 0, 960, channel: 0);
        AssertNote(midi, 1, 62, 1920, 2880, channel: 0);
        AssertNote(midi, 1, 64, 2880, 3840, channel: 0);
        Assert.DoesNotContain(midi.Notes, n => n.StartTick >= 960 && n.EndTick <= 1920);
    }

    [Fact]
    public async Task Chords_share_start_and_do_not_advance_the_cursor()
    {
        var xml = Score(Part("P1", Measure(
            Attributes("4") +
            Note(60, 8) + Chord(64, 8) + Chord(67, 8) + Note(62, 4))));
        var midi = ParseMidi(await ConvertAsync("chord.musicxml", Encoding.UTF8.GetBytes(xml)));

        Assert.Equal(4, midi.Notes.Count);
        AssertNote(midi, 1, 60, 0, 1920);
        AssertNote(midi, 1, 64, 0, 1920);
        AssertNote(midi, 1, 67, 0, 1920);
        AssertNote(midi, 1, 62, 1920, 2880);
        Assert.Single(midi.Notes.Select(n => n.Channel).Distinct());
    }

    [Fact]
    public async Task Backup_and_forward_keep_voices_on_independent_timelines()
    {
        var xml = Score(Part("P1", Measure(
            Attributes("4") +
            Note(60, 4, "1") + Note(62, 4, "1") + Note(64, 4, "1") + Note(65, 4, "1") +
            "<backup><duration>16</duration></backup>" +
            Note(67, 8, "2") + "<forward><duration>4</duration></forward>" + Note(69, 4, "2"))));
        var midi = ParseMidi(await ConvertAsync("voices.musicxml", Encoding.UTF8.GetBytes(xml)));

        Assert.Equal(6, midi.Notes.Count);
        AssertNote(midi, 1, 60, 0, 960, channel: 0);
        AssertNote(midi, 1, 62, 960, 1920, channel: 0);
        AssertNote(midi, 1, 64, 1920, 2880, channel: 0);
        AssertNote(midi, 1, 65, 2880, 3840, channel: 0);
        AssertNote(midi, 1, 67, 0, 1920, channel: 1);
        AssertNote(midi, 1, 69, 2880, 3840, channel: 1);
        Assert.DoesNotContain(midi.Notes, n => n.Pitch == 69 && n.StartTick < 2880);
    }

    [Fact]
    public async Task Multiple_parts_share_the_score_origin_and_align_by_measure()
    {
        var parts =
            Part("P1", Measure(Attributes("4") + Note(60, 16)) + Measure(Note(62, 4), "2")) +
            Part("P2", Measure(Attributes("2") + Note(64, 2)) + Measure(Note(67, 2), "2"));
        var xml = Score(parts, "<part-list><score-part id=\"P1\"><part-name>Upper</part-name></score-part><score-part id=\"P2\"><part-name>Lower</part-name></score-part></part-list>");
        var midi = ParseMidi(await ConvertAsync("parts.musicxml", Encoding.UTF8.GetBytes(xml)));

        Assert.Equal(3, midi.TrackNames.Count);
        Assert.Equal(["Upper", "Lower"], midi.TrackNames.Skip(1));
        AssertNote(midi, 1, 60, 0, 3840, channel: 0);
        AssertNote(midi, 1, 62, 3840, 4800, channel: 0);
        AssertNote(midi, 2, 64, 0, 960, channel: 1);
        AssertNote(midi, 2, 67, 3840, 4800, channel: 1);
    }

    [Fact]
    public async Task Divisions_changes_keep_exact_quarter_note_positions()
    {
        var measures =
            Measure(
                Attributes("4") + Note(60, 4) +
                "<attributes><divisions>8</divisions></attributes>" +
                Note(62, 8) + Note(64, 4)) +
            Measure(Attributes("3", extra: "") + Note(65, 2), "2") +
            Measure(Note(67, 3), "3");
        var xml = Score(Part("P1", measures));
        var midi = ParseMidi(await ConvertAsync("divisions.musicxml", Encoding.UTF8.GetBytes(xml)));

        AssertNote(midi, 1, 60, 0, 960);
        AssertNote(midi, 1, 62, 960, 1920);
        AssertNote(midi, 1, 64, 1920, 2400);
        AssertNote(midi, 1, 65, 2400, 3040);
        AssertNote(midi, 1, 67, 3040, 4000);
    }

    [Fact]
    public async Task Ties_across_measures_form_one_sustained_note_without_retriggering()
    {
        var measures =
            Measure(Attributes("4") + Note(60, 8, extra: "<tie type=\"start\"/>") + Note(60, 4, extra: "<tie type=\"stop\"/><tie type=\"start\"/>")) +
            Measure(Note(60, 4, extra: "<tie type=\"stop\"/>") + Note(62, 4), "2");
        var xml = Score(Part("P1", measures));
        var midi = ParseMidi(await ConvertAsync("ties.musicxml", Encoding.UTF8.GetBytes(xml)));

        Assert.Equal(2, midi.Notes.Count);
        AssertNote(midi, 1, 60, 0, 3840);
        AssertNote(midi, 1, 62, 3840, 4800);
        var sustain = midi.Notes.Single(n => n.Pitch == 60);
        Assert.True(sustain.StartOrder < sustain.EndOrder);
        Assert.DoesNotContain(midi.Notes, n => n.Pitch == 60 && n.StartTick is 1920 or 2880);
    }

    [Fact]
    public async Task Ties_do_not_cross_voices_or_parts()
    {
        var xml = Score(Part("P1", Measure(
            Attributes("4") +
            Note(60, 8, "1", "<tie type=\"start\"/>") + Note(60, 8, "1", "<tie type=\"stop\"/>") +
            "<backup><duration>16</duration></backup>" +
            Note(60, 16, "2", "<tie type=\"start\"/>"))));
        var midi = ParseMidi(await ConvertAsync("ties-voices.musicxml", Encoding.UTF8.GetBytes(xml)));

        Assert.Equal(2, midi.Notes.Count);
        AssertNote(midi, 1, 60, 0, 3840, channel: 0);
        AssertNote(midi, 1, 60, 0, 3840, channel: 1);
    }

    [Fact]
    public async Task Huge_time_gaps_are_refused_instead_of_writing_invalid_vlq()
    {
        var xml = Score(Part("P1", Measure(Attributes("1") + Note(60, 1_000_000_000))));
        await ExpectRefusedTextAsync("huge-gap.musicxml", xml, "error.musicxml_too_large");
    }

    [Fact]
    public async Task A_zip_entry_with_an_escaping_path_is_refused()
    {
        var xml = Score(Part("P1", Measure(Attributes("4") + Note(60, 4))));
        var package = MakeZip(("META-INF/container.xml", Container("score.xml")), ("score.xml", xml), ("../outside.txt", "x"));
        await ExpectRefusedAsync("unsafe-entry.mxl", package, "error.musicxml_invalid");
    }

    [Fact]
    public async Task Adjacent_same_pitch_notes_release_before_the_next_note_on()
    {
        var xml = Score(Part("P1", Measure(Attributes("4") + Note(60, 4) + Note(60, 4))));
        var midi = ParseMidi(await ConvertAsync("repeat.musicxml", Encoding.UTF8.GetBytes(xml)));

        var notes = midi.Notes.OrderBy(n => n.StartTick).ToList();
        Assert.Equal(2, notes.Count);
        Assert.Equal(0, notes[0].StartTick);
        Assert.Equal(960, notes[0].EndTick);
        Assert.Equal(960, notes[1].StartTick);
        Assert.Equal(1920, notes[1].EndTick);
        Assert.True(notes[0].EndOrder < notes[1].StartOrder);
    }

    [Fact]
    public async Task Metronome_tempo_uses_the_beat_unit_and_tempo_changes_keep_their_tick()
    {
        var measures =
            Measure(Attributes("4") + "<direction><sound tempo=\"90\"/></direction>" + Note(60, 16)) +
            Measure(
                """
                <direction><direction-type><metronome><beat-unit>half</beat-unit><per-minute>60</per-minute></metronome></direction-type></direction>
                """ + Note(62, 16), "2");
        var xml = Score(Part("P1", measures));
        var midi = ParseMidi(await ConvertAsync("tempo.musicxml", Encoding.UTF8.GetBytes(xml)));

        Assert.Equal([new TestTempo(0, 666667), new TestTempo(3840, 500000)], midi.Tempos);
    }

    [Fact]
    public async Task Fractions_do_not_accumulate_rounding_error_across_many_notes()
    {
        var notes = string.Concat(Enumerable.Repeat(Note(60, 1), 70));
        var xml = Score(Part("P1", Measure(Attributes("7") + notes)));
        var midi = ParseMidi(await ConvertAsync("fractions.musicxml", Encoding.UTF8.GetBytes(xml)));

        Assert.Equal(70, midi.Notes.Count);
        var ordered = midi.Notes.OrderBy(n => n.StartTick).ToList();
        Assert.Equal(0, ordered[0].StartTick);
        Assert.Equal(960, ordered[6].EndTick);
        Assert.Equal(9600, ordered[^1].EndTick);
        Assert.True(ordered.Zip(ordered.Skip(1)).All(pair => pair.First.EndTick <= pair.Second.EndTick));
    }

    [Theory]
    [InlineData("<transpose number=\"1\"><chromatic>2</chromatic></transpose>")]
    [InlineData("<transpose><chromatic>0</chromatic><double/></transpose>")]
    public async Task Unsupported_transpose_forms_are_refused(string transpose)
    {
        var xml = Score(Part("P1", Measure(Attributes("4", extra: transpose) + Note(60, 4))));
        await ExpectRefusedTextAsync("unsupported-transpose.musicxml", xml, "error.musicxml_unsupported");
    }

    [Fact]
    public void Modal_key_signatures_do_not_emit_a_wrong_major_or_minor_meta()
    {
        var xml = Score(Part("P1", Measure(
            Attributes("4", extra: "<key><fifths>0</fifths><mode>dorian</mode></key>") + Note(60, 4))));
        var path = Path.Combine(fx.NewFolder(), "modal.musicxml");
        File.WriteAllText(path, xml);
        var score = MusicXmlToMidi.Read(path, "musicxml", MusicXmlLimits.Default, TestContext.Current.CancellationToken, out var simplified);
        Assert.True(simplified);
        Assert.Empty(score.KeySignatures);
        Assert.Equal(60, Assert.Single(Assert.Single(score.Tracks).Notes).Pitch);
    }

    [Fact]
    public async Task Transposition_changes_the_sounding_pitch()
    {
        var xml = Score(Part("P1", Measure(
            Attributes("4", extra: "<transpose><diatonic>-1</diatonic><chromatic>-2</chromatic><octave-change>0</octave-change></transpose>") + Note(74, 4))));
        var midi = ParseMidi(await ConvertAsync("transpose.musicxml", Encoding.UTF8.GetBytes(xml)));
        AssertNote(midi, 1, 72, 0, 960);
    }

    [Fact]
    public async Task Compressed_mxl_has_the_same_musical_events_as_uncompressed_musicxml()
    {
        var xml = Score(Part("P1", Measure(
            Attributes("4") +
            """
            <direction><sound tempo="90"/></direction>
            """ + Note(60, 4) + Rest(4) + Note(64, 4) + Note(67, 4))));
        var plain = await ConvertAsync("same.musicxml", Encoding.UTF8.GetBytes(xml));
        var mxl = MakeMxl("score.xml", xml, Container("score.xml", secondPath: "score.pdf", secondMediaType: "application/pdf"), ("score.pdf", "%PDF-1.7"));
        var compressed = await ConvertAsync("same.mxl", mxl);
        var first = ParseMidi(plain);
        var second = ParseMidi(compressed);

        Assert.Equal(first.Notes, second.Notes);
        Assert.Equal(first.Tempos, second.Tempos);
        Assert.Equal(first.TimeSignatures, second.TimeSignatures);
    }

    [Fact]
    public async Task Grace_notes_and_dynamics_are_skipped_with_a_notice()
    {
        var xml = Score(Part("P1", Measure(
            Attributes("4") +
            "<note><grace/><pitch><step>C</step><octave>5</octave></pitch><voice>1</voice><type>eighth</type></note>" +
            "<direction><direction-type><dynamics><f/></dynamics></direction-type></direction>" +
            Note(60, 4) + Note(62, 4))));
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, "simplified.musicxml");
        await File.WriteAllTextAsync(input, xml, TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "mid" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var midi = ParseMidi(await File.ReadAllBytesAsync(Assert.Single(job.Outputs), TestContext.Current.CancellationToken));
        Assert.Equal(2, midi.Notes.Count);
        Assert.DoesNotContain(midi.Notes, n => n.Pitch == 72);
        Assert.Equal("notice.musicxml_simplified", Assert.Single(job.Files).NoticeKey);
    }

    [Fact]
    public void Planner_offers_only_direct_musicxml_and_mxl_to_midi_edges()
    {
        var planner = fx.Catalog.CreatePlanner();
        Assert.Equal("midi", Assert.Single(planner.Plan("musicxml", "mid")!.Steps).Converter.Id);
        Assert.Equal("midi", Assert.Single(planner.Plan("mxl", "mid")!.Steps).Converter.Id);
        Assert.Null(planner.Plan("mxl", "musicxml"));
        Assert.Null(planner.Plan("musicxml", "musicxml"));
        Assert.Null(planner.Plan("mxl", "mp3"));
        Assert.Null(planner.Plan("musicxml", "mp3"));
    }

    // ───────────────────────── Refusal and safety tests ─────────────────────────

    [Fact]
    public async Task Malformed_and_non_musicxml_files_are_refused()
    {
        await ExpectRefusedTextAsync("broken.musicxml", "<score-partwise><part-list>", "error.musicxml_invalid");
        await ExpectRefusedTextAsync("other.musicxml", "<not-music><x/></not-music>", "error.musicxml_invalid");
        await ExpectRefusedTextAsync("timewise.musicxml", Score("<part id=\"P1\"><measure number=\"1\"/></part>", root: "score-timewise"), "error.musicxml_unsupported");
    }

    [Theory]
    [InlineData("divisions", "<attributes><divisions>0</divisions></attributes><note><pitch><step>C</step><octave>4</octave></pitch><duration>1</duration></note>")]
    [InlineData("duration", "<attributes><divisions>4</divisions></attributes><note><pitch><step>C</step><octave>4</octave></pitch><duration>-4</duration></note>")]
    [InlineData("pitch", "<attributes><divisions>4</divisions></attributes><note><pitch><step>H</step><octave>4</octave></pitch><duration>4</duration></note>")]
    [InlineData("octave", "<attributes><divisions>4</divisions></attributes><note><pitch><step>C</step><octave>10</octave></pitch><duration>4</duration></note>")]
    [InlineData("chord", "<attributes><divisions>4</divisions></attributes><note><chord/><pitch><step>E</step><octave>4</octave></pitch><duration>4</duration></note>")]
    [InlineData("chord-longer", "<attributes><divisions>4</divisions></attributes><note><pitch><step>C</step><octave>4</octave></pitch><duration>4</duration></note><note><chord/><pitch><step>E</step><octave>4</octave></pitch><duration>8</duration></note>")]
    [InlineData("backup", "<attributes><divisions>4</divisions></attributes><note><pitch><step>C</step><octave>4</octave></pitch><duration>4</duration></note><backup><duration>8</duration></backup>")]
    public async Task Invalid_music_values_are_refused(string name, string measure)
    {
        await ExpectRefusedTextAsync($"bad-{name}.musicxml", Score(Part("P1", Measure(measure))), "error.musicxml_invalid");
    }

    [Fact]
    public async Task Simple_repeats_and_first_second_endings_expand_in_playback_order()
    {
        var xml = Score(Part("P1",
            Measure(Attributes("4") + "<barline location=\"left\"><repeat direction=\"forward\"/></barline>" + Note(60, 4), "1") +
            Measure("<barline location=\"left\"><ending number=\"1\" type=\"start\"/></barline>" + Note(62, 4) +
                "<barline location=\"right\"><ending number=\"1\" type=\"stop\"/><repeat direction=\"backward\"/></barline>", "2") +
            Measure("<barline location=\"left\"><ending number=\"2\" type=\"start\"/></barline>" + Note(64, 4) +
                "<barline location=\"right\"><ending number=\"2\" type=\"stop\"/></barline>", "3")));
        var path = Path.Combine(fx.NewFolder(), "repeat-endings.musicxml");
        await File.WriteAllTextAsync(path, xml, TestContext.Current.CancellationToken);
        var score = MusicXmlToMidi.Read(path, "musicxml", MusicXmlLimits.Default, TestContext.Current.CancellationToken, out var simplified);
        Assert.False(simplified);
        var notes = Assert.Single(score.Tracks).Notes;
        Assert.Equal([(60, 0L, 960L), (62, 960, 1920), (60, 1920, 2880), (64, 2880, 3840)], notes.Select(n => (n.Pitch, n.StartTick, n.EndTick)));
    }

    // F = forward repeat, B = backward repeat, 1 / 2 / 12 / 3 = the endings a measure stands in; the measures are pitches 60, 61, ...
    [Theory]
    [InlineData("F,1B,2B,3", new[] { 60, 61, 60, 62, 60, 63 }, false)] // three endings, three passes
    [InlineData("F,12B,3", new[] { 60, 61, 60, 61, 60, 62 }, false)]
    [InlineData("F,B,-,B", new[] { 60, 61, 60, 61, 62, 63, 62, 63 }, false)] // the second repeat goes back to where the first one ended
    [InlineData("F,1B,2,-,B", new[] { 60, 61, 60, 62, 63, 64, 63, 64 }, false)]
    [InlineData("-,B,-", new[] { 60, 61, 60, 61, 62 }, false)]
    [InlineData("F,1B,4,-", new[] { 60, 61, 62, 63 }, true)] // no pass 2 or 3: played once rather than leaving music out
    public async Task Repeats_play_every_measure(string layout, int[] expected, bool noticed)
    {
        var measures = string.Concat(layout.Split(',').Select((marks, m) =>
        {
            var numbers = string.Join(",", marks.Where(char.IsDigit));
            var left = (marks.Contains('F') ? "<repeat direction=\"forward\"/>" : "") + (numbers.Length > 0 ? $"<ending number=\"{numbers}\" type=\"start\"/>" : "");
            var right = (numbers.Length > 0 ? $"<ending number=\"{numbers}\" type=\"stop\"/>" : "") + (marks.Contains('B') ? "<repeat direction=\"backward\"/>" : "");
            return Measure((m == 0 ? Attributes("4") : "") + $"<barline location=\"left\">{left}</barline>" + Note(60 + m, 4)
                + $"<barline location=\"right\">{right}</barline>", $"{m + 1}");
        }));
        var path = Path.Combine(fx.NewFolder(), "repeats.musicxml");
        await File.WriteAllTextAsync(path, Score(Part("P1", measures)), TestContext.Current.CancellationToken);

        var score = MusicXmlToMidi.Read(path, "musicxml", MusicXmlLimits.Default, TestContext.Current.CancellationToken, out var simplified);

        Assert.Equal(expected, Assert.Single(score.Tracks).Notes.OrderBy(n => n.StartTick).Select(n => n.Pitch));
        Assert.Equal(noticed, simplified);
    }

    [Fact]
    public async Task Conflicting_part_repeat_markers_play_once_with_a_notice()
    {
        var xml = Score(
            Part("P1", Measure(Attributes("4") + "<barline><repeat direction=\"backward\" times=\"2\"/></barline>" + Note(60, 4))) +
            Part("P2", Measure(Attributes("4") + "<barline><repeat direction=\"backward\" times=\"3\"/></barline>" + Note(64, 4))),
            partList: "<part-list><score-part id=\"P1\"><part-name>One</part-name></score-part><score-part id=\"P2\"><part-name>Two</part-name></score-part></part-list>");
        var path = Path.Combine(fx.NewFolder(), "repeat-parts.musicxml");
        await File.WriteAllTextAsync(path, xml, TestContext.Current.CancellationToken);
        var score = MusicXmlToMidi.Read(path, "musicxml", MusicXmlLimits.Default, TestContext.Current.CancellationToken, out var simplified);
        Assert.True(simplified);
        Assert.Equal(2, score.Tracks.Sum(t => t.Notes.Count));
        Assert.Single(score.Tracks[0].Notes);
    }

    [Fact]
    public void Repeat_expansion_budget_is_enforced_while_playing()
    {
        var xml = Score(Part("P1",
            Measure(Attributes("4") + "<barline><repeat direction=\"forward\"/></barline>" + Note(60, 4)) +
            Measure("<barline><repeat direction=\"backward\"/></barline>" + Note(62, 4))));
        var path = Path.Combine(fx.NewFolder(), "repeat-budget.musicxml");
        File.WriteAllText(path, xml);
        var ex = Assert.Throws<ConversionRefusedException>(() =>
            MusicXmlToMidi.Read(path, "musicxml", new MusicXmlLimits { MaxPlayedMeasures = 3 }, TestContext.Current.CancellationToken, out _));
        Assert.Equal("error.musicxml_too_large", ex.ErrorKey);
    }

    [Fact]
    public async Task Unpitched_notes_and_jumps_are_left_out_with_a_notice()
    {
        var xml = Score(Part("P1", Measure(
            Attributes("4") +
            "<note><unpitched><display-step>E</display-step><display-octave>4</display-octave></unpitched><duration>4</duration><voice>1</voice></note>" +
            "<direction><sound dacapo=\"yes\"/></direction>" +
            Note(60, 4))));
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, "unpitched-jump.musicxml");
        await File.WriteAllTextAsync(input, xml, TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "mid" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        Assert.Equal("notice.musicxml_simplified", Assert.Single(job.Files).NoticeKey);
        var midi = ParseMidi(await File.ReadAllBytesAsync(Assert.Single(job.Outputs), TestContext.Current.CancellationToken));
        AssertNote(midi, 1, 60, 960, 1920);
    }

    [Fact]
    public async Task Transposed_parts_keep_concert_key_signatures_and_sounding_pitches()
    {
        var xml = Score(
            Part("P1", Measure(Attributes("4", extra: "<key><fifths>0</fifths><mode>major</mode></key>") + Note(72, 4))) +
            Part("P2", Measure(Attributes("4", extra: "<key><fifths>2</fifths><mode>major</mode></key><transpose><diatonic>1</diatonic><chromatic>-2</chromatic></transpose>") + Note(74, 4))),
            partList: "<part-list><score-part id=\"P1\"><part-name>Flute</part-name></score-part><score-part id=\"P2\"><part-name>Clarinet</part-name></score-part></part-list>");
        var midi = ParseMidi(await ConvertAsync("transposed-parts.musicxml", Encoding.UTF8.GetBytes(xml)));
        Assert.Equal([new TestKeySignature(0, 0, false)], midi.KeySignatures);
        AssertNote(midi, 1, 72, 0, 960);
        AssertNote(midi, 2, 72, 0, 960);
    }

    [Fact]
    public async Task More_than_15_voices_share_a_part_channel()
    {
        var notes = string.Concat(Enumerable.Range(0, 16).Select(i => Note(48 + i, 4, voice: (i + 1).ToString())));
        var xml = Score(Part("P1", Measure(Attributes("4") + notes)));
        var midi = ParseMidi(await ConvertAsync("many-voices.musicxml", Encoding.UTF8.GetBytes(xml)));
        Assert.Equal(16, midi.Notes.Count);
        Assert.Single(midi.Notes.Select(n => n.Channel).Distinct());
        Assert.Equal(Enumerable.Range(48, 16), midi.Notes.OrderBy(n => n.StartTick).Select(n => n.Pitch));
    }

    [Fact]
    public async Task Empty_scores_are_refused()
    {
        await ExpectRefusedTextAsync("empty.musicxml", Score(Part("P1", Measure(Attributes("4") + Rest(16)))), "error.musicxml_empty");
    }

    [Fact]
    public async Task Xml_depth_and_document_budget_are_bounded()
    {
        var open = "<score-partwise version=\"4.0\"><part-list/><x>";
        var nested = string.Concat(Enumerable.Repeat("<x>", 1100)) + string.Concat(Enumerable.Repeat("</x>", 1100));
        await ExpectRefusedTextAsync("deep.musicxml", open + nested + "</score-partwise>", "error.document_too_large");

        var dir = fx.NewFolder();
        var bigXml = Score(Part("P1", Measure(Attributes("4") + Note(60, 4))), partList: "<part-list><score-part id=\"P1\"><part-name>" + new string('x', 4096) + "</part-name></score-part></part-list>");
        var path = Path.Combine(dir, "big.mxl");
        await File.WriteAllBytesAsync(path, MakeMxl("score.xml", bigXml), TestContext.Current.CancellationToken);
        var ex = Assert.Throws<ConversionRefusedException>(() =>
            MusicXmlToMidi.Read(path, "mxl", new MusicXmlLimits { MaxXmlBytes = 1024 }, TestContext.Current.CancellationToken, out _));
        Assert.Equal("error.document_too_large", ex.ErrorKey);
    }

    [Fact]
    public async Task External_entities_are_not_resolved()
    {
        var secret = Path.Combine(fx.NewFolder(), "secret.txt");
        await File.WriteAllTextAsync(secret, "TOP-SECRET-CONTENT", TestContext.Current.CancellationToken);
        var xml = $"""
<?xml version="1.0"?>
<!DOCTYPE score-partwise [<!ENTITY xxe SYSTEM "file:///{secret.Replace('\\', '/')}">]>
<score-partwise version="4.0"><part-list><score-part id="P1"><part-name>&xxe;</part-name></score-part></part-list><part id="P1"><measure number="1"><attributes><divisions>4</divisions></attributes><note><pitch><step>C</step><octave>4</octave></pitch><duration>4</duration></note></measure></part></score-partwise>
""";
        var result = await ExpectRefusedTextAsync("xxe.musicxml", xml, "error.musicxml_invalid");
        Assert.DoesNotContain("TOP-SECRET-CONTENT", result.ErrorDetail ?? "");
    }

    [Theory]
    [InlineData("missing-container")]
    [InlineData("missing-root")]
    [InlineData("unsafe-root")]
    [InlineData("duplicate")]
    [InlineData("ambiguous")]
    [InlineData("bad-first-root")]
    [InlineData("bad-zip")]
    public async Task Invalid_mxl_packages_are_refused(string kind)
    {
        var xml = Score(Part("P1", Measure(Attributes("4") + Note(60, 4))));
        byte[] package = kind switch
        {
            "missing-container" => MakeZip(("score.xml", xml)),
            "missing-root" => MakeMxl("score.xml", xml, Container("other.xml")),
            "unsafe-root" => MakeMxl("score.xml", xml, Container("../outside.musicxml")),
            "duplicate" => MakeZip(
                ("META-INF/container.xml", Container("score.xml")),
                ("score.xml", xml),
                ("score.xml", xml)),
            "ambiguous" => MakeMxl("score.xml", xml, Container("score.xml", secondPath: "other.xml", secondMediaType: "application/vnd.recordare.musicxml+xml"), ("other.xml", xml)),
            "bad-first-root" => MakeMxl("score.xml", xml, Container("cover.pdf", "application/pdf", "score.xml", "application/vnd.recordare.musicxml+xml"), ("cover.pdf", "%PDF-1.7")),
            "bad-zip" => Encoding.UTF8.GetBytes("this is not a zip package"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        await ExpectRefusedAsync($"bad-{kind}.mxl", package, "error.musicxml_invalid");
    }

    [Fact]
    public async Task Failed_conversion_leaves_existing_output_untouched()
    {
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, "broken.mxl");
        var output = Path.Combine(dir, "broken.mid");
        await File.WriteAllBytesAsync(input, MakeZip(("not-music.xml", "x")), TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(output, "EXISTING-CONTENT"u8.ToArray(), TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "mid", Output = { Conflict = ConflictPolicy.Overwrite } });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("EXISTING-CONTENT", await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(Directory.EnumerateFiles(dir), path => path.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public void Resource_limits_refuse_oversized_music()
    {
        var dir = fx.NewFolder();
        var xml = Score(Part("P1", Measure(Attributes("4") + Note(60, 4) + Note(62, 4))));
        var path = Path.Combine(dir, "limits.musicxml");
        File.WriteAllText(path, xml);
        var ex = Assert.Throws<ConversionRefusedException>(() =>
            MusicXmlToMidi.Read(path, "musicxml", new MusicXmlLimits { MaxNotes = 1 }, TestContext.Current.CancellationToken, out _));
        Assert.Equal("error.musicxml_too_large", ex.ErrorKey);
    }

    [Fact]
    public void Cancelled_conversion_does_not_write_output()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var path = Path.Combine(fx.NewFolder(), "cancelled.mid");
        var score = new MidiScore([], [], [], []);
        Assert.Throws<OperationCanceledException>(() => MidiWriter.WriteAtomically(score, path, cts.Token));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Key_signature_and_time_signature_are_conductor_meta_events()
    {
        var xml = Score(Part("P1", Measure(
            Attributes("4", time: "<time><beats>3</beats><beat-type>8</beat-type></time>", extra: "<key><fifths>-2</fifths><mode>minor</mode></key>") + Note(60, 4) + Note(62, 4) + Note(64, 4))));
        var midi = ParseMidi(await ConvertAsync("meta.musicxml", Encoding.UTF8.GetBytes(xml)));
        Assert.Equal([new TestTimeSignature(0, 3, 8)], midi.TimeSignatures);
        Assert.Equal([new TestKeySignature(0, -2, true)], midi.KeySignatures);
    }

    [Fact]
    public async Task A_single_sub_tick_note_is_extended_to_one_tick()
    {
        var xml = Score(Part("P1", Measure(Attributes("4800") + Note(60, 1))));
        var midi = ParseMidi(await ConvertAsync("short-single.musicxml", Encoding.UTF8.GetBytes(xml)));
        AssertNote(midi, track: 1, pitch: 60, start: 0, end: 1);
    }

    [Fact]
    public async Task Consecutive_sub_tick_same_pitch_notes_are_refused_when_quantization_would_overlap()
    {
        var xml = Score(Part("P1", Measure(Attributes("4800") + Note(60, 1) + Note(60, 1))));
        var result = await ExpectRefusedTextAsync("short-overlap.musicxml", xml, "error.musicxml_unsupported");
        Assert.Contains("overlap after MIDI quantization", result.ErrorDetail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_sub_tick_rest_cannot_make_same_pitch_notes_quantize_into_each_other()
    {
        var xml = Score(Part("P1", Measure(Attributes("4800") + Note(60, 1) + Rest(1) + Note(60, 1))));
        var result = await ExpectRefusedTextAsync("short-rest-overlap.musicxml", xml, "error.musicxml_unsupported");
        Assert.Contains("overlap after MIDI quantization", result.ErrorDetail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Sub_tick_notes_of_different_pitches_remaining_within_one_tick_are_kept()
    {
        var xml = Score(Part("P1", Measure(Attributes("4800") + Note(60, 1) + Note(62, 1))));
        var midi = ParseMidi(await ConvertAsync("short-pitches.musicxml", Encoding.UTF8.GetBytes(xml)));
        Assert.Equal(2, midi.Notes.Count);
        AssertNote(midi, track: 1, pitch: 60, start: 0, end: 1);
        AssertNote(midi, track: 1, pitch: 62, start: 0, end: 1);
    }

    [Fact]
    public async Task A_short_tie_chain_followed_by_the_same_pitch_cannot_overlap_after_quantization()
    {
        var xml = Score(Part("P1", Measure(
            Attributes("4800") +
            Note(60, 1, extra: "<tie type=\"start\"/>") +
            Note(60, 1, extra: "<tie type=\"stop\"/>") +
            Note(60, 1))));
        var result = await ExpectRefusedTextAsync("short-tie-overlap.musicxml", xml, "error.musicxml_unsupported");
        Assert.Contains("overlap after MIDI quantization", result.ErrorDetail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Non_controlling_measures_are_refused_instead_of_misaligned()
    {
        var xml = Score(
            Part("P1", "<measure number=\"1\" non-controlling=\"yes\">" + Attributes("4") + Note(60, 4) + "</measure>") +
            Part("P2", Measure(Attributes("4") + Note(64, 16))),
            partList: "<part-list><score-part id=\"P1\"><part-name>One</part-name></score-part><score-part id=\"P2\"><part-name>Two</part-name></score-part></part-list>");
        var result = await ExpectRefusedTextAsync("non-controlling.musicxml", xml, "error.musicxml_unsupported");
        Assert.Contains("non-controlling", result.ErrorDetail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Composite_time_signatures_with_multiple_beat_pairs_are_refused()
    {
        var xml = Score(Part("P1", Measure(
            "<attributes><divisions>4</divisions><time><beats>2</beats><beat-type>4</beat-type><beats>3</beats><beat-type>8</beat-type></time></attributes>" +
            Note(60, 8))));
        var result = await ExpectRefusedTextAsync("composite-time.musicxml", xml, "error.musicxml_unsupported");
        Assert.Contains("composite time", result.ErrorDetail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Zip_entry_budget_is_checked_before_constructing_ZipArchive()
    {
        var path = Path.Combine(fx.NewFolder(), "declared-entries.mxl");
        // A minimal EOCD declaring two entries, with no central directory: ZipArchive would reject the damaged
        // archive, while the entry budget must already reject it before ZipArchive allocates entries.
        File.WriteAllBytes(path, [
            0x50, 0x4B, 0x05, 0x06, 0, 0, 0, 0, 2, 0, 2, 0,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        ]);
        var ex = Assert.Throws<ConversionRefusedException>(() =>
            MusicXmlToMidi.Read(path, "mxl", new MusicXmlLimits { MaxZipEntries = 1 }, TestContext.Current.CancellationToken, out _));
        Assert.Equal("error.musicxml_too_large", ex.ErrorKey);
    }

    [Fact]
    public void Xml_element_budget_is_enforced_while_reading_the_document()
    {
        var path = Path.Combine(fx.NewFolder(), "too-many-elements.musicxml");
        // The input is truncated after three elements. If the budget were checked only after XDocument.Load,
        // the XML syntax error would win; stopping during reading makes the element budget error win.
        File.WriteAllText(path, "<score-partwise><x/><x/><x/>");
        var ex = Assert.Throws<ConversionRefusedException>(() =>
            MusicXmlToMidi.Read(path, "musicxml", new MusicXmlLimits { MaxElements = 2 }, TestContext.Current.CancellationToken, out _));
        Assert.Equal("error.musicxml_too_large", ex.ErrorKey);
        Assert.Contains("2 XML elements", ex.Detail ?? ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Pickup_implicit_and_non_numeric_measure_numbers_align_by_measure_order()
    {
        var parts =
            Part("P1",
                "<measure number=\"0\" implicit=\"yes\">" + Attributes("4") + Note(60, 4) + "</measure>" +
                "<measure number=\"X1\">" + Note(62, 16) + "</measure>") +
            Part("P2",
                "<measure number=\"0\" implicit=\"yes\">" + Attributes("2") + Note(64, 2) + "</measure>" +
                "<measure number=\"X1\">" + Note(65, 8) + "</measure>" +
                "<measure number=\"X2\">" + Note(67, 8) + "</measure>");
        var xml = Score(parts, "<part-list><score-part id=\"P1\"><part-name>P1</part-name></score-part><score-part id=\"P2\"><part-name>P2</part-name></score-part></part-list>");
        var midi = ParseMidi(await ConvertAsync("pickup.musicxml", Encoding.UTF8.GetBytes(xml)));

        AssertNote(midi, 1, 60, 0, 960);
        AssertNote(midi, 1, 62, 960, 4800);
        AssertNote(midi, 2, 64, 0, 960);
        AssertNote(midi, 2, 65, 960, 4800);
        AssertNote(midi, 2, 67, 4800, 8640);
    }

    [Fact]
    public async Task Parts_missing_a_pickup_measure_align_shared_measure_numbers()
    {
        var parts =
            Part("P1",
                "<measure number=\"0\" implicit=\"yes\">" + Attributes("4") + Note(60, 4) + "</measure>" +
                "<measure number=\"1\">" + Note(62, 16) + "</measure>") +
            Part("P2",
                "<measure number=\"1\">" + Attributes("4") + "<direction><sound tempo=\"100\"/></direction>" + Note(64, 16) + "</measure>" +
                "<measure number=\"2\">" + Note(65, 16) + "</measure>");
        var xml = Score(parts, "<part-list><score-part id=\"P1\"><part-name>P1</part-name></score-part><score-part id=\"P2\"><part-name>P2</part-name></score-part></part-list>");
        var midi = ParseMidi(await ConvertAsync("missing-pickup.musicxml", Encoding.UTF8.GetBytes(xml)));

        AssertNote(midi, 1, 60, 0, 960);
        AssertNote(midi, 1, 62, 960, 4800);
        AssertNote(midi, 2, 64, 960, 4800);
        AssertNote(midi, 2, 65, 4800, 8640);
        Assert.Equal([new TestTempo(960, 600000)], midi.Tempos);
    }

    [Fact]
    public async Task Parts_with_different_measure_counts_align_shared_measure_numbers()
    {
        var parts =
            Part("P1",
                Measure(Attributes("4") + Note(60, 16), "1") +
                Measure(Note(62, 16), "2") +
                Measure(Note(64, 16), "3")) +
            Part("P2",
                Measure(Attributes("4") + Note(67, 16), "1") +
                Measure(Note(69, 16), "3"));
        var xml = Score(parts, "<part-list><score-part id=\"P1\"><part-name>P1</part-name></score-part><score-part id=\"P2\"><part-name>P2</part-name></score-part></part-list>");
        var midi = ParseMidi(await ConvertAsync("missing-middle.musicxml", Encoding.UTF8.GetBytes(xml)));

        AssertNote(midi, 1, 60, 0, 3840);
        AssertNote(midi, 1, 62, 3840, 7680);
        AssertNote(midi, 1, 64, 7680, 11520);
        AssertNote(midi, 2, 67, 0, 3840);
        AssertNote(midi, 2, 69, 7680, 11520);
    }

    [Fact]
    public async Task Repeated_measure_numbers_are_refused_when_parts_do_not_share_the_same_sequence()
    {
        var parts =
            Part("P1",
                Measure(Attributes("4") + Note(60, 16), "1") +
                Measure(Note(62, 16), "1")) +
            Part("P2",
                Measure(Attributes("4") + Note(64, 16), "1") +
                Measure(Note(65, 16), "2"));
        var xml = Score(parts, "<part-list><score-part id=\"P1\"><part-name>P1</part-name></score-part><score-part id=\"P2\"><part-name>P2</part-name></score-part></part-list>");
        await ExpectRefusedTextAsync("repeated-measure-numbers.musicxml", xml, "error.musicxml_unsupported");
    }

    [Fact]
    public async Task Basic_tempo_and_notes_survive_musicxml_midi_musicxml_midi_round_trip()
    {
        var xml = Score(Part("P1", Measure(
            Attributes("4", extra: "<key><fifths>0</fifths></key>") +
            "<direction><sound tempo=\"90\"/></direction>" +
            Note(60, 4) + Note(62, 4) + Note(64, 4) + Note(65, 4))));
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, "roundtrip.musicxml");
        await File.WriteAllTextAsync(input, xml, TestContext.Current.CancellationToken);
        var first = await fx.ConvertAsync([input], new Preset { TargetFormat = "mid" });
        Assert.True(first.State == JobState.Completed);
        var midiPath = Assert.Single(first.Outputs);
        var second = await fx.ConvertAsync([midiPath], new Preset { TargetFormat = "musicxml" });
        Assert.True(second.State == JobState.Completed);
        var xmlPath = Assert.Single(second.Outputs);
        var third = await fx.ConvertAsync([xmlPath], new Preset { TargetFormat = "mid" });
        Assert.True(third.State == JobState.Completed);
        var midiAgain = Assert.Single(third.Outputs);

        var a = ParseMidi(await File.ReadAllBytesAsync(midiPath, TestContext.Current.CancellationToken));
        var b = ParseMidi(await File.ReadAllBytesAsync(midiAgain, TestContext.Current.CancellationToken));
        Assert.Equal(a.Notes.Select(n => (n.Pitch, n.StartTick, n.EndTick)), b.Notes.Select(n => (n.Pitch, n.StartTick, n.EndTick)));
        Assert.Equal([new TestTempo(0, 666667)], a.Tempos);
        Assert.Equal(a.Tempos, b.Tempos);
    }

    [Fact]
    public async Task Conflicting_tempo_events_on_one_tick_keep_the_last()
    {
        var xml = Score(Part("P1", Measure(
            Attributes("4800") +
            "<direction><sound tempo=\"120\"/></direction>" +
            Note(60, 1) +
            "<direction><sound tempo=\"60\"/></direction>" +
            Note(62, 1))));
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, "tempo-collision.musicxml");
        await File.WriteAllTextAsync(input, xml, TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "mid" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var midi = ParseMidi(await File.ReadAllBytesAsync(Assert.Single(job.Outputs), TestContext.Current.CancellationToken));
        Assert.Equal([new TestTempo(0, 1_000_000)], midi.Tempos);
        Assert.Equal(2, midi.Notes.Count);
    }

    [Fact]
    public async Task Repeated_sections_reemit_tempo_and_time_at_each_occurrence()
    {
        var xml = Score(Part("P1",
            Measure(Attributes("4") + "<barline><repeat direction=\"forward\"/></barline><direction><sound tempo=\"120\"/></direction>" + Note(60, 4), "1") +
            Measure("<direction><sound tempo=\"90\"/></direction>" + Note(62, 4) + "<barline><repeat direction=\"backward\"/></barline>", "2")));
        var midi = ParseMidi(await ConvertAsync("repeat-meta.musicxml", Encoding.UTF8.GetBytes(xml)));
        Assert.Equal([(60, 0L), (62, 960), (60, 1920), (62, 2880)], midi.Notes.Select(n => (n.Pitch, n.StartTick)));
        Assert.Equal([new TestTempo(0, 500000), new TestTempo(960, 666667), new TestTempo(1920, 500000), new TestTempo(2880, 666667)], midi.Tempos);
        Assert.Equal([0L, 1920L], midi.TimeSignatures.Select(t => t.Tick));
    }

    [Fact]
    public async Task F_horn_transpose_with_octave_change_moves_key_and_pitch()
    {
        var xml = Score(Part("P1", Measure(Attributes("4", extra: "<key><fifths>0</fifths><mode>major</mode></key><transpose><diatonic>-4</diatonic><chromatic>-7</chromatic><octave-change>1</octave-change></transpose>") + Note(72, 4))));
        var midi = ParseMidi(await ConvertAsync("horn.musicxml", Encoding.UTF8.GetBytes(xml)));
        Assert.Equal([new TestKeySignature(0, -1, false)], midi.KeySignatures);
        AssertNote(midi, 1, 77, 0, 960);
    }

    [Fact]
    public async Task Conflicting_time_signatures_on_one_tick_keep_the_last_with_notice()
    {
        var xml = Score(Part("P1", Measure(
            "<attributes><divisions>4</divisions><time><beats>3</beats><beat-type>4</beat-type></time><time><beats>2</beats><beat-type>4</beat-type></time></attributes>" +
            Note(60, 4))));
        var path = Path.Combine(fx.NewFolder(), "time-collision.musicxml");
        await File.WriteAllTextAsync(path, xml, TestContext.Current.CancellationToken);
        var score = MusicXmlToMidi.Read(path, "musicxml", MusicXmlLimits.Default, TestContext.Current.CancellationToken, out var simplified);
        Assert.True(simplified);
        Assert.Equal([new MidiTimeSignature(0, 2, 4)], score.TimeSignatures);
        Assert.Single(Assert.Single(score.Tracks).Notes);
    }

    [Fact]
    public async Task A_score_with_only_unpitched_notes_reports_empty()
    {
        var xml = Score(Part("P1", Measure(Attributes("4") + "<note><unpitched><display-step>E</display-step><display-octave>4</display-octave></unpitched><duration>4</duration><voice>1</voice></note>")));
        await ExpectRefusedTextAsync("unpitched-only.musicxml", xml, "error.musicxml_empty");
    }
}
