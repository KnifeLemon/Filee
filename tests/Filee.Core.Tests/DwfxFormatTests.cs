// DWFx (#999): a read-only format that becomes a PDF, opened from the office donut like XPS, and learned by existing
// libraries on settings schema 143 without taking a custom donut's claim.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class DwfxFormatTests
{
    [Fact]
    public void It_is_read_only_and_known_by_its_extension()
    {
        var format = FormatRegistry.Detect("plan.DWFX");
        Assert.Equal("dwfx", format?.Id);
        Assert.False(format!.Writable);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
    }

    [Fact]
    public void New_libraries_open_it_from_the_office_donut() =>
        Assert.Equal("office", ProfileSelector.Select(BuiltInData.CreateProfiles(), ["plan.dwfx"])?.Id);

    [Fact]
    public void Existing_libraries_learn_it_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var office = profiles.Single(p => p.Id == "office");
        office.Extensions.Remove("dwfx");

        Assert.True(SettingsMigrations.ApplyToLibrary(142, presets, profiles));
        Assert.Contains("dwfx", office.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(143, presets, profiles));

        office.Extensions.Remove("dwfx");
        profiles.Insert(0, new ToolbarProfile { Id = "my-cad", Name = "CAD", Extensions = ["DWFX"] });
        SettingsMigrations.ApplyToLibrary(142, presets, profiles);
        Assert.DoesNotContain("dwfx", office.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-cad", ProfileSelector.Select(profiles, ["plan.dwfx"])?.Id);
    }
}
