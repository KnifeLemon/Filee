// Camera previews named .lrv (#2570) are MP4 inside: they open as MP4 on the video donut.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class LrvAliasTests
{
    [Theory]
    [InlineData("GL010123.lrv")]
    [InlineData("GL010123.LRV")]
    public void Lrv_is_an_mp4_and_uses_the_video_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("mp4"), FormatRegistry.Detect(file));
        Assert.Equal("video", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void Version_159_libraries_learn_lrv_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var video = profiles.Single(p => p.Id == "video");
        video.Extensions.Remove("lrv");
        Assert.True(SettingsMigrations.ApplyToLibrary(159, presets, profiles));
        Assert.Contains("lrv", video.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(159, presets, profiles));

        video.Extensions.Remove("lrv");
        profiles.Insert(0, new ToolbarProfile { Id = "my-previews", Extensions = ["LRV"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(159, presets, profiles));
        Assert.DoesNotContain("lrv", video.Extensions);
        Assert.Equal("my-previews", ProfileSelector.Select(profiles, ["GL010123.lrv"])?.Id);
    }
}
