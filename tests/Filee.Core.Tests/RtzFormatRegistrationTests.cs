// RTZ route exchange XML (.rtz, IEC 61174, #1998): a writable specialist geospatial format on the geospatial donut of
// new installs, taught to existing libraries by settings schema 121 along with its palette-only "RTZ" preset without
// taking custom claims or changing any donut's slots.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class RtzFormatRegistrationTests
{
    [Theory]
    [InlineData("voyage.rtz")]
    [InlineData("MARIEL_TO_VERACRUZ.RTZ")]
    public void Rtz_is_a_writable_specialist_geospatial_format(string file)
    {
        var format = FormatRegistry.Detect(file);

        Assert.NotNull(format);
        Assert.Equal(("rtz", "RTZ", FormatCategory.Geo, true), (format.Id, format.DisplayName, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["geo"], FormatFields.Of(format).Select(f => f.Id));
        Assert.False(FormatFields.IsShown("rtz", new HashSet<string> { "geo" }));
        Assert.True(FormatFields.IsShown("rtz", new HashSet<string>()));
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["rtz"]);
    }

    [Fact]
    public void Fresh_profiles_open_the_geospatial_donut_for_rtz() =>
        Assert.Equal("geo", ProfileSelector.Select(BuiltInData.CreateProfiles(), ["voyage.rtz"])?.Id);

    [Fact]
    public void Rtz_preset_sits_after_geo_presets_in_the_palette_and_on_no_donut()
    {
        var presets = BuiltInData.CreatePresets();
        var ids = presets.Select(p => p.Id).ToList();
        var afterBands = ids.IndexOf("geo-stack-bands");

        Assert.True(afterBands >= 0);
        Assert.Equal(BuiltInData.RtzId, ids[afterBands + 1]);

        var rtz = presets.Single(p => p.Id == BuiltInData.RtzId);
        Assert.Equal(("RTZ", "rtz"), (rtz.Name, rtz.TargetFormat));
        Assert.All(BuiltInData.CreateProfiles(), p =>
            Assert.DoesNotContain(BuiltInData.RtzId, p.PresetIds.Concat(p.BackPresetIds ?? [])));
    }

    [Fact]
    public void Version_120_libraries_learn_rtz_and_get_its_preset_once_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        presets.RemoveAll(p => p.Id == BuiltInData.RtzId);
        var profiles = BuiltInData.CreateProfiles();
        var geo = profiles.Single(p => p.Id == "geo");
        geo.Extensions.Remove("rtz");
        var slotsBefore = profiles.Select(p => (p.Id, Front: p.PresetIds.ToArray(), Back: (p.BackPresetIds ?? []).ToArray())).ToList();

        Assert.True(SettingsMigrations.ApplyToLibrary(120, presets, profiles));
        Assert.Contains("rtz", geo.Extensions);
        Assert.Equal(BuiltInData.CreatePresets().Select(p => p.Id), presets.Select(p => p.Id));
        foreach (var before in slotsBefore)
        {
            var after = profiles.Single(p => p.Id == before.Id);
            Assert.Equal(before.Front, after.PresetIds);
            Assert.Equal(before.Back, after.BackPresetIds ?? []);
        }
        Assert.False(SettingsMigrations.ApplyToLibrary(120, presets, profiles));

        geo.Extensions.Remove("rtz");
        profiles.Insert(0, new ToolbarProfile { Id = "my-ecdis", Extensions = ["RTZ"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(120, presets, profiles));
        Assert.DoesNotContain("rtz", geo.Extensions);
        Assert.Equal("my-ecdis", ProfileSelector.Select(profiles, ["route.rtz"])?.Id);
    }
}
