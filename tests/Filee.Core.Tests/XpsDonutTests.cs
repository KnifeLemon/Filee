// XPS and OpenXPS (#613): new libraries open them from the office donut, and existing ones learn them on settings
// schema 123 without taking a custom donut's claim.

using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class XpsDonutTests
{
    [Theory]
    [InlineData("report.xps")]
    [InlineData("REPORT.OXPS")]
    public void New_libraries_open_them_from_the_office_donut(string name) =>
        Assert.Equal("office", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);

    [Fact]
    public void Existing_libraries_learn_them_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var office = profiles.Single(p => p.Id == "office");
        office.Extensions.RemoveAll(e => e is "xps" or "oxps");

        Assert.True(SettingsMigrations.ApplyToLibrary(122, presets, profiles));
        Assert.Contains("xps", office.Extensions);
        Assert.Contains("oxps", office.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(123, presets, profiles));

        office.Extensions.RemoveAll(e => e is "xps" or "oxps");
        profiles.Insert(0, new ToolbarProfile { Id = "my-print", Name = "Print", Extensions = ["XPS"] });
        SettingsMigrations.ApplyToLibrary(122, presets, profiles);
        Assert.DoesNotContain("xps", office.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("oxps", office.Extensions);
        Assert.Equal("my-print", ProfileSelector.Select(profiles, ["report.xps"])?.Id);
    }
}
