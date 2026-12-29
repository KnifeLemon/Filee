// "Picture + audio to video" (#2562): preset defaults, settings migration, selection planning, drop order
// independence, output naming after the audio file, and safe temp-then-move failure handling.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class PictureAudioVideoTests
{
    private const string PresetId = "picture-audio-video";

    private static Preset BuiltIn() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.PictureAudioVideoId);

    [Fact]
    public void Plan_accepts_one_picture_and_one_audio_in_either_order()
    {
        var picFirst = PictureAudioVideo.Plan(["cover.png", "song.mp3"]);
        Assert.NotNull(picFirst);
        Assert.Equal(0, picFirst.PictureIndex);
        Assert.Equal(1, picFirst.AudioIndex);
        Assert.Equal("png", picFirst.PictureFormat.Id);
        Assert.Equal("mp3", picFirst.AudioFormat.Id);

        var audioFirst = PictureAudioVideo.Plan(["song.wav", "photo.jpg"]);
        Assert.NotNull(audioFirst);
        Assert.Equal(1, audioFirst.PictureIndex);
        Assert.Equal(0, audioFirst.AudioIndex);
        Assert.Equal("jpg", audioFirst.PictureFormat.Id);
        Assert.Equal("wav", audioFirst.AudioFormat.Id);
    }

    [Theory]
    [InlineData]
    [InlineData("a.png")]
    [InlineData("a.mp3")]
    [InlineData("a.png", "b.jpg")]
    [InlineData("a.mp3", "b.wav")]
    [InlineData("a.png", "clip.mp4")]
    [InlineData("a.png", "b.jpg", "song.mp3")]
    [InlineData("a.png", "s1.mp3", "s2.wav")]
    [InlineData("a.png", "doc.pdf")]
    [InlineData("a.png", "unknown.xyz")]
    [InlineData("a.png", "song.mid")]
    public void Plan_rejects_non_pair_selections(params string[] files)
    {
        Assert.Null(PictureAudioVideo.Plan(files));
    }

    [Fact]
    public void Plan_rejects_folders_and_blank_paths()
    {
        Assert.Null(PictureAudioVideo.Plan(["cover.png", "song.mp3"], new HashSet<string>(["cover.png"])));
        Assert.Null(PictureAudioVideo.Plan(["", "song.mp3"]));
    }

    [Fact]
    public void Built_in_preset_has_expected_defaults_and_sits_on_mixed_donut()
    {
        var preset = BuiltIn();
        Assert.Equal("preset.picture_audio_video", preset.NameKey);
        Assert.Equal("mp4", preset.TargetFormat);
        Assert.True(preset.Media.PictureAudioVideo);
        Assert.True(preset.CombinesPictureAndAudio);
        Assert.False(preset.JoinsIntoOneMedia);
        Assert.False(preset.EncodesFrameSequence);
        Assert.True(AskedLocation.MakesOneResult(preset, 2));
        Assert.False(AskedCompression.Asks(preset));
        Assert.False(AskedDvd.Asks(preset));

        foreach (var target in new[] { "mp4", "mov", "mkv", "webm" })
            Assert.True(new Preset { TargetFormat = target, Media = { PictureAudioVideo = true } }.CombinesPictureAndAudio);
        Assert.False(new Preset { TargetFormat = "jpg", Media = { PictureAudioVideo = true } }.CombinesPictureAndAudio);
        Assert.False(new Preset { TargetFormat = "m4a", Media = { PictureAudioVideo = true } }.CombinesPictureAndAudio);

        var mixed = BuiltInData.CreateProfiles().Single(p => p.Id == "mixed");
        Assert.Contains(PresetId, mixed.PresetIds);
        Assert.Equal("mixed", ProfileSelector.Select(BuiltInData.CreateProfiles(), ["photo.png", "song.mp3"])?.Id);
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

        Assert.True(SettingsMigrations.ApplyToLibrary(165, presets, profiles));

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
    public async Task One_picture_and_one_audio_plan_one_job_named_after_audio_in_either_order(bool audioFirst)
    {
        using var dir = new TempDir();
        var picture = dir.File("cover.png", "png-data");
        var audio = dir.File("track.wav", "wav-data");
        string[] dropped = audioFirst ? [audio, picture] : [picture, audio];

        var joiner = new FakeJoiner();
        await using var queue = new JobQueue(new ConverterCatalog([]), mediaJoiner: joiner);
        var job = new ConversionJob(dropped, BuiltIn(), "Picture + audio to video");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        var call = Assert.Single(joiner.Calls);
        Assert.Equal([picture, audio], call.Inputs);
        Assert.Equal("mp4", call.Format);
        Assert.Equal([Path.Combine(dir.Path, "track.mp4")], job.Outputs);
    }

    [Theory]
    [InlineData("a.png", "b.jpg", "song.mp3")]
    [InlineData("a.png", "b.jpg")]
    [InlineData("a.mp3", "b.wav")]
    [InlineData("a.png", "clip.mp4")]
    [InlineData("a.png")]
    [InlineData("song.mp3")]
    public async Task Invalid_selections_are_refused_with_clear_error_and_never_run_joiner(params string[] names)
    {
        using var dir = new TempDir();
        var files = names.Select(n => dir.File(n, "data")).ToList();

        var joiner = new FakeJoiner();
        await using var queue = new JobQueue(new ConverterCatalog([]), mediaJoiner: joiner);
        var job = new ConversionJob(files, BuiltIn(), "Picture + audio to video");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(joiner.Calls);
        Assert.All(job.Files, f => Assert.Equal("error.picture_audio_pair", f.ErrorKey));
    }

    [Fact]
    public async Task Failed_or_cancelled_encode_under_Overwrite_preserves_existing_output()
    {
        using var dir = new TempDir();
        var picture = dir.File("cover.png", "png-data");
        var audio = dir.File("track.wav", "wav-data");
        var existing = dir.File("track.mp4", "existing-video");

        var preset = BuiltIn();
        preset.Output.Conflict = ConflictPolicy.Overwrite;

        var joiner = new FakeJoiner((_, outputPath, _, _) =>
        {
            Assert.NotEqual(Path.GetFullPath(existing), Path.GetFullPath(outputPath));
            File.WriteAllBytes(outputPath, [0, 0]);
            throw new InvalidOperationException("Simulated FFmpeg failure");
        });

        await using var queue = new JobQueue(new ConverterCatalog([]), mediaJoiner: joiner);
        var job = new ConversionJob([picture, audio], preset, "Picture + audio to video");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("existing-video", File.ReadAllText(existing));
    }

    [Fact]
    public async Task Cancelled_encode_under_Overwrite_preserves_existing_output()
    {
        using var dir = new TempDir();
        var picture = dir.File("cover.png", "png-data");
        var audio = dir.File("track.wav", "wav-data");
        var existing = dir.File("track.mp4", "existing-video");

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
        runningJob = new ConversionJob([picture, audio], preset, "Picture + audio to video");
        await queue.RunAsync(runningJob);

        Assert.Equal(JobState.Cancelled, runningJob.State);
        Assert.Equal("existing-video", File.ReadAllText(existing));
    }

    [Fact]
    public async Task Non_png_picture_is_converted_to_intermediate_png_before_joining()
    {
        using var dir = new TempDir();
        var jpg = dir.File("photo.jpg", "jpg-data");
        var mp3 = dir.File("song.mp3", "mp3-data");

        var converter = new FakeConverter("magick", new ConversionEdge("jpg", "png"));
        var joiner = new FakeJoiner();
        await using var queue = new JobQueue(new ConverterCatalog([converter]), mediaJoiner: joiner);
        var job = new ConversionJob([mp3, jpg], BuiltIn(), "Picture + audio to video");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Single(converter.Presets);
        var call = Assert.Single(joiner.Calls);
        Assert.EndsWith(".png", call.Inputs[0], StringComparison.OrdinalIgnoreCase);
        Assert.Equal(mp3, call.Inputs[1]);
        Assert.Equal([Path.Combine(dir.Path, "song.mp4")], job.Outputs);
    }
}
