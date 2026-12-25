// Tajima embroidery designs (.dst, issue #397) are a vector format, learnt by existing vector donuts.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class DstFormatTests
{
    [Theory]
    [InlineData("dst", "badge.dst")]
    [InlineData("jef", "badge.jef")]
    [InlineData("pes", "badge.pes")]
    public void Embroidery_formats_are_writable_vectors(string id, string file)
    {
        var format = FormatRegistry.Detect(file)!;
        Assert.Equal((id, FormatCategory.Vector, true), (format.Id, format.Category, format.Writable));
    }

    [Fact]
    public void Version_143_moves_embroidery_to_its_own_donut()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var ids = BuiltInData.EmbroideryPresets().Select(p => p.Id).ToHashSet();
        presets.RemoveAll(p => ids.Contains(p.Id));
        profiles.RemoveAll(p => p.Id == "embroidery");
        var vector = profiles.Single(p => p.Id == "vector");
        vector.Extensions.AddRange(["dst", "jef", "pes"]);

        Assert.True(SettingsMigrations.ApplyToLibrary(142, presets, profiles));

        var embroidery = profiles.Single(p => p.Id == "embroidery");
        Assert.Contains(BuiltInData.EmbroideryGroupId, embroidery.PresetIds);
        Assert.All(["dst", "jef", "pes"], e => Assert.DoesNotContain(e, vector.Extensions));
        Assert.Equal("embroidery", ProfileSelector.Select(profiles, ["design.dst"])?.Id);
    }

    [Fact]
    public void Version_144_adds_the_embroidery_formats_folder_to_existing_libraries()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        presets.RemoveAll(p => p.Id is "to-exp" or "to-vp3" or "to-hus" or "embroidery-formats");
        var embroidery = profiles.Single(p => p.Id == "embroidery");
        embroidery.PresetIds = ["to-dst", "to-jef", "to-pes", "to-png", "to-pdf", "to-svg"];

        Assert.True(SettingsMigrations.ApplyToLibrary(143, presets, profiles));

        foreach (var id in new[] { "to-exp", "to-vp3", "to-hus", "embroidery-formats" })
            Assert.Contains(id, presets.Select(p => p.Id));
        Assert.Equal(BuiltInData.CreateProfiles().Single(p => p.Id == "embroidery").PresetIds, embroidery.PresetIds);
        var group = presets.Single(p => p.Id == BuiltInData.EmbroideryGroupId);
        Assert.Equal(9, group.SubPresetIds.Count);
    }

    [Fact]
    public void Version_145_adds_three_more_embroidery_formats_to_existing_libraries()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        presets.RemoveAll(p => p.Id is "to-pec" or "to-xxx" or "to-sew");
        var group = presets.Single(p => p.Id == BuiltInData.EmbroideryGroupId);
        group.SubPresetIds = ["to-dst", "to-jef", "to-pes", "to-exp", "to-vp3", "to-hus"];

        Assert.True(SettingsMigrations.ApplyToLibrary(144, presets, profiles));

        foreach (var id in new[] { "to-pec", "to-xxx", "to-sew" })
            Assert.Contains(id, presets.Select(p => p.Id));
        Assert.Equal(BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.EmbroideryGroupId).SubPresetIds,
            group.SubPresetIds);
    }

    [Fact]
    public void Version_145_keeps_a_custom_embroidery_group()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        presets.RemoveAll(p => p.Id is "to-pec" or "to-xxx" or "to-sew");
        string[] members = ["to-dst", "to-sew"];
        var group = presets.Single(p => p.Id == BuiltInData.EmbroideryGroupId);
        group.SubPresetIds = [.. members];

        SettingsMigrations.ApplyToLibrary(144, presets, profiles);

        Assert.Equal(members, group.SubPresetIds);
    }

    [Fact]
    public void Version_144_keeps_a_custom_embroidery_donut()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        presets.RemoveAll(p => p.Id is "to-exp" or "to-vp3" or "to-hus" or "embroidery-formats");
        string[] front = ["to-dst", "to-dxf", "to-png"];
        var embroidery = profiles.Single(p => p.Id == "embroidery");
        embroidery.PresetIds = [.. front];

        SettingsMigrations.ApplyToLibrary(143, presets, profiles);

        Assert.Equal(front, embroidery.PresetIds);
        Assert.Contains("to-exp", presets.Select(p => p.Id));
    }

    [Fact]
    public void Version_37_vector_donuts_learn_it_without_taking_a_custom_claim()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        profiles.RemoveAll(p => p.Id == "embroidery"); // the donut of v143 did not exist at schema 37
        foreach (var profile in profiles)
            profile.Extensions.Remove("dst");
        Assert.True(SettingsMigrations.ApplyToLibrary(37, presets, profiles));
        // v38 gives it to the vector donut, and v143 later moves it to the embroidery donut.
        Assert.Contains("dst", profiles.Single(p => p.Id == "embroidery").Extensions);
        Assert.DoesNotContain("dst", profiles.Single(p => p.Id == "vector").Extensions);

        profiles = BuiltInData.CreateProfiles();
        profiles.RemoveAll(p => p.Id == "embroidery");
        foreach (var profile in profiles)
            profile.Extensions.Remove("dst");
        profiles.Insert(0, new ToolbarProfile { Id = "my-cad", Name = "Sheet sets", Extensions = ["dst"] });
        SettingsMigrations.ApplyToLibrary(37, presets, profiles);
        Assert.DoesNotContain("dst", profiles.Single(p => p.Id == "vector").Extensions);
        Assert.Contains("dst", profiles.Single(p => p.Id == "my-cad").Extensions);
    }
}
