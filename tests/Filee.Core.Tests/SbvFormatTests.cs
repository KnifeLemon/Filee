// YouTube captions (.sbv, #2057): a read-only subtitle format on the subtitles donut.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class SbvFormatTests
{
    [Theory]
    [InlineData("captions.sbv")]
    [InlineData("CAPTIONS.SBV")]
    public void Youtube_captions_use_the_subtitles_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("sbv"), FormatRegistry.Detect(file));
        Assert.Equal("subtitles", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void They_are_read_only_and_classed_as_webvtt_is()
    {
        var sbv = FormatRegistry.Get("sbv");
        Assert.False(sbv.Writable);
        Assert.Equal(FormatFields.GradeOf(FormatRegistry.Get("vtt")), FormatFields.GradeOf(sbv));
        Assert.Equal(FormatFields.Of(FormatRegistry.Get("vtt")).Select(f => f.Id), FormatFields.Of(sbv).Select(f => f.Id));
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["sbv"]);
    }

    [Fact]
    public void Version_158_libraries_learn_sbv_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var subtitles = profiles.Single(p => p.Id == "subtitles");
        subtitles.Extensions.Remove("sbv");
        Assert.True(SettingsMigrations.ApplyToLibrary(158, presets, profiles));
        Assert.Contains("sbv", subtitles.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(158, presets, profiles));

        subtitles.Extensions.Remove("sbv");
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));
        Assert.DoesNotContain("sbv", subtitles.Extensions);

        profiles.Insert(0, new ToolbarProfile { Id = "my-captions", Extensions = ["SBV"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(158, presets, profiles));
        Assert.DoesNotContain("sbv", subtitles.Extensions);
        Assert.Equal("my-captions", ProfileSelector.Select(profiles, ["talk.sbv"])?.Id);
    }
}
