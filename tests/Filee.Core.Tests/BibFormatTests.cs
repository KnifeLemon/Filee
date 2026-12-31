// BibTeX references (.bib, .bibtex, #2560): a read-only data format on the data donut, classed as RIS references are.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class BibFormatTests
{
    [Theory]
    [InlineData("library.bib")]
    [InlineData("THESIS.BIB")]
    [InlineData("export.bibtex")]
    public void Bibtex_references_use_the_data_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("bib"), FormatRegistry.Detect(file));
        Assert.Equal("data", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void They_are_read_only_and_classed_as_ris_references_are()
    {
        var bib = FormatRegistry.Get("bib");
        Assert.False(bib.Writable);
        Assert.Equal(FormatFields.GradeOf(FormatRegistry.Get("ris")), FormatFields.GradeOf(bib));
        Assert.Equal(FormatFields.Of(FormatRegistry.Get("ris")).Select(f => f.Id), FormatFields.Of(bib).Select(f => f.Id));
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["bib"]);
    }

    [Fact]
    public void Version_161_libraries_learn_bib_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var data = profiles.Single(p => p.Id == "data");
        void Forget() => data.Extensions.RemoveAll(e => e is "bib" or "bibtex");

        Forget();
        Assert.True(SettingsMigrations.ApplyToLibrary(161, presets, profiles));
        Assert.Contains("bib", data.Extensions);
        Assert.Contains("bibtex", data.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(161, presets, profiles));

        Forget();
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));
        Assert.DoesNotContain("bib", data.Extensions);

        profiles.Insert(0, new ToolbarProfile { Id = "my-papers", Extensions = ["BIB", "BIBTEX"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(161, presets, profiles));
        Assert.DoesNotContain("bib", data.Extensions);
        Assert.Equal("my-papers", ProfileSelector.Select(profiles, ["thesis.bib"])?.Id);
    }
}
