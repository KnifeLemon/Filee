// Satellite receiver recordings (.trp, #1649): an extension of TS, learned by existing libraries' video donut on
// schema 116 without taking custom claims.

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
    public void Trp_recordings_are_transport_streams_on_the_video_donut(string name)
    {
        Assert.Same(FormatRegistry.Get("ts"), FormatRegistry.Detect(name));
        Assert.Equal("ts", FormatRegistry.Get("ts")!.Extensions[0]);
        Assert.Equal("video", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_trp_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var video = profiles.Single(p => p.Id == "video");
        video.Extensions.Remove("trp");

        Assert.True(SettingsMigrations.ApplyToLibrary(115, presets, profiles));
        Assert.Contains("trp", video.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(115, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(116, presets, profiles));

        video.Extensions.Remove("trp");
        profiles.Insert(0, new ToolbarProfile { Id = "my-receiver", Name = "Receiver", Extensions = ["TRP"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(115, presets, profiles));
        Assert.DoesNotContain("trp", video.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-receiver", ProfileSelector.Select(profiles, ["recording.trp"])?.Id);
    }
}
