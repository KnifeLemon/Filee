// Macro-enabled PowerPoint slide shows (.ppsm, #1950): a presentation format. Juanvert has no presentations
// donut, so a .ppsm falls back to the mixed donut and existing libraries do not learn it; a custom claim wins.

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
    public void A_ppsm_falls_back_to_the_mixed_donut_in_juanvert(string file)
    {
        Assert.Same(FormatRegistry.Get("ppsm"), FormatRegistry.Detect(file));
        Assert.Equal("mixed", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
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
    public void Version_110_libraries_do_not_learn_ppsm_in_juanvert()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        Assert.DoesNotContain(profiles, p => p.Id == "presentations");

        Assert.False(SettingsMigrations.ApplyToLibrary(110, presets, profiles));

        profiles.Insert(0, new ToolbarProfile { Id = "my-shows", Extensions = ["PPSM"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(110, presets, profiles));
        Assert.Equal("my-shows", ProfileSelector.Select(profiles, ["deck.ppsm"])?.Id);
    }
}
