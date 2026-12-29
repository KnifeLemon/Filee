// "Cover art" (#2260) in the library, the route planner and the job queue: added after Shift dates (settings schema
// 165), and on the audio donut's back face in a new library only; its CoverEdit rides the job in memory
// (never written to JSON), and only a Cover edge runs it, which ordinary same-format audio conversions never take.

using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.History;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class CoverArtToolTests
{
    private static Preset Tool() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.CoverArtId);

    [Fact]
    public void A_new_library_has_the_tool_after_shift_dates_and_on_the_audio_back_face()
    {
        var presets = BuiltInData.CreatePresets();
        var tool = Tool();

        Assert.Equal(BuiltInData.CoverArtId, presets[presets.FindIndex(p => p.Id == BuiltInData.ShiftDatesId) + 1].Id);
        Assert.True(tool.IsCoverArtTool);
        Assert.False(tool.IsMetadataTool);
        Assert.Equal((PresetKind.Tool, BuiltInData.SameAsSource, "{name}_cover"),
            (tool.Kind, tool.TargetFormat, tool.Output.FileNamePattern));

        var profiles = BuiltInData.CreateProfiles();
        var audioBack = profiles.Single(p => p.Id == "audio").BackPresetIds!;
        Assert.Equal(BuiltInData.CoverArtId, audioBack[audioBack.IndexOf("merge-audio") + 1]);
        Assert.All(profiles.Where(p => p.Id != "audio"),
            p => Assert.DoesNotContain(BuiltInData.CoverArtId, p.PresetIds.Concat(p.BackPresetIds ?? [])));
    }

    [Fact]
    public void An_older_library_gets_the_tool_once_and_keeps_its_donuts()
    {
        var presets = BuiltInData.CreatePresets().Where(p => p.Id != BuiltInData.CoverArtId).ToList();
        var profiles = BuiltInData.CreateProfiles();
        var back = profiles.Single(p => p.Id == "audio").BackPresetIds!;
        back.Remove(BuiltInData.CoverArtId);
        var before = back.ToList();

        Assert.True(SettingsMigrations.ApplyToLibrary(164, presets, profiles));
        Assert.Equal(BuiltInData.CreatePresets().Select(p => p.Id), presets.Select(p => p.Id));
        Assert.Equal(before, back);
        Assert.False(SettingsMigrations.ApplyToLibrary(164, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));
        Assert.True(AppSettings.CurrentSchemaVersion >= 165);
    }

    [Fact]
    public void Conversion_carries_the_edit_through_clone_and_never_reaches_json()
    {
        var edit = new CoverEdit { Bytes = [0x89, 0x50, 0x4E, 0x47], MimeType = "image/png", Width = 600, Height = 600 };
        var tool = Tool();
        CoverArtTool.Remember(tool, replaceOriginal: true);
        Assert.True(CoverArtTool.ReplacesOriginal(tool));

        var preset = CoverArtTool.ConversionOf(tool, edit, replaceOriginal: false);
        Assert.True(preset.EditsCover);
        Assert.Equal(PresetKind.Convert, preset.Kind);
        Assert.Null(preset.Tool);
        Assert.Equal(BuiltInData.SameAsSource, preset.TargetFormat);
        Assert.False(preset.Output.ReplaceOriginal);
        Assert.False(preset.Output.OnlyIfSmaller);

        var clone = preset.Clone();
        Assert.True(clone.EditsCover);
        Assert.Same(edit, clone.CoverEdit);

        var json = JsonSerializer.Serialize(new List<Preset> { preset }, FileeJsonContext.Default.ListPreset);
        Assert.DoesNotContain("coverEdit", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("image/png", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Planner_picks_only_a_cover_edge_and_gives_no_route_without_one()
    {
        var ffmpeg = new FakeConverter("ffmpeg", new ConversionEdge("mp3", "mp3", Cost: 5), new ConversionEdge("mp3", "m4a", Cost: 5));
        var cover = new FakeConverter("cover-editor", new ConversionEdge("mp3", "mp3", Cost: 10, Cover: true));

        var withCover = new RoutePlanner([ffmpeg, cover]);
        var route = withCover.Plan("mp3", "mp3", cover: true);
        Assert.NotNull(route);
        var step = Assert.Single(route.Steps);
        Assert.Same(cover, step.Converter);
        Assert.True(step.Cover);
        Assert.Null(withCover.Plan("mp3", "m4a", cover: true));

        var withoutCover = new RoutePlanner([ffmpeg]);
        Assert.Null(withoutCover.Plan("mp3", "mp3", cover: true));
        Assert.False(withoutCover.CanConvert("mp3", "mp3", cover: true));
    }

    [Fact]
    public void Cover_edge_is_never_used_for_ordinary_same_format_conversion()
    {
        var coverOnly = new FakeConverter("cover-editor", new ConversionEdge("mp3", "mp3", Cost: 1, Cover: true));
        var plannerOnly = new RoutePlanner([coverOnly]);
        Assert.Null(plannerOnly.Plan("mp3", "mp3"));
        Assert.False(plannerOnly.CanConvert("mp3", "mp3"));

        var ffmpeg = new FakeConverter("ffmpeg", new ConversionEdge("mp3", "mp3", Cost: 10));
        var plannerBoth = new RoutePlanner([coverOnly, ffmpeg]);
        var route = plannerBoth.Plan("mp3", "mp3");
        Assert.NotNull(route);
        var step = Assert.Single(route.Steps);
        Assert.Same(ffmpeg, step.Converter);
        Assert.False(step.Cover);
    }

    [Fact]
    public async Task Job_queue_runs_a_cover_edit_through_the_cover_edge_with_the_edit_intact()
    {
        using var dir = new TempDir();
        var source = dir.File("song.mp3");
        var edit = new CoverEdit { Bytes = [0xFF, 0xD8, 0xFF], MimeType = "image/jpeg", Width = 500, Height = 500 };
        var preset = CoverArtTool.ConversionOf(Tool(), edit, replaceOriginal: false);
        var ffmpeg = new FakeConverter("ffmpeg", new ConversionEdge("mp3", "mp3", Cost: 1));
        var coverEditor = new FakeConverter("cover-editor", new ConversionEdge("mp3", "mp3", Cost: 10, Cover: true));

        await using var queue = new JobQueue(new ConverterCatalog([ffmpeg, coverEditor]));
        var job = new ConversionJob([source], preset, "Cover art");

        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        var output = Assert.Single(job.Outputs);
        Assert.Equal("song_cover.mp3", Path.GetFileName(output));
        Assert.Empty(ffmpeg.Presets);
        var received = Assert.Single(coverEditor.Presets);
        Assert.Same(edit, received.CoverEdit);
    }

    [Fact]
    public void A_failed_cover_change_offers_no_retry_that_would_encode_the_song_again()
    {
        var job = new ConversionJob(["song.mp3"], CoverArtTool.ConversionOf(Tool(), new CoverEdit { Bytes = [1] }, replaceOriginal: true), "Cover art");
        job.Files[0].State = FileState.Failed;
        Assert.Null(HistoryEntry.From(job).Preset);
    }
}
