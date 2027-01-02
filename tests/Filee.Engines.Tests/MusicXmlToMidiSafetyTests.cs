// MusicXML / MXL refusal, limits, repeats, transposition, rounding and round-trip safety tests.

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Music;

namespace Filee.Engines.Tests;

public class MusicXmlToMidiSafetyTests(EngineFixture fixture) : MusicXmlTestBase(fixture), IClassFixture<EngineFixture>
{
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
