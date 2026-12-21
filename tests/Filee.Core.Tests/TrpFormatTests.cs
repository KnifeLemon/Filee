// Satellite receiver recordings (.trp, #1649) were an extension of TS on the video donut. Video is out of
// scope in Juanvert: the TS format and the video donut are gone, so a .trp is unknown and falls back to the
// mixed donut; a custom claim still wins.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class TrpFormatTests
{
    [Theory]
    [InlineData("recording.trp")]
    [InlineData("REC_0001.TRP")]
    public void Trp_recordings_are_unknown_and_fall_back_to_the_mixed_donut_in_juanvert(string name)
    {
        Assert.Null(FormatRegistry.Detect(name));
        Assert.Equal("mixed", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_do_not_learn_trp_in_juanvert()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        Assert.DoesNotContain(profiles, p => p.Id == "video");

        Assert.False(SettingsMigrations.ApplyToLibrary(124, presets, profiles));

        profiles.Insert(0, new ToolbarProfile { Id = "my-receiver", Name = "Receiver", Extensions = ["TRP"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(124, presets, profiles));
        Assert.Equal("my-receiver", ProfileSelector.Select(profiles, ["recording.trp"])?.Id);
    }
}
