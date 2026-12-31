// Magic Lantern raw video (.mlv, #2057), read only: it opens the video donut, which existing libraries learn without
// taking a donut of the user's own, and belongs to the video production field.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class MlvFormatTests
{
    [Fact]
    public void Mlv_is_a_read_only_specialist_video_on_the_video_donut()
    {
        var format = FormatRegistry.Detect("M19-0333.MLV")!;
        Assert.Equal(("mlv", FormatCategory.Video, false), (format.Id, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["video-pro"], FormatFields.Of(format).Select(field => field.Id));
        Assert.Equal("video", ProfileSelector.Select(BuiltInData.CreateProfiles(), ["M19-0333.MLV"])?.Id);
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["mlv"]);
    }

    [Fact]
    public void Version_167_libraries_learn_mlv_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var video = profiles.Single(p => p.Id == "video");
        video.Extensions.Remove("mlv");
        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains("mlv", video.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));

        video.Extensions.Remove("mlv");
        profiles.Insert(0, new ToolbarProfile { Id = "my-raw", Extensions = ["MLV"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("mlv", video.Extensions);
    }
}
