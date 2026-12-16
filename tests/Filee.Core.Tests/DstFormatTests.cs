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
    public void Version_37_vector_donuts_learn_it_without_taking_a_custom_claim()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        foreach (var profile in profiles)
            profile.Extensions.Remove("dst");
        Assert.True(SettingsMigrations.ApplyToLibrary(37, presets, profiles));
        Assert.Contains("dst", profiles.Single(p => p.Id == "vector").Extensions);

        profiles = BuiltInData.CreateProfiles();
        foreach (var profile in profiles)
            profile.Extensions.Remove("dst");
        profiles.Insert(0, new ToolbarProfile { Id = "my-cad", Name = "Sheet sets", Extensions = ["dst"] });
        SettingsMigrations.ApplyToLibrary(37, presets, profiles);
        Assert.DoesNotContain("dst", profiles.Single(p => p.Id == "vector").Extensions);
    }
}
