// The everyday tools of settings schema 37 that remain: compress image and remove metadata, their presets, and how
// existing libraries get them.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class MediaToolTests
{
    private static readonly string[] ToolIds =
        ["compress-image", "remove-metadata"];

    private static Preset BuiltIn(string id) => BuiltInData.CreatePresets().Single(p => p.Id == id);

    [Fact]
    public void A_new_library_has_every_tool_with_a_name_to_show()
    {
        var presets = BuiltInData.CreatePresets();
        foreach (var id in ToolIds)
            Assert.StartsWith("preset.", Assert.Single(presets, p => p.Id == id).NameKey);
    }

    [Fact]
    public void Remove_metadata_takes_everything_and_keeps_the_format()
    {
        var clean = BuiltIn("remove-metadata");
        Assert.Equal(BuiltInData.SameAsSource, clean.TargetFormat);
        Assert.False(clean.Image.KeepMetadata);
        Assert.False(clean.Image.KeepColorProfile);
        Assert.True(clean.Image.KeepSourceQuality);
        Assert.True(clean.Pdf.RemoveMetadata);
        Assert.False(clean.Output.KeepDates);
    }

    [Fact]
    public void Options_survive_a_copy()
    {
        Assert.True(BuiltIn("compress-image").Clone().Image.MaxCompression);
    }

    [Fact]
    public void A_new_library_images_back_face_has_eight_tools()
    {
        var presets = BuiltInData.CreatePresets();
        var images = BuiltInData.CreateProfiles().Single(p => p.Id == "images").BackPresetIds!;
        // Eight, a full new-install face, since the AI cut-out joined the plain-background one (Fase 3).
        Assert.Equal(["tool-crop", "rotate", "remove-background", "remove-background-ai", "merge-images", "compress-image", "half-size", "tool-image-edit"], images);
        Assert.Contains("compress-image", images);
        Assert.DoesNotContain("remove-metadata", images);
        Assert.Single(presets, p => p.Id == "remove-metadata");
    }

    [Fact]
    public void A_schema_36_images_back_face_takes_what_fits_and_never_more_than_the_donut_holds()
    {
        var presets = BuiltInData.CreatePresets().Where(p => !ToolIds.Contains(p.Id)).ToList();
        var profiles = BuiltInData.ProfilesSchema58();
        // The images back face as schema 36 wrote it: eleven slices, "Extract Live Photo video" among them.
        var images = profiles.Single(p => p.Id == "images");
        images.BackPresetIds = ["tool-crop", "rotate", "flip", "remove-background", "trim-transparent", "grayscale", "extract-motion",
            "to-avif", "to-gif", "merge-pdf", "zip-all"];

        Assert.True(SettingsMigrations.ApplyToLibrary(36, presets, profiles));

        // The face filled up at schema 37, then the Juanvert prune took "Extract Live Photo video" and
        // "Compress into one archive" off it again, and schema 144 put the AI cut-out after "Cut out":
        // eleven slices, never more than the donut holds.
        Assert.Equal(11, images.BackPresetIds.Count);
        Assert.Equal("remove-background-ai", images.BackPresetIds[4]);
        Assert.True(images.BackPresetIds.Count <= ToolbarProfile.MaxSlices);
        Assert.Equal(["merge-images", "merge-pdf", "compress-image"], images.BackPresetIds[^3..]);
        Assert.DoesNotContain("extract-motion", images.BackPresetIds);
        Assert.DoesNotContain("zip-all", images.BackPresetIds);
        Assert.DoesNotContain("remove-metadata", images.BackPresetIds); // no room left, still in the library
        Assert.Single(presets, p => p.Id == "remove-metadata");
        Assert.All(profiles, p => Assert.InRange(p.BackPresetIds!.Count, 0, ToolbarProfile.MaxSlices));
    }

}
