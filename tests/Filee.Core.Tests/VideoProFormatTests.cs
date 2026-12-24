// Y4M (YUV4MPEG2), IVF and NUT video production formats (#2057): readable and writable through FFmpeg, graded
// Specialist in the video-pro field (off by default, rule 5), learnt by existing video donuts in settings schema 150.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class VideoProFormatTests
{
    [Theory]
    [InlineData("y4m", "YUV4MPEG2", "clip.y4m")]
    [InlineData("y4m", "YUV4MPEG2", "CLIP.Y4M")]
    [InlineData("ivf", "IVF", "clip.ivf")]
    [InlineData("ivf", "IVF", "CLIP.IVF")]
    [InlineData("nut", "NUT", "clip.nut")]
    [InlineData("nut", "NUT", "CLIP.NUT")]
    public void Video_pro_formats_are_readable_and_writable_and_open_the_video_donut(string id, string displayName, string file)
    {
        var format = FormatRegistry.Detect(file);
        Assert.NotNull(format);
        Assert.Equal((id, displayName, FormatCategory.Video, true, true),
            (format.Id, format.DisplayName, format.Category, format.Readable, format.Writable));
        Assert.Equal("video", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Theory]
    [InlineData("y4m")]
    [InlineData("ivf")]
    [InlineData("nut")]
    public void Video_pro_formats_are_specialist_in_video_pro_and_hidden_when_off(string id)
    {
        var format = FormatRegistry.Get(id);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["video-pro"], FormatFields.Of(format).Select(field => field.Id));
        Assert.False(FormatFields.IsShown(id, new HashSet<string> { "video-pro" }));
        Assert.True(FormatFields.IsShown(id, new HashSet<string>()));
    }

    [Theory]
    [InlineData("y4m")]
    [InlineData("ivf")]
    [InlineData("nut")]
    public void Shared_presets_and_donuts_for_y4m_ivf_and_nut_need_the_next_release(string id) =>
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats[id]);

    [Fact]
    public void Version_149_libraries_learn_y4m_ivf_and_nut_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var video = profiles.Single(p => p.Id == "video");
        foreach (var ext in new[] { "y4m", "ivf", "nut" })
            video.Extensions.Remove(ext);

        Assert.True(SettingsMigrations.ApplyToLibrary(149, presets, profiles));
        Assert.All(["y4m", "ivf", "nut"], ext => Assert.Contains(ext, video.Extensions));
        Assert.False(SettingsMigrations.ApplyToLibrary(149, presets, profiles));

        foreach (var ext in new[] { "y4m", "ivf", "nut" })
            video.Extensions.Remove(ext);
        profiles.Insert(0, new ToolbarProfile { Id = "my-ivf", Extensions = ["IVF"] });
        Assert.True(SettingsMigrations.ApplyToLibrary(149, presets, profiles));
        Assert.Contains("y4m", video.Extensions);
        Assert.Contains("nut", video.Extensions);
        Assert.DoesNotContain("ivf", video.Extensions);
        Assert.Equal("my-ivf", ProfileSelector.Select(profiles, ["sample.ivf"])?.Id);
    }
}
