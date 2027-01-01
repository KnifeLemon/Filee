// Microsoft OneNote sections (.one, #305): a read-only document format on the office donut, learned by existing
// libraries on schema 168 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class OneNoteFormatTests
{
    [Theory]
    [InlineData("notes.one")]
    [InlineData("NOTES.ONE")]
    public void One_is_a_read_only_document_on_the_office_donut(string name)
    {
        var format = FormatRegistry.Detect(name);

        Assert.NotNull(format);
        Assert.Equal(("one", FormatCategory.Document, false), (format.Id, format.Category, format.Writable));
        Assert.Equal(FormatGrade.General, FormatFields.GradeOf(format));
        Assert.Equal("office", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_one_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var office = profiles.Single(p => p.Id == "office");
        office.Extensions.Remove("one");

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains("one", office.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(168, presets, profiles));

        office.Extensions.Remove("one");
        profiles.Insert(0, new ToolbarProfile { Id = "my-notes", Name = "Notes", Extensions = ["ONE"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("one", office.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-notes", ProfileSelector.Select(profiles, ["notes.one"])?.Id);
    }

    [Fact]
    public void Shared_preset_versions_lists_one_under_next() =>
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["one"]);
}
