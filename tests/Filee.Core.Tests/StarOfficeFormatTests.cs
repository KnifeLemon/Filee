// StarOffice / OpenOffice.org 1.x files and templates (#2057): read-only legacy formats on the donuts of their kinds,
// learned by existing libraries on schema 164 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class StarOfficeFormatTests
{
    private static readonly string[] Extensions = ["sxw", "stw", "sxc", "stc", "sxi", "sti", "sxd", "std"];

    private static List<string> DonutOf(List<ToolbarProfile> profiles, string extension) =>
        ProfileSelector.Select(profiles, ["file." + extension])!.Extensions;

    [Theory]
    [InlineData("letter.sxw", "sxw", FormatCategory.Document, "odt")]
    [InlineData("LETTER.STW", "sxw", FormatCategory.Document, "odt")]
    [InlineData("fees.sxc", "sxc", FormatCategory.Spreadsheet, "ods")]
    [InlineData("fees.stc", "sxc", FormatCategory.Spreadsheet, "ods")]
    [InlineData("deck.sxi", "sxi", FormatCategory.Presentation, "odp")]
    [InlineData("deck.sti", "sxi", FormatCategory.Presentation, "odp")]
    [InlineData("plan.sxd", "sxd", FormatCategory.Vector, "odg")]
    [InlineData("plan.std", "sxd", FormatCategory.Vector, "odg")]
    public void Old_openoffice_files_are_read_only_legacy_formats_on_the_donut_of_their_successor(string name, string id, FormatCategory category, string successor)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal((id, category, false), (format.Id, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Legacy, FormatFields.GradeOf(format));
        var profiles = BuiltInData.CreateProfiles();
        Assert.Same(DonutOf(profiles, successor), DonutOf(profiles, FormatRegistry.ExtensionOf(name).ToLowerInvariant()));
    }

    [Fact]
    public void Version_163_libraries_learn_them_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        void Forget() => profiles.ForEach(p => p.Extensions.RemoveAll(e => Extensions.Contains(e)));
        Forget();
        Assert.True(SettingsMigrations.ApplyToLibrary(163, presets, profiles));
        foreach (var extension in Extensions)
            Assert.Contains(profiles, p => !p.IsFallback && p.Extensions.Contains(extension));
        Assert.False(SettingsMigrations.ApplyToLibrary(163, presets, profiles));

        Forget();
        profiles.Insert(0, new ToolbarProfile { Id = "my-archive", Name = "Archive", Extensions = ["SXW"] });
        Assert.True(SettingsMigrations.ApplyToLibrary(163, presets, profiles));
        Assert.Equal("my-archive", ProfileSelector.Select(profiles, ["letter.sxw"])?.Id);
        Assert.DoesNotContain(profiles.Skip(1), p => p.Extensions.Contains("sxw"));
    }
}
