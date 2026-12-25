// Audacity projects (.aup4, .aup3, #1767): a read-only specialist audio format that is no sound stream, learnt by
// existing audio donuts in settings schema 156 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class AudacityFormatTests
{
    [Theory]
    [InlineData("talk.aup4")]
    [InlineData("TALK.AUP3")]
    public void Audacity_projects_are_read_only_specialist_audio_files(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("aup4", FormatCategory.Audio, false), (format.Id, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["audio-pro"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("audio", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void A_project_is_not_treated_as_a_sound_by_media_tools()
    {
        Assert.False(FormatRegistry.IsSound("aup4"));
        Assert.False(ClipTool.IsSound("aup4"));
        Assert.False(AskedRingtone.IsSound("talk.aup3"));
        Assert.False(new Preset { TargetFormat = "srt", Media = { Caption = true } }.CaptionsVideo("aup4"));
    }

    [Fact]
    public void Existing_libraries_learn_the_extensions_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var audio = profiles.Single(p => p.Id == "audio");
        string[] added = ["aup4", "aup3"];
        audio.Extensions.RemoveAll(added.Contains);

        Assert.True(SettingsMigrations.ApplyToLibrary(155, presets, profiles));
        Assert.All(added, ext => Assert.Contains(ext, audio.Extensions));
        Assert.False(SettingsMigrations.ApplyToLibrary(156, presets, profiles));

        audio.Extensions.Remove("aup3");
        profiles.Insert(0, new ToolbarProfile { Id = "mine", Name = "Mine", Extensions = ["AUP3"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(155, presets, profiles));
        Assert.DoesNotContain("aup3", audio.Extensions, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Shared_preset_versions_lists_aup4_under_next()
    {
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["aup4"]);
    }
}
