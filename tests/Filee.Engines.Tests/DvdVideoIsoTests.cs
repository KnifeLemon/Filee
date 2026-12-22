// DVD-Video disc images and folders (DvdVideoIso): the title FFmpeg's dvdvideo demuxer is given, read from generated
// images and plain VIDEO_TS folders with IFO files written here, what is refused (data discs, missing/invalid IFOs,
// CSS-scrambled video), and real ISO vs IFO FFmpeg conversions when FFmpeg with dvdvideo is installed.

using System.Buffers.Binary;
using System.Text;
using DiscUtils.Iso9660;
using DiscUtils.Udf;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Media;

namespace Filee.Engines.Tests;

public sealed class DvdVideoIsoTests : IDisposable
{
    private const int Sector = DvdVideoIso.Sector;

    private readonly string _root = Directory.CreateTempSubdirectory("filee-dvd-iso-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    /// <summary>A title of a generated disc: its title set, its number in that set and its playing time.</summary>
    private sealed record TitleSpec(int TitleSet, int TitleInSet, TimeSpan Length);

    [Fact]
    public void The_longest_title_is_given_to_the_dvdvideo_demuxer()
    {
        // Title 1 is a warning, title 2 the film, title 3 a trailer in the same title set as the warning.
        var iso = Disc("film.iso",
            new(1, 1, TimeSpan.FromSeconds(20)), new(2, 1, new TimeSpan(1, 23, 45)), new(1, 2, TimeSpan.FromMinutes(2)));
        var notices = new List<string>();

        var input = MediaInput.For(iso, notice: notices.Add);

        Assert.Equal($"dvdvideo:2:{iso}", input);
        Assert.True(MediaInput.IsUrl(input));
        Assert.Equal(["-f", "dvdvideo", "-title", "2", "-i", iso], MediaInput.Open(input));
        // The trailer is long enough to say it was left out; the warning alone wouldn't be.
        Assert.Equal(["notice.dvd_titles_left_out"], notices);
    }

    [Fact]
    public void A_disc_with_one_title_says_nothing_is_left_out()
    {
        var iso = Disc("one.iso", new(1, 1, new TimeSpan(0, 45, 0)), new(1, 2, TimeSpan.FromSeconds(15)));
        var notices = new List<string>();

        Assert.Equal($"dvdvideo:1:{iso}", MediaInput.For(iso, notice: notices.Add));
        Assert.Empty(notices);
    }

    [Fact]
    public void The_titles_and_their_lengths_come_from_the_ifo_files()
    {
        var iso = Disc("lengths.iso", new(1, 1, new TimeSpan(0, 1, 2, 3, 400)), new(3, 1, TimeSpan.FromMinutes(90)));
        using var file = File.OpenRead(iso);

        var titles = DvdVideoIso.Titles(file, DvdVideoIso.Read(file));

        Assert.Equal([1, 2], titles.Select(t => t.Number));
        Assert.Equal([1, 3], titles.Select(t => t.TitleSet));
        // 400 ms is 10 frames at 25 fps.
        Assert.Equal(new TimeSpan(0, 1, 2, 3, 400), titles[0].Length);
        Assert.Equal(TimeSpan.FromMinutes(90), titles[1].Length);
    }

    [Fact]
    public void A_data_disc_is_refused_and_still_an_archive()
    {
        var iso = Path.Combine(_root, "data.iso");
        var builder = new CDBuilder();
        builder.AddFile("SETUP.EXE", "MZ"u8.ToArray());
        builder.Build(iso);

        var refused = Assert.Throws<ConversionRefusedException>(() => MediaInput.For(iso));
        Assert.Equal("error.iso_no_dvd_video", refused.ErrorKey);
    }

    [Fact]
    public void A_dvd_with_scrambled_video_is_refused()
    {
        var iso = ScrambledOrNot("scrambled.iso", scrambled: true, new TitleSpec(1, 1, TimeSpan.FromMinutes(80)));

        var refused = Assert.Throws<ConversionRefusedException>(() => MediaInput.For(iso));
        Assert.Equal("error.dvd_scrambled", refused.ErrorKey);
    }

    [Fact]
    public void A_file_that_is_no_disc_image_is_damaged()
    {
        var iso = Path.Combine(_root, "not.iso");
        File.WriteAllBytes(iso, new byte[40 * Sector]);

        Assert.Throws<InvalidDataException>(() => MediaInput.For(iso));
    }

    [Fact]
    public void A_title_whose_ifo_offsets_point_past_2_gib_is_left_out()
    {
        // Title 1's chapter offset and title 2's program chain offset are 0x80000000 or more: read as int they'd be
        // negative and pass the bounds checks. Only title 3 is left to choose.
        var iso = Disc("offsets.iso",
            new(1, 1, new TimeSpan(1, 30, 0)), new(2, 1, new TimeSpan(1, 20, 0)), new(3, 1, TimeSpan.FromMinutes(5)));
        using (var file = File.Open(iso, FileMode.Open, FileAccess.ReadWrite))
        {
            var files = DvdVideoIso.Read(file);
            Patch(file, files.Single(f => f.Name == "VTS_01_0.IFO").Start + Sector + 8, 0x80000000);
            Patch(file, files.Single(f => f.Name == "VTS_02_0.IFO").Start + 2 * Sector + 8 + 4, 0xFFFFFFF0);
        }

        using (var file = File.OpenRead(iso))
            Assert.Equal([3], DvdVideoIso.Titles(file, DvdVideoIso.Read(file)).Select(t => t.Number));
        Assert.Equal($"dvdvideo:3:{iso}", MediaInput.For(iso));

        static void Patch(FileStream file, long at, uint value)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            file.Position = at;
            file.Write(bytes);
        }
    }

    [Theory]
    [InlineData(new byte[] { 0x01, 0x23, 0x45, 0x10 }, 1, 23, 45, 400)]  // 25 fps (rate bits 01), frame 10
    [InlineData(new byte[] { 0x00, 0x00, 0x01, 0xD5 }, 0, 0, 1, 500)]    // 30 fps (rate bits 11), frame 15
    public void Playing_times_are_bcd_with_frames(byte[] time, int hours, int minutes, int seconds, int milliseconds) =>
        Assert.Equal(new TimeSpan(0, hours, minutes, seconds, milliseconds), DvdVideoIso.PlayingTime(time));

