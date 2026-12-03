// jamovi data files (.omv, #1818), read only by Filee: they open the spreadsheets donut and belong to the science
// field. The schema-112 migration test lives alongside the other schema-step tests in UserDataStoreTests.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;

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
}
