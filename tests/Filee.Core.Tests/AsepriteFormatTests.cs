// Aseprite sprites (.aseprite, #2351), read only by Filee's own reader: they open the images donut, which existing
// libraries learn without taking a donut of the user's own, and belong to the Games and Design fields.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class AsepriteFormatTests
{
    [Theory]
    [InlineData("sprite.aseprite")]
    [InlineData("Knight.ASEPRITE")]
    public void An_aseprite_uses_the_image_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("aseprite"), FormatRegistry.Detect(file));
        Assert.Equal("images", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void Aseprite_is_a_read_only_image_format_for_game_and_design_work()
    {
        var format = FormatRegistry.Get("aseprite")!;
        Assert.Equal(FormatCategory.Image, format.Category);
        Assert.False(format.Writable);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["game", "design"], FormatFields.Of(format).Select(field => field.Id));
        Assert.False(FormatFields.IsShown("aseprite", new HashSet<string> { "game", "design" }));
        Assert.True(FormatFields.IsShown("aseprite", new HashSet<string> { "game" })); // design still on
    }

    [Fact]
    public void A_shared_donut_for_aseprite_needs_the_next_release() =>
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["aseprite"]);

    [Fact]
    public void Version_143_libraries_learn_aseprite_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var images = profiles.Single(p => p.Id == "images");
        images.Extensions.Remove("aseprite");

        Assert.True(SettingsMigrations.ApplyToLibrary(143, presets, profiles));
        Assert.Contains("aseprite", images.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(143, presets, profiles));

        images.Extensions.Remove("aseprite");
        profiles.Insert(0, new ToolbarProfile { Id = "my-sprites", Extensions = ["ASEPRITE"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(143, presets, profiles));
        Assert.DoesNotContain("aseprite", images.Extensions); // the user's own donut has it
        Assert.Equal("my-sprites", ProfileSelector.Select(profiles, ["hero.aseprite"])?.Id);
    }
}
