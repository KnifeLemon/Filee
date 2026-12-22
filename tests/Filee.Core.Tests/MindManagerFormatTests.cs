// MindManager maps and templates (.mmap, .mmat, #2375): a read-only document format in the documents field, on the
// documents donut of a new library and learned by existing ones on schema 165 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class MindManagerFormatTests
{
    [Theory]
    [InlineData("process.mmap")]
    [InlineData("Template.MMAT")]
    public void Maps_and_templates_are_a_read_only_document_format(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("mmap", "MindManager", FormatCategory.Document, false), (format.Id, format.DisplayName, format.Category, format.Writable));
        Assert.Equal(FormatGrade.General, FormatFields.GradeOf(format));
        Assert.Equal(["document"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("office", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Version_165_donuts_learn_mindmanager_maps_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var donut = profiles.Single(p => p.Id == "office").Extensions;
        donut.Remove("mmap");
        donut.Remove("mmat");

        Assert.True(SettingsMigrations.ApplyToLibrary(164, presets, profiles));
        Assert.Contains("mmap", donut);
        Assert.Contains("mmat", donut);
        Assert.False(SettingsMigrations.ApplyToLibrary(164, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(165, presets, profiles));

        donut.Remove("mmap");
        profiles.Insert(0, new ToolbarProfile { Id = "my-maps", Name = "Maps", Extensions = ["MMAP"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(164, presets, profiles));
        Assert.DoesNotContain("mmap", donut); // the user's own donut has it
    }
}
