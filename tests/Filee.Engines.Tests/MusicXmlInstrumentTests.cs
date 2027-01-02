// MusicXML instrument programs, unpitched percussion mapping, cue timing, chord durations and overlap recovery.

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Music;

namespace Filee.Engines.Tests;

public class MusicXmlInstrumentTests(EngineFixture fixture) : MusicXmlTestBase(fixture), IClassFixture<EngineFixture>
{
    [Fact]
    public async Task Midi_instrument_program_becomes_a_program_change()
    {
        var partList = """
            <part-list>
              <score-part id="P1">
                <part-name>Violin</part-name>
                <score-instrument id="P1-I1"><instrument-name>Violin</instrument-name></score-instrument>
                <midi-instrument id="P1-I1"><midi-channel>1</midi-channel><midi-program>41</midi-program></midi-instrument>
              </score-part>
            </part-list>
            """;
        var xml = Score(Part("P1", Measure(Attributes("4") + Note(60, 4))), partList);
        var midi = ParseMidi(await ConvertAsync("program.musicxml", Encoding.UTF8.GetBytes(xml)));

        var program = Assert.Single(midi.Programs);
        Assert.Equal((1, 0L, 0, 40), (program.Track, program.Tick, program.Channel, program.Program));
        var note = Assert.Single(midi.Notes);
        Assert.True(program.Order < note.StartOrder);
        AssertNote(midi, 1, 60, 0, 960, channel: 0);
    }

    [Fact]
    public async Task Instrument_changes_on_notes_write_program_changes_at_their_onsets()
    {
        var partList = """
            <part-list>
              <score-part id="P1">
                <part-name>Piano / Flute</part-name>
                <score-instrument id="P1-I1"><instrument-name>Piano</instrument-name></score-instrument>
                <score-instrument id="P1-I2"><instrument-name>Flute</instrument-name></score-instrument>
                <midi-instrument id="P1-I1"><midi-channel>1</midi-channel><midi-program>1</midi-program></midi-instrument>
                <midi-instrument id="P1-I2"><midi-channel>1</midi-channel><midi-program>74</midi-program></midi-instrument>
              </score-part>
            </part-list>
            """;
        var notes =
            Note(60, 4, extra: "<instrument id=\"P1-I1\"/>") +
            Note(62, 4, extra: "<instrument id=\"P1-I2\"/>") +
            Note(64, 4, extra: "<instrument id=\"P1-I1\"/>");
        var xml = Score(Part("P1", Measure(Attributes("4") + notes)), partList);
        var midi = ParseMidi(await ConvertAsync("program-change.musicxml", Encoding.UTF8.GetBytes(xml)));

        Assert.Equal([(0L, 0), (960L, 73), (1920L, 0)], midi.Programs.Select(p => (p.Tick, p.Program)));
        Assert.All(midi.Programs, p => Assert.Equal((1, 0), (p.Track, p.Channel)));
        Assert.Equal(3, midi.Notes.Count);
    }

    [Fact]
    public async Task Invalid_midi_program_numbers_are_clamped_to_one_through_128()
    {
        var partList = """
            <part-list>
              <score-part id="P1">
                <part-name>Low</part-name>
                <score-instrument id="P1-I1"><instrument-name>Zero</instrument-name></score-instrument>
                <midi-instrument id="P1-I1"><midi-program>0</midi-program></midi-instrument>
              </score-part>
              <score-part id="P2">
                <part-name>High</part-name>
                <score-instrument id="P2-I1"><instrument-name>Too high</instrument-name></score-instrument>
                <midi-instrument id="P2-I1"><midi-program>129</midi-program></midi-instrument>
              </score-part>
            </part-list>
            """;
        var parts =
            Part("P1", Measure(Attributes("4") + Note(60, 4))) +
            Part("P2", Measure(Attributes("4") + Note(64, 4)));
        var xml = Score(parts, partList);
        var midi = ParseMidi(await ConvertAsync("bad-program.musicxml", Encoding.UTF8.GetBytes(xml)));

        Assert.Equal([(1, 0), (2, 127)], midi.Programs.Select(p => (p.Track, p.Program)));
        AssertNote(midi, 1, 60, 0, 960);
        AssertNote(midi, 2, 64, 0, 960);
    }

