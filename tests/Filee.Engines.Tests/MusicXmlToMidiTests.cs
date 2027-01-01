// MusicXML (.musicxml, .mxl, .xml) -> MIDI conversion behavior tests: notes, chords, rests, voices, parts, tempo.

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Music;

namespace Filee.Engines.Tests;

public class MusicXmlToMidiTests(EngineFixture fixture) : MusicXmlTestBase(fixture), IClassFixture<EngineFixture>
{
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
    public void Planner_offers_only_direct_notation_edges()
    {
        var planner = fx.Catalog.CreatePlanner();
        Assert.Equal("midi", Assert.Single(planner.Plan("musicxml", "mid")!.Steps).Converter.Id);
        Assert.Equal("midi", Assert.Single(planner.Plan("mxl", "mid")!.Steps).Converter.Id);
        Assert.Equal("midi", Assert.Single(planner.Plan("mid", "mxl")!.Steps).Converter.Id);
        Assert.Equal("midi", Assert.Single(planner.Plan("mxl", "musicxml")!.Steps).Converter.Id);
        Assert.Equal("midi", Assert.Single(planner.Plan("mxl", "xml")!.Steps).Converter.Id);
        Assert.Equal("midi", Assert.Single(planner.Plan("musicxml", "mxl")!.Steps).Converter.Id);
        Assert.Null(planner.Plan("musicxml", "musicxml"));
        Assert.Null(planner.Plan("mxl", "mp3"));
        Assert.Null(planner.Plan("musicxml", "mp3"));
        Assert.Null(planner.Plan("mid", "mp3"));
    }
}
