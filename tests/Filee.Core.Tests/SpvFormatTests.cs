// SPSS Viewer output (.spv, #647): read-only document format in the Science field, its office donut extension
// migration and shared-preset version.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class SpvFormatTests
{
    [Fact]
    public void Spv_is_a_read_only_document_format_in_the_science_field()
    {
        var format = FormatRegistry.Get("spv");
        Assert.Equal(FormatCategory.Document, format.Category);
        Assert.True(format.Readable);
        Assert.False(format.Writable);
        Assert.Equal(["spv"], format.Extensions);
        Assert.Same(format, FormatRegistry.FindByExtension(".spv"));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["science"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("2.9.0", SharedPresetVersions.Next);
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["spv"]);
        Assert.Equal(168, AppSettings.CurrentSchemaVersion);
    }

    [Fact]
    public void Version_168_teaches_the_office_donut_spv_without_touching_presets()
    {
        var presets = BuiltInData.CreatePresets();
        var before = string.Join(",", presets.Select(p => p.Id));
        var profiles = BuiltInData.CreateProfiles();
        foreach (var profile in profiles)
            profile.Extensions.Remove("spv");
        Assert.DoesNotContain("spv", profiles.Single(p => p.Id == "office").Extensions);

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));

        Assert.Contains("spv", profiles.Single(p => p.Id == "office").Extensions);
        Assert.Equal(before, string.Join(",", presets.Select(p => p.Id)));
    }

    [Fact]
    public void Version_168_keeps_a_custom_claim_on_spv()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        foreach (var profile in profiles)
            profile.Extensions.Remove("spv");
        profiles.Insert(0, new ToolbarProfile { Id = "my-spss", Name = "SPSS", Extensions = ["spv"] });

        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));

        Assert.DoesNotContain("spv", profiles.Single(p => p.Id == "office").Extensions);
        Assert.Contains("spv", profiles.Single(p => p.Id == "my-spss").Extensions);
    }
}
