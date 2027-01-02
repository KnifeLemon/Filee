// Compressed MusicXML (MXL) package extraction, writing, conversion routes and failure safety tests.

using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Music;

namespace Filee.Engines.Tests;

public class MusicXmlPackageTests(EngineFixture fixture) : MusicXmlTestBase(fixture), IClassFixture<EngineFixture>
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private static string SimpleScore() =>
        Score(Part("P1", Measure(
            Attributes("4", time: "<time><beats>3</beats><beat-type>4</beat-type></time>", extra: "<key><fifths>-2</fifths><mode>major</mode></key>") +
            "<direction><sound tempo=\"96\"/></direction>" +
            Note(60, 4) + Rest(4) + Note(62, 4))));

    [Fact]
    public async Task Mxl_unpacks_to_the_original_musicxml_or_xml_bytes()
    {
        var xml = SimpleScore();
        var original = Utf8NoBom.GetBytes(xml);
        var package = MakeMxl("score.xml", xml, Container("score.xml", secondPath: "score.pdf", secondMediaType: "application/pdf"), ("score.pdf", "%PDF-1.7"));

        var (musicXmlPath, musicXmlResult) = await ConvertToTargetPathAsync("piece.mxl", package, "musicxml");
        Assert.Equal(".musicxml", Path.GetExtension(musicXmlPath));
        Assert.Equal(original, await File.ReadAllBytesAsync(musicXmlPath, TestContext.Current.CancellationToken));
        Assert.Null(musicXmlResult.NoticeKey);

        var (xmlPath, _) = await ConvertToTargetPathAsync("piece.mxl", package, "xml");
        Assert.Equal(".xml", Path.GetExtension(xmlPath));
        Assert.Equal(original, await File.ReadAllBytesAsync(xmlPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Mxl_extraction_keeps_timewise_xml_that_midi_conversion_refuses()
    {
        var xml = Score("<part id=\"P1\"><measure number=\"1\"/></part>", root: "score-timewise");
        var package = MakeMxl("timed.xml", xml);

        var (path, _) = await ConvertToTargetPathAsync("timewise.mxl", package, "musicxml");
        Assert.Equal(Utf8NoBom.GetBytes(xml), await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        await ExpectRefusedAsync("timewise.mxl", package, "error.musicxml_unsupported", target: "mid");
    }

    [Fact]
    public async Task Musicxml_compresses_to_a_standard_mxl_package_that_round_trips()
    {
        var xml = SimpleScore();
        var original = Utf8NoBom.GetBytes(xml);
        var (mxlPath, result) = await ConvertToTargetPathAsync("piece.musicxml", original, "mxl");
        Assert.Equal(".mxl", Path.GetExtension(mxlPath));
        Assert.Null(result.NoticeKey);

        using (var archive = ZipFile.OpenRead(mxlPath))
        {
            Assert.Equal(["META-INF/container.xml", "score.xml"], archive.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal));
            using (var reader = new StreamReader(archive.GetEntry("META-INF/container.xml")!.Open()))
            {
                var container = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
                Assert.Contains("full-path=\"score.xml\"", container, StringComparison.Ordinal);
                Assert.Contains("application/vnd.recordare.musicxml+xml", container, StringComparison.Ordinal);
            }
            using var root = archive.GetEntry("score.xml")!.Open();
            using var copy = new MemoryStream();
            await root.CopyToAsync(copy, TestContext.Current.CancellationToken);
            Assert.Equal(original, copy.ToArray());
        }

        var direct = ParseMidi(await ConvertAsync("piece.musicxml", original));
        var fromMxl = ParseMidi(await ConvertAsync("piece.mxl", await File.ReadAllBytesAsync(mxlPath, TestContext.Current.CancellationToken)));
        Assert.Equal(direct.Notes.Select(n => (n.Pitch, n.StartTick, n.EndTick)), fromMxl.Notes.Select(n => (n.Pitch, n.StartTick, n.EndTick)));
        Assert.Equal(direct.Tempos, fromMxl.Tempos);
        Assert.Equal(direct.TimeSignatures, fromMxl.TimeSignatures);
        Assert.Equal(direct.KeySignatures, fromMxl.KeySignatures);
    }

    [Fact]
    public async Task Midi_converts_to_mxl_and_the_package_round_trips_to_the_same_notes()
    {
        var xml = SimpleScore();
        var midiBytes = await ConvertAsync("piece.musicxml", Utf8NoBom.GetBytes(xml));
        var (mxlPath, _) = await ConvertToTargetPathAsync("piece.mid", midiBytes, "mxl");
        Assert.Equal(".mxl", Path.GetExtension(mxlPath));

        using (var archive = ZipFile.OpenRead(mxlPath))
        {
            var root = archive.GetEntry("score.xml");
            Assert.NotNull(root);
            using var stream = root!.Open();
            using var reader = new StreamReader(stream);
            var text = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
            Assert.Contains("<score-partwise", text, StringComparison.Ordinal);
            Assert.Contains("<part id=\"P1\">", text, StringComparison.Ordinal);
        }

        var original = ParseMidi(midiBytes);
        var roundTrip = ParseMidi(await ConvertAsync("piece.mxl", await File.ReadAllBytesAsync(mxlPath, TestContext.Current.CancellationToken)));
        Assert.Equal(original.Notes.Select(n => (n.Pitch, n.StartTick, n.EndTick, n.Channel)), roundTrip.Notes.Select(n => (n.Pitch, n.StartTick, n.EndTick, n.Channel)));
        Assert.Equal(original.Tempos, roundTrip.Tempos);
    }

    [Fact]
    public async Task Invalid_packages_and_non_musicxml_are_refused_for_all_new_targets()
    {
        await ExpectRefusedTextAsync("broken.musicxml", "<score-partwise><part-list/>", "error.musicxml_invalid", target: "mxl");
        await ExpectRefusedTextAsync("other.musicxml", "<other/>", "error.musicxml_invalid", target: "mxl");
        await ExpectRefusedAsync("broken.mxl", Encoding.UTF8.GetBytes("not a zip"), "error.musicxml_invalid", target: "musicxml");
        var wrongRoot = MakeMxl("score.xml", "<root><child/></root>");
        await ExpectRefusedAsync("wrong-root.mxl", wrongRoot, "error.musicxml_invalid", target: "xml");
    }

    [Fact]
    public async Task Cancelled_package_writers_leave_existing_output_untouched()
    {
        var dir = fx.NewFolder();
        var path = Path.Combine(dir, "existing.mxl");
        await File.WriteAllTextAsync(path, "EXISTING", TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => MxlWriter.WriteAtomically(new byte[] { 1, 2, 3 }, path, cts.Token));
        Assert.Equal("EXISTING", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => MxlWriter.WriteAtomically(CreateScore(), path, cts.Token));
        Assert.Equal("EXISTING", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));

        var plain = Path.Combine(dir, "existing.musicxml");
        await File.WriteAllTextAsync(plain, "EXISTING", TestContext.Current.CancellationToken);
        Assert.Throws<OperationCanceledException>(() => MxlWriter.WriteBytesAtomically(new byte[] { 1, 2, 3 }, plain, cts.Token));
        Assert.Equal("EXISTING", await File.ReadAllTextAsync(plain, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(Directory.EnumerateFiles(dir), f => f.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Extraction_failure_leaves_an_existing_musicxml_untouched()
    {
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, "broken.mxl");
        var output = Path.Combine(dir, "broken.musicxml");
        await File.WriteAllBytesAsync(input, MakeZip(("not-music.xml", "x")), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(output, "EXISTING-CONTENT", TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "musicxml", Output = { Conflict = ConflictPolicy.Overwrite } });

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("EXISTING-CONTENT", await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken));
    }

    private static Score CreateScore() =>
        new("Title", 4, [new ScorePart("P1", "Piano", false, 1, ClefKind.Treble, null,
            [new ScoreMeasure(1, 16, new TimeSignature(4, 4), new KeySignature(0, false), 120, [[
                new ScoreElement(false, false, false, false, new SpelledPitch('C', 0, 4), 16, "whole", 0, false, false, 1, 1)]] )])]);
}