    [Fact]
    public void Dvd_titles_are_opened_wherever_ffmpeg_or_ffprobe_reads_them()
    {
        var input = MediaInput.DvdVideo(@"D:\DVD\Film.iso", 4);
        var other = Path.Combine(_root, "clip.mp4");

        Assert.Equal(["-v", "error", "-f", "dvdvideo", "-title", "4", "-i", @"D:\DVD\Film.iso", "-map", "0:V:0", "out.mkv"],
            MediaInput.Arguments(["-v", "error", "-i", input, "-map", "0:V:0", "out.mkv"]));
        // ffprobe takes its input without -i.
        Assert.Equal(["-show_streams", "-f", "dvdvideo", "-title", "4", "-i", @"D:\DVD\Film.iso"],
            MediaInput.Arguments(["-show_streams", input]));
        string[] plain = ["-i", other, "out.mkv"];
        Assert.Same(plain, MediaInput.Arguments(plain));
        Assert.Equal(@"D:\DVD\Film.iso", MediaInput.DvdVideoPath(input));
    }

    [Fact]
    public void Scrambling_is_read_from_the_pes_header_of_audio_and_video_packets()
    {
        Assert.Equal(0, DvdVideoIso.ScramblingOf(Pack(0xE0, scrambled: false)));
        Assert.Equal(1, DvdVideoIso.ScramblingOf(Pack(0xBD, scrambled: true)));
        // A navigation pack (private stream 2) holds no A/V packet.
        Assert.Null(DvdVideoIso.ScramblingOf(Pack(0xBF, scrambled: false)));
        Assert.Null(DvdVideoIso.ScramblingOf(new byte[Sector]));
    }

    // ───────────────────────── VIDEO_TS folders (.ifo) ─────────────────────────

    [Fact]
    public void The_longest_title_is_given_to_the_dvdvideo_demuxer_from_a_folder()
    {
        var (videoTs, vmg) = FolderDisc("film-folder",
            new(1, 1, TimeSpan.FromSeconds(20)), new(2, 1, new TimeSpan(1, 23, 45)), new(1, 2, TimeSpan.FromMinutes(2)));
        var notices = new List<string>();

        var input = MediaInput.For(vmg, notice: notices.Add);

        Assert.Equal($"dvdvideo:2:{videoTs}", input);
        Assert.True(MediaInput.IsUrl(input));
        Assert.Equal(["-f", "dvdvideo", "-title", "2", "-i", videoTs], MediaInput.Open(input));
        Assert.Equal(["notice.dvd_titles_left_out"], notices);
    }

    [Fact]
    public void A_folder_disc_with_one_title_says_nothing_is_left_out()
    {
        var (videoTs, vmg) = FolderDisc("one-folder", new(1, 1, new TimeSpan(0, 45, 0)), new(1, 2, TimeSpan.FromSeconds(15)));
        var notices = new List<string>();

        Assert.Equal($"dvdvideo:1:{videoTs}", MediaInput.For(vmg, notice: notices.Add));
        Assert.Empty(notices);
    }

    [Fact]
    public void A_title_set_ifo_preselects_the_longest_title_in_that_title_set()
    {
        // Set 2 has the longest title overall (title 2, 1h 23m); set 1 has title 1 (20 s) and title 3 (2 min).
        var (videoTs, _) = FolderDisc("vts-folder",
            new(1, 1, TimeSpan.FromSeconds(20)), new(2, 1, new TimeSpan(1, 23, 45)), new(1, 2, TimeSpan.FromMinutes(2)));
        var vts1 = Path.Combine(videoTs, "VTS_01_0.IFO");

        // All three titles are listed for the title window, while VTS_01_0.IFO defaults to title 3 (longest in set 1).
        Assert.Equal([1, 2, 3], DvdVideoIso.TitlesOf(vts1).Select(t => t.Number));
        Assert.Equal($"dvdvideo:3:{videoTs}", MediaInput.For(vts1));
        // An explicit choice from the title window still overrides the preselected title set.
        Assert.Equal($"dvdvideo:2:{videoTs}", MediaInput.For(vts1, dvdTitle: 2));
    }

    [Fact]
    public void Mixed_case_folder_and_file_names_work()
    {
        var videoTs = Directory.CreateDirectory(Path.Combine(_root, "mixed", "video_ts")).FullName;
        TitleSpec[] specs = [new(1, 1, TimeSpan.FromSeconds(20)), new(2, 1, TimeSpan.FromMinutes(50))];
        var vmg = Path.Combine(videoTs, "Video_Ts.Ifo");
        File.WriteAllBytes(vmg, VideoManager(specs));
        File.WriteAllBytes(Path.Combine(videoTs, "vts_01_0.ifo"), TitleSet([specs[0]]));
        File.WriteAllBytes(Path.Combine(videoTs, "Vts_01_1.Vob"), Vob(scrambled: false));
        File.WriteAllBytes(Path.Combine(videoTs, "VTS_02_0.ifo"), TitleSet([specs[1]]));
        File.WriteAllBytes(Path.Combine(videoTs, "vts_02_1.VOB"), Vob(scrambled: false));

        var titles = DvdVideoIso.TitlesOf(vmg);
        Assert.Equal([1, 2], titles.Select(t => t.Number));
        Assert.Equal($"dvdvideo:2:{videoTs}", MediaInput.For(vmg));
        Assert.Equal($"dvdvideo:1:{videoTs}", MediaInput.For(Path.Combine(videoTs, "vts_01_0.ifo")));
    }

