// Macro-enabled PowerPoint slide shows (.ppsm, #1950): a presentation format on the presentations donut, learned by
// existing libraries without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class PpsmFormatTests
{
    [Theory]
    [InlineData("deck.ppsm")]
    [InlineData("DECK.PPSM")]
    public void A_ppsm_uses_the_presentations_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("ppsm"), FormatRegistry.Detect(file));
        Assert.Equal("presentations", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void A_ppsm_is_a_writable_general_presentation_format()
    {
        var ppsm = FormatRegistry.Get("ppsm");
        Assert.Equal(FormatCategory.Presentation, ppsm.Category);
        Assert.True(ppsm.Writable);
        Assert.Equal(FormatGrade.General, FormatFields.GradeOf(ppsm));
        Assert.Equal(["presentation"], FormatFields.Of(ppsm).Select(f => f.Id));
    }

    [Fact]
    public void Version_110_libraries_learn_ppsm_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var presentations = profiles.Single(p => p.Id == "presentations");
        presentations.Extensions.Remove("ppsm");

        Assert.True(SettingsMigrations.ApplyToLibrary(110, presets, profiles));
        Assert.Contains("ppsm", presentations.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(110, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(111, presets, profiles));

        presentations.Extensions.Remove("ppsm");
        profiles.Insert(0, new ToolbarProfile { Id = "my-shows", Extensions = ["PPSM"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(110, presets, profiles));
        Assert.DoesNotContain("ppsm", presentations.Extensions); // the user's own donut has it
        Assert.Equal("my-shows", ProfileSelector.Select(profiles, ["deck.ppsm"])?.Id);
    }
}
