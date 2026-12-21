// Colour-mapped raster previews (#155): the built-in colour presets are out of Juanvert scope and no migration
// adds them back, but the RasterColours option stays on Preset, so its serialization/cloning and Maps (geo)
// preset-level field gating via FormatFields.IsShown(Preset, ...) are still pinned here with hand-made presets.

using System.Text.Json;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class RasterColoursPresetTests
{
    private static List<string> Slots(IEnumerable<ToolbarProfile> profiles) =>
        [.. profiles.Select(p => $"{p.Id}: {string.Join(",", p.PresetIds)} | {string.Join(",", p.BackPresetIds ?? [])}")];

    private static Preset ColourPreset(RasterColours colours) => new()
    {
        Id = colours == RasterColours.Viridis ? "geo-colours-viridis" : "geo-colours-terrain",
        TargetFormat = "png",
        Image = { RasterColours = colours },
        Output = { FileNamePattern = "{name}_colours" },
    };

    [Fact]
    public void Colour_presets_are_not_built_in_in_juanvert()
    {
        var ids = BuiltInData.CreatePresets().Select(p => p.Id).ToList();

        Assert.DoesNotContain("geo-colours-terrain", ids);
        Assert.DoesNotContain("geo-colours-viridis", ids);
        Assert.All(BuiltInData.CreateProfiles(), p =>
            Assert.DoesNotContain("geo-colours-terrain", p.PresetIds.Concat(p.BackPresetIds ?? [])));
        Assert.All(BuiltInData.CreateProfiles(), p =>
            Assert.DoesNotContain("geo-colours-viridis", p.PresetIds.Concat(p.BackPresetIds ?? [])));
    }

    [Fact]
    public void Migration_from_106_does_not_add_colour_presets_in_juanvert()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var beforeIds = presets.Select(p => p.Id).ToList();
        var beforeSlots = Slots(profiles);

        Assert.False(SettingsMigrations.ApplyToLibrary(106, presets, profiles));
        Assert.Equal(beforeIds, presets.Select(p => p.Id));
        Assert.Equal(beforeSlots, Slots(profiles));
    }

    [Fact]
    public void Preset_field_gating_hides_colour_presets_when_geo_is_off_and_leaves_plain_png_shown()
    {
        var terrain = ColourPreset(RasterColours.Terrain);
        var viridis = ColourPreset(RasterColours.Viridis);
        var copy = terrain.Clone();
        copy.Id = "my-dem-colours";
        var plainPng = BuiltInData.CreatePresets().Single(p => p.Id == "to-png");

        var geoOff = new HashSet<string>(["geo"], StringComparer.OrdinalIgnoreCase);
        var noneOff = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Assert.False(FormatFields.IsShown(terrain, geoOff));
        Assert.False(FormatFields.IsShown(viridis, geoOff));
        Assert.False(FormatFields.IsShown(copy, geoOff));
        Assert.True(FormatFields.IsShown(plainPng, geoOff));

        Assert.True(FormatFields.IsShown(terrain, noneOff));
        Assert.True(FormatFields.IsShown(viridis, noneOff));
        Assert.True(FormatFields.IsShown(copy, noneOff));
        Assert.Null(plainPng.FieldId);
    }

    [Fact]
    public void Raster_colours_round_trips_in_json_reads_unknown_as_off_and_clones()
    {
        const string json = """
        [
          { "id": "old", "targetFormat": "png", "image": {} },
          { "id": "newer", "targetFormat": "png", "image": { "rasterColours": "Rainbow" } },
          { "id": "terrain", "targetFormat": "png", "image": { "rasterColours": "Terrain" } },
          { "id": "viridis", "targetFormat": "png", "image": { "rasterColours": "Viridis" } }
        ]
        """;

        var list = JsonSerializer.Deserialize(json, FileeJsonContext.Default.ListPreset)!;
        var byId = list.ToDictionary(p => p.Id, p => p.Image.RasterColours);

        Assert.Equal(RasterColours.Off, byId["old"]);
        Assert.Equal(RasterColours.Off, byId["newer"]);
        Assert.Equal(RasterColours.Terrain, byId["terrain"]);
        Assert.Equal(RasterColours.Viridis, byId["viridis"]);

        var cloned = list.Single(p => p.Id == "viridis").Clone();
        Assert.Equal(RasterColours.Viridis, cloned.Image.RasterColours);
        Assert.Equal("geo", cloned.FieldId);
    }
}