    [Fact]
    public void A_folder_without_video_ts_ifo_is_refused()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "no-vmg")).FullName;
        var vts1 = Path.Combine(dir, "VTS_01_0.IFO");
        File.WriteAllBytes(vts1, TitleSet([new(1, 1, TimeSpan.FromMinutes(10))]));

        Assert.Empty(DvdVideoIso.TitlesOf(vts1));
        var refused = Assert.Throws<ConversionRefusedException>(() => MediaInput.For(vts1));
        Assert.Equal("error.iso_no_dvd_video", refused.ErrorKey);
    }

    [Fact]
    public void A_folder_with_a_garbage_ifo_is_refused()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "garbage-ifo")).FullName;
        var vmg = Path.Combine(dir, "VIDEO_TS.IFO");
        File.WriteAllBytes(vmg, "not an ifo file"u8.ToArray());

        Assert.Empty(DvdVideoIso.TitlesOf(vmg));
        var refused = Assert.Throws<ConversionRefusedException>(() => MediaInput.For(vmg));
        Assert.Equal("error.iso_no_dvd_video", refused.ErrorKey);
    }

    [Fact]
    public void A_folder_with_no_titles_is_refused()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "empty-titles")).FullName;
        var vmg = Path.Combine(dir, "VIDEO_TS.IFO");
        File.WriteAllBytes(vmg, VideoManager([]));

        Assert.Empty(DvdVideoIso.TitlesOf(vmg));
        var refused = Assert.Throws<ConversionRefusedException>(() => MediaInput.For(vmg));
        Assert.Equal("error.iso_no_dvd_video", refused.ErrorKey);
    }

    [Fact]
    public void A_folder_with_scrambled_video_is_refused()
    {
        var (_, vmg) = FolderScrambledOrNot("scrambled-folder", scrambled: true, new TitleSpec(1, 1, TimeSpan.FromMinutes(80)));

        var refused = Assert.Throws<ConversionRefusedException>(() => MediaInput.For(vmg));
        Assert.Equal("error.dvd_scrambled", refused.ErrorKey);
    }

    // ───────────────────────── A DVD in the drive (#1606) ─────────────────────────

    [Fact]
    public void A_disc_in_the_drive_is_read_from_its_video_ts_folder()
    {
        var (videoTs, vmg) = FolderDisc("drive-disc", new(1, 1, TimeSpan.FromSeconds(15)), new(2, 1, TimeSpan.FromMinutes(3)));
        var root = Path.GetDirectoryName(videoTs)!;
        File.WriteAllText(Path.Combine(root, "autorun.inf"), "[autorun]");

        using var discs = DvdVideoFolders.UseDiscs(new DvdVideoFolders.Disc(root, "FILEE_TEST"));
        Assert.Equal(vmg, DvdVideoFolders.DiscIfo(root));
        Assert.Equal([1, 2], DvdVideoIso.TitlesOf(vmg).Select(t => t.Number));
        Assert.Equal($"dvdvideo:2:{videoTs}", MediaInput.For(vmg));
    }

    [Fact]
    public void A_scrambled_disc_in_the_drive_is_refused()
    {
        var (videoTs, vmg) = FolderScrambledOrNot("drive-css", scrambled: true, new TitleSpec(1, 1, TimeSpan.FromMinutes(80)));

        using var discs = DvdVideoFolders.UseDiscs(new DvdVideoFolders.Disc(Path.GetDirectoryName(videoTs)!, "STORE_FILM"));
        Assert.Equal("error.dvd_scrambled", Assert.Throws<ConversionRefusedException>(() => MediaInput.For(vmg)).ErrorKey);
    }

    [Fact]
    public void A_read_error_on_the_film_of_a_disc_in_the_drive_is_copy_protection()
    {
        // A drive refuses the scrambled sectors of a CSS disc to a program that hasn't unlocked it: the read fails.
        Assert.True(DvdVideoIso.IsScrambledFile(() => new FailingStream(), inDrive: () => true));
        // On a hard disk a read error is one, not a protected disc.
        Assert.Throws<IOException>(() => DvdVideoIso.IsScrambledFile(() => new FailingStream(), inDrive: () => false));
        // A disc that reads is checked as before.
        Assert.False(DvdVideoIso.IsScrambledFile(() => new MemoryStream(Vob(scrambled: false)), inDrive: () => true));
        Assert.True(DvdVideoIso.IsScrambledFile(() => new MemoryStream(Vob(scrambled: true)), inDrive: () => false));
    }

    /// <summary>A VOB on a CSS disc as the drive gives it before it's unlocked: every read fails.</summary>
    private sealed class FailingStream() : MemoryStream(new byte[64 * Sector])
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("Data error (cyclic redundancy check).");
        public override int Read(Span<byte> buffer) => throw new IOException("Data error (cyclic redundancy check).");
    }

    [Fact]
    public void Ifo_reaches_the_same_ffmpeg_targets_as_iso_and_is_read_only()
    {
        var ffmpeg = new FfmpegConverter();
        var isoTargets = ffmpeg.Edges.Where(e => e.From == "iso").Select(e => (e.To, e.DirectOnly, e.NotForImageSources)).Order().ToList();
        var ifoTargets = ffmpeg.Edges.Where(e => e.From == "ifo").Select(e => (e.To, e.DirectOnly, e.NotForImageSources)).Order().ToList();

        Assert.NotEmpty(isoTargets);
        Assert.Equal(isoTargets, ifoTargets);
        Assert.DoesNotContain(ffmpeg.Edges, e => e.To == "ifo");
        Assert.DoesNotContain(ffmpeg.Edges, e => e.From == "ifo" && e.To is "png" or "gif" or "srt");
        Assert.DoesNotContain(new WhisperConverter().Edges, e => e.From == "ifo");
    }

    [Fact]
    public async Task Folder_ifo_to_mp4_matches_iso_to_mp4_with_real_ffmpeg()
    {
        var tools = FfmpegConverter.Locate();
        Assert.SkipUnless(tools is not null, "FFmpeg is not installed.");
        var demuxers = await FfmpegConverter.DemuxersOfAsync(tools.Value.Ffmpeg);
        Assert.SkipUnless(demuxers is not null && demuxers.Contains(DvdVideoIso.Demuxer),
            "This FFmpeg build has no dvdvideo demuxer.");

        // Generate a real 1-second PAL DVD VOB (MPEG-2 video + AC-3 audio) with FFmpeg and wrap it into a playable
        // DVD-Video structure both as an ISO image and as a plain VIDEO_TS folder (and a mixed-case folder).
        var rawVob = Path.Combine(_root, "raw.vob");
        var encode = await ProcessRunner.RunAsync(tools.Value.Ffmpeg,
            ["-hide_banner", "-nostdin", "-v", "error", "-y",
                "-f", "lavfi", "-i", "testsrc=duration=1:size=720x576:rate=25",
                "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=1",
                "-target", "pal-dvd", "-ac", "2", "-f", "dvd", rawVob],
            TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        Assert.True(encode.ExitCode == 0, encode.StandardError);

        var (vmgBytes, vtsBytes, vobBytes) = BuildPlayableDvd(await File.ReadAllBytesAsync(rawVob, TestContext.Current.CancellationToken));

        var isoPath = Path.Combine(_root, "playable.iso");
        await File.WriteAllBytesAsync(isoPath, BuildUdfBridgeIso(vmgBytes, vtsBytes, vobBytes), TestContext.Current.CancellationToken);

        var mixedDir = Directory.CreateDirectory(Path.Combine(_root, "playable-disc", "video_ts")).FullName;
        var ifoPath = Path.Combine(mixedDir, "Video_Ts.Ifo");
        var vtsPath = Path.Combine(mixedDir, "vts_01_0.ifo");
        await File.WriteAllBytesAsync(ifoPath, vmgBytes, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(mixedDir, "Video_Ts.Bup"), vmgBytes, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(vtsPath, vtsBytes, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(mixedDir, "vts_01_0.bup"), vtsBytes, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(mixedDir, "Vts_01_1.Vob"), vobBytes, TestContext.Current.CancellationToken);

        // TracksAsync (used by "Choose the DVD title") reads audio tracks straight from the folder.
        var tracks = await DvdVideoIso.TracksAsync(ifoPath, 1, TestContext.Current.CancellationToken);
        Assert.NotEmpty(tracks.Audio);

        using var fx = new EngineFixture();
        var isoOutDir = Path.Combine(_root, "out-iso");
        var ifoOutDir = Path.Combine(_root, "out-ifo");
        var vtsOutDir = Path.Combine(_root, "out-vts");
        Preset Mp4To(string dir, DvdChoice? choice = null) => new()
        {
            TargetFormat = "mp4",
            Media = { Dvd = choice },
            Output = { Location = OutputLocation.CustomFolder, CustomFolder = dir },
        };

        var isoJob = await fx.ConvertAsync([isoPath], Mp4To(isoOutDir));
        Assert.Equal(JobState.Completed, isoJob.State);
        var ifoJob = await fx.ConvertAsync([ifoPath], Mp4To(ifoOutDir));
        Assert.Equal(JobState.Completed, ifoJob.State);
        var vtsJob = await fx.ConvertAsync([vtsPath], Mp4To(vtsOutDir, new DvdChoice(1, [tracks.Audio[0].Id], [])));
        Assert.Equal(JobState.Completed, vtsJob.State);

        var isoInfo = await MediaInfo.ProbeAsync(tools.Value.Ffprobe, isoJob.Outputs.Single(), TestContext.Current.CancellationToken);
        var ifoInfo = await MediaInfo.ProbeAsync(tools.Value.Ffprobe, ifoJob.Outputs.Single(), TestContext.Current.CancellationToken);
        var vtsInfo = await MediaInfo.ProbeAsync(tools.Value.Ffprobe, vtsJob.Outputs.Single(), TestContext.Current.CancellationToken);

        Assert.NotNull(isoInfo.Video);
        Assert.NotNull(ifoInfo.Video);
        Assert.NotNull(vtsInfo.Video);
        Assert.Equal((isoInfo.Video.Codec, isoInfo.Video.Width, isoInfo.Video.Height),
            (ifoInfo.Video.Codec, ifoInfo.Video.Width, ifoInfo.Video.Height));
        Assert.Equal((isoInfo.Video.Codec, isoInfo.Video.Width, isoInfo.Video.Height),
            (vtsInfo.Video.Codec, vtsInfo.Video.Width, vtsInfo.Video.Height));
        Assert.NotNull(isoInfo.Audio);
        Assert.NotNull(ifoInfo.Audio);
        Assert.NotNull(vtsInfo.Audio);
        Assert.Equal(isoInfo.Audio.Codec, ifoInfo.Audio.Codec);
        Assert.InRange(Math.Abs((isoInfo.Duration!.Value - ifoInfo.Duration!.Value).TotalSeconds), 0, 0.15);
    }

    // ───────────────────────── Generated discs ─────────────────────────

    private string Disc(string name, params TitleSpec[] titles) => ScrambledOrNot(name, false, titles);

    private (string VideoTs, string VideoTsIfo) FolderDisc(string name, params TitleSpec[] titles) =>
        FolderScrambledOrNot(name, scrambled: false, titles);

    /// <summary>The same synthetic DVD-Video structure as <see cref="ScrambledOrNot"/>, written as a plain VIDEO_TS folder.</summary>
    private (string VideoTs, string VideoTsIfo) FolderScrambledOrNot(string name, bool scrambled, params TitleSpec[] titles)
    {
        var disc = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.Combine(disc, "AUDIO_TS"));
        var videoTs = Directory.CreateDirectory(Path.Combine(disc, "VIDEO_TS")).FullName;
        var vmg = Path.Combine(videoTs, "VIDEO_TS.IFO");
        File.WriteAllBytes(vmg, VideoManager(titles));
        foreach (var set in titles.GroupBy(t => t.TitleSet))
        {
            File.WriteAllBytes(Path.Combine(videoTs, $"VTS_{set.Key:00}_0.IFO"), TitleSet(set.OrderBy(t => t.TitleInSet).ToList()));
            File.WriteAllBytes(Path.Combine(videoTs, $"VTS_{set.Key:00}_1.VOB"), Vob(scrambled));
        }
        return (videoTs, vmg);
    }

    /// <summary>
    /// Wraps an FFmpeg <c>-f dvd</c> VOB into minimal valid VIDEO_TS.IFO, VTS_01_0.IFO and patched VTS_01_1.VOB that
    /// libdvdread / libdvdnav play as a 1-title PAL DVD.
    /// </summary>
    private static (byte[] Vmg, byte[] Vts, byte[] Vob) BuildPlayableDvd(byte[] rawVob)
    {
        var vob = (byte[])rawVob.Clone();
        var totalSectors = vob.Length / Sector;
        var navSectors = new List<int>();
        for (var s = 0; s < totalSectors; s++)
        {
            var off = s * Sector;
            // FFmpeg's dvd muxer writes a 0xBB system header followed by 0xBF PCI (substream 0x00) and DSI (0x01).
            if (off + 45 < vob.Length
                && vob[off] == 0 && vob[off + 1] == 0 && vob[off + 2] == 1 && vob[off + 3] == 0xBA
                && vob[off + 38] == 0 && vob[off + 39] == 0 && vob[off + 40] == 1 && vob[off + 41] == 0xBF
                && vob[off + 44] == 0x00)
                navSectors.Add(s);
        }
        Assert.NotEmpty(navSectors);

        // Read each VOBU's actual video PTS range from the FFmpeg-encoded VOB so dvdvideo keeps every frame.
        static uint? FirstVideoPts(ReadOnlySpan<byte> vob, int fromSector, int toSector)
        {
            for (var s = fromSector; s < toSector; s++)
            {
                if (ReadPesPts(vob.Slice(s * Sector, Sector), 0xE0) is { } pts)
                    return pts;
            }
            return null;
        }
        static uint? LastVideoPts(ReadOnlySpan<byte> vob, int fromSector, int toSector)
        {
            uint? last = null;
            for (var s = fromSector; s < toSector; s++)
            {
                if (ReadPesPts(vob.Slice(s * Sector, Sector), 0xE0) is { } pts && (last is null || pts > last))
                    last = pts;
            }
            return last;
        }
        static uint? ReadPesPts(ReadOnlySpan<byte> pack, byte streamId)
        {
            if (pack.Length < 14 || pack[0] != 0 || pack[1] != 0 || pack[2] != 1 || pack[3] != 0xBA)
                return null;
            var at = 14 + (pack[13] & 7);
            while (at + 14 <= pack.Length && pack[at] == 0 && pack[at + 1] == 0 && pack[at + 2] == 1)
            {
                var id = pack[at + 3];
                var len = BinaryPrimitives.ReadUInt16BigEndian(pack[(at + 4)..]);
                if (id == streamId && (pack[at + 7] & 0x80) != 0)
                {
                    var p = pack.Slice(at + 9, 5);
                    return (uint)(((ulong)(p[0] & 0x0E) << 29) | ((ulong)p[1] << 22) | ((ulong)(p[2] & 0xFE) << 14) | ((ulong)p[3] << 7) | ((ulong)p[4] >> 1));
                }
                at += 6 + len;
            }
            return null;
        }

        for (var i = 0; i < navSectors.Count; i++)
        {
            var s = navSectors[i];
            var next = i + 1 < navSectors.Count ? navSectors[i + 1] : totalSectors;
            var vobuEa = (uint)(next - s - 1);
            var sPtm = FirstVideoPts(vob, s + 1, next) ?? (uint)(45000 + i * 45000);
            var ePtm = (LastVideoPts(vob, s + 1, next) is { } last ? last + 3600 : sPtm + 45000);
            var off = s * Sector;

            // PCI (starts at off + 45)
            BinaryPrimitives.WriteUInt32BigEndian(vob.AsSpan(off + 45), (uint)s);
            BinaryPrimitives.WriteUInt32BigEndian(vob.AsSpan(off + 45 + 12), sPtm);
            BinaryPrimitives.WriteUInt32BigEndian(vob.AsSpan(off + 45 + 16), ePtm);
            Bcd(TimeSpan.FromSeconds((double)i / navSectors.Count)).CopyTo(vob, off + 45 + 24);

            // DSI (starts at off + 1031: dsi_gi 32 B + sml_pbi 148 B + sml_agli 54 B + vobu_sri 168 B)
            BinaryPrimitives.WriteUInt32BigEndian(vob.AsSpan(off + 1031), sPtm); // nv_pck_scr
            BinaryPrimitives.WriteUInt32BigEndian(vob.AsSpan(off + 1031 + 4), (uint)s);
            BinaryPrimitives.WriteUInt32BigEndian(vob.AsSpan(off + 1031 + 8), vobuEa);
            BinaryPrimitives.WriteUInt32BigEndian(vob.AsSpan(off + 1031 + 12), vobuEa);
            BinaryPrimitives.WriteUInt16BigEndian(vob.AsSpan(off + 1031 + 24), 1); // vob_idn
            vob[off + 1031 + 27] = 1; // c_idn
            Bcd(TimeSpan.FromSeconds((double)i / navSectors.Count)).CopyTo(vob, off + 1031 + 28);

            // VOBU_SRI (starts at off + 1031 + 234 = off + 1265)
            var sri = off + 1265;
            var nextDist = i + 1 < navSectors.Count ? (uint)(navSectors[i + 1] - s) : 0x3FFFFFFFu;
            var prevDist = i > 0 ? (uint)(s - navSectors[i - 1]) : 0x3FFFFFFFu;
            BinaryPrimitives.WriteUInt32BigEndian(vob.AsSpan(sri), 0x80000000u | nextDist); // next_video
            for (var k = 0; k < 19; k++)
                BinaryPrimitives.WriteUInt32BigEndian(vob.AsSpan(sri + 4 + k * 4), 0x3FFFFFFFu);
            BinaryPrimitives.WriteUInt32BigEndian(vob.AsSpan(sri + 80), nextDist); // next_vobu
            BinaryPrimitives.WriteUInt32BigEndian(vob.AsSpan(sri + 84), prevDist); // prev_vobu
            for (var k = 0; k < 19; k++)
                BinaryPrimitives.WriteUInt32BigEndian(vob.AsSpan(sri + 88 + k * 4), 0x3FFFFFFFu);
            BinaryPrimitives.WriteUInt32BigEndian(vob.AsSpan(sri + 164), 0x80000000u | prevDist); // prev_video
        }

        // VIDEO_TS.IFO (3 sectors: VMGI_MAT, TT_SRPT, VMG_VTS_ATRT)
        var vmg = new byte[3 * Sector];
        "DVDVIDEO-VMG"u8.CopyTo(vmg);
        BinaryPrimitives.WriteUInt32BigEndian(vmg.AsSpan(0x0C), 5); // vmg_last_sector (IFO + BUP)
        BinaryPrimitives.WriteUInt32BigEndian(vmg.AsSpan(0x1C), 2); // vmgi_last_sector
        vmg[0x21] = 0x11; // DVD spec 1.1
        BinaryPrimitives.WriteUInt16BigEndian(vmg.AsSpan(0x26), 1); // nr_of_volumes
        BinaryPrimitives.WriteUInt16BigEndian(vmg.AsSpan(0x28), 1); // this_volume_nr
        vmg[0x2A] = 1; // disc_side
        BinaryPrimitives.WriteUInt16BigEndian(vmg.AsSpan(0x3E), 1); // nr_of_title_sets
        BinaryPrimitives.WriteUInt32BigEndian(vmg.AsSpan(0x80), Sector - 1); // vmgi_last_byte
        BinaryPrimitives.WriteUInt32BigEndian(vmg.AsSpan(0x84), 0x0400); // first_play_pgc
        BinaryPrimitives.WriteUInt32BigEndian(vmg.AsSpan(0xC4), 1); // tt_srpt
        BinaryPrimitives.WriteUInt32BigEndian(vmg.AsSpan(0xD0), 2); // vmg_vts_atrt

        // First-Play PGC at 0x400 with one pre-command (JumpTT 1) so libdvdnav's vm_start doesn't stop the VM.
        var fp = vmg.AsSpan(0x400);
        BinaryPrimitives.WriteUInt16BigEndian(fp[0xE4..], 0xEC); // command_tbl_offset
        var fpCmd = fp[0xEC..];
        BinaryPrimitives.WriteUInt16BigEndian(fpCmd, 1); // nr_of_pre
        BinaryPrimitives.WriteUInt16BigEndian(fpCmd[6..], 15); // last_byte (8-byte header + 1 * 8-byte command - 1)
        ((ReadOnlySpan<byte>)[0x30, 0x02, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00]).CopyTo(fpCmd[8..]); // JumpTT 1

        var tt = vmg.AsSpan(Sector);
        BinaryPrimitives.WriteUInt16BigEndian(tt, 1); // 1 title
        BinaryPrimitives.WriteUInt32BigEndian(tt[4..], 8 + 12 - 1);
        tt[8] = 0x3C; // playback type
        tt[9] = 1; // angles
        BinaryPrimitives.WriteUInt16BigEndian(tt[10..], 1); // chapters
        tt[14] = 1; // title_set_nr
        tt[15] = 1; // vts_ttn

        var atrt = vmg.AsSpan(2 * Sector);
        BinaryPrimitives.WriteUInt16BigEndian(atrt, 1); // 1 VTS
        BinaryPrimitives.WriteUInt32BigEndian(atrt[4..], 8 + 4 + 0x308 - 1);
        BinaryPrimitives.WriteUInt32BigEndian(atrt[8..], 12);
        BinaryPrimitives.WriteUInt32BigEndian(atrt[12..], 0x307);
        atrt[12 + 0x108] = 0x50; // PAL MPEG-2 4:3
        BinaryPrimitives.WriteUInt16BigEndian(atrt[(12 + 0x10A)..], 1); // 1 audio stream
        atrt[12 + 0x10C] = 0x04; // AC-3, language present
        atrt[12 + 0x10D] = 0x01; // 48 kHz, stereo
        atrt[12 + 0x10E] = (byte)'e';
        atrt[12 + 0x10F] = (byte)'n';

        // VTS_01_0.IFO (5 sectors: VTSI_MAT, VTS_PTT_SRPT, VTS_PGCITI, VTS_C_ADT, VTS_VOBU_ADMAP)
        var vts = new byte[5 * Sector];
        "DVDVIDEO-VTS"u8.CopyTo(vts);
        BinaryPrimitives.WriteUInt32BigEndian(vts.AsSpan(0x0C), (uint)(5 + totalSectors + 5 - 1)); // vts_last_sector
        BinaryPrimitives.WriteUInt32BigEndian(vts.AsSpan(0x1C), 4); // vtsi_last_sector
        vts[0x21] = 0x11;
        BinaryPrimitives.WriteUInt32BigEndian(vts.AsSpan(0x80), Sector - 1);
        BinaryPrimitives.WriteUInt32BigEndian(vts.AsSpan(0xC4), 5); // vtstt_vobs
        BinaryPrimitives.WriteUInt32BigEndian(vts.AsSpan(0xC8), 1); // vts_ptt_srpt
        BinaryPrimitives.WriteUInt32BigEndian(vts.AsSpan(0xCC), 2); // vts_pgcit
        BinaryPrimitives.WriteUInt32BigEndian(vts.AsSpan(0xE0), 3); // vts_c_adt
        BinaryPrimitives.WriteUInt32BigEndian(vts.AsSpan(0xE4), 4); // vts_vobu_admap
        vts[0x200] = 0x50; // PAL MPEG-2 4:3
        BinaryPrimitives.WriteUInt16BigEndian(vts.AsSpan(0x202), 1); // 1 audio stream
        vts[0x204] = 0x04; // AC-3, language present
        vts[0x205] = 0x01; // 48 kHz, stereo
        vts[0x206] = (byte)'e';
        vts[0x207] = (byte)'n';

        // Sector 1: VTS_PTT_SRPT
        var ptt = vts.AsSpan(Sector);
        BinaryPrimitives.WriteUInt16BigEndian(ptt, 1);
        BinaryPrimitives.WriteUInt32BigEndian(ptt[4..], 8 + 4 + 4 - 1);
        BinaryPrimitives.WriteUInt32BigEndian(ptt[8..], 12);
        BinaryPrimitives.WriteUInt16BigEndian(ptt[12..], 1); // pgcn = 1
        BinaryPrimitives.WriteUInt16BigEndian(ptt[14..], 1); // pgn = 1

        // Sector 2: VTS_PGCITI
        var pgcit = vts.AsSpan(2 * Sector);
        BinaryPrimitives.WriteUInt16BigEndian(pgcit, 1); // 1 PGC
        const int pgcStart = 16;
        const int pgcSize = 0x10A; // 266 bytes (header 0xEC + 1B program_map + 1B pad + 24B cell_playback + 4B cell_position)
        BinaryPrimitives.WriteUInt32BigEndian(pgcit[4..], pgcStart + pgcSize - 1);
        pgcit[8] = 0x81; // entry PGC for title 1
        BinaryPrimitives.WriteUInt32BigEndian(pgcit[12..], pgcStart);
        var pgc = pgcit.Slice(pgcStart, pgcSize);
        pgc[2] = 1; // nr_of_programs
        pgc[3] = 1; // nr_of_cells
        Bcd(TimeSpan.FromSeconds(1)).CopyTo(pgc[4..]);
        BinaryPrimitives.WriteUInt16BigEndian(pgc[0x0C..], 0x8000); // audio stream 0 present
        BinaryPrimitives.WriteUInt16BigEndian(pgc[0xE6..], 0xEC); // program_map_offset
        BinaryPrimitives.WriteUInt16BigEndian(pgc[0xE8..], 0xEE); // cell_playback_offset
        BinaryPrimitives.WriteUInt16BigEndian(pgc[0xEA..], 0x106); // cell_position_offset
        pgc[0xEC] = 1; // program 1 starts at cell 1
        Bcd(TimeSpan.FromSeconds(1)).CopyTo(pgc[(0xEE + 4)..]);
        BinaryPrimitives.WriteUInt32BigEndian(pgc[(0xEE + 8)..], 0); // first_sector
        BinaryPrimitives.WriteUInt32BigEndian(pgc[(0xEE + 16)..], (uint)navSectors[^1]); // last_vobu_start_sector
        BinaryPrimitives.WriteUInt32BigEndian(pgc[(0xEE + 20)..], (uint)(totalSectors - 1)); // last_sector
        BinaryPrimitives.WriteUInt16BigEndian(pgc[0x106..], 1); // vob_id_nr
        pgc[0x109] = 1; // cell_nr

        // Sector 3: VTS_C_ADT
        var cadt = vts.AsSpan(3 * Sector);
        BinaryPrimitives.WriteUInt16BigEndian(cadt, 1); // nr_of_vobs
        BinaryPrimitives.WriteUInt32BigEndian(cadt[4..], 8 + 12 - 1);
        BinaryPrimitives.WriteUInt16BigEndian(cadt[8..], 1); // vob_id
        cadt[10] = 1; // cell_id
        BinaryPrimitives.WriteUInt32BigEndian(cadt[12..], 0);
        BinaryPrimitives.WriteUInt32BigEndian(cadt[16..], (uint)(totalSectors - 1));

        // Sector 4: VTS_VOBU_ADMAP
        var admap = vts.AsSpan(4 * Sector);
        BinaryPrimitives.WriteUInt32BigEndian(admap, (uint)(4 + navSectors.Count * 4 - 1));
        for (var i = 0; i < navSectors.Count; i++)
            BinaryPrimitives.WriteUInt32BigEndian(admap[(4 + i * 4)..], (uint)navSectors[i]);

        return (vmg, vts, vob);
    }

    /// <summary>
    /// Builds a UDF-bridge DVD-Video ISO (both UDF for libdvdread and an ISO 9660 primary volume descriptor at sector
    /// 16 for <see cref="DvdVideoIso.Read"/>) holding the generated VIDEO_TS files.
    /// </summary>
    private static byte[] BuildUdfBridgeIso(byte[] vmg, byte[] vts, byte[] vob)
    {
        var udf = new UdfBuilder { VolumeIdentifier = "TEST_DVD" };
        udf.AddDirectory("AUDIO_TS");
        udf.AddDirectory("VIDEO_TS");
        udf.AddFile(@"VIDEO_TS\VIDEO_TS.IFO", vmg);
        udf.AddFile(@"VIDEO_TS\VIDEO_TS.BUP", vmg);
        udf.AddFile(@"VIDEO_TS\VTS_01_0.IFO", vts);
        udf.AddFile(@"VIDEO_TS\VTS_01_0.BUP", vts);
        udf.AddFile(@"VIDEO_TS\VTS_01_1.VOB", vob);
        using var stream = udf.Build();
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        var image = ms.ToArray();

        // UdfBuilder puts BEA01/NSR03/TEA01 at sectors 16..18 and VDS at sector 32; shift the VRS to 18..20 so sectors
        // 16..17 hold the ISO 9660 PVD + terminator and sectors 22..23 hold the ISO 9660 root and VIDEO_TS directories.
        Buffer.BlockCopy(image, 16 * Sector, image, 18 * Sector, 3 * Sector);
        Array.Clear(image, 16 * Sector, 2 * Sector);

        static uint FindSector(byte[] image, byte[] content)
        {
            for (var s = 32; s * Sector + content.Length <= image.Length; s++)
            {
                if (image.AsSpan(s * Sector, Math.Min(content.Length, 64)).SequenceEqual(content.AsSpan(0, Math.Min(content.Length, 64)))
                    && image.AsSpan(s * Sector, content.Length).SequenceEqual(content))
                    return (uint)s;
            }
            throw new InvalidOperationException("Could not locate file extent inside UDF image.");
        }

        const uint rootSector = 22, videoTsSector = 23;
        WriteIsoPvd(image.AsSpan(16 * Sector, Sector), rootSector);
        image[17 * Sector] = 0xFF;
        "CD001"u8.CopyTo(image.AsSpan(17 * Sector + 1));
        image[17 * Sector + 6] = 1;

        var rootDir = image.AsSpan((int)rootSector * Sector, Sector);
        var pos = 0;
        pos += WriteIsoRecord(rootDir[pos..], "\0", rootSector, Sector, isDir: true);
        pos += WriteIsoRecord(rootDir[pos..], "\u0001", rootSector, Sector, isDir: true);
        WriteIsoRecord(rootDir[pos..], "VIDEO_TS", videoTsSector, Sector, isDir: true);

        var vtsDir = image.AsSpan((int)videoTsSector * Sector, Sector);
        pos = 0;
        pos += WriteIsoRecord(vtsDir[pos..], "\0", videoTsSector, Sector, isDir: true);
        pos += WriteIsoRecord(vtsDir[pos..], "\u0001", rootSector, Sector, isDir: true);
        pos += WriteIsoRecord(vtsDir[pos..], "VIDEO_TS.IFO;1", FindSector(image, vmg), (uint)vmg.Length, isDir: false);
        pos += WriteIsoRecord(vtsDir[pos..], "VTS_01_0.IFO;1", FindSector(image, vts), (uint)vts.Length, isDir: false);
        WriteIsoRecord(vtsDir[pos..], "VTS_01_1.VOB;1", FindSector(image, vob), (uint)vob.Length, isDir: false);

        return image;
    }

    private static void WriteIsoPvd(Span<byte> pvd, uint rootSector)
    {
        pvd[0] = 1;
        "CD001"u8.CopyTo(pvd[1..]);
        pvd[6] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(pvd[128..], Sector);
        BinaryPrimitives.WriteUInt16BigEndian(pvd[130..], Sector);
        WriteIsoRecord(pvd[156..], "\0", rootSector, Sector, isDir: true);
    }

    private static int WriteIsoRecord(Span<byte> dst, string name, uint extent, uint size, bool isDir)
    {
        var nameBytes = Encoding.ASCII.GetBytes(name);
        var length = 33 + nameBytes.Length;
        if (length % 2 == 1)
            length++;
        dst[0] = (byte)length;
        BinaryPrimitives.WriteUInt32LittleEndian(dst[2..], extent);
        BinaryPrimitives.WriteUInt32BigEndian(dst[6..], extent);
        BinaryPrimitives.WriteUInt32LittleEndian(dst[10..], size);
        BinaryPrimitives.WriteUInt32BigEndian(dst[14..], size);
        dst[25] = isDir ? (byte)2 : (byte)0;
        dst[32] = (byte)nameBytes.Length;
        nameBytes.CopyTo(dst[33..]);
        return length;
    }

    /// <summary>
    /// A DVD-Video image: VIDEO_TS.IFO with the title table, one VTS_nn_0.IFO per title set with a program chain per
    /// title, and a VTS_nn_1.VOB of MPEG-2 packs.
    /// </summary>
    private string ScrambledOrNot(string name, bool scrambled, params TitleSpec[] titles)
    {
        var builder = new CDBuilder();
        builder.AddDirectory("AUDIO_TS");
        builder.AddFile(@"VIDEO_TS\VIDEO_TS.IFO", VideoManager(titles));
        foreach (var set in titles.GroupBy(t => t.TitleSet))
        {
            builder.AddFile($@"VIDEO_TS\VTS_{set.Key:00}_0.IFO", TitleSet(set.OrderBy(t => t.TitleInSet).ToList()));
            builder.AddFile($@"VIDEO_TS\VTS_{set.Key:00}_1.VOB", Vob(scrambled));
        }
        var path = Path.Combine(_root, name);
        builder.Build(path);
        return path;
    }

    /// <summary>VIDEO_TS.IFO: VMGI_MAT, and the title table (TT_SRPT) in its second sector.</summary>
    private static byte[] VideoManager(TitleSpec[] titles)
    {
        var ifo = new byte[2 * Sector];
        "DVDVIDEO-VMG"u8.CopyTo(ifo);
        BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(0xC4), 1);
        var table = ifo.AsSpan(Sector);
        BinaryPrimitives.WriteUInt16BigEndian(table, (ushort)titles.Length);
        BinaryPrimitives.WriteUInt32BigEndian(table[4..], (uint)(8 + titles.Length * 12 - 1));
        for (var i = 0; i < titles.Length; i++)
        {
            var entry = table.Slice(8 + i * 12, 12);
            entry[1] = 1; // angles
            BinaryPrimitives.WriteUInt16BigEndian(entry[2..], 1); // chapters
            entry[6] = (byte)titles[i].TitleSet;
            entry[7] = (byte)titles[i].TitleInSet;
        }
        return ifo;
    }

    /// <summary>VTS_nn_0.IFO: VTSI_MAT, the chapter table (sector 1) and the program chains (sector 2), one per title.</summary>
    private static byte[] TitleSet(IReadOnlyList<TitleSpec> titles)
    {
        var ifo = new byte[3 * Sector];
        "DVDVIDEO-VTS"u8.CopyTo(ifo);
        BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(0xC8), 1);
        BinaryPrimitives.WriteUInt32BigEndian(ifo.AsSpan(0xCC), 2);
        var count = titles.Max(t => t.TitleInSet);

        // Chapter table: count, end, an offset per title, then one chapter (program chain n, program 1) per title.
        var chapters = ifo.AsSpan(Sector, Sector);
        BinaryPrimitives.WriteUInt16BigEndian(chapters, (ushort)count);
        var entries = 8 + count * 4;
        BinaryPrimitives.WriteUInt32BigEndian(chapters[4..], (uint)(entries + count * 4 - 1));
        for (var i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(chapters[(8 + i * 4)..], (uint)(entries + i * 4));
            BinaryPrimitives.WriteUInt16BigEndian(chapters[(entries + i * 4)..], (ushort)(i + 1));
            BinaryPrimitives.WriteUInt16BigEndian(chapters[(entries + i * 4 + 2)..], 1);
        }

        // Program chains: count, end, an 8-byte entry per chain, then each chain's 16 bytes (playing time at 4).
        var chains = ifo.AsSpan(2 * Sector, Sector);
        BinaryPrimitives.WriteUInt16BigEndian(chains, (ushort)count);
        var first = 8 + count * 8;
        BinaryPrimitives.WriteUInt32BigEndian(chains[4..], (uint)(first + count * 16 - 1));
        for (var i = 0; i < count; i++)
        {
            var at = first + i * 16;
            BinaryPrimitives.WriteUInt32BigEndian(chains[(8 + i * 8 + 4)..], (uint)at);
            var length = titles.FirstOrDefault(t => t.TitleInSet == i + 1)?.Length ?? TimeSpan.Zero;
            Bcd(length).CopyTo(chains[(at + 4)..]);
        }
        return ifo;
    }

    /// <summary>A playing time as the disc states it: BCD hours, minutes, seconds, and frames at 25 fps.</summary>
    private static byte[] Bcd(TimeSpan time)
    {
        static byte Two(int value) => (byte)((value / 10 << 4) | (value % 10));
        return [Two((int)time.TotalHours), Two(time.Minutes), Two(time.Seconds), (byte)(0x40 | Two(time.Milliseconds / 40))];
    }

    /// <summary>A VOB of video packs, their PES scrambling bits set or not.</summary>
    private static byte[] Vob(bool scrambled)
    {
        const int packs = 64;
        var vob = new byte[packs * Sector];
        for (var i = 0; i < packs; i++)
            Pack(i % 2 == 0 ? (byte)0xE0 : (byte)0xBD, scrambled).CopyTo(vob, i * Sector);
        return vob;
    }

    /// <summary>One MPEG-2 pack holding a single PES packet of stream <paramref name="id"/>.</summary>
    private static byte[] Pack(byte id, bool scrambled)
    {
        var pack = new byte[Sector];
        byte[] header = [0, 0, 1, 0xBA, 0x44, 0, 4, 0, 4, 1, 1, 0x89, 0xC3, 0xF8];
        header.CopyTo(pack, 0);
        var at = header.Length;
        pack[at + 2] = 1;
        pack[at + 3] = id;
        BinaryPrimitives.WriteUInt16BigEndian(pack.AsSpan(at + 4), (ushort)(Sector - at - 6));
        pack[at + 6] = (byte)(0x80 | (scrambled ? 0x10 : 0));
        return pack;
    }
}
