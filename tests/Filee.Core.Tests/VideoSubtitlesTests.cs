// "Add subtitles to video" (#2563): preset defaults, settings migration, selection planning, ordering, output naming,
// and safe temp-then-move failure handling.

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class VideoSubtitlesTests
{
    private const string PresetId = "add-subtitles";

    private static Preset BuiltIn() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.AddSubtitlesId);

    [Fact]
    public void Plan_accepts_one_video_and_one_or_more_subtitles_in_either_order()
    {
        var videoFirst = VideoSubtitles.Plan(["movie.mp4", "movie.srt"]);
        Assert.NotNull(videoFirst);
        Assert.Equal(0, videoFirst.VideoIndex);
        Assert.Equal("mp4", videoFirst.VideoFormat.Id);
        var one = Assert.Single(videoFirst.Subtitles);
        Assert.Equal(1, one.Index);
        Assert.Equal("srt", one.Format.Id);

        var mixed = VideoSubtitles.Plan(["movie.en.srt", "clip.mkv", "movie.ass", "movie.zh.vtt"]);
        Assert.NotNull(mixed);
        Assert.Equal(1, mixed.VideoIndex);
        Assert.Equal("mkv", mixed.VideoFormat.Id);
        Assert.Equal([0, 2, 3], mixed.Subtitles.Select(s => s.Index));
        Assert.Equal(["srt", "ass", "vtt"], mixed.Subtitles.Select(s => s.Format.Id));
    }

    [Theory]
    [InlineData]
    [InlineData("a.mp4")]
    [InlineData("a.srt")]
    [InlineData("a.srt", "b.ass")]
    [InlineData("a.mp4", "b.mkv", "c.srt")]
    [InlineData("a.mp4", "b.srt", "c.png")]
    [InlineData("a.mp4", "b.srt", "doc.pdf")]
    [InlineData("a.mp4", "unknown.xyz")]
    [InlineData("a.mp4", "b.txt")]
    public void Plan_rejects_selections_that_are_not_one_video_and_subtitles(params string[] files)
    {
        Assert.Null(VideoSubtitles.Plan(files));
    }

    [Fact]
    public void Plan_rejects_folders_and_blank_paths()
    {
        Assert.Null(VideoSubtitles.Plan(["movie.mp4", "movie.srt"], new HashSet<string>(["movie.srt"])));
        Assert.Null(VideoSubtitles.Plan(["movie.mp4", "movie.srt"], new HashSet<string>(["movie.mp4"])));
        Assert.Null(VideoSubtitles.Plan(["", "movie.srt"]));
    }

    [Fact]
    public void Text_subtitle_formats_cover_every_built_in_text_reader_and_not_picture_subtitles()
    {
        foreach (var id in new[] { "srt", "ass", "ssa", "vtt", "smi", "lrc", "krc", "ttml", "sub", "scc", "sbv" })
            Assert.True(VideoSubtitles.IsTextSubtitle(FormatRegistry.Get(id)), id);
        Assert.False(VideoSubtitles.IsTextSubtitle(FormatRegistry.Get("sup")));
        Assert.False(VideoSubtitles.IsTextSubtitle(FormatRegistry.Get("idx")));
        Assert.False(VideoSubtitles.IsTextSubtitle(FormatRegistry.Get("mp4")));
    }

    [Fact]
    public void Built_in_preset_has_expected_defaults_and_sits_on_mixed_donut()
    {
        var preset = BuiltIn();
        Assert.Equal("preset.add_subtitles", preset.NameKey);
        Assert.Equal("mp4", preset.TargetFormat);
        Assert.True(preset.Media.AddSubtitles);
        Assert.False(preset.Media.BurnSubtitles);
        Assert.True(preset.AddsSubtitlesToVideo);
        Assert.Equal("{name}_subtitled", preset.Output.FileNamePattern);
        Assert.False(preset.JoinsIntoOneMedia);
        Assert.False(preset.EncodesFrameSequence);
        Assert.False(preset.CombinesPictureAndAudio);
        Assert.True(AskedLocation.MakesOneResult(preset, 2));
        Assert.False(AskedCompression.Asks(preset));
        Assert.False(AskedDvd.Asks(preset));

        foreach (var target in new[] { "mp4", "m4v", "mov", "mkv", "webm" })
            Assert.True(new Preset { TargetFormat = target, Media = { AddSubtitles = true } }.AddsSubtitlesToVideo);
        foreach (var target in new[] { "avi", "jpg", "mp3", "m4a" })
            Assert.False(new Preset { TargetFormat = target, Media = { AddSubtitles = true } }.AddsSubtitlesToVideo);

        var profiles = BuiltInData.CreateProfiles();
        var mixed = profiles.Single(p => p.Id == "mixed");
        Assert.Contains(PresetId, mixed.PresetIds);
        Assert.Equal("mixed", ProfileSelector.Select(profiles, ["movie.mp4", "movie.srt"])?.Id);
    }

    [Fact]
    public void Burning_subtitles_targets_the_same_video_containers()
    {
        var preset = new Preset { TargetFormat = "mkv", Media = { AddSubtitles = true, BurnSubtitles = true } };
        Assert.True(preset.AddsSubtitlesToVideo);
        Assert.True(preset.Media.BurnSubtitles);
        Assert.True(AskedLocation.MakesOneResult(preset, 2));
        Assert.False(AskedCompression.Asks(preset));
        Assert.False(AskedDvd.Asks(preset));
    }

    [Fact]
    public void Migration_adds_preset_once_and_keeps_user_presets_and_donuts()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        presets.RemoveAll(p => p.Id == PresetId);
        var mixed = profiles.Single(p => p.Id == "mixed");
        mixed.PresetIds = ["to-pdf", "merge-pdf", "zip-all", "to-png", "to-txt"];
        var custom = new Preset { Id = "user-custom", Name = "My preset", TargetFormat = "jpg" };
        presets.Add(custom);
        var userDonut = new ToolbarProfile { Id = "user-donut", Name = "Mine", IsFallback = true, PresetIds = ["to-pdf"] };
        profiles.Add(userDonut);

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));

        Assert.Single(presets, p => p.Id == PresetId);
        Assert.Contains(custom, presets);
        // In the palette only: neither the built-in mixed donut nor the user's own changes.
        Assert.Equal(["to-pdf", "merge-pdf", "zip-all", "to-png", "to-txt"], mixed.PresetIds);
        Assert.Equal(["to-pdf"], userDonut.PresetIds);

        // Running again at current schema is a no-op, and deleting after migration stays deleted.
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));
        presets.RemoveAll(p => p.Id == PresetId);
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));
        Assert.DoesNotContain(presets, p => p.Id == PresetId);
    }

    [Fact]
    public void Preset_gallery_rules_allow_the_new_flags()
    {
        var bundle = GalleryFiles.Bundle(BuiltIn());
        var result = Filee.Core.Gallery.SharedBundleCheck.Check(bundle);
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(Filee.Core.Gallery.SharedPresetVersions.Next, result.Derived!.MinVersion);
    }

    private sealed class FakeJoiner(Action<IReadOnlyList<string>, string, string, Preset>? onJoin = null) : IMediaJoiner
    {
        public List<(IReadOnlyList<string> Inputs, string Output, string Format)> Calls { get; } = [];

        public Task JoinAsync(IReadOnlyList<string> inputPaths, string outputPath, string format, Preset preset,
            string workDirectory, IProgress<double>? progress, CancellationToken cancellationToken, Action<string>? notice = null)
        {
            Calls.Add(([.. inputPaths], outputPath, format));
            if (onJoin is not null)
                onJoin(inputPaths, outputPath, format, preset);
            else
                File.WriteAllBytes(outputPath, [1, 2, 3, 4]);
            progress?.Report(1);
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_video_and_subtitles_plan_one_job_named_after_video_in_either_order(bool subtitlesFirst)
    {
        using var dir = new TempDir();
        var video = dir.File("movie.mp4", "video-data");
        var en = dir.File("movie.en.srt", "srt-en");
        var ko = dir.File("movie.ko.srt", "srt-ko");
        string[] dropped = subtitlesFirst ? [en, video, ko] : [video, en, ko];

        var joiner = new FakeJoiner();
        await using var queue = new JobQueue(new ConverterCatalog([]), mediaJoiner: joiner);
        var job = new ConversionJob(dropped, BuiltIn(), "Add subtitles to video");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        var call = Assert.Single(joiner.Calls);
        Assert.Equal([video, en, ko], call.Inputs);
        Assert.Equal("mp4", call.Format);
        Assert.Equal([Path.Combine(dir.Path, "movie_subtitled.mp4")], job.Outputs);
        Assert.All(job.Files, f => Assert.Equal(FileState.Done, f.State));
    }

    [Theory]
    [InlineData("a.mp4", "b.mkv", "c.srt")]
    [InlineData("a.mp4", "b.srt", "c.png")]
    [InlineData("a.mp4")]
    [InlineData("a.srt")]
    [InlineData("a.srt", "b.ass")]
    public async Task Invalid_selections_are_refused_with_clear_error_and_never_run_joiner(params string[] names)
    {
        using var dir = new TempDir();
        var files = names.Select(n => dir.File(n, "data")).ToList();

        var joiner = new FakeJoiner();
        await using var queue = new JobQueue(new ConverterCatalog([]), mediaJoiner: joiner);
        var job = new ConversionJob(files, BuiltIn(), "Add subtitles to video");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(joiner.Calls);
        Assert.All(job.Files, f => Assert.Equal("error.video_subtitles_pair", f.ErrorKey));
    }

    [Fact]
    public async Task Empty_subtitle_fails_with_empty_file_and_never_runs_joiner()
    {
        using var dir = new TempDir();
        var video = dir.File("movie.mp4", "video-data");
        var subtitle = dir.File("movie.srt", "");

        var joiner = new FakeJoiner();
        await using var queue = new JobQueue(new ConverterCatalog([]), mediaJoiner: joiner);
        var job = new ConversionJob([video, subtitle], BuiltIn(), "Add subtitles to video");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(joiner.Calls);
        Assert.All(job.Files, f => Assert.Equal("error.empty_file", f.ErrorKey));
        Assert.All(job.Files, f => Assert.Equal("movie.srt", f.ErrorDetail));
    }

    [Fact]
    public async Task Failed_or_cancelled_encode_under_Overwrite_preserves_existing_output()
    {
        using var dir = new TempDir();
        var video = dir.File("movie.mp4", "video-data");
        var subtitle = dir.File("movie.srt", "srt-data");
        var existing = dir.File("movie_subtitled.mp4", "existing-video");

        var preset = BuiltIn();
        preset.Output.Conflict = ConflictPolicy.Overwrite;

        var joiner = new FakeJoiner((_, outputPath, _, _) =>
        {
            Assert.NotEqual(Path.GetFullPath(existing), Path.GetFullPath(outputPath));
            File.WriteAllBytes(outputPath, [0, 0]);
            throw new InvalidOperationException("Simulated FFmpeg failure");
        });

        await using var queue = new JobQueue(new ConverterCatalog([]), mediaJoiner: joiner);
        var job = new ConversionJob([video, subtitle], preset, "Add subtitles to video");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("existing-video", File.ReadAllText(existing));
    }

    [Fact]
    public async Task Cancelled_encode_under_Overwrite_preserves_existing_output()
    {
        using var dir = new TempDir();
        var video = dir.File("movie.mp4", "video-data");
        var subtitle = dir.File("movie.srt", "srt-data");
        var existing = dir.File("movie_subtitled.mp4", "existing-video");

        var preset = BuiltIn();
        preset.Output.Conflict = ConflictPolicy.Overwrite;

        ConversionJob? runningJob = null;
        var joiner = new FakeJoiner((_, outputPath, _, _) =>
        {
            File.WriteAllBytes(outputPath, [0, 0]);
            runningJob!.Cancel();
            throw new OperationCanceledException();
        });

        await using var queue = new JobQueue(new ConverterCatalog([]), mediaJoiner: joiner);
        runningJob = new ConversionJob([video, subtitle], preset, "Add subtitles to video");
        await queue.RunAsync(runningJob);

        Assert.Equal(JobState.Cancelled, runningJob.State);
        Assert.Equal("existing-video", File.ReadAllText(existing));
    }
}
