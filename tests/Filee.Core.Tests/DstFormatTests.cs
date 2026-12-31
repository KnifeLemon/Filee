// Tajima embroidery designs (.dst, issue #397) are a vector format, and open the embroidery donut.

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
    public void New_library_has_direct_dst_jef_pes_and_the_embroidery_folder_beside_them()
    {
        var presets = BuiltInData.CreatePresets();
        var embroidery = BuiltInData.CreateProfiles().Single(p => p.Id == "embroidery");
        Assert.Equal(["to-dst", "to-jef", "to-pes", BuiltInData.EmbroideryGroupId, "to-png", "to-pdf", "to-svg"],
            embroidery.PresetIds);
        var group = presets.Single(p => p.Id == BuiltInData.EmbroideryGroupId);
        Assert.Equal("Embroidery", group.Name);
        Assert.Equal(["to-exp", "to-vp3", "to-hus", "to-pec", "to-xxx", "to-sew"], group.SubPresetIds);
    }

    [Fact]
    public void Version_143_gives_the_new_donut_what_an_older_library_never_learnt()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        profiles.RemoveAll(p => p.Id == "embroidery");
        profiles.Single(p => p.Id == "vector").Extensions.Add("dst"); // saved before 2.6.0: no .jef or .pes
        profiles.Insert(0, new ToolbarProfile { Id = "mine", Name = "Brother", Extensions = ["PES"] });

        Assert.True(SettingsMigrations.ApplyToLibrary(142, presets, profiles));

        var embroidery = profiles.Single(p => p.Id == "embroidery");
        Assert.Contains("jef", embroidery.Extensions);
        Assert.Contains("10o", embroidery.Extensions);
        Assert.Equal("embroidery", ProfileSelector.Select(profiles, ["badge.jef"])?.Id);
        Assert.Equal("mine", ProfileSelector.Select(profiles, ["badge.pes"])?.Id);
        Assert.DoesNotContain("dst", profiles.Single(p => p.Id == "vector").Extensions);
    }

    [Fact]
    public void Version_143_leaves_a_vector_donut_with_the_users_own_slice_alone()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        profiles.RemoveAll(p => p.Id == "embroidery");
        var vector = profiles.Single(p => p.Id == "vector");
        vector.Extensions.AddRange(["dst", "jef", "pes"]);
        presets.Add(new Preset { Id = "mine", Name = "Preview", TargetFormat = "png" });
        vector.PresetIds[0] = "mine";

        SettingsMigrations.ApplyToLibrary(142, presets, profiles);

        Assert.Equal("vector", ProfileSelector.Select(profiles, ["design.dst"])?.Id);
        Assert.Contains("mine", profiles.Single(p => p.Id == "vector").PresetIds);
        Assert.Contains(presets, p => p.Id == "to-dst"); // in the palette
    }

    [Fact]
    public void Version_143_reaches_an_untouched_library_of_an_early_version()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.ProfilesSchema58();

        SettingsMigrations.ApplyToLibrary(58, presets, profiles);

        Assert.Equal("embroidery", ProfileSelector.Select(profiles, ["design.dst"])?.Id);
    }

    [Fact]
    public void Version_37_libraries_learn_it_without_taking_a_custom_claim()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        profiles.RemoveAll(p => p.Id == "embroidery"); // the donut of v143 did not exist at schema 37
        foreach (var profile in profiles)
            profile.Extensions.Remove("dst");
        Assert.True(SettingsMigrations.ApplyToLibrary(37, presets, profiles));
        // The embroidery donut of v143 takes it, not the vector donut of v38.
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

    [Fact]
    public void Version_167_teaches_existing_users_the_new_embroidery_formats_without_changing_their_donut()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var addedIds = BuiltInData.EmbroideryFolderPresets().Select(p => p.Id).ToHashSet();
        presets.RemoveAll(p => addedIds.Contains(p.Id));
        var embroidery = profiles.Single(p => p.Id == "embroidery");
        embroidery.Extensions = ["dst", "jef", "pes"];
        embroidery.PresetIds = ["to-dst", "to-jef", "to-pes", "to-png"];
        profiles.Insert(0, new ToolbarProfile { Id = "my-exp", Name = "Melco", Extensions = ["exp"] });

        Assert.True(SettingsMigrations.ApplyToLibrary(166, presets, profiles));

        Assert.All(addedIds, id => Assert.Contains(presets, p => p.Id == id));
        Assert.Equal(["to-dst", "to-jef", "to-pes", "to-png"], embroidery.PresetIds);
        Assert.Contains("vp3", embroidery.Extensions);
        Assert.Contains("hus", embroidery.Extensions);
        Assert.DoesNotContain("exp", embroidery.Extensions);
        Assert.Contains("exp", profiles.Single(p => p.Id == "my-exp").Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));
    }
}
