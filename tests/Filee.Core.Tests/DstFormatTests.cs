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
        Assert.Contains("to-dst", embroidery.PresetIds);
        Assert.All(["dst", "jef", "pes"], e => Assert.DoesNotContain(e, vector.Extensions));
        Assert.Equal("embroidery", ProfileSelector.Select(profiles, ["design.dst"])?.Id);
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

        Assert.Equal(["dst", "jef"], profiles.Single(p => p.Id == "embroidery").Extensions);
        Assert.Equal("embroidery", ProfileSelector.Select(profiles, ["badge.jef"])?.Id);
        Assert.Equal("mine", ProfileSelector.Select(profiles, ["badge.pes"])?.Id);
        Assert.DoesNotContain("dst", profiles.Single(p => p.Id == "vector").Extensions);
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
}
