// 3D Studio models (.3ds, #1895), read only by Filee: they open the 3D models donut, which existing libraries learn
// without taking a donut of the user's own, and belong to the 3D models field.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class ThreeDsFormatTests
{
    [Theory]
    [InlineData("chair.3ds")]
    [InlineData("MODEL_01.3DS")]
    public void A_3ds_uses_the_3d_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("3ds"), FormatRegistry.Detect(file));
        Assert.Equal("models", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void A_3ds_is_a_read_only_model3d_format()
    {
        var format = FormatRegistry.Get("3ds")!;
        Assert.Equal(FormatCategory.Model3D, format.Category);
        Assert.False(format.Writable);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.False(FormatFields.IsShown("3ds", new HashSet<string> { "model3d" }));
        Assert.True(FormatFields.IsShown("3ds", new HashSet<string>()));
    }

    [Fact]
    public void Version_108_libraries_learn_3ds_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var models = profiles.Single(p => p.Id == "models");
        models.Extensions.Remove("3ds");
        Assert.True(SettingsMigrations.ApplyToLibrary(108, presets, profiles));
        Assert.Contains("3ds", models.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(108, presets, profiles));

        models.Extensions.Remove("3ds");
        profiles.Insert(0, new ToolbarProfile { Id = "my-3ds", Extensions = ["3DS"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(108, presets, profiles));
        Assert.DoesNotContain("3ds", models.Extensions); // the user's own donut has it
        Assert.Equal("my-3ds", ProfileSelector.Select(profiles, ["chair.3ds"])?.Id);
    }
}
