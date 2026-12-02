// jamovi data files (.omv, #1818), read only by Filee: they open the spreadsheets donut, which existing libraries
// learn without taking a donut of the user's own, and belong to the science field.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class OmvFormatTests
{
    [Theory]
    [InlineData("study.omv")]
    [InlineData("SURVEY_01.OMV")]
    public void An_omv_uses_the_spreadsheets_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("omv"), FormatRegistry.Detect(file));
        Assert.Equal("spreadsheets", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void An_omv_is_a_read_only_specialist_spreadsheet_in_the_science_field()
    {
        var format = FormatRegistry.Get("omv");
        Assert.Equal(FormatCategory.Spreadsheet, format.Category);
        Assert.False(format.Writable);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["science"], FormatFields.Of(format).Select(f => f.Id));
        Assert.False(FormatFields.IsShown("omv", new HashSet<string> { "science" }));
        Assert.True(FormatFields.IsShown("omv", new HashSet<string>()));
    }

    [Fact]
    public void Version_111_libraries_learn_omv_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var spreadsheets = profiles.Single(p => p.Id == "spreadsheets");
        spreadsheets.Extensions.Remove("omv");

        Assert.True(SettingsMigrations.ApplyToLibrary(111, presets, profiles));
        Assert.Contains("omv", spreadsheets.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(111, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(112, presets, profiles));

        spreadsheets.Extensions.Remove("omv");
        profiles.Insert(0, new ToolbarProfile { Id = "my-omv", Extensions = ["OMV"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(111, presets, profiles));
        Assert.DoesNotContain("omv", spreadsheets.Extensions); // the user's own donut has it
        Assert.Equal("my-omv", ProfileSelector.Select(profiles, ["study.omv"])?.Id);
    }
}