    [Fact]
    public async Task Unpitched_notes_with_midi_unpitched_become_channel_10_drums()
    {
        var partList = """
            <part-list>
              <score-part id="P1">
                <part-name>Drumkit</part-name>
                <score-instrument id="P1-I36"><instrument-name>Bass Drum</instrument-name></score-instrument>
                <score-instrument id="P1-I41"><instrument-name>Snare</instrument-name></score-instrument>
                <midi-instrument id="P1-I36"><midi-channel>10</midi-channel><midi-program>1</midi-program><midi-unpitched>36</midi-unpitched></midi-instrument>
                <midi-instrument id="P1-I41"><midi-channel>10</midi-channel><midi-program>1</midi-program><midi-unpitched>41</midi-unpitched></midi-instrument>
              </score-part>
            </part-list>
            """;
        var measure = Attributes("4") +
            """
            <note><unpitched><display-step>F</display-step><display-octave>4</display-octave></unpitched><duration>4</duration><instrument id="P1-I36"/><voice>1</voice></note>
            <note><chord/><unpitched><display-step>C</display-step><display-octave>5</display-octave></unpitched><duration>4</duration><instrument id="P1-I41"/><voice>1</voice></note>
            <note><unpitched><display-step>C</display-step><display-octave>5</display-octave></unpitched><duration>4</duration><instrument id="P1-I41"/><voice>1</voice></note>
            """;
        var xml = Score(Part("P1", Measure(measure)), partList);
        var (_, result) = await ConvertToTargetPathAsync("drums.musicxml", Encoding.UTF8.GetBytes(xml), "mid");
        var midi = ParseMidi(await ConvertAsync("drums.musicxml", Encoding.UTF8.GetBytes(xml)));

        Assert.Null(result.NoticeKey);
        Assert.Equal(3, midi.Notes.Count);
        AssertNote(midi, 1, 35, 0, 960, channel: 9);
        AssertNote(midi, 1, 40, 0, 960, channel: 9);
        AssertNote(midi, 1, 40, 960, 1920, channel: 9);
        Assert.All(midi.Programs, p => Assert.Equal((0L, 9, 0), (p.Tick, p.Channel, p.Program)));
    }

    [Fact]
    public async Task Unpitched_notes_without_a_mapping_keep_time_and_leave_pitched_parts_playing()
    {
        var partList = """
            <part-list>
              <score-part id="P1">
                <part-name>Drumset</part-name>
                <score-instrument id="P1-I1"><instrument-name>Drums</instrument-name></score-instrument>
                <midi-instrument id="P1-I1"><midi-channel>10</midi-channel><midi-program>1</midi-program></midi-instrument>
              </score-part>
            </part-list>
            """;
        var drums = Measure(Attributes("4") +
            "<note><unpitched><display-step>F</display-step><display-octave>4</display-octave></unpitched><duration>4</duration><voice>1</voice></note>" +
            Note(64, 4));
        var xml = Score(Part("P1", drums), partList);
        var (output, result) = await ConvertToTargetPathAsync("unmapped-drums.musicxml", Encoding.UTF8.GetBytes(xml), "mid");
        var midi = ParseMidi(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));

