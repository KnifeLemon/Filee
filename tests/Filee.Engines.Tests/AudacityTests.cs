// Audacity projects (.aup4, .aup3, #1767): read by Filee itself and mixed down to 32-bit float WAV, which FFmpeg turns
// into the other audio formats. Every project is built here (AudacityBuilder).

using System.Buffers.Binary;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Geo.GeoPackage;
using static Filee.Engines.Tests.AudacityBuilder;

namespace Filee.Engines.Tests;

public class AudacityTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private sealed record Wav(int Channels, int Rate, float[] Samples)
    {
        public float[] Channel(int channel) => [.. Samples.Where((_, i) => i % Channels == channel)];
    }

    private static Wav ReadWav(string path)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.Equal("RIFF"u8.ToArray(), bytes[..4]);
        Assert.Equal((uint)bytes.Length - 8, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        int channels = 0, rate = 0;
        for (var at = 12; at + 8 <= bytes.Length;)
        {
            var id = System.Text.Encoding.ASCII.GetString(bytes, at, 4);
            var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at + 4));
            if (id == "fmt ")
            {
                Assert.Equal(3, BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(at + 8)));
                channels = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(at + 10));
                rate = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at + 12));
                Assert.Equal(32, BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(at + 22)));
            }
            if (id == "data")
            {
                var samples = new float[size / 4];
                Buffer.BlockCopy(bytes, at + 8, samples, 0, size);
                return new Wav(channels, rate, samples);
            }
            at += 8 + size + (size & 1);
        }
        throw new InvalidDataException("no data chunk");
    }

    private string Write(byte[] database, string name = "song.aup3", byte[]? wal = null)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, database);
        if (wal is not null)
            File.WriteAllBytes(path + "-wal", wal);
        return path;
    }

    private async Task<(Wav Wav, FileResult File)> MixAsync(AudacityBuilder project, string name = "song.aup3") =>
        await MixFileAsync(Write(project.Build(), name));

    private async Task<(Wav Wav, FileResult File)> MixFileAsync(string path)
    {
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "wav" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return (ReadWav(job.Outputs.Single()), job.Files.Single());
    }

    private async Task<string?> RefusalAsync(byte[] database)
    {
        var path = Write(database);
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "wav" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));
        return job.Files.Single().ErrorKey;
    }

    private static void Near(float[] expected, float[] actual, double tolerance = 1e-6)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
            Assert.True(Math.Abs(expected[i] - actual[i]) <= tolerance, $"sample {i}: expected {expected[i]}, got {actual[i]}");
    }

    private static AudacityBuilder OneClip(object block, int rate = 8000)
    {
        var project = new AudacityBuilder(rate);
        project.Clip(project.Track(), 0, block);
        return project;
    }

    [Theory]
    [InlineData("song.aup3")]
    [InlineData("song.aup4")]
    public async Task A_16_bit_clip_is_mixed_at_the_projects_rate_as_mono(string name)
    {
        var (wav, file) = await MixAsync(OneClip(new short[] { 16384, -16384, 0, -32768 }), name);

        Assert.Equal((1, 8000), (wav.Channels, wav.Rate));
        Near([0.5f, -0.5f, 0, -1], wav.Samples);
        Assert.Null(file.NoticeKey);
    }

    [Fact]
    public async Task A_24_bit_clip_is_read_from_four_byte_integers() =>
        Near([0.5f, -0.5f, -1], (await MixAsync(OneClip(new[] { 4194304, -4194304, -8388608 }))).Wav.Samples);

    [Fact]
    public async Task A_float_clip_keeps_its_values_also_over_full_scale() =>
        Near([0.25f, 1.5f, -2], (await MixAsync(OneClip(new[] { 0.25f, 1.5f, -2f }))).Wav.Samples);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public async Task Every_character_size_of_the_binary_xml_is_read(int charSize)
    {
        var project = OneClip(new[] { 0.5f });
        project.Root.Children[0].Set("name", "Sprecher ä");

        var (wav, _) = await MixFileAsync(Write(project.Build(Encode(project.Root, charSize))));

        Near([0.5f], wav.Samples);
    }

    [Fact]
    public async Task Tracks_are_summed_without_clipping()
    {
        var project = new AudacityBuilder();
        project.Clip(project.Track(), 0, Constant(0.5f, 4));
        project.Clip(project.Track(), 0, Constant(0.75f, 2));

        Near([1.25f, 1.25f, 0.5f, 0.5f], (await MixAsync(project)).Wav.Samples);
    }

    [Fact]
    public async Task Clips_are_placed_by_offset_and_trims_and_cut_at_zero()
    {
        var project = new AudacityBuilder();
        var track = project.Track();
        // Samples 1..8 (×0.1) at frame 4, two trimmed on the left and three on the right: frames 6..8 hold 3, 4, 5.
        float[] ramp = [.1f, .2f, .3f, .4f, .5f, .6f, .7f, .8f];
        project.Clip(track, 4 / 8000.0, ramp).Set("trimLeft", 2 / 8000.0).Set("trimRight", 3 / 8000.0);
        // Starts two frames before zero: only its last sample is heard.
        project.Clip(project.Track(), -2 / 8000.0, new[] { 0.9f, 0.9f, 0.05f });

        Near([0.05f, 0, 0, 0, 0, 0, .3f, .4f, .5f], (await MixAsync(project)).Wav.Samples);
    }

    [Fact]
    public async Task Silent_blocks_and_several_blocks_follow_each_other()
    {
        var project = new AudacityBuilder();
        project.Clip(project.Track(), 0, new[] { 0.5f }, 3, new short[] { 8192 });

        Near([0.5f, 0, 0, 0, 0.25f], (await MixAsync(project)).Wav.Samples);
    }

    [Fact]
    public async Task Track_gain_and_clip_gain_scale_the_samples()
    {
        var project = new AudacityBuilder();
        project.Clip(project.Track(("gain", 0.5)), 0, Constant(0.8f, 3)).Set("gain", 0.5);

        Near(Constant(0.2f, 3), (await MixAsync(project)).Wav.Samples);
    }

    [Theory]
    [InlineData(1.0, 0f, 0.8f)]
    [InlineData(0.5, 0.4f, 0.8f)]
    [InlineData(-0.75, 0.8f, 0.2f)]
    public async Task A_panned_mono_track_makes_a_stereo_mix(double pan, float left, float right)
    {
        var project = new AudacityBuilder();
        project.Clip(project.Track(("pan", pan)), 0, Constant(0.8f, 2));

        var (wav, _) = await MixAsync(project);

        Assert.Equal(2, wav.Channels);
        Near([left, right, left, right], wav.Samples);
    }

    [Theory]
    [InlineData(null, 0.1f)]
    [InlineData(true, 0.1f)]
    [InlineData(false, 0.505f)]
    public async Task The_envelope_is_exponential_between_points_unless_it_says_linear(bool? db, float middle)
    {
        var project = new AudacityBuilder();
        var clip = project.Clip(project.Track(), 0, Constant(1, 9));
        var envelope = new AupElement("envelope", ("numpoints", 2u)).Add(
            new AupElement("controlpoint", ("t", 2 / 8000.0), ("val", 1.0)),
            new AupElement("controlpoint", ("t", 6 / 8000.0), ("val", 0.01)));
        if (db is { } value)
            envelope.Set("db", value);
        clip.Add(envelope);

        var samples = (await MixAsync(project)).Wav.Samples;

        Near([1, 1, 1], samples[..3]);
        Assert.Equal(middle, samples[4], 0.0001);
        Near([0.01f, 0.01f, 0.01f], samples[6..]);
    }

    [Theory]
    [InlineData(false, false, false, false, 0.75f)]
    [InlineData(true, false, false, false, 0.25f)]
    [InlineData(false, false, false, true, 0.25f)]
    [InlineData(true, true, false, false, 0.5f)]
    public async Task Mute_and_solo_choose_the_audible_tracks(bool muteFirst, bool soloFirst, bool soloSecond, bool soloSecondOnly, float expected)
    {
        var project = new AudacityBuilder();
        project.Clip(project.Track(("mute", muteFirst), ("solo", soloFirst)), 0, Constant(0.5f, 2));
        project.Clip(project.Track(("solo", soloSecond || soloSecondOnly)), 0, Constant(0.25f, 2));

        Near(Constant(expected, 2), (await MixAsync(project)).Wav.Samples);
    }

    [Fact]
    public async Task Linked_tracks_are_the_two_sides_of_a_stereo_track_with_the_first_ones_settings()
    {
        var project = new AudacityBuilder();
        project.Clip(project.Track(("channel", 0), ("linked", 2), ("gain", 0.5)), 0, Constant(0.5f, 2));
        project.Clip(project.Track(("channel", 1), ("gain", 1.0)), 0, Constant(1, 2));

        var (wav, _) = await MixAsync(project);

        Assert.Equal(2, wav.Channels);
        Near([.25f, .5f, .25f, .5f], wav.Samples);
    }

    [Fact]
    public async Task A_clip_with_two_sequences_is_stereo()
    {
        var project = new AudacityBuilder();
        project.Clip(project.Track(), 0, Constant(0.5f, 2)).Add(project.Sequence(Constant(-0.5f, 2)));

        var (wav, _) = await MixAsync(project, "song.aup4");

        Near([.5f, -.5f, .5f, -.5f], wav.Samples);
    }

    [Fact]
    public async Task A_cut_line_inside_a_clip_is_not_heard()
    {
        var project = new AudacityBuilder();
        var clip = project.Clip(project.Track(), 0, Constant(0.5f, 2));
        clip.Add(new AupElement("waveclip", ("offset", 0.0)).Add(project.Sequence(Constant(0.5f, 50))));

        Near(Constant(0.5f, 2), (await MixAsync(project)).Wav.Samples);
    }

    [Fact]
    public async Task A_track_at_another_rate_is_resampled()
    {
        var project = new AudacityBuilder(8000);
        project.Clip(project.Track(("rate", 4000)), 0, Constant(0.5f, 500));

        var (wav, _) = await MixAsync(project);

        Assert.Equal((8000, 1000), (wav.Rate, wav.Samples.Length));
        Near(Constant(0.5f, 800), wav.Samples[100..900], 0.002);
    }

    [Fact]
    public async Task A_sine_keeps_its_shape_through_the_resampler()
    {
        var project = new AudacityBuilder(48000);
        project.Clip(project.Track(("rate", 44100)), 0, Enumerable.Range(0, 4410).Select(i => (float)Math.Sin(2 * Math.PI * 1000 * i / 44100)).ToArray());

        var samples = (await MixAsync(project)).Wav.Samples;

        Assert.Equal(4800, samples.Length);
        Near(Enumerable.Range(200, 4400).Select(i => (float)Math.Sin(2 * Math.PI * 1000 * i / 48000)).ToArray(), samples[200..4600], 0.002);
    }

    [Fact]
    public async Task Blocks_of_a_megabyte_are_read_by_their_row()
    {
        var project = new AudacityBuilder();
        var block = Enumerable.Range(0, 262144).Select(i => i / 262144f).ToArray();
        var track = project.Track();
        project.Clip(track, 0, block, block.Reverse().ToArray());

        var samples = (await MixAsync(project)).Wav.Samples;

        Assert.Equal(524288, samples.Length);
        Near([block[0], block[^1], block[^1], block[0]], [samples[0], samples[262143], samples[262144], samples[^1]]);
    }

    [Theory]
    [InlineData("clipStretchRatio", 1.5)]
    [InlineData("centShift", 100)]
    [InlineData("rawAudioTempo", 90.0)]
    public async Task A_stretched_clip_is_left_out_and_noted(string attribute, object value)
    {
        var project = new AudacityBuilder();
        project.Root.Set("time_signature_tempo", 120.0);
        var track = project.Track();
        project.Clip(track, 0, Constant(0.5f, 2));
        project.Clip(track, 2 / 8000.0, Constant(0.5f, 2)).Set(attribute, value);

        var (wav, file) = await MixAsync(project);

        Near([0.5f, 0.5f], wav.Samples);
        Assert.Equal("notice.audacity_left_out", file.NoticeKey);
        Assert.Equal([new NoticeCount("notice.audacity_count.stretched", 1)], file.NoticeCounts!.Counts);
    }

    /// <summary>Audacity 3 fits every clip to the project's tempo, Audacity 4 only those marked for it.</summary>
    [Theory]
    [InlineData(90.0, 0.75 * 16 / 9, null, null, true)] // 3.x: the two ratios cancel out
    [InlineData(90.0, 1.0, null, false, true)]
    [InlineData(90.0, 1.0, null, true, false)]
    [InlineData(90.0, 1.0, 90.0, true, true)]
    [InlineData(120.0, 1.0, 90.0, false, false)]
    public async Task A_clip_of_another_tempo_is_only_left_out_when_it_is_stretched(
        double raw, double ratio, double? clipTempo, bool? match, bool heard)
    {
        var project = new AudacityBuilder();
        project.Root.Set("time_signature_tempo", 120.0);
        var track = project.Track();
        project.Clip(track, 0, Constant(0.5f, 2));
        var clip = project.Clip(track, 2 / 8000.0, Constant(0.5f, 2));
        clip.Set("rawAudioTempo", raw);
        clip.Set("clipStretchRatio", ratio);
        if (clipTempo is { } tempo)
            clip.Set("clipTempo", tempo);
        if (match is { } fitted)
            clip.Set("clipStretchToMatchTempo", fitted);

        var (wav, file) = await MixAsync(project);

        Assert.Equal(heard ? 4 : 2, wav.Samples.Length);
        Assert.Equal(heard ? null : "notice.audacity_left_out", file.NoticeKey);
    }

    [Fact]
    public async Task A_project_of_only_stretched_clips_is_refused()
    {
        var project = OneClip(Constant(0.5f, 2));
        project.Root.Children[0].Children[0].Set("clipStretchRatio", 2.0);

        Assert.Equal("error.audacity_only_stretched", await RefusalAsync(project.Build()));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Only_active_realtime_effects_are_noted(bool active, int noted)
    {
        var project = OneClip(Constant(0.5f, 2));
        project.Root.Children[0].Add(new AupElement("effects", ("active", active)).Add(new AupElement("effect", ("id", "reverb"))));

        var (wav, file) = await MixAsync(project);

        Near([0.5f, 0.5f], wav.Samples);
        Assert.Equal(noted == 0 ? null : "notice.audacity_left_out", file.NoticeKey);
        Assert.Equal(noted, file.NoticeCounts?.Counts.Single().Count ?? 0);
    }

    [Fact]
    public async Task Unsaved_work_in_autosave_wins_over_the_saved_document()
    {
        var project = OneClip(Constant(0.5f, 2));
        var saved = Encode(project.Root);
        project.Root.Children[0].Set("gain", 0.5);

        var (wav, file) = await MixFileAsync(Write(project.Build(saved, autosave: Encode(project.Root))));

        Near([0.25f, 0.25f], wav.Samples);
        Assert.Null(file.NoticeKey);
    }

    [Fact]
    public async Task A_damaged_autosave_falls_back_to_the_saved_document_and_says_so()
    {
        var project = OneClip(Constant(0.5f, 2));
        var saved = Encode(project.Root);

        var (wav, file) = await MixFileAsync(Write(project.Build(saved, autosave: (saved.Dict, saved.Doc[..(saved.Doc.Length / 2)]))));

        Near([0.5f, 0.5f], wav.Samples);
        Assert.Equal([new NoticeCount("notice.audacity_count.autosave", 1)], file.NoticeCounts!.Counts);
    }

    [Theory]
    [InlineData(true, false, false, 0.25f)]
    [InlineData(true, true, false, 0.25f)]
    [InlineData(false, false, false, 0.5f)]
    [InlineData(true, false, true, 0.5f)]
    public async Task Committed_frames_of_the_wal_are_read(bool commit, bool bigEndian, bool badChecksum, float expected)
    {
        var project = OneClip(Constant(0.5f, 2));
        var old = project.Build();
        project.Root.Children[0].Set("gain", 0.5);
        var path = Write(old, wal: Wal(old, project.Build(), project.PageSize, commit, bigEndian, badChecksum));

        Near([expected, expected], (await MixFileAsync(path)).Wav.Samples);
        Assert.Equal(old, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task A_wal_that_adds_pages_holds_new_blocks()
    {
        var project = OneClip(Constant(0.5f, 2));
        var old = project.Build();
        project.Clip(project.Track(), 0, Constant(0.25f, 5000));
        var path = Write(old, wal: Wal(old, project.Build(), project.PageSize));

        var samples = (await MixFileAsync(path)).Wav.Samples;

        Assert.Equal(5000, samples.Length);
        Near([0.75f, 0.25f], [samples[0], samples[^1]]);
    }

    [Theory]
    [InlineData(360_000.0, "error.document_too_large")]
    [InlineData(1e300, "error.document_too_large")]
    [InlineData(double.NaN, "error.audacity_damaged")]
    [InlineData(double.PositiveInfinity, "error.audacity_damaged")]
    public async Task An_impossible_offset_is_refused_before_anything_is_written(double offset, string error)
    {
        var project = new AudacityBuilder();
        project.Clip(project.Track(), offset, Constant(0.5f, 2));

        Assert.Equal(error, await RefusalAsync(project.Build()));
    }

    [Fact]
    public async Task One_block_used_over_and_over_is_bounded()
    {
        var project = OneClip(3);
        var sequence = project.Root.Children[0].Children[0].Children[0];
        sequence.Children.Clear();
        const int length = 4_000_000;
        for (var i = 0; i < 200; i++)
            sequence.Add(new AupElement("waveblock", ("start", (long)i * length), ("blockid", -(long)length)));
        sequence.Set("numsamples", 200L * length);

        Assert.Equal("error.document_too_large", await RefusalAsync(project.Build()));
    }

    [Theory]
    [InlineData("tracks")]
    [InlineData("depth")]
    [InlineData("envelope")]
    [InlineData("names")]
    public async Task Too_many_of_anything_is_refused(string what)
    {
        var project = OneClip(Constant(0.5f, 2));
        switch (what)
        {
            case "tracks":
                for (var i = 0; i < 300; i++)
                    project.Track();
                break;
            case "depth":
                var parent = project.Root;
                for (var i = 0; i < 100; i++)
                {
                    var child = new AupElement("tags");
                    parent.Add(child);
                    parent = child;
                }
                break;
            case "envelope":
                var envelope = new AupElement("envelope");
                for (var i = 0; i < 200_001; i++)
                    envelope.Add(new AupElement("controlpoint", ("t", 0.0), ("val", 1.0)));
                project.Root.Children[0].Children[0].Add(envelope);
                break;
            case "names":
                for (var i = 0; i < 5000; i++)
                    project.Root.Set("a" + i, 1);
                break;
        }

        Assert.Equal("error.document_too_large", await RefusalAsync(project.Build()));
    }

    [Theory]
    [InlineData("truncated", "error.audacity_damaged")]
    [InlineData("unknown token", "error.audacity_unsupported")]
    [InlineData("unknown name", "error.audacity_damaged")]
    [InlineData("negative length", "error.audacity_damaged")]
    [InlineData("char size", "error.audacity_unsupported")]
    public async Task A_damaged_document_is_refused(string what, string error)
    {
        var (dict, doc) = Encode(OneClip(Constant(0.5f, 2)).Root);
        switch (what)
        {
            case "truncated": doc = doc[..^3]; break;
            case "unknown token": doc = [.. doc, 99]; break;
            case "unknown name": dict = dict[..2]; break;
            case "negative length": doc = [12, 255, 255, 255, 255]; break;
            case "char size": dict[1] = 3; break;
        }

        Assert.Equal(error, await RefusalAsync(OneClip(Constant(0.5f, 2)).Build((dict, doc))));
    }

    [Theory]
    [InlineData("missing block")]
    [InlineData("short block")]
    [InlineData("unknown format")]
    public async Task A_block_that_does_not_fit_is_refused(string what)
    {
        var project = OneClip(Constant(0.5f, 4));
        var sequence = project.Root.Children[0].Children[0].Children[0];
        if (what == "missing block")
            sequence.Children[0].Set("blockid", 77L);
        if (what == "short block")
            sequence.Set("numsamples", 5L);
        if (what == "unknown format")
            sequence.Children[0].Set("blockid", project.Block(123, new byte[16]));

        Assert.Equal("error.audacity_damaged", await RefusalAsync(project.Build()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_project_with_nothing_to_hear_is_refused(bool muted)
    {
        var project = new AudacityBuilder();
        project.Root.Add(new AupElement("labeltrack", ("name", "Labels")));
        if (muted)
            project.Clip(project.Track(("mute", true)), 0, Constant(0.5f, 2));

        Assert.Equal("error.audacity_no_audio", await RefusalAsync(project.Build()));
    }

    [Fact]
    public async Task Another_database_or_file_is_not_a_project()
    {
        var db = new GeoPackageTests.TestSqliteBuilder();
        db.AddTable("notes", "CREATE TABLE notes (id INTEGER PRIMARY KEY, text TEXT)", [(1, [null, "hi"])]);

        Assert.Equal("error.audacity_not_project", await RefusalAsync(db.Build()));
        Assert.Equal("error.audacity_not_project", await RefusalAsync(new byte[4096]));
    }

    [Fact]
    public void Every_audio_target_is_reached_through_wav()
    {
        var planner = new RoutePlanner(fx.Converters);
        foreach (var target in Filee.Engines.Media.MediaEncoding.AudioTargets.Keys.Where(t => t != "wav"))
        {
            var route = planner.Plan("aup4", target);
            Assert.NotNull(route);
            Assert.Equal(["audacity", "ffmpeg"], route.Steps.Select(s => s.Converter.Id));
        }
        Assert.Equal(["audacity"], planner.Plan("aup4", "wav")!.Steps.Select(s => s.Converter.Id));
        Assert.Null(planner.Plan("aup4", "mp4"));
    }

    [Fact]
    public async Task A_project_becomes_an_mp3_with_ffmpeg()
    {
        Assert.SkipUnless(fx.Converters.Single(c => c.Id == "ffmpeg").GetStatus().IsAvailable, "FFmpeg is not installed");
        var project = OneClip(Constant(0.5f, 16000));

        var job = await fx.ConvertAsync([Write(project.Build(), "talk.aup4")], new Preset { TargetFormat = "mp3" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.True(new FileInfo(job.Outputs.Single()).Length > 1000);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(17)]
    public void A_row_is_found_by_its_rowid(long rowId)
    {
        var db = new GeoPackageTests.TestSqliteBuilder(512);
        db.AddTable("t", "CREATE TABLE t (id INTEGER PRIMARY KEY, text TEXT)",
            [.. Enumerable.Range(1, 16).Select(i => ((long)i, new object?[] { null, new string('x', i * 100) }))], forceInterior: true);
        using var file = SqliteFile.Open(new MemoryStream(db.Build()), ownsStream: true, TestContext.Current.CancellationToken);
        var table = file.FindTable("t")!;

        // Read more often than the file is long: a lookup must not count towards the scan's "overlapping cells" budget.
        for (var i = 0; i < 100; i++)
        {
            var found = file.TryReadRow(table, rowId, TestContext.Current.CancellationToken, out var row);
            Assert.Equal(rowId <= 16, found);
            if (found)
                Assert.Equal((rowId, rowId, (int)rowId * 100), (row.RowId, (long)row.Values[0]!, ((string)row.Values[1]!).Length));
        }
    }
}
