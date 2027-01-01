// Standard MIDI File (.mid, .midi) → MusicXML 4.0 partwise conversion tests (#382).
// Every MIDI input is built in memory so tests run everywhere without committed sample files.

using System.Buffers.Binary;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Music;

namespace Filee.Engines.Tests;

public class MidiTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const int Tpq = 480;

    private async Task<string> ConvertToMusicXmlAsync(byte[] midiBytes, string fileName = "piece.mid", Preset? preset = null)
    {
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, fileName);
        await File.WriteAllBytesAsync(input, midiBytes, TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([input], preset ?? new Preset { TargetFormat = "musicxml" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return Assert.Single(job.Outputs);
    }

    private async Task<FileResult> ExpectRefusedAsync(byte[] midiBytes, string expectedKey, string fileName = "bad.mid")
    {
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, fileName);
        await File.WriteAllBytesAsync(input, midiBytes, TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "musicxml" });
        Assert.Equal(JobState.Failed, job.State);
        var result = Assert.Single(job.Files);
        Assert.Equal(expectedKey, result.ErrorKey);
        return result;
    }

    private static XDocument LoadMusicXml(string path)
    {
        var bytes = File.ReadAllBytes(path);
        // UTF-8 without BOM.
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "Must not emit UTF-8 BOM");
        var text = Encoding.UTF8.GetString(bytes);
        Assert.Contains("<!DOCTYPE score-partwise PUBLIC \"-//Recordare//DTD MusicXML 4.0 Partwise//EN\"", text);

        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
        var doc = XDocument.Load(reader);
        Assert.Equal("score-partwise", doc.Root?.Name.LocalName);
        Assert.Equal("4.0", doc.Root?.Attribute("version")?.Value);
        return doc;
    }

    // ───────────────────────── Basic notation ─────────────────────────

    [Fact]
    public async Task C_major_scale_quarters_in_4_4_produce_two_measures_with_exact_pitches()
    {
        int[] scale = [60, 62, 64, 65, 67, 69, 71, 72]; // C4..C5
        var track = new MidiTrackBuilder()
            .TimeSignature(0, 4, 4)
            .KeySignature(0, 0, isMinor: false)
            .Tempo(0, 120);
        for (var i = 0; i < scale.Length; i++)
            track.Note(i * Tpq, Tpq, 0, scale[i]);

        var xmlPath = await ConvertToMusicXmlAsync(MidiBuilder.Format0(Tpq, track), "c_major_scale.mid");
        var doc = LoadMusicXml(xmlPath);

        Assert.Equal("c_major_scale", doc.Root!.Element("work")?.Element("work-title")?.Value);
        Assert.Equal("Filee", doc.Root.Element("identification")?.Element("encoding")?.Element("software")?.Value);

        var part = Assert.Single(doc.Root.Elements("part"));
        var measures = part.Elements("measure").ToList();
        Assert.Equal(2, measures.Count);

        var attrs = measures[0].Element("attributes")!;
        Assert.Equal("4", attrs.Element("divisions")?.Value);
        Assert.Equal("0", attrs.Element("key")?.Element("fifths")?.Value);
        Assert.Equal("major", attrs.Element("key")?.Element("mode")?.Value);
        Assert.Equal("4", attrs.Element("time")?.Element("beats")?.Value);
        Assert.Equal("4", attrs.Element("time")?.Element("beat-type")?.Value);
        Assert.Equal("G", attrs.Element("clef")?.Element("sign")?.Value);
        Assert.Equal("2", attrs.Element("clef")?.Element("line")?.Value);

        var direction = measures[0].Element("direction");
        Assert.Equal("120", direction?.Element("sound")?.Attribute("tempo")?.Value);
        Assert.Equal("120", direction?.Element("direction-type")?.Element("metronome")?.Element("per-minute")?.Value);

        var notes = measures.SelectMany(m => m.Elements("note")).ToList();
        Assert.Equal(8, notes.Count);
        string[] expectedPitches = ["C4", "D4", "E4", "F4", "G4", "A4", "B4", "C5"];
        for (var i = 0; i < 8; i++)
        {
            var pitch = notes[i].Element("pitch")!;
            Assert.Equal(expectedPitches[i], $"{pitch.Element("step")!.Value}{pitch.Element("octave")!.Value}");
            Assert.Null(pitch.Element("alter"));
            Assert.Equal("4", notes[i].Element("duration")?.Value);
            Assert.Equal("quarter", notes[i].Element("type")?.Value);
        }
    }

    [Fact]
    public async Task Slightly_humanised_timings_quantize_to_the_same_scale()
    {
        int[] scale = [60, 62, 64, 65, 67, 69, 71, 72];
        int[] jitter = [0, -18, 15, -20, 20, -12, 19, -15];

        var clean = new MidiTrackBuilder().TimeSignature(0, 4, 4).KeySignature(0, 0, false);
        var humanised = new MidiTrackBuilder().TimeSignature(0, 4, 4).KeySignature(0, 0, false);
        for (var i = 0; i < scale.Length; i++)
        {
            clean.Note(i * Tpq, Tpq, 0, scale[i]);
            var start = Math.Max(0, i * Tpq + jitter[i]);
            var dur = Tpq + (i % 2 == 0 ? 18 : -16);
            humanised.Note(start, dur, 0, scale[i]);
        }

        var cleanXml = await File.ReadAllTextAsync(
            await ConvertToMusicXmlAsync(MidiBuilder.Format0(Tpq, clean), "scale.mid"),
            TestContext.Current.CancellationToken);
        var humanisedXml = await File.ReadAllTextAsync(
            await ConvertToMusicXmlAsync(MidiBuilder.Format0(Tpq, humanised), "scale.mid"),
            TestContext.Current.CancellationToken);

        Assert.Equal(cleanXml, humanisedXml);
    }

    [Fact]
    public async Task Half_note_starting_on_beat_4_is_tied_across_the_barline()
    {
        var track = new MidiTrackBuilder()
            .TimeSignature(0, 4, 4)
            .Note(3 * Tpq, 2 * Tpq, 0, 64); // E4 from beat 4 of m1 through beat 1 of m2

        var doc = LoadMusicXml(await ConvertToMusicXmlAsync(MidiBuilder.Format0(Tpq, track)));
        var measures = doc.Root!.Element("part")!.Elements("measure").ToList();
        Assert.Equal(2, measures.Count);

        var m1Notes = measures[0].Elements("note").Where(n => n.Element("rest") is null).ToList();
        var m2Notes = measures[1].Elements("note").Where(n => n.Element("rest") is null).ToList();
        var firstHalf = Assert.Single(m1Notes);
        var secondHalf = Assert.Single(m2Notes);

        Assert.Equal("4", firstHalf.Element("duration")?.Value);
        Assert.Equal("quarter", firstHalf.Element("type")?.Value);
        Assert.Equal("start", firstHalf.Element("tie")?.Attribute("type")?.Value);
        Assert.Equal("start", firstHalf.Element("notations")?.Element("tied")?.Attribute("type")?.Value);

        Assert.Equal("4", secondHalf.Element("duration")?.Value);
        Assert.Equal("quarter", secondHalf.Element("type")?.Value);
        Assert.Equal("stop", secondHalf.Element("tie")?.Attribute("type")?.Value);
        Assert.Equal("stop", secondHalf.Element("notations")?.Element("tied")?.Attribute("type")?.Value);

        // Measure durations stay balanced (16 divisions each).
        Assert.Equal(16, measures[0].Elements("note").Sum(n => int.Parse(n.Element("duration")!.Value)));
        Assert.Equal(16, measures[1].Elements("note").Sum(n => int.Parse(n.Element("duration")!.Value)));
    }

    [Fact]
    public async Task Simultaneous_chord_marks_second_and_third_notes_with_chord_element()
    {
        var track = new MidiTrackBuilder()
            .TimeSignature(0, 4, 4)
            .Note(0, Tpq, 0, 60) // C4
            .Note(0, Tpq, 0, 64) // E4
            .Note(0, Tpq, 0, 67); // G4

        var doc = LoadMusicXml(await ConvertToMusicXmlAsync(MidiBuilder.Format0(Tpq, track)));
        var measure = Assert.Single(doc.Root!.Element("part")!.Elements("measure"));
        var pitched = measure.Elements("note").Where(n => n.Element("pitch") is not null).ToList();

        Assert.Equal(3, pitched.Count);
        Assert.Null(pitched[0].Element("chord"));
        Assert.NotNull(pitched[1].Element("chord"));
        Assert.NotNull(pitched[2].Element("chord"));
        Assert.Equal(["C", "E", "G"], pitched.Select(n => n.Element("pitch")!.Element("step")!.Value));
    }

    [Fact]
    public async Task Overlapping_notes_of_different_durations_split_into_two_voices_and_truncate_third_overlap()
    {
        var track = new MidiTrackBuilder()
            .TimeSignature(0, 4, 4)
            .Note(0, 4 * Tpq, 0, 60) // whole note C4 (voice 2 or 1)
            .Note(0, Tpq, 0, 67) // quarter G4
            .Note(Tpq, 2 * Tpq, 0, 64) // half E4 overlapping whole note
            .Note(2 * Tpq, Tpq, 0, 65); // quarter F4 at beat 3 while both voices busy

        var doc = LoadMusicXml(await ConvertToMusicXmlAsync(MidiBuilder.Format0(Tpq, track)));
        var measure = Assert.Single(doc.Root!.Element("part")!.Elements("measure"));
        Assert.NotNull(measure.Element("backup"));
        var voices = measure.Elements("note").Select(n => n.Element("voice")!.Value).Distinct().Order().ToList();
        Assert.Equal(["1", "2"], voices);

        // Each voice sums cleanly to the full measure duration (16).
        foreach (var v in voices)
        {
            var sum = measure.Elements("note")
                .Where(n => n.Element("voice")!.Value == v && n.Element("chord") is null)
                .Sum(n => int.Parse(n.Element("duration")!.Value));
            Assert.Equal(16, sum);
        }
    }

    [Fact]
    public async Task Three_four_time_and_sharp_vs_flat_keys_spell_F_sharp_and_G_flat_correctly()
    {
        // D major (2 sharps) in 3/4 with MIDI 66 -> F#4
        var dMajorTrack = new MidiTrackBuilder()
            .TimeSignature(0, 3, 4)
            .KeySignature(0, 2, isMinor: false)
            .Note(0, Tpq, 0, 62) // D4
            .Note(Tpq, Tpq, 0, 66) // F#4
            .Note(2 * Tpq, Tpq, 0, 69); // A4

        var dDoc = LoadMusicXml(await ConvertToMusicXmlAsync(MidiBuilder.Format0(Tpq, dMajorTrack), "dmajor.mid"));
        var dMeasure = Assert.Single(dDoc.Root!.Element("part")!.Elements("measure"));
        Assert.Equal("3", dMeasure.Element("attributes")!.Element("time")!.Element("beats")!.Value);
        Assert.Equal("4", dMeasure.Element("attributes")!.Element("time")!.Element("beat-type")!.Value);
        Assert.Equal("2", dMeasure.Element("attributes")!.Element("key")!.Element("fifths")!.Value);
        var fSharp = dMeasure.Elements("note").ElementAt(1).Element("pitch")!;
        Assert.Equal(("F", "1", "4"), (fSharp.Element("step")!.Value, fSharp.Element("alter")!.Value, fSharp.Element("octave")!.Value));

        // Eb major (3 flats) in 3/4 with MIDI 66 -> Gb4
        var ebMajorTrack = new MidiTrackBuilder()
            .TimeSignature(0, 3, 4)
            .KeySignature(0, -3, isMinor: false)
            .Note(0, Tpq, 0, 63) // Eb4
            .Note(Tpq, Tpq, 0, 66) // Gb4
            .Note(2 * Tpq, Tpq, 0, 70); // Bb4

        var ebDoc = LoadMusicXml(await ConvertToMusicXmlAsync(MidiBuilder.Format0(Tpq, ebMajorTrack), "ebmajor.mid"));
        var ebMeasure = Assert.Single(ebDoc.Root!.Element("part")!.Elements("measure"));
        Assert.Equal("-3", ebMeasure.Element("attributes")!.Element("key")!.Element("fifths")!.Value);
        var gFlat = ebMeasure.Elements("note").ElementAt(1).Element("pitch")!;
        Assert.Equal(("G", "-1", "4"), (gFlat.Element("step")!.Value, gFlat.Element("alter")!.Value, gFlat.Element("octave")!.Value));
    }

    [Fact]
    public async Task Mid_piece_time_signature_change_starts_a_new_measure()
    {
        var track = new MidiTrackBuilder()
            .TimeSignature(0, 4, 4)
            .Note(0, 4 * Tpq, 0, 60)
            .TimeSignature(4 * Tpq, 3, 4)
            .Note(4 * Tpq, 3 * Tpq, 0, 64);

        var doc = LoadMusicXml(await ConvertToMusicXmlAsync(MidiBuilder.Format0(Tpq, track)));
        var measures = doc.Root!.Element("part")!.Elements("measure").ToList();
        Assert.Equal(2, measures.Count);
        Assert.Equal("4", measures[0].Element("attributes")!.Element("time")!.Element("beats")!.Value);
        Assert.Equal("3", measures[1].Element("attributes")!.Element("time")!.Element("beats")!.Value);
    }

    [Fact]
    public async Task Wide_range_part_uses_two_staves_with_treble_and_bass_clefs()
    {
        var track = new MidiTrackBuilder()
            .TimeSignature(0, 4, 4)
            .Note(0, Tpq, 0, 36) // C2 (< C3)
            .Note(Tpq, Tpq, 0, 76); // E5 (> C5)

        var doc = LoadMusicXml(await ConvertToMusicXmlAsync(MidiBuilder.Format0(Tpq, track)));
        var measure = Assert.Single(doc.Root!.Element("part")!.Elements("measure"));
        var attrs = measure.Element("attributes")!;
        Assert.Equal("2", attrs.Element("staves")?.Value);

        var clefs = attrs.Elements("clef").ToList();
        Assert.Equal(2, clefs.Count);
        Assert.Equal(("1", "G", "2"), (clefs[0].Attribute("number")?.Value, clefs[0].Element("sign")?.Value, clefs[0].Element("line")?.Value));
        Assert.Equal(("2", "F", "4"), (clefs[1].Attribute("number")?.Value, clefs[1].Element("sign")?.Value, clefs[1].Element("line")?.Value));

        var pitched = measure.Elements("note").Where(n => n.Element("pitch") is not null).ToList();
        Assert.Equal("1", pitched.Single(n => n.Element("pitch")!.Element("step")!.Value == "E").Element("staff")?.Value);
        Assert.Equal("2", pitched.Single(n => n.Element("pitch")!.Element("step")!.Value == "C").Element("staff")?.Value);
    }

    [Fact]
    public async Task Two_tracks_and_percussion_channel_become_named_parts_and_empty_track_is_skipped()
    {
        var metaTrack = new MidiTrackBuilder()
            .TrackName("Conductor")
            .TimeSignature(0, 4, 4)
            .Tempo(0, 100);
        var fluteTrack = new MidiTrackBuilder()
            .TrackName("Flute")
            .Note(0, Tpq, 0, 72);
        var drumsTrack = new MidiTrackBuilder()
            .TrackName("Drums")
            .Note(0, Tpq, 9, 36) // Bass drum on channel 10 (index 9)
            .Note(Tpq, Tpq, 9, 38); // Snare on channel 10

        var bytes = MidiBuilder.Format1(Tpq, metaTrack, fluteTrack, drumsTrack);
        var doc = LoadMusicXml(await ConvertToMusicXmlAsync(bytes, "ensemble.midi"));

        var scoreParts = doc.Root!.Element("part-list")!.Elements("score-part").ToList();
        Assert.Equal(2, scoreParts.Count); // empty Conductor track is skipped
        Assert.Equal(["Flute", "Drums"], scoreParts.Select(p => p.Element("part-name")!.Value));

        var drumPart = doc.Root.Elements("part").ElementAt(1);
        var drumMeasure = Assert.Single(drumPart.Elements("measure"));
        Assert.Equal("percussion", drumMeasure.Element("attributes")!.Element("clef")!.Element("sign")!.Value);
        var drumNotes = drumMeasure.Elements("note").Where(n => n.Element("rest") is null).ToList();
        Assert.Equal(2, drumNotes.Count);
        Assert.All(drumNotes, n =>
        {
            Assert.Null(n.Element("pitch"));
            Assert.NotNull(n.Element("unpitched")?.Element("display-step"));
            Assert.NotNull(n.Element("unpitched")?.Element("display-octave"));
        });
    }

    [Fact]
    public async Task Rests_fill_gaps_between_notes_and_silent_measures_use_whole_measure_rest()
    {
        var track = new MidiTrackBuilder()
            .TimeSignature(0, 4, 4)
            .Note(0, Tpq, 0, 60) // m1 beat 1
            .Note(2 * Tpq, Tpq, 0, 64) // m1 beat 3 (quarter rest on beat 2, quarter rest on beat 4)
            .Note(8 * Tpq, Tpq, 0, 67); // m3 beat 1 (m2 is completely silent)

        var doc = LoadMusicXml(await ConvertToMusicXmlAsync(MidiBuilder.Format0(Tpq, track)));
        var measures = doc.Root!.Element("part")!.Elements("measure").ToList();
        Assert.Equal(3, measures.Count);

        // Measure 1: C4, rest, E4, rest
        var m1 = measures[0].Elements("note").ToList();
        Assert.Equal(4, m1.Count);
        Assert.Null(m1[0].Element("rest"));
        Assert.NotNull(m1[1].Element("rest"));
        Assert.Equal("4", m1[1].Element("duration")?.Value);
        Assert.Null(m1[2].Element("rest"));
        Assert.NotNull(m1[3].Element("rest"));

        // Measure 2: single whole-measure rest
        var m2Rest = Assert.Single(measures[1].Elements("note"));
        Assert.Equal("yes", m2Rest.Element("rest")?.Attribute("measure")?.Value);
        Assert.Equal("16", m2Rest.Element("duration")?.Value);
    }

    [Fact]
    public async Task Low_range_part_uses_single_bass_clef_and_non_standard_duration_splits_with_ties()
    {
        var track = new MidiTrackBuilder()
            .TrackName("Cello & <Bass>")
            .TimeSignature(0, 4, 4)
            .Note(0, 5 * (Tpq / 4), 0, 48); // C3, 5 sixteenths = quarter + tied 16th

        var doc = LoadMusicXml(await ConvertToMusicXmlAsync(MidiBuilder.Format0(Tpq, track), "a&b.mid"));
        Assert.Equal("a&b", doc.Root!.Element("work")!.Element("work-title")!.Value);
        Assert.Equal("Cello & <Bass>", doc.Root.Element("part-list")!.Element("score-part")!.Element("part-name")!.Value);

        var measure = Assert.Single(doc.Root.Element("part")!.Elements("measure"));
        var attrs = measure.Element("attributes")!;
        Assert.Null(attrs.Element("staves"));
        Assert.Equal(("F", "4"), (attrs.Element("clef")!.Element("sign")!.Value, attrs.Element("clef")!.Element("line")!.Value));

        var pitched = measure.Elements("note").Where(n => n.Element("pitch") is not null).ToList();
        Assert.Equal(2, pitched.Count);
        Assert.Equal(("4", "quarter", "start"), (pitched[0].Element("duration")!.Value, pitched[0].Element("type")!.Value, pitched[0].Element("tie")!.Attribute("type")!.Value));
        Assert.Equal(("1", "16th", "stop"), (pitched[1].Element("duration")!.Value, pitched[1].Element("type")!.Value, pitched[1].Element("tie")!.Attribute("type")!.Value));
    }

    [Fact]
    public async Task Running_status_note_on_vel_0_sysex_unknown_chunk_and_riff_rmid_are_handled()
    {
        // Manually build an MTrk using running status (0x90 omitted on subsequent notes), note-on vel 0 as note-off,
        // and a SysEx event skipped by length, plus an unknown chunk after MThd, wrapped in RIFF RMID.
        using var trk = new MemoryStream();
        // Delta 0: SysEx F0 03 7E 7F F7
        trk.Write([0x00, 0xF0, 0x04, 0x7E, 0x7F, 0x09, 0xF7]);
        // Delta 0: Note On ch 0 C4 vel 100
        trk.Write([0x00, 0x90, 60, 100]);
        // Delta 480 (VLQ 0x83 0x60): running status Note On vel 0 (= Note Off C4)
        trk.Write([0x83, 0x60, 60, 0]);
        // Delta 0: running status Note On E4 vel 90
        trk.Write([0x00, 64, 90]);
        // Delta 480: running status Note On vel 0 (= Note Off E4)
        trk.Write([0x83, 0x60, 64, 0]);
        // End of Track
        trk.Write([0x00, 0xFF, 0x2F, 0x00]);

        var smf = MidiBuilder.RawSmf(format: 0, tpq: Tpq, extraUnknownChunk: true, trk.ToArray());
        var rmid = MidiBuilder.WrapRiff(smf);

        var doc = LoadMusicXml(await ConvertToMusicXmlAsync(rmid, "wrapped.mid"));
        var notes = doc.Root!.Element("part")!.Elements("measure").SelectMany(m => m.Elements("note"))
            .Where(n => n.Element("pitch") is not null).ToList();
        Assert.Equal(2, notes.Count);
        Assert.Equal(["C", "E"], notes.Select(n => n.Element("pitch")!.Element("step")!.Value));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    public async Task Padding_after_the_last_track_is_ignored(int bytes)
    {
        var midi = MidiBuilder.Format0(Tpq, new MidiTrackBuilder().Note(0, Tpq, 0, 60));
        var doc = LoadMusicXml(await ConvertToMusicXmlAsync([.. midi, .. new byte[bytes]]));
        Assert.Single(doc.Descendants("pitch"));
    }

    [Fact]
    public async Task Running_status_carried_past_a_meta_or_sysex_event_is_read()
    {
        byte[] track =
        [
            0x00, 0x90, 60, 100,
            0x00, 0xFF, 0x01, 0x02, (byte)'h', (byte)'i', // text
            0x83, 0x60, 60, 0, // the running status is still Note On
            0x00, 0xF0, 0x02, 0x7E, 0xF7, // SysEx
            0x00, 64, 90,
            0x83, 0x60, 64, 0,
            0x00, 0xFF, 0x2F, 0x00,
        ];
        var doc = LoadMusicXml(await ConvertToMusicXmlAsync(MidiBuilder.RawSmf(format: 0, tpq: Tpq, extraUnknownChunk: false, track)));
        Assert.Equal(["C", "E"], doc.Descendants("pitch").Select(p => p.Element("step")!.Value));
    }

    // ───────────────────────── Refusals, caps & safety ─────────────────────────

    [Fact]
    public void Many_parts_with_one_late_note_are_refused_before_their_measures_are_made()
    {
        // 30 parts of one note, and one more note at measure 15,000: 450,000 measures, nearly all silent.
        var track = new MidiTrackBuilder();
        for (var channel = 0; channel < 15; channel++)
            track.Note(0, Tpq, channel, 60);
        var second = new MidiTrackBuilder();
        for (var channel = 0; channel < 15; channel++)
            second.Note(0, Tpq, channel, 60);
        second.Note(14_999L * 4 * Tpq, Tpq, 0, 60);
        var midi = MidiFile.Parse(MidiBuilder.Format1(Tpq, track, second), TestContext.Current.CancellationToken);

        var ex = Assert.Throws<ConversionRefusedException>(() => Notation.FromMidi(midi, "late", TestContext.Current.CancellationToken));
        Assert.Equal("error.midi_too_large", ex.ErrorKey);
        Assert.Equal(">400000 measures in all parts", ex.Detail);
    }

    [Fact]
    public async Task File_with_no_notes_is_refused()
    {
        var empty = new MidiTrackBuilder().TimeSignature(0, 4, 4).Tempo(0, 120);
        await ExpectRefusedAsync(MidiBuilder.Format0(Tpq, empty), "error.midi_empty");
    }

    [Fact]
    public async Task Not_a_midi_file_is_refused()
    {
        await ExpectRefusedAsync("Hello, this is plain text, not MIDI!"u8.ToArray(), "error.midi_not_midi");
    }

    [Fact]
    public async Task Truncated_chunk_is_refused()
    {
        var valid = MidiBuilder.Format0(Tpq, new MidiTrackBuilder().Note(0, Tpq, 0, 60));
        await ExpectRefusedAsync(valid[..^5], "error.midi_damaged");
    }

    [Fact]
    public async Task Vlq_overflow_is_refused()
    {
        // Five continuation bytes (0x81 * 5) in a delta time violates the 4-byte SMF VLQ limit.
        byte[] badTrack = [0x81, 0x81, 0x81, 0x81, 0x81, 0x00, 0x90, 60, 100, 0x00, 0xFF, 0x2F, 0x00];
        var smf = MidiBuilder.RawSmf(format: 0, tpq: Tpq, extraUnknownChunk: false, badTrack);
        await ExpectRefusedAsync(smf, "error.midi_damaged");
    }

    [Fact]
    public async Task Format_2_is_refused()
    {
        var track = new MidiTrackBuilder().Note(0, Tpq, 0, 60);
        var smf = MidiBuilder.RawSmf(format: 2, tpq: Tpq, extraUnknownChunk: false, track.Build());
        await ExpectRefusedAsync(smf, "error.midi_format_unsupported");
    }

    [Fact]
    public async Task Smpte_timecode_division_is_refused()
    {
        var track = new MidiTrackBuilder().Note(0, Tpq, 0, 60);
        // Bit 15 set: -25 fps (0xE7), 40 ticks/frame (0x28) -> 0xE728
        var smf = MidiBuilder.RawSmf(format: 0, tpq: 0xE728, extraUnknownChunk: false, track.Build());
        await ExpectRefusedAsync(smf, "error.midi_smpte_unsupported");
    }

    [Fact]
    public void Caps_refuse_too_many_tracks_events_notes_and_measures()
    {
        var singleNote = MidiBuilder.Format0(Tpq, new MidiTrackBuilder().Note(0, Tpq, 0, 60).Note(Tpq, Tpq, 0, 62));

        // Too many tracks (declaredTracks > maxTracks)
        var tooManyTracksHeader = new byte[14];
        "MThd"u8.CopyTo(tooManyTracksHeader);
        BinaryPrimitives.WriteUInt32BigEndian(tooManyTracksHeader.AsSpan(4), 6);
        BinaryPrimitives.WriteUInt16BigEndian(tooManyTracksHeader.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16BigEndian(tooManyTracksHeader.AsSpan(10), (ushort)(MidiFile.MaxTracks + 1));
        BinaryPrimitives.WriteUInt16BigEndian(tooManyTracksHeader.AsSpan(12), Tpq);
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal("error.midi_too_large",
            Assert.Throws<ConversionRefusedException>(() => MidiFile.Parse(tooManyTracksHeader, ct)).ErrorKey);

        // Too many events
        Assert.Equal("error.midi_too_large",
            Assert.Throws<ConversionRefusedException>(() => MidiFile.Parse(singleNote, ct, maxEvents: 2)).ErrorKey);

        // Too many notes
        Assert.Equal("error.midi_too_large",
            Assert.Throws<ConversionRefusedException>(() => MidiFile.Parse(singleNote, ct, maxNotes: 1)).ErrorKey);

        // Too many measures (huge tick gap)
        var hugeGap = MidiBuilder.Format0(Tpq, new MidiTrackBuilder().Note(0, Tpq, 0, 60).Note((long)(Notation.MaxMeasures + 5) * 4 * Tpq, Tpq, 0, 62));
        var parsedHuge = MidiFile.Parse(hugeGap, ct);
        Assert.Equal("error.midi_too_large",
            Assert.Throws<ConversionRefusedException>(() => Notation.FromMidi(parsedHuge, "huge", ct)).ErrorKey);
    }

    [Fact]
    public async Task Failed_conversion_leaves_existing_output_untouched()
    {
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, "song.mid");
        var existingOutput = Path.Combine(dir, "song.musicxml");
        await File.WriteAllBytesAsync(input, "not a midi file"u8.ToArray(), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(existingOutput, "<existing>keep me</existing>", TestContext.Current.CancellationToken);

        var preset = new Preset
        {
            TargetFormat = "musicxml",
            Output = { Conflict = ConflictPolicy.Overwrite },
        };
        var job = await fx.ConvertAsync([input], preset);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("<existing>keep me</existing>", await File.ReadAllTextAsync(existingOutput, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Planner_keeps_notation_direct_and_reaches_sound_from_midi_only()
    {
        var planner = fx.Catalog.CreatePlanner();
        var route = planner.Plan("mid", "musicxml");
        Assert.NotNull(route);
        var step = Assert.Single(route.Steps);
        Assert.Equal("midi", step.Converter.Id);

        var wav = planner.Plan("mid", "wav");
        Assert.NotNull(wav);
        Assert.Equal("midi", Assert.Single(wav!.Steps).Converter.Id);

        if (fx.Converters.OfType<Filee.Engines.Media.FfmpegConverter>().Single() is { } ffmpeg
            && fx.Catalog.StatusOf(ffmpeg).IsAvailable)
        {
            var mp3 = planner.Plan("mid", "mp3");
            Assert.NotNull(mp3);
            Assert.Equal(2, mp3!.Steps.Count);
            Assert.Equal("midi", mp3.Steps[0].Converter.Id);
            Assert.Equal("ffmpeg", mp3.Steps[1].Converter.Id);
        }

        Assert.Null(planner.Plan("mid", "srt", caption: true));
        Assert.Null(planner.Plan("musicxml", "mp3"));
    }

    // ───────────────────────── Test SMF builder ─────────────────────────

    internal sealed class MidiTrackBuilder
    {
        private readonly List<(long Tick, int Order, byte[] Payload)> _events = [];
        private int _order;

        public MidiTrackBuilder TrackName(string name, long tick = 0)
        {
            var utf8 = Encoding.UTF8.GetBytes(name);
            _events.Add((tick, _order++, [0xFF, 0x03, .. EncodeVlq((uint)utf8.Length), .. utf8]));
            return this;
        }

        public MidiTrackBuilder Tempo(long tick, double bpm)
        {
            var us = (int)Math.Round(60_000_000.0 / bpm);
            _events.Add((tick, _order++, [0xFF, 0x51, 0x03, (byte)(us >> 16), (byte)(us >> 8), (byte)us]));
            return this;
        }

        public MidiTrackBuilder TimeSignature(long tick, int numerator, int denominator)
        {
            var denomExp = (byte)Math.Round(Math.Log2(denominator));
            _events.Add((tick, _order++, [0xFF, 0x58, 0x04, (byte)numerator, denomExp, 24, 8]));
            return this;
        }

        public MidiTrackBuilder KeySignature(long tick, int fifths, bool isMinor)
        {
            _events.Add((tick, _order++, [0xFF, 0x59, 0x02, unchecked((byte)(sbyte)fifths), (byte)(isMinor ? 1 : 0)]));
            return this;
        }

        public MidiTrackBuilder Program(long tick, int channel, int program)
        {
            _events.Add((tick, _order++, [(byte)(0xC0 | (channel & 0x0F)), (byte)(program & 0x7F)]));
            return this;
        }

        public MidiTrackBuilder Control(long tick, int channel, int controller, int value)
        {
            _events.Add((tick, _order++, [(byte)(0xB0 | (channel & 0x0F)), (byte)(controller & 0x7F), (byte)(value & 0x7F)]));
            return this;
        }

        public MidiTrackBuilder PitchBend(long tick, int channel, int value)
        {
            _events.Add((tick, _order++,
                [(byte)(0xE0 | (channel & 0x0F)), (byte)(value & 0x7F), (byte)((value >> 7) & 0x7F)]));
            return this;
        }

        public MidiTrackBuilder Marker(long tick, string text)
        {
            var utf8 = Encoding.UTF8.GetBytes(text);
            _events.Add((tick, _order++, [0xFF, 0x06, .. EncodeVlq((uint)utf8.Length), .. utf8]));
            return this;
        }

        public MidiTrackBuilder Note(long startTick, long durationTicks, int channel, int pitch, int velocity = 100)
        {
            _events.Add((startTick, _order++, [(byte)(0x90 | (channel & 0x0F)), (byte)(pitch & 0x7F), (byte)(velocity & 0x7F)]));
            _events.Add((startTick + durationTicks, _order++, [(byte)(0x80 | (channel & 0x0F)), (byte)(pitch & 0x7F), 0]));
            return this;
        }

        public byte[] Build()
        {
            var ordered = _events.OrderBy(e => e.Tick).ThenBy(e => e.Order).ToList();
            using var ms = new MemoryStream();
            long prev = 0;
            foreach (var (tick, _, payload) in ordered)
            {
                ms.Write(EncodeVlq((uint)(tick - prev)));
                ms.Write(payload);
                prev = tick;
            }
            ms.Write([0x00, 0xFF, 0x2F, 0x00]); // End of Track
            return ms.ToArray();
        }

        private static byte[] EncodeVlq(uint value)
        {
            Span<byte> buf = stackalloc byte[4];
            var count = 0;
            buf[count++] = (byte)(value & 0x7F);
            while ((value >>= 7) > 0)
                buf[count++] = (byte)((value & 0x7F) | 0x80);
            var result = new byte[count];
            for (var i = 0; i < count; i++)
                result[i] = buf[count - 1 - i];
            return result;
        }
    }

    internal static class MidiBuilder
    {
        public static byte[] Format0(int tpq, MidiTrackBuilder track) =>
            RawSmf(0, tpq, extraUnknownChunk: false, track.Build());

        public static byte[] Format1(int tpq, params MidiTrackBuilder[] tracks) =>
            RawSmf(1, tpq, extraUnknownChunk: false, [.. tracks.Select(t => t.Build())]);

        public static byte[] RawSmf(int format, int tpq, bool extraUnknownChunk, params byte[][] tracks)
        {
            using var ms = new MemoryStream();
            ms.Write("MThd"u8);
            WriteU32BE(ms, 6);
            WriteU16BE(ms, (ushort)format);
            WriteU16BE(ms, (ushort)tracks.Length);
            WriteU16BE(ms, (ushort)tpq);

            if (extraUnknownChunk)
            {
                ms.Write("XTRA"u8);
                WriteU32BE(ms, 4);
                ms.Write([1, 2, 3, 4]);
            }

            foreach (var track in tracks)
            {
                ms.Write("MTrk"u8);
                WriteU32BE(ms, (uint)track.Length);
                ms.Write(track);
            }

            return ms.ToArray();
        }

        public static byte[] WrapRiff(byte[] smf)
        {
            using var ms = new MemoryStream();
            var pad = (smf.Length & 1) != 0 ? 1 : 0;
            ms.Write("RIFF"u8);
            WriteU32LE(ms, (uint)(4 + 8 + smf.Length + pad));
            ms.Write("RMID"u8);
            ms.Write("data"u8);
            WriteU32LE(ms, (uint)smf.Length);
            ms.Write(smf);
            if (pad != 0)
                ms.WriteByte(0);
            return ms.ToArray();
        }

        private static void WriteU16BE(Stream s, ushort value)
        {
            Span<byte> b = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(b, value);
            s.Write(b);
        }

        private static void WriteU32BE(Stream s, uint value)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(b, value);
            s.Write(b);
        }

        private static void WriteU32LE(Stream s, uint value)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(b, value);
            s.Write(b);
        }
    }
}
