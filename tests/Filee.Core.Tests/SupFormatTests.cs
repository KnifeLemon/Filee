// Blu-ray picture subtitles (.sup, #1872): read-only specialist subtitle format on the subtitles donut, learned by
// existing libraries without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class SupFormatTests
{
    [Theory]
    [InlineData("movie.sup")]
    [InlineData("MOVIE.SUP")]
    public void Blu_ray_subtitles_use_the_subtitles_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("sup"), FormatRegistry.Detect(file));
        Assert.Equal("subtitles", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void It_is_read_only_and_classed_as_ass_and_scc_are()
    {
        var sup = FormatRegistry.Get("sup");
        Assert.Equal(FormatCategory.Subtitle, sup.Category);
        Assert.False(sup.Writable);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(sup));
        Assert.Equal(["video-pro"], FormatFields.Of(sup).Select(f => f.Id));
    }

    [Fact]
    public void Version_113_libraries_learn_sup_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var subtitles = profiles.Single(p => p.Id == "subtitles");
        subtitles.Extensions.Remove("sup");

        Assert.True(SettingsMigrations.ApplyToLibrary(113, presets, profiles));
        Assert.Contains("sup", subtitles.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(113, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(114, presets, profiles));

        subtitles.Extensions.Remove("sup");
        profiles.Insert(0, new ToolbarProfile { Id = "my-subs", Extensions = ["SUP"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(113, presets, profiles));
        Assert.DoesNotContain("sup", subtitles.Extensions); // the user's own donut has it
        Assert.Equal("my-subs", ProfileSelector.Select(profiles, ["movie.sup"])?.Id);
    }
}