        Assert.Equal("notice.musicxml_simplified", result.NoticeKey);
        AssertNote(midi, 1, 64, 960, 1920, channel: 0);
        Assert.DoesNotContain(midi.Notes, n => n.Channel == 9);
    }

    [Fact]
    public async Task Cue_notes_advance_the_cursor_but_are_not_played()
    {
        var measure = Attributes("4") +
            "<note><cue/><pitch><step>C</step><octave>5</octave></pitch><duration>4</duration><voice>1</voice></note>" +
            Note(60, 4) +
            "<backup><duration>8</duration></backup>" +
            Note(64, 8, "2");
        var xml = Score(Part("P1", Measure(measure)));
        var (output, result) = await ConvertToTargetPathAsync("cue-time.musicxml", Encoding.UTF8.GetBytes(xml), "mid");
        var midi = ParseMidi(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));

        Assert.Equal("notice.musicxml_simplified", result.NoticeKey);
        Assert.Equal(2, midi.Notes.Count);
        AssertNote(midi, 1, 60, 960, 1920, channel: 0);
        AssertNote(midi, 1, 64, 0, 1920, channel: 1);
        Assert.DoesNotContain(midi.Notes, n => n.Pitch == 72);
    }

    [Fact]
    public async Task Chord_notes_can_be_longer_than_their_base_note()
    {
        var measure = Attributes("4") +
            Note(60, 4) +
            Chord(64, 8) +
            Note(62, 4);
        var xml = Score(Part("P1", Measure(measure)));
        var midi = ParseMidi(await ConvertAsync("long-chord.musicxml", Encoding.UTF8.GetBytes(xml)));

        Assert.Equal(3, midi.Notes.Count);
        AssertNote(midi, 1, 60, 0, 960);
        AssertNote(midi, 1, 64, 0, 1920);
        AssertNote(midi, 1, 62, 960, 1920);
    }

    [Fact]
    public void Overlapping_same_pitch_notes_are_clipped_at_the_next_onset_with_a_notice()
    {
        var measure = Attributes("4") +
            Note(60, 8) +
            "<backup><duration>4</duration></backup>" +
            Note(60, 4);
        var xml = Score(Part("P1", Measure(measure)));
        var path = Path.Combine(fx.NewFolder(), "overlap.musicxml");
        File.WriteAllText(path, xml);
        var score = MusicXmlToMidi.Read(path, "musicxml", MusicXmlLimits.Default, TestContext.Current.CancellationToken, out var simplified);

        Assert.True(simplified);
        var notes = Assert.Single(score.Tracks).Notes.OrderBy(n => n.StartTick).ToList();
        Assert.Equal(2, notes.Count);
        Assert.Equal((60, 0L, 960L), (notes[0].Pitch, notes[0].StartTick, notes[0].EndTick));
        Assert.Equal((60, 960L, 1920L), (notes[1].Pitch, notes[1].StartTick, notes[1].EndTick));
    }

    [Fact]
    public async Task Directions_without_a_tempo_ignore_layout_offsets()
    {
        var measure = Attributes("4") +
            "<direction><direction-type><words>x</words></direction-type><offset>-576</offset></direction>" +
            Note(60, 4);
        var xml = Score(Part("P1", Measure(measure)));
        var (output, result) = await ConvertToTargetPathAsync("layout-offset.musicxml", Encoding.UTF8.GetBytes(xml), "mid");
        var midi = ParseMidi(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));

        Assert.Null(result.NoticeKey);
        Assert.Empty(midi.Tempos);
        AssertNote(midi, 1, 60, 0, 960);
    }

    [Fact]
    public async Task Tempo_directions_before_the_measure_start_clamp_to_the_measure_start()
    {
        var measure = Attributes("4") +
            "<direction><sound tempo=\"120\"/><offset>-4</offset></direction>" +
            Note(60, 4);
        var xml = Score(Part("P1", Measure(measure)));
        var (output, result) = await ConvertToTargetPathAsync("tempo-offset.musicxml", Encoding.UTF8.GetBytes(xml), "mid");
        var midi = ParseMidi(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));

        Assert.Equal("notice.musicxml_simplified", result.NoticeKey);
        Assert.Equal([new TestTempo(0, 500000)], midi.Tempos);
        AssertNote(midi, 1, 60, 0, 960);
    }
}
