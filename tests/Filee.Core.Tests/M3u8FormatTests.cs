// Local HLS playlists (.m3u8, #689): a read-only video format on the video donut, learned by existing libraries
// without taking custom claims. Not in FormatRegistry.Envelopes, so "index.m3u8" converts to "index.mp4".

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class M3u8FormatTests
{
    [Theory]
    [InlineData("index.m3u8")]
    [InlineData("PLAYLIST.M3U8")]
    public void An_m3u8_uses_the_video_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("m3u8"), FormatRegistry.Detect(file));
        Assert.Equal("video", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void An_m3u8_is_a_read_only_specialist_video_format_in_developer_field()
    {
        var m3u8 = FormatRegistry.Get("m3u8");
        Assert.Equal(FormatCategory.Video, m3u8.Category);
        Assert.False(m3u8.Writable);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(m3u8));
        Assert.Equal(["developer"], FormatFields.Of(m3u8).Select(f => f.Id));
        Assert.Equal("index", FormatRegistry.NameWithoutExtension("index.m3u8"));
        Assert.Equal("stream.ts", FormatRegistry.NameWithoutExtension("stream.ts.m3u8"));
        Assert.False(FormatRegistry.IsNamedEnvelope("m3u8"));
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["m3u8"]);
    }

    [Fact]
    public void Version_121_libraries_learn_m3u8_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var video = profiles.Single(p => p.Id == "video");
        video.Extensions.Remove("m3u8");

        Assert.True(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.Contains("m3u8", video.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(122, presets, profiles));

        video.Extensions.Remove("m3u8");
        profiles.Insert(0, new ToolbarProfile { Id = "my-hls", Extensions = ["M3U8"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.DoesNotContain("m3u8", video.Extensions);
        Assert.Equal("my-hls", ProfileSelector.Select(profiles, ["index.m3u8"])?.Id);
    }
}
