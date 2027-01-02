// "Geotag from a track" (#2094) in the library: a palette tool after Cover art (settings schema 168) on no donut,
// allowed in a shared preset.json only from the Filee that can read it, and offered by ExifTool.Equals.

using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class GeotagToolTests
{
    private static Preset Tool() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.GeotagId);

    [Fact]
    public void A_new_library_has_the_tool_after_cover_art_in_the_palette_only()
    {
        var presets = BuiltInData.CreatePresets();
        var tool = Tool();

        Assert.Equal(BuiltInData.GeotagId, presets[presets.FindIndex(p => p.Id == BuiltInData.CoverArtId) + 1].Id);
        Assert.True(tool.IsGeotagTool);
        Assert.False(tool.IsShiftDatesTool);
        Assert.False(tool.IsMetadataTool);
        Assert.Equal((PresetKind.Tool, BuiltInData.SameAsSource, "{name}_geotagged"),
            (tool.Kind, tool.TargetFormat, tool.Output.FileNamePattern));
        Assert.All(BuiltInData.CreateProfiles(),
            p => Assert.DoesNotContain(BuiltInData.GeotagId, p.PresetIds.Concat(p.BackPresetIds ?? [])));
    }

    [Fact]
    public void An_older_library_gets_the_tool_after_cover_art_once()
    {
        var presets = BuiltInData.CreatePresets().Where(p => p.Id != BuiltInData.GeotagId).ToList();
        var profiles = BuiltInData.CreateProfiles();

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Equal(BuiltInData.CreatePresets().Select(p => p.Id), presets.Select(p => p.Id));
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));
        Assert.True(AppSettings.CurrentSchemaVersion >= 168);
    }

    [Fact]
    public void The_tool_is_allowed_in_a_shared_preset_that_needs_this_filee()
    {
        Assert.Contains(Preset.GeotagTool, Filee.Core.Gallery.SharedPresetRules.Tools);
        Assert.Equal(Filee.Core.Gallery.SharedPresetVersions.Next, Filee.Core.Gallery.SharedPresetVersions.Tools[Preset.GeotagTool]);
    }
}
