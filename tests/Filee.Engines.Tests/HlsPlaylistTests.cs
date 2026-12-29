// Local HLS playlists (.m3u8, #689): pure parser tests (VOD TS, fMP4 EXT-X-MAP, BOM/CRLF, comments, percent-encoding,
// subfolders, and all offline/security/feature refusals), synthetic byte-concatenation tests for TS and fMP4 without
// FFmpeg, and an end-to-end JobQueue test to MP4 when FFmpeg is installed.

using System.Globalization;
using System.Text;
using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Media;

namespace Filee.Engines.Tests;

[Collection(nameof(FfmpegCollection))]
public sealed class HlsPlaylistTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly (string Ffmpeg, string Ffprobe)? Tools = FfmpegConverter.Locate();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipUnlessFfmpegInstalled() =>
        Assert.SkipUnless(Tools is not null, "FFmpeg is not installed (pwsh build/fetch-engines.ps1 -Only ffmpeg)");

    private static void AssertDone(ConversionJob job) =>
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));

    // ───────────────────────── Pure parser tests (no files) ─────────────────────────

    [Fact]
    public void Plain_vod_playlist_parses_ordered_ts_segments()
    {
        const string text = """
            #EXTM3U
            #EXT-X-VERSION:3
            #EXT-X-TARGETDURATION:10
            #EXT-X-MEDIA-SEQUENCE:0
            #EXTINF:9.009,
            seg001.ts
            #EXTINF:9.009,
            seg002.ts
            #EXTINF:3.003,
            seg003.ts
            #EXT-X-ENDLIST
            """;

        var parsed = HlsPlaylistConverter.Parse(text);

        Assert.Equal("ts", parsed.InnerFormat);
        Assert.Equal(["seg001.ts", "seg002.ts", "seg003.ts"], parsed.Segments);
    }

    [Fact]
    public void Ext_x_map_playlist_parses_as_mp4_with_init_segment_first()
    {
        const string text = """
            #EXTM3U
            #EXT-X-VERSION:7
            #EXT-X-TARGETDURATION:6
            #EXT-X-MAP:URI="init.mp4"
            #EXTINF:6.0,
            frag1.m4s
            #EXTINF:6.0,
            frag2.m4s
            #EXT-X-ENDLIST
            """;

        var parsed = HlsPlaylistConverter.Parse(text);

        Assert.Equal("mp4", parsed.InnerFormat);
        Assert.Equal(["init.mp4", "frag1.m4s", "frag2.m4s"], parsed.Segments);
    }

    [Fact]
    public void Bom_crlf_comments_unknown_tags_method_none_percent_encoding_and_subfolders_are_allowed()
    {
        var text = "\uFEFF#EXTM3U\r\n"
            + "# plain comment\r\n"
            + "#EXT-X-UNKNOWN-TAG:FOO=BAR\r\n"
            + "#EXT-X-KEY:METHOD=NONE\r\n"
            + "#EXT-X-DISCONTINUITY\r\n"
            + "#EXTINF:4.0,\r\n"
            + "my%20clips/part%201.ts\r\n"
            + "#EXTINF:4.0,\r\n"
            + @"sub\nested\part2.ts" + "\r\n"
            + "#EXTINF:4.0,\r\n"
            + "sub/../part3.ts\r\n"
            + "#EXT-X-ENDLIST\r\n";

        var parsed = HlsPlaylistConverter.Parse(text);

        Assert.Equal("ts", parsed.InnerFormat);
        Assert.Equal(["my clips/part 1.ts", "sub/nested/part2.ts", "part3.ts"], parsed.Segments);
    }

    [Fact]
    public void Missing_extm3u_header_is_refused()
    {
        var ex = Assert.Throws<ConversionRefusedException>(() => HlsPlaylistConverter.Parse("seg1.ts\nseg2.ts\n"));
        Assert.Equal("error.m3u8_invalid", ex.ErrorKey);

        var empty = Assert.Throws<ConversionRefusedException>(() => HlsPlaylistConverter.Parse(""));
        Assert.Equal("error.m3u8_invalid", empty.ErrorKey);
    }

    [Fact]
    public void Master_playlist_is_refused()
    {
        const string master = """
            #EXTM3U
            #EXT-X-STREAM-INF:BANDWIDTH=1280000,RESOLUTION=1280x720
            720p/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=2560000,RESOLUTION=1920x1080
            1080p/index.m3u8
            """;

        var ex = Assert.Throws<ConversionRefusedException>(() => HlsPlaylistConverter.Parse(master));
        Assert.Equal("error.m3u8_master_playlist", ex.ErrorKey);
    }

    [Theory]
    [InlineData("http://example.com/seg1.ts")]
    [InlineData("https://cdn.example.com/live/001.ts")]
    [InlineData("ftp://files.example.com/001.ts")]
    [InlineData("data:video/mp2t;base64,R0AA")]
    [InlineData("file:///C:/video/001.ts")]
    public void Online_or_scheme_uris_are_refused(string uri)
    {
        var playlist = $"#EXTM3U\n#EXTINF:5.0,\n{uri}\n";
        var ex = Assert.Throws<ConversionRefusedException>(() => HlsPlaylistConverter.Parse(playlist));
        Assert.Equal("error.m3u8_online", ex.ErrorKey);

        var mapPlaylist = $"#EXTM3U\n#EXT-X-MAP:URI=\"{uri}\"\n#EXTINF:5.0,\nfrag1.m4s\n";
        var mapEx = Assert.Throws<ConversionRefusedException>(() => HlsPlaylistConverter.Parse(mapPlaylist));
        Assert.Equal("error.m3u8_online", mapEx.ErrorKey);
    }

    [Fact]
    public void Encrypted_playlist_is_refused_while_method_none_is_allowed()
    {
        const string encrypted = """
            #EXTM3U
            #EXT-X-KEY:METHOD=AES-128,URI="key.bin"
            #EXTINF:5.0,
            seg1.ts
            """;

        var ex = Assert.Throws<ConversionRefusedException>(() => HlsPlaylistConverter.Parse(encrypted));
        Assert.Equal("error.m3u8_encrypted", ex.ErrorKey);
        Assert.Equal("AES-128", ex.Detail);

        const string unencrypted = """
            #EXTM3U
            #EXT-X-KEY:METHOD=NONE
            #EXTINF:5.0,
            seg1.ts
            """;

        var parsed = HlsPlaylistConverter.Parse(unencrypted);
        Assert.Equal(["seg1.ts"], parsed.Segments);
    }

    [Fact]
    public void Byterange_tag_and_map_byterange_are_refused()
    {
        const string segRange = """
            #EXTM3U
            #EXTINF:5.0,
            #EXT-X-BYTERANGE:1024@0
            video.ts
            """;

        var ex = Assert.Throws<ConversionRefusedException>(() => HlsPlaylistConverter.Parse(segRange));
        Assert.Equal("error.m3u8_unsupported", ex.ErrorKey);
        Assert.Equal("BYTERANGE", ex.Detail);

        const string mapRange = """
            #EXTM3U
            #EXT-X-MAP:URI="init.mp4",BYTERANGE="720@0"
            #EXTINF:5.0,
            frag1.m4s
            """;

        var mapEx = Assert.Throws<ConversionRefusedException>(() => HlsPlaylistConverter.Parse(mapRange));
        Assert.Equal("error.m3u8_unsupported", mapEx.ErrorKey);
        Assert.Equal("BYTERANGE", mapEx.Detail);
    }

    [Theory]
    [InlineData(@"..\x.ts")]
    [InlineData("../x.ts")]
    [InlineData("sub/../../x.ts")]
    [InlineData("%2e%2e/x.ts")]
    [InlineData("/abs/x.ts")]
    [InlineData(@"\abs\x.ts")]
    [InlineData(@"C:\x.ts")]
    [InlineData("C:x.ts")]
    [InlineData(@"\\server\share\x.ts")]
    [InlineData("//server/share/x.ts")]
    public void Paths_outside_playlist_folder_are_refused(string badEntry)
    {
        var playlist = $"#EXTM3U\n#EXTINF:5.0,\n{badEntry}\n";
        var ex = Assert.Throws<ConversionRefusedException>(() => HlsPlaylistConverter.Parse(playlist));
        Assert.Equal("error.m3u8_path_outside", ex.ErrorKey);
        Assert.Equal(badEntry, ex.Detail);
    }

    [Fact]
    public void Empty_playlist_and_init_only_playlist_are_refused()
    {
        var ex1 = Assert.Throws<ConversionRefusedException>(() => HlsPlaylistConverter.Parse("#EXTM3U\n#EXT-X-ENDLIST\n"));
        Assert.Equal("error.m3u8_empty", ex1.ErrorKey);

        var ex2 = Assert.Throws<ConversionRefusedException>(() =>
            HlsPlaylistConverter.Parse("#EXTM3U\n#EXT-X-MAP:URI=\"init.mp4\"\n#EXT-X-ENDLIST\n"));
        Assert.Equal("error.m3u8_empty", ex2.ErrorKey);
    }

    [Fact]
    public void Too_many_segments_and_oversized_playlist_are_refused()
    {
        var playlist = "#EXTM3U\n#EXTINF:1,\na.ts\n#EXTINF:1,\nb.ts\n#EXTINF:1,\nc.ts\n#EXTINF:1,\nd.ts\n";
        var ex = Assert.Throws<ConversionRefusedException>(() => HlsPlaylistConverter.Parse(playlist, maxSegments: 3));
        Assert.Equal("error.m3u8_too_large", ex.ErrorKey);
        Assert.Equal("4 > 3", ex.Detail);

        var folder = fx.NewFolder();
        var path = Path.Combine(folder, "big.m3u8");
        File.WriteAllText(path, "#EXTM3U\n" + new string('#', 200) + "\na.ts\n");
        var capped = new HlsPlaylistConverter { MaxPlaylistBytes = 64 };
        var sizeEx = Assert.Throws<ConversionRefusedException>(() => capped.InnerFormat(path, "m3u8"));
        Assert.Equal("error.m3u8_too_large", sizeEx.ErrorKey);
    }

    // ───────────────────────── Route & conversion tests (no FFmpeg needed) ─────────────────────────

    [Fact]
    public void Planner_routes_m3u8_through_hls_converter_never_directly_to_ffmpeg()
    {
        Assert.DoesNotContain(new FfmpegConverter().Edges, e => e.From == "m3u8" || e.To == "m3u8");
        Assert.DoesNotContain(new WhisperConverter().Edges, e => e.From == "m3u8");

        var planner = fx.Catalog.CreatePlanner(["hls", "ffmpeg", "whisper"]);

        var tsToMp4 = planner.PlanThrough("m3u8", "ts", "mp4");
        Assert.NotNull(tsToMp4);
        Assert.Equal([("hls", "m3u8", "ts"), ("ffmpeg", "ts", "mp4")],
            tsToMp4.Steps.Select(s => (s.Converter.Id, s.From, s.To)));

        var tsToMkv = planner.PlanThrough("m3u8", "ts", "mkv");
        Assert.NotNull(tsToMkv);
        Assert.Equal([("hls", "m3u8", "ts"), ("ffmpeg", "ts", "mkv")],
            tsToMkv.Steps.Select(s => (s.Converter.Id, s.From, s.To)));

        var mp4Direct = planner.PlanThrough("m3u8", "mp4", "mp4");
        Assert.NotNull(mp4Direct);
        Assert.Equal([("hls", "m3u8", "mp4")],
            mp4Direct.Steps.Select(s => (s.Converter.Id, s.From, s.To)));

        var mp4Reencoded = planner.PlanThrough("m3u8", "mp4", "mp4", reprocess: true);
        Assert.NotNull(mp4Reencoded);
        Assert.Equal([("hls", "m3u8", "mp4"), ("ffmpeg", "mp4", "mp4")],
            mp4Reencoded.Steps.Select(s => (s.Converter.Id, s.From, s.To)));

        var tsToMp3 = planner.PlanThrough("m3u8", "ts", "mp3");
        Assert.NotNull(tsToMp3);
        Assert.Equal([("hls", "m3u8", "ts"), ("ffmpeg", "ts", "mp3")],
            tsToMp3.Steps.Select(s => (s.Converter.Id, s.From, s.To)));

        var tsCaption = planner.PlanThrough("m3u8", "ts", "srt", caption: true);
        Assert.NotNull(tsCaption);
        Assert.Equal([("hls", "m3u8", "ts"), ("whisper", "ts", "srt")],
            tsCaption.Steps.Select(s => (s.Converter.Id, s.From, s.To)));
    }

    [Fact]
    public async Task Ts_segments_concatenate_in_playlist_order_without_ffmpeg()
    {
        var folder = fx.NewFolder();
        Directory.CreateDirectory(Path.Combine(folder, "sub dir"));
        byte[] seg1 = [0x47, 0x40, 0x00, 0x10, 0x01, 0x02, 0x03];
        byte[] seg2 = [0x47, 0x40, 0x00, 0x11, 0x04, 0x05];
        byte[] seg3 = [0x47, 0x40, 0x00, 0x12, 0x06, 0x07, 0x08, 0x09];
        await File.WriteAllBytesAsync(Path.Combine(folder, "001.ts"), seg1, Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "sub dir", "002 part.ts"), seg2, Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "003.ts"), seg3, Ct);

        var playlist = Path.Combine(folder, "index.m3u8");
        await File.WriteAllTextAsync(playlist, """
            #EXTM3U
            #EXT-X-TARGETDURATION:6
            #EXTINF:6.0,
            001.ts
            #EXTINF:6.0,
            sub%20dir/002%20part.ts
            #EXTINF:6.0,
            003.ts
            #EXT-X-ENDLIST
            """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), Ct);

        var converter = new HlsPlaylistConverter();
        Assert.Equal("ts", converter.InnerFormat(playlist, "m3u8"));

        var job = await fx.ConvertAsync([playlist], new Preset { TargetFormat = "ts" });

        AssertDone(job);
        var output = Assert.Single(job.Outputs);
        Assert.Equal(Path.Combine(folder, "index.ts"), output);
        byte[] expected = [.. seg1, .. seg2, .. seg3];
        Assert.Equal(expected, await File.ReadAllBytesAsync(output, Ct));
        Assert.True(File.Exists(playlist));
    }

    [Fact]
    public async Task Fmp4_init_and_fragments_concatenate_in_order_without_ffmpeg()
    {
        var folder = fx.NewFolder();
        var init = MovieBoxes.Box("ftyp", Encoding.ASCII.GetBytes("iso6"), MovieBoxes.U32(0), Encoding.ASCII.GetBytes("iso6msdh"));
        var frag1 = MovieBoxes.Box("moof", [0x01, 0x02, 0x03, 0x04]);
        var frag2 = MovieBoxes.Box("moof", [0x05, 0x06, 0x07, 0x08]);
        await File.WriteAllBytesAsync(Path.Combine(folder, "init.mp4"), init, Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "seg1.m4s"), frag1, Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "seg2.m4s"), frag2, Ct);

        var playlist = Path.Combine(folder, "movie.m3u8");
        await File.WriteAllTextAsync(playlist, """
            #EXTM3U
            #EXT-X-VERSION:7
            #EXT-X-TARGETDURATION:4
            #EXT-X-MAP:URI="init.mp4"
            #EXTINF:4.0,
            seg1.m4s
            #EXTINF:4.0,
            seg2.m4s
            #EXT-X-ENDLIST
            """, Ct);

        var converter = new HlsPlaylistConverter();
        Assert.Equal("mp4", converter.InnerFormat(playlist, "m3u8"));

        var job = await fx.ConvertAsync([playlist], new Preset { TargetFormat = "mp4" });

        AssertDone(job);
        var output = Assert.Single(job.Outputs);
        Assert.Equal(Path.Combine(folder, "movie.mp4"), output);
        byte[] expected = [.. init, .. frag1, .. frag2];
        Assert.Equal(expected, await File.ReadAllBytesAsync(output, Ct));
    }

    [Fact]
    public async Task Missing_segment_and_bad_segment_bytes_are_refused()
    {
        var folder = fx.NewFolder();
        await File.WriteAllBytesAsync(Path.Combine(folder, "001.ts"), [0x47, 0x40, 0x00, 0x10], Ct);
        var missingPlaylist = Path.Combine(folder, "missing.m3u8");
        await File.WriteAllTextAsync(missingPlaylist, "#EXTM3U\n#EXTINF:5,\n001.ts\n#EXTINF:5,\n002.ts\n", Ct);

        var missingJob = await fx.ConvertAsync([missingPlaylist], new Preset { TargetFormat = "ts" });
        Assert.Equal(JobState.Failed, missingJob.State);
        Assert.Equal("error.m3u8_missing_segment", missingJob.Files.Single().ErrorKey);
        Assert.Equal("002.ts", missingJob.Files.Single().ErrorDetail);

        // Non-TS bytes where TS is expected.
        await File.WriteAllTextAsync(Path.Combine(folder, "not_ts.ts"), "<html>not video</html>", Ct);
        var badTsPlaylist = Path.Combine(folder, "bad_ts.m3u8");
        await File.WriteAllTextAsync(badTsPlaylist, "#EXTM3U\n#EXTINF:5,\nnot_ts.ts\n", Ct);

        var badTsJob = await fx.ConvertAsync([badTsPlaylist], new Preset { TargetFormat = "ts" });
        Assert.Equal(JobState.Failed, badTsJob.State);
        Assert.Equal("error.m3u8_bad_segment", badTsJob.Files.Single().ErrorKey);
        Assert.Equal("not_ts.ts", badTsJob.Files.Single().ErrorDetail);

        // Mixed EXT-X-MAP init box + TS media segment is refused.
        await File.WriteAllBytesAsync(Path.Combine(folder, "init.mp4"), MovieBoxes.Box("ftyp", Encoding.ASCII.GetBytes("iso6")), Ct);
        var mixedPlaylist = Path.Combine(folder, "mixed.m3u8");
        await File.WriteAllTextAsync(mixedPlaylist, "#EXTM3U\n#EXT-X-MAP:URI=\"init.mp4\"\n#EXTINF:5,\n001.ts\n", Ct);

        var mixedJob = await fx.ConvertAsync([mixedPlaylist], new Preset { TargetFormat = "mp4" });
        Assert.Equal(JobState.Failed, mixedJob.State);
        Assert.Equal("error.m3u8_bad_segment", mixedJob.Files.Single().ErrorKey);
        Assert.Equal("001.ts", mixedJob.Files.Single().ErrorDetail);
    }

    [Fact]
    public async Task Failed_conversion_leaves_existing_output_intact_and_cleans_temp_files()
    {
        var folder = fx.NewFolder();
        var existing = Path.Combine(folder, "clip.ts");
        await File.WriteAllTextAsync(existing, "keep-existing-output", Ct);

        // Refused during JobQueue planning (missing segment) leaves existing output untouched.
        var playlist = Path.Combine(folder, "clip.m3u8");
        await File.WriteAllTextAsync(playlist, "#EXTM3U\n#EXTINF:5,\nmissing.ts\n", Ct);

        var preset = new Preset
        {
            TargetFormat = "ts",
            Output = { Location = OutputLocation.SameFolder, Conflict = ConflictPolicy.Overwrite },
        };
        var job = await fx.ConvertAsync([playlist], preset);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.m3u8_missing_segment", job.Files.Single().ErrorKey);
        Assert.Equal("keep-existing-output", await File.ReadAllTextAsync(existing, Ct));

        // Direct ConvertAsync with mismatched target format (changed since planning) also leaves existing output intact.
        var init = MovieBoxes.Box("ftyp", Encoding.ASCII.GetBytes("iso6"));
        var frag = MovieBoxes.Box("moof", [1, 2, 3, 4]);
        await File.WriteAllBytesAsync(Path.Combine(folder, "init.mp4"), init, Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "frag.m4s"), frag, Ct);
        await File.WriteAllTextAsync(playlist, "#EXTM3U\n#EXT-X-MAP:URI=\"init.mp4\"\n#EXTINF:5,\nfrag.m4s\n", Ct);

        var converter = new HlsPlaylistConverter();
        var step = new ConversionStep(playlist, "m3u8", "ts", preset, new FixedAllocator(existing), fx.NewFolder());
        var ex = await Assert.ThrowsAsync<ConversionRefusedException>(() => converter.ConvertAsync(step, null, Ct));
        Assert.Equal("error.m3u8_bad_segment", ex.ErrorKey);
        Assert.Equal("keep-existing-output", await File.ReadAllTextAsync(existing, Ct));
        Assert.Empty(Directory.GetFiles(folder, "*.filee-tmp", new EnumerationOptions { AttributesToSkip = 0 }));
    }

    [Fact]
    public void Ffmpeg_is_never_given_a_playlist()
    {
        // The Cut a clip window, size estimates and thumbnails ask MediaInput too; nothing there has checked the segments.
        Assert.Equal("error.m3u8_unsupported", Assert.Throws<ConversionRefusedException>(() => MediaInput.For("index.m3u8")).ErrorKey);
        Assert.Equal("error.m3u8_unsupported", Assert.Throws<ConversionRefusedException>(() => MediaInput.For("index", "m3u8")).ErrorKey);
    }

    [Theory]
    [InlineData("seg1.ts?token=abc", "seg1.ts")]
    [InlineData("sub/seg%201.ts?a=1&b=../../x", "sub/seg 1.ts")]
    [InlineData("seg1.ts?next=https://example.com/", "seg1.ts")]
    [InlineData("what%3F.ts", "what?.ts")]
    public void A_query_after_a_segment_name_is_ignored(string entry, string expected) =>
        Assert.Equal([expected], HlsPlaylistConverter.Parse($"#EXTM3U\n#EXTINF:5,\n{entry}\n").Segments);

    [Theory]
    [InlineData("../x.ts?token=abc")]
    [InlineData("%2e%2e/x.ts?token=abc")]
    [InlineData("?token=abc")]
    public void A_query_does_not_hide_a_path_outside_the_folder(string entry) =>
        Assert.Equal("error.m3u8_path_outside",
            Assert.Throws<ConversionRefusedException>(() => HlsPlaylistConverter.Parse($"#EXTM3U\n#EXTINF:5,\n{entry}\n")).ErrorKey);

    [Fact]
    public async Task Segments_that_do_not_fit_on_the_drive_are_refused_before_anything_is_written()
    {
        var folder = fx.NewFolder();
        await File.WriteAllBytesAsync(Path.Combine(folder, "a.ts"), [0x47, 0x40, 0x00, 0x10], Ct);
        var playlist = Path.Combine(folder, "long.m3u8");
        await File.WriteAllTextAsync(playlist, "#EXTM3U\n" + string.Concat(Enumerable.Repeat("#EXTINF:5,\na.ts\n", 10)), Ct);
        var output = Path.Combine(folder, "long.ts");
        var step = new ConversionStep(playlist, "m3u8", "ts", new Preset { TargetFormat = "ts" }, new FixedAllocator(output), fx.NewFolder());

        var full = new HlsPlaylistConverter { FreeSpace = _ => 39 };
        var ex = await Assert.ThrowsAsync<ConversionRefusedException>(() => full.ConvertAsync(step, null, Ct));
        Assert.Equal("error.m3u8_not_enough_space", ex.ErrorKey);
        Assert.Equal(["a.ts", "long.m3u8"], Directory.EnumerateFiles(folder).Select(Path.GetFileName).Order());

        // Just enough, and a drive whose free space can't be read (a network share).
        await new HlsPlaylistConverter { FreeSpace = _ => 40 }.ConvertAsync(step, null, Ct);
        await new HlsPlaylistConverter { FreeSpace = _ => null }.ConvertAsync(step, null, Ct);
        Assert.Equal(40, new FileInfo(output).Length);
    }

    [Fact]
    public void Media_options_reprocess_video_matches_options_that_modify_same_format_video()
    {
        Assert.False(new MediaOptions().ReprocessesVideo("mp4"));
        Assert.False(new MediaOptions { Quality = MediaQuality.Balanced }.ReprocessesVideo("mp4"));
        Assert.False(new MediaOptions { Quality = MediaQuality.High }.ReprocessesVideo("mp4"));
        Assert.False(new MediaOptions { HardwareEncoding = true }.ReprocessesVideo("mp4"));

        Assert.True(new MediaOptions { Quality = MediaQuality.Small }.ReprocessesVideo("mp4"));
        Assert.True(new MediaOptions { MaxHeight = 1080 }.ReprocessesVideo("mp4"));
        Assert.True(new MediaOptions { MaxSizeMb = 10 }.ReprocessesVideo("mp4"));
        Assert.True(new MediaOptions { MaxSizePercent = 50 }.ReprocessesVideo("mp4"));
        Assert.True(new MediaOptions { VideoBitrateKbps = 500 }.ReprocessesVideo("mp4"));
        Assert.True(new MediaOptions { AudioBitrateKbps = 96 }.ReprocessesVideo("mp4"));
        Assert.True(new MediaOptions { AudioChannels = 1 }.ReprocessesVideo("mp4"));
        Assert.True(new MediaOptions { RemoveAudio = true }.ReprocessesVideo("mp4"));
        Assert.True(new MediaOptions { CropFrame = "16:9" }.ReprocessesVideo("mp4"));
        Assert.True(new MediaOptions { VideoCodec = VideoCodec.Hevc }.ReprocessesVideo("mp4"));
        Assert.True(new MediaOptions { VideoCodec = VideoCodec.Av1 }.ReprocessesVideo("mp4"));
        Assert.True(new MediaOptions { TurnUpright = true }.ReprocessesVideo("mp4"));
        Assert.True(new MediaOptions { HdrVideo = HdrVideo.AlwaysSdr }.ReprocessesVideo("mp4"));
        Assert.False(new MediaOptions { HdrVideo = HdrVideo.KeepHdr }.ReprocessesVideo("mp4"));
        Assert.True(new MediaOptions { RemoveMetadata = true }.ReprocessesVideo("mp4"));
        Assert.True(new MediaOptions { SplitParts = 2 }.ReprocessesVideo("mp4"));
    }

    [Fact]
    public async Task Fmp4_compress_joins_to_work_folder_then_hands_off_to_ffmpeg_and_cleans_up()
    {
        var folder = fx.NewFolder();
        var init = MovieBoxes.Box("ftyp", Encoding.ASCII.GetBytes("iso6"), MovieBoxes.U32(0), Encoding.ASCII.GetBytes("iso6msdh"));
        var frag1 = MovieBoxes.Box("moof", [0x01, 0x02, 0x03, 0x04]);
        var frag2 = MovieBoxes.Box("moof", [0x05, 0x06, 0x07, 0x08]);
        byte[] joinedBytes = [.. init, .. frag1, .. frag2];
        await File.WriteAllBytesAsync(Path.Combine(folder, "init.mp4"), init, Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "seg1.m4s"), frag1, Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "seg2.m4s"), frag2, Ct);

        var playlist = Path.Combine(folder, "movie.m3u8");
        await File.WriteAllTextAsync(playlist, """
            #EXTM3U
            #EXT-X-VERSION:7
            #EXT-X-TARGETDURATION:4
            #EXT-X-MAP:URI="init.mp4"
            #EXTINF:4.0,
            seg1.m4s
            #EXTINF:4.0,
            seg2.m4s
            #EXT-X-ENDLIST
            """, Ct);

        var recorder = new RecordingMp4Converter();
        await using var queue = new JobQueue(new ConverterCatalog([new HlsPlaylistConverter(), recorder]));

        // Plain MP4 (no re-encode options): lossless join only, FFmpeg step is not invoked.
        var plainJob = new ConversionJob([playlist], new Preset { TargetFormat = "mp4" }, "MP4");
        await queue.RunAsync(plainJob);
        AssertDone(plainJob);
        Assert.Empty(recorder.Steps);
        Assert.Equal(joinedBytes, await File.ReadAllBytesAsync(Assert.Single(plainJob.Outputs), Ct));

        // Compress video: HLS joins into the job's work folder, then the mp4 → mp4 step runs on it.
        var compress = BuiltInData.CreatePresets().Single(p => p.Id == "compress-video").Clone();
        var compressJob = new ConversionJob([playlist], compress, "Compress video");
        await queue.RunAsync(compressJob);
        AssertDone(compressJob);
        var recorded = Assert.Single(recorder.Steps);
        Assert.Equal(("mp4", "mp4", MediaQuality.Small, 1080),
            (recorded.From, recorded.To, recorded.Quality, recorded.MaxHeight));
        Assert.StartsWith(Path.GetFullPath(recorded.WorkDirectory), Path.GetFullPath(recorded.InputPath), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(joinedBytes, recorded.InputBytes);
        Assert.Equal(Path.Combine(folder, "movie_compressed.mp4"), Assert.Single(compressJob.Outputs));
        Assert.False(File.Exists(recorded.InputPath));
        Assert.False(Directory.Exists(recorded.WorkDirectory));

        // Failure in the second step under ConflictPolicy.Overwrite leaves an existing output intact and cleans up.
        var existing = Path.Combine(folder, "movie_compressed.mp4");
        await File.WriteAllTextAsync(existing, "keep-existing-output", Ct);
        var failing = new RecordingMp4Converter { FailWith = new ConversionRefusedException("error.over_size_limit") };
        await using var failQueue = new JobQueue(new ConverterCatalog([new HlsPlaylistConverter(), failing]));
        compress.Output.Conflict = ConflictPolicy.Overwrite;
        var failedJob = new ConversionJob([playlist], compress, "Compress video");
        await failQueue.RunAsync(failedJob);
        Assert.Equal(JobState.Failed, failedJob.State);
        Assert.Equal("error.over_size_limit", failedJob.Files.Single().ErrorKey);
        Assert.Equal("keep-existing-output", await File.ReadAllTextAsync(existing, Ct));
        var failedStep = Assert.Single(failing.Steps);
        Assert.False(File.Exists(failedStep.InputPath));
        Assert.False(Directory.Exists(failedStep.WorkDirectory));
    }

    // ───────────────────────── End-to-end with FFmpeg (skipped if missing) ─────────────────────────

    [Fact]
    public async Task Real_ts_hls_playlist_converts_end_to_end_to_mp4_through_job_queue()
    {
        SkipUnlessFfmpegInstalled();
        var folder = fx.NewFolder();
        var playlist = Path.Combine(folder, "index.m3u8");
        var segPattern = Path.Combine(folder, "seg%03d.ts");

        // Generate a 3-second real HLS stream (MPEG-TS segments + local index.m3u8) with FFmpeg.
        List<string> args =
        [
            "-hide_banner", "-nostdin", "-v", "error", "-y",
            "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=25:duration=3",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=3", "-ac", "2",
            "-c:v", "libx264", "-g", "25", "-pix_fmt", "yuv420p", "-c:a", "aac",
            "-f", "hls", "-hls_time", "1", "-hls_list_size", "0",
            "-hls_segment_filename", segPattern,
            playlist,
        ];
        var make = await ProcessRunner.RunAsync(Tools!.Value.Ffmpeg, args, TimeSpan.FromMinutes(2), Ct);
        Assert.True(make.ExitCode == 0, make.StandardError);
        Assert.True(File.Exists(playlist));

        var job = await fx.ConvertAsync([playlist], new Preset { TargetFormat = "mp4" });

        AssertDone(job);
        var output = Assert.Single(job.Outputs);
        Assert.Equal(Path.Combine(folder, "index.mp4"), output);

        var probe = await ProcessRunner.RunAsync(Tools!.Value.Ffprobe,
            ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", output],
            TimeSpan.FromMinutes(1), Ct);
        Assert.True(probe.ExitCode == 0, probe.StandardError);
        using var json = JsonDocument.Parse(probe.StandardOutput);
        var streams = json.RootElement.GetProperty("streams").EnumerateArray().ToList();
        Assert.Contains(streams, s => s.GetProperty("codec_type").GetString() == "video");
        Assert.Contains(streams, s => s.GetProperty("codec_type").GetString() == "audio");
        var duration = double.Parse(json.RootElement.GetProperty("format").GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
        Assert.InRange(duration, 2.5, 3.6);
    }

    [Theory]
    [InlineData("mpegts")]
    [InlineData("fmp4")]
    public async Task The_sound_copy_and_a_percentage_limit_look_at_the_segments(string segments)
    {
        SkipUnlessFfmpegInstalled();
        var folder = fx.NewFolder();
        var playlist = Path.Combine(folder, "index.m3u8");
        List<string> args =
        [
            "-hide_banner", "-nostdin", "-v", "error", "-y",
            "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=3",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=3",
            "-c:v", "libx264", "-g", "25", "-crf", "12", "-pix_fmt", "yuv420p", "-c:a", "aac",
            "-f", "hls", "-hls_time", "1", "-hls_list_size", "0", "-hls_segment_type", segments,
            "-hls_segment_filename", Path.Combine(folder, segments == "fmp4" ? "seg%03d.m4s" : "seg%03d.ts"),
            playlist,
        ];
        // FFmpeg writes the init segment beside its working folder unless the playlist's own folder is that.
        var make = await ProcessRunner.RunAsync(Tools!.Value.Ffmpeg, args, TimeSpan.FromMinutes(2), Ct, workingDirectory: folder);
        Assert.True(make.ExitCode == 0, make.StandardError);

        // "Same format as the audio": AAC, read from the first segment and copied.
        Assert.Equal("m4a", await new FfmpegConverter().AudioCopyTargetAsync(playlist, Ct));
        var sound = await fx.ConvertAsync([playlist], new Preset { TargetFormat = BuiltInData.SameAsAudio });
        AssertDone(sound);
        Assert.Equal(Path.Combine(folder, "index.m4a"), Assert.Single(sound.Outputs));

        // Half of the segments' size, not of the playlist's few hundred bytes.
        var joined = Directory.EnumerateFiles(folder).Where(f => !f.EndsWith(".m3u8") && !f.EndsWith("index.m4a")).Sum(f => new FileInfo(f).Length);
        var half = await fx.ConvertAsync([playlist], new Preset { TargetFormat = "mkv", Media = { MaxSizePercent = 50 } });
        AssertDone(half);
        Assert.InRange(new FileInfo(Assert.Single(half.Outputs)).Length, new FileInfo(playlist).Length, joined / 2);
    }

    [Fact]
    public async Task Real_fmp4_hls_playlist_compress_video_reencodes_to_smaller_mp4_while_plain_mp4_stays_lossless()
    {
        SkipUnlessFfmpegInstalled();
        var folder = fx.NewFolder();
        var playlist = Path.Combine(folder, "index.m3u8");
        List<string> args =
        [
            "-hide_banner", "-nostdin", "-v", "error", "-y",
            "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=3",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=3", "-ac", "2",
            "-c:v", "libx264", "-g", "25", "-crf", "10", "-pix_fmt", "yuv420p", "-c:a", "aac",
            "-f", "hls", "-hls_time", "1", "-hls_list_size", "0", "-hls_segment_type", "fmp4",
            "-hls_segment_filename", Path.Combine(folder, "seg%03d.m4s"),
            playlist,
        ];
        var make = await ProcessRunner.RunAsync(Tools!.Value.Ffmpeg, args, TimeSpan.FromMinutes(2), Ct, workingDirectory: folder);
        Assert.True(make.ExitCode == 0, make.StandardError);

        // Plain MP4 (Compress video off): exact lossless byte-concatenation of init + fragments.
        var parsed = HlsPlaylistConverter.Parse(await File.ReadAllTextAsync(playlist, Ct));
        var expectedJoined = new MemoryStream();
        foreach (var segment in parsed.Segments)
            expectedJoined.Write(await File.ReadAllBytesAsync(Path.Combine(folder, segment.Replace('/', Path.DirectorySeparatorChar)), Ct));

        var plainJob = await fx.ConvertAsync([playlist], new Preset { TargetFormat = "mp4" });
        AssertDone(plainJob);
        var plainOutput = Assert.Single(plainJob.Outputs);
        Assert.Equal(Path.Combine(folder, "index.mp4"), plainOutput);
        Assert.Equal(expectedJoined.ToArray(), await File.ReadAllBytesAsync(plainOutput, Ct));

        // Built-in "Compress video" preset: re-encoded by FFmpeg, strictly smaller than the joined fMP4.
        var compress = BuiltInData.CreatePresets().Single(p => p.Id == "compress-video").Clone();
        var compressJob = await fx.ConvertAsync([playlist], compress);
        AssertDone(compressJob);
        var compressedOutput = Assert.Single(compressJob.Outputs);
        Assert.Equal(Path.Combine(folder, "index_compressed.mp4"), compressedOutput);
        Assert.True(new FileInfo(compressedOutput).Length < new FileInfo(plainOutput).Length,
            $"Expected compressed MP4 ({new FileInfo(compressedOutput).Length} B) to be smaller than joined fMP4 ({new FileInfo(plainOutput).Length} B).");

        var probe = await ProcessRunner.RunAsync(Tools!.Value.Ffprobe,
            ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", compressedOutput],
            TimeSpan.FromMinutes(1), Ct);
        Assert.True(probe.ExitCode == 0, probe.StandardError);
        using var json = JsonDocument.Parse(probe.StandardOutput);
        var streams = json.RootElement.GetProperty("streams").EnumerateArray().ToList();
        Assert.Contains(streams, s => s.GetProperty("codec_type").GetString() == "video" && s.GetProperty("codec_name").GetString() == "h264");
        Assert.Contains(streams, s => s.GetProperty("codec_type").GetString() == "audio" && s.GetProperty("codec_name").GetString() == "aac");
        var duration = double.Parse(json.RootElement.GetProperty("format").GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
        Assert.InRange(duration, 2.5, 3.6);

        // Scaling and percentage size limits to MP4 also run FFmpeg on fMP4 playlists.
        var scaledJob = await fx.ConvertAsync([playlist], new Preset
        {
            TargetFormat = "mp4",
            Media = { MaxHeight = 240 },
            Output = { FileNamePattern = "{name}_240p" },
        });
        AssertDone(scaledJob);
        var scaledOutput = Assert.Single(scaledJob.Outputs);
        var scaledProbe = await MediaInfo.ProbeAsync(Tools!.Value.Ffprobe, scaledOutput, Ct);
        Assert.NotNull(scaledProbe.Video);
        Assert.Equal(240, scaledProbe.Video.Height);
    }

    [Fact]
    public async Task Real_ts_hls_playlist_compress_video_behaviour_is_unchanged()
    {
        SkipUnlessFfmpegInstalled();
        var folder = fx.NewFolder();
        var playlist = Path.Combine(folder, "index.m3u8");
        List<string> args =
        [
            "-hide_banner", "-nostdin", "-v", "error", "-y",
            "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=3",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=3", "-ac", "2",
            "-c:v", "libx264", "-g", "25", "-crf", "10", "-pix_fmt", "yuv420p", "-c:a", "aac",
            "-f", "hls", "-hls_time", "1", "-hls_list_size", "0", "-hls_segment_type", "mpegts",
            "-hls_segment_filename", Path.Combine(folder, "seg%03d.ts"),
            playlist,
        ];
        var make = await ProcessRunner.RunAsync(Tools!.Value.Ffmpeg, args, TimeSpan.FromMinutes(2), Ct);
        Assert.True(make.ExitCode == 0, make.StandardError);

        var plainJob = await fx.ConvertAsync([playlist], new Preset { TargetFormat = "mp4" });
        AssertDone(plainJob);
        var plainOutput = Assert.Single(plainJob.Outputs);

        var compress = BuiltInData.CreatePresets().Single(p => p.Id == "compress-video").Clone();
        var compressJob = await fx.ConvertAsync([playlist], compress);
        AssertDone(compressJob);
        var compressedOutput = Assert.Single(compressJob.Outputs);
        Assert.Equal(Path.Combine(folder, "index_compressed.mp4"), compressedOutput);
        Assert.True(new FileInfo(compressedOutput).Length < new FileInfo(plainOutput).Length);
    }

    private sealed class FixedAllocator(string path) : IOutputAllocator
    {
        public string? Allocate(string extension, string? suffix = null) => path;
    }

    private sealed record RecordedStep(string InputPath, string WorkDirectory, string From, string To, MediaQuality Quality, int MaxHeight, byte[] InputBytes);

    private sealed class RecordingMp4Converter : IConverter
    {
        public List<RecordedStep> Steps { get; } = [];
        public Exception? FailWith { get; init; }
        public string Id => "ffmpeg";
        public string DisplayName => "Fake FFmpeg";
        public IReadOnlyList<ConversionEdge> Edges { get; } = [new("mp4", "mp4")];
        public int MaxParallelism => 1;
        public EngineStatus GetStatus() => EngineStatus.Available();

        public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            var bytes = await File.ReadAllBytesAsync(step.InputPath, cancellationToken);
            Steps.Add(new(step.InputPath, step.WorkDirectory, step.From, step.To, step.Preset.Media.Quality, step.Preset.Media.MaxHeight, bytes));
            if (FailWith is not null)
                throw FailWith;
            var output = step.Output.Allocate(step.To);
            if (output is null)
                return [];
            await File.WriteAllBytesAsync(output, "reencoded"u8.ToArray(), cancellationToken);
            return [output];
        }
    }
}
