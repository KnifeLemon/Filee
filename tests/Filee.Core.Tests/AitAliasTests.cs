// Adobe Illustrator templates (.ait, #1726) open as AI and stay read-only. Juanvert has no vector donut, so
// they fall back to the mixed donut and existing libraries do not learn them; a custom claim still wins.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;
using Filee.Core.Web;

namespace Filee.Core.Tests;

public class AitAliasTests
{
    [Theory]
    [InlineData("template.ait")]
    [InlineData("template.AIT")]
    public void Ait_is_an_ai_and_falls_back_to_the_mixed_donut_in_juanvert(string file)
    {
        Assert.Same(FormatRegistry.Get("ai"), FormatRegistry.Detect(file));
        Assert.Equal("mixed", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void Ai_stays_read_only_with_ai_as_primary_extension()
    {
        var ai = FormatRegistry.Get("ai");
        Assert.False(ai.Writable);
        Assert.Equal("ai", ai.PrimaryExtension);
    }

    [Fact]
    public void Web_sniffing_keeps_ait_name_for_pdf_compatible_templates() =>
        Assert.Equal("template.ait", WebFormats.NameFor("template.ait", "%PDF-1.6"u8, null));

    [Fact]
    public void Version_109_libraries_do_not_learn_ait_in_juanvert()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        Assert.DoesNotContain(profiles, p => p.Id == "vector");

        Assert.False(SettingsMigrations.ApplyToLibrary(109, presets, profiles));

        profiles.Insert(0, new ToolbarProfile { Id = "my-templates", Extensions = ["AIT"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(109, presets, profiles));
        Assert.Equal("my-templates", ProfileSelector.Select(profiles, ["template.ait"])?.Id);
    }
}
