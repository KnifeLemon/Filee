// XPS and OpenXPS (#613): in Juanvert the office donut only claims the DOCX family, so they fall back to the
// mixed donut and existing libraries do not learn them; a custom donut's claim still wins.

using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class XpsDonutTests
{
    [Theory]
    [InlineData("report.xps")]
    [InlineData("REPORT.OXPS")]
    public void New_libraries_open_them_from_the_mixed_donut_in_juanvert(string name) =>
        Assert.Equal("mixed", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);

    [Fact]
    public void Existing_libraries_do_not_learn_them_in_juanvert()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var office = profiles.Single(p => p.Id == "office");
        office.Extensions.RemoveAll(e => e is "xps" or "oxps");

        Assert.False(SettingsMigrations.ApplyToLibrary(122, presets, profiles));
        Assert.DoesNotContain("xps", office.Extensions);
        Assert.DoesNotContain("oxps", office.Extensions);
        profiles.Insert(0, new ToolbarProfile { Id = "my-print", Name = "Print", Extensions = ["XPS"] });
        SettingsMigrations.ApplyToLibrary(122, presets, profiles);
        Assert.DoesNotContain("xps", office.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("oxps", office.Extensions);
        Assert.Equal("my-print", ProfileSelector.Select(profiles, ["report.xps"])?.Id);
    }
}
