// DVD picture subtitles of a rip (VobSub .idx, #2057): read-only specialist subtitle format on the subtitles donut,
// learned by existing libraries without taking custom claims.

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class VobSubFormatTests
{
    [Fact]
    public void Dvd_subtitles_are_read_only_and_use_the_subtitles_donut()
    {
        var idx = FormatRegistry.Get("idx");
        Assert.Same(idx, FormatRegistry.Detect("FILM.IDX"));
        Assert.Equal(FormatCategory.Subtitle, idx.Category);
        Assert.False(idx.Writable);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(idx));
        Assert.Equal(["video-pro"], FormatFields.Of(idx).Select(f => f.Id));
        Assert.Equal("subtitles", ProfileSelector.Select(BuiltInData.CreateProfiles(), ["film.idx"])?.Id);
    }

    [Fact]
    public void Version_160_libraries_learn_idx_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var subtitles = profiles.Single(p => p.Id == "subtitles");
        subtitles.Extensions.Remove("idx");

        Assert.True(SettingsMigrations.ApplyToLibrary(160, presets, profiles));
        Assert.Contains("idx", subtitles.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(160, presets, profiles));

        subtitles.Extensions.Remove("idx");
        Assert.False(SettingsMigrations.ApplyToLibrary(161, presets, profiles));
        profiles.Insert(0, new ToolbarProfile { Id = "my-subs", Extensions = ["IDX"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(160, presets, profiles));
        Assert.DoesNotContain("idx", subtitles.Extensions); // the user's own donut has it
    }

    [Fact]
    public async Task Converting_dvd_subtitles_never_moves_only_their_index_to_the_trash()
    {
        using var dir = new TempDir();
        string idx = dir.File("film.idx"), pictures = dir.File("film.sub");
        var moved = new List<string>();
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("fake", new ConversionEdge("idx", "srt"))]),
            moveToTrash: path => { moved.Add(path); return null; });
        var job = new ConversionJob([idx, pictures], new Preset { TargetFormat = "srt", Output = { TrashOriginalAfterConvert = true } }, "SRT");

        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Empty(moved);
        Assert.True(File.Exists(idx));
    }
}
