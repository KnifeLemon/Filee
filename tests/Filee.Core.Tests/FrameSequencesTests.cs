// "Frames to video" (#2033): pure grouping, numeric sorting, gap detection, output naming, settings migration 117,
// and JobQueue sequence orchestration (including temp-then-move safety on failure).

using Filee.Core.Conversion;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class FrameSequencesTests
{
    private static Preset BuiltIn() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.FramesToVideoId);

    // ───────────────────────── Pure FrameSequences ─────────────────────────

    [Fact]
    public void Groups_sorts_numerically_across_padding_widths_and_trims_output_name()
    {
        using var dir = new TempDir();
        string[] files =
        [
            Path.Combine(dir.Path, "render_0010.png"),
            Path.Combine(dir.Path, "render_9.png"),
            Path.Combine(dir.Path, "render_0008.png"),
            Path.Combine(dir.Path, "render_11.png"),
        ];

        var plan = FrameSequences.Group(files);

        Assert.Empty(plan.Refused);
        var seq = Assert.Single(plan.Sequences);
        Assert.Equal("render_", seq.Prefix);
        Assert.Equal("render", seq.OutputName);
        Assert.Equal(".png", seq.Extension);
        Assert.Equal([8, 9, 10, 11], seq.Frames.Select(f => f.Number));
        Assert.False(seq.HasMissingFrames);
        Assert.Equal(0, seq.MissingCount);
        Assert.Empty(seq.FirstMissing);
    }

    [Fact]
    public void Splits_several_sequences_by_folder_prefix_and_extension()
    {
        using var dir = new TempDir();
        var sub = Path.Combine(dir.Path, "pass_b");
        string[] files =
        [
            Path.Combine(dir.Path, "shotA_002.png"),
            Path.Combine(dir.Path, "shotA_001.jpg"),
            Path.Combine(dir.Path, "shotA_001.png"),
            Path.Combine(dir.Path, "shotA_002.jpg"),
            Path.Combine(sub, "shotA_001.png"),
            Path.Combine(sub, "shotA_002.png"),
            Path.Combine(dir.Path, "shotB-001.png"),
            Path.Combine(dir.Path, "shotB-002.png"),
        ];

        var plan = FrameSequences.Group(files);

        Assert.Empty(plan.Refused);
        Assert.Equal(4, plan.Sequences.Count);
        Assert.Equal(["shotA", "shotA", "shotA", "shotB"], plan.Sequences.Select(s => s.OutputName));
        Assert.Equal([".png", ".jpg", ".png", ".png"], plan.Sequences.Select(s => s.Extension));
        Assert.All(plan.Sequences, s => Assert.Equal([1, 2], s.Frames.Select(f => f.Number)));
    }

    [Fact]
    public void Refuses_unnumbered_files_singleton_groups_and_overflowing_numbers()
    {
        using var dir = new TempDir();
        string[] files =
        [
            Path.Combine(dir.Path, "render_0001.png"),
            Path.Combine(dir.Path, "render_0002.png"),
            Path.Combine(dir.Path, "cover.png"),
            Path.Combine(dir.Path, "solo_0001.png"),
            Path.Combine(dir.Path, "huge_999999999999999999999999.png"),
        ];

        var plan = FrameSequences.Group(files);

        Assert.Single(plan.Sequences);
        Assert.Equal(3, plan.Refused.Count);
        Assert.Equal(FrameSequences.NoNumberErrorKey, plan.Refused.Single(r => r.SourceIndex == 2).ErrorKey);
        Assert.Equal(FrameSequences.SingleFrameErrorKey, plan.Refused.Single(r => r.SourceIndex == 3).ErrorKey);
        Assert.Equal(FrameSequences.NoNumberErrorKey, plan.Refused.Single(r => r.SourceIndex == 4).ErrorKey);
    }

    [Fact]
    public void Reports_missing_frame_count_and_first_missing_numbers_safely()
    {
        using var dir = new TempDir();
        string[] smallGap =
        [
            Path.Combine(dir.Path, "anim.0001.png"),
            Path.Combine(dir.Path, "anim.0002.png"),
            Path.Combine(dir.Path, "anim.0005.png"),
            Path.Combine(dir.Path, "anim.0007.png"),
        ];

        var small = Assert.Single(FrameSequences.Group(smallGap).Sequences);
        Assert.True(small.HasMissingFrames);
        Assert.Equal(3, small.MissingCount);
        Assert.Equal([3, 4, 6], small.FirstMissing);
        Assert.Equal("3: 3, 4, 6", small.MissingDetail);

        // Large gap must not allocate or loop over the entire range.
        string[] largeGap =
        [
            Path.Combine(dir.Path, "clip 0001.png"),
            Path.Combine(dir.Path, "clip 1000000001.png"),
        ];
        var large = Assert.Single(FrameSequences.Group(largeGap).Sequences);
        Assert.Equal("clip", large.OutputName);
        Assert.Equal(999_999_999, large.MissingCount);
        Assert.Equal([2, 3, 4, 5, 6], large.FirstMissing);
        Assert.Equal("999999999: 2, 3, 4, 5, 6, …", large.MissingDetail);
    }

    [Fact]
    public void Empty_or_separator_only_prefix_falls_back_to_folder_name()
    {
        using var dir = new TempDir();
        var folder = Path.Combine(dir.Path, "beauty_pass");
        string[] bare = [Path.Combine(folder, "0001.png"), Path.Combine(folder, "0002.png")];
        string[] sepOnly = [Path.Combine(folder, "_-. 0001.png"), Path.Combine(folder, "_-. 0002.png")];

        Assert.Equal("beauty_pass", Assert.Single(FrameSequences.Group(bare).Sequences).OutputName);
        Assert.Equal("beauty_pass", Assert.Single(FrameSequences.Group(sepOnly).Sequences).OutputName);
    }

    // ───────────────────────── Preset & Migration ─────────────────────────

    [Fact]
    public void Built_in_preset_has_expected_defaults_and_targets()
    {
        var preset = BuiltIn();
        Assert.Equal("preset.frames_to_video", preset.NameKey);
        Assert.Equal("mp4", preset.TargetFormat);
        Assert.True(preset.Media.FrameSequence);
        Assert.Equal(25, preset.Media.SequenceFrameRate);
        Assert.True(preset.EncodesFrameSequence);
        Assert.False(preset.JoinsIntoOneMedia);

        foreach (var target in new[] { "mp4", "mov", "mkv", "webm" })
            Assert.True(new Preset { TargetFormat = target, Media = { FrameSequence = true } }.EncodesFrameSequence);
        Assert.False(new Preset { TargetFormat = "jpg", Media = { FrameSequence = true } }.EncodesFrameSequence);
        Assert.False(new Preset { TargetFormat = "m4a", Media = { FrameSequence = true } }.EncodesFrameSequence);
    }

    [Fact]
    public void Version_116_libraries_get_Frames_to_video_without_changing_donuts()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        presets.RemoveAll(p => p.Id == BuiltInData.FramesToVideoId);

        Assert.True(SettingsMigrations.ApplyToLibrary(117, presets, profiles));

        Assert.Equal(presets.FindIndex(p => p.Id == "remove-metadata") + 1,
            presets.FindIndex(p => p.Id == BuiltInData.FramesToVideoId));
        Assert.DoesNotContain(profiles, p =>
            p.PresetIds.Contains(BuiltInData.FramesToVideoId) || p.BackPresetIds?.Contains(BuiltInData.FramesToVideoId) == true);

        // Deleted after schema 118 stays deleted.
        presets.RemoveAll(p => p.Id == BuiltInData.FramesToVideoId);
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));
        Assert.DoesNotContain(presets, p => p.Id == BuiltInData.FramesToVideoId);
    }

    // ───────────────────────── JobQueue Orchestration ─────────────────────────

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

    [Fact]
    public async Task Queue_encodes_multiple_sequences_reports_gaps_and_refuses_non_sequences()
    {
        using var dir = new TempDir();
        var a1 = dir.File("alpha_0001.png");
        var a3 = dir.File("alpha_0003.png"); // missing frame 2
        var b1 = dir.File("beta-01.png");
        var b2 = dir.File("beta-02.png");
        var loose = dir.File("poster.png");
        var solo = dir.File("gamma_0001.png");

        var joiner = new FakeJoiner();
        await using var queue = new JobQueue(new ConverterCatalog([]), mediaJoiner: joiner);
        var job = new ConversionJob([a3, b2, loose, a1, solo, b1], BuiltIn(), "Frames to video");
        await queue.RunAsync(job);

        Assert.Equal(JobState.CompletedWithErrors, job.State);
        Assert.Equal(2, joiner.Calls.Count);
        Assert.Equal([a1, a3], joiner.Calls[0].Inputs);
        Assert.Equal([b1, b2], joiner.Calls[1].Inputs);

        Assert.Equal(
            [Path.Combine(dir.Path, "alpha.mp4"), Path.Combine(dir.Path, "beta.mp4")],
            job.Outputs.Order().ToList());

        var alphaFirst = job.Files.Single(f => f.SourcePath == a1);
        Assert.Equal(FrameSequences.MissingFramesNoticeKey, alphaFirst.NoticeKey);
        Assert.Equal("1: 2", alphaFirst.NoticeDetail);
        Assert.Null(job.Files.Single(f => f.SourcePath == b1).NoticeKey);

        Assert.Equal(FrameSequences.NoNumberErrorKey, job.Files.Single(f => f.SourcePath == loose).ErrorKey);
        Assert.Equal(FrameSequences.SingleFrameErrorKey, job.Files.Single(f => f.SourcePath == solo).ErrorKey);
    }

    [Fact]
    public async Task Failed_encode_under_Overwrite_preserves_existing_output_via_temp_file()
    {
        using var dir = new TempDir();
        var f1 = dir.File("render_0001.png");
        var f2 = dir.File("render_0002.png");
        var existing = dir.File("render.mp4", "existing-video");

        var preset = BuiltIn();
        preset.Output.Conflict = ConflictPolicy.Overwrite;

        var joiner = new FakeJoiner((_, outputPath, _, _) =>
        {
            Assert.NotEqual(Path.GetFullPath(existing), Path.GetFullPath(outputPath));
            File.WriteAllBytes(outputPath, [0, 0]);
            throw new InvalidOperationException("Simulated FFmpeg failure");
        });

        await using var queue = new JobQueue(new ConverterCatalog([]), mediaJoiner: joiner);
        var job = new ConversionJob([f1, f2], preset, "Frames to video");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("existing-video", File.ReadAllText(existing));
    }
}
