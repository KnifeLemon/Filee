// 3D camera photos (.mpo and .jps, #2057) are JPEG inside: they open as JPG on the images donut.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class StereoPhotoAliasTests
{
    [Theory]
    [InlineData("DSCF0001.MPO")]
    [InlineData("photo.mpo")]
    [InlineData("photo.jps")]
    public void A_3D_photo_is_a_jpeg_and_uses_the_images_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("jpg"), FormatRegistry.Detect(file));
        Assert.Equal("jpg", FormatRegistry.Get("jpg").PrimaryExtension);
        Assert.Equal("images", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Theory]
    [InlineData("mpo")]
    [InlineData("jps")]
    public void Version_167_libraries_learn_3D_photos_without_taking_custom_claims(string extension)
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var images = profiles.Single(p => p.Id == "images");
        images.Extensions.Remove(extension);
        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains(extension, images.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));

        images.Extensions.Remove(extension);
        profiles.Insert(0, new ToolbarProfile { Id = "my-3d", Extensions = [extension.ToUpperInvariant()] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain(extension, images.Extensions);
        Assert.Equal("my-3d", ProfileSelector.Select(profiles, ["photo." + extension])?.Id);
    }
}
