// Videos of astronomy cameras (.ser, #2057), read only: they open the video donut, which existing libraries learn without
// taking a donut of the user's own, and belong to the science field.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class SerFormatTests
{
    [Fact]
    public void Ser_is_a_read_only_specialist_video_on_the_video_donut()
    {
        var format = FormatRegistry.Detect("Jupiter_214512.SER")!;
        Assert.Equal(("ser", FormatCategory.Video, false), (format.Id, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["science"], FormatFields.Of(format).Select(field => field.Id));
        Assert.Equal("video", ProfileSelector.Select(BuiltInData.CreateProfiles(), ["Jupiter_214512.SER"])?.Id);
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["ser"]);
    }

    [Fact]
    public void Version_167_libraries_learn_ser_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var video = profiles.Single(p => p.Id == "video");
        video.Extensions.Remove("ser");
        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains("ser", video.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));

        video.Extensions.Remove("ser");
        profiles.Insert(0, new ToolbarProfile { Id = "my-sky", Extensions = ["SER"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("ser", video.Extensions);
    }
}
