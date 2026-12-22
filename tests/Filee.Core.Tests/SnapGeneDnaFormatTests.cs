// SnapGene DNA (.dna) and GenBank (.gb, .gbk, .genbank, #2259): registration, fields, shared preset versions,
// built-in palette preset, and settings schema 141 → 142 migration.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class SnapGeneDnaFormatTests
{
    [Theory]
    [InlineData("plasmid.dna")]
    [InlineData("PUC19.DNA")]
    public void SnapGene_dna_files_are_read_only_specialist_data_formats_in_science(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("dna", "SnapGene DNA", FormatCategory.Data, false, true),
            (format.Id, format.DisplayName, format.Category, format.Writable, format.Readable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["science"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("data", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void GenBank_is_output_only_specialist_data_format_in_science()
    {
        var gb = FormatRegistry.Get("gb");
        Assert.Equal(("GenBank", FormatCategory.Data, "gb", true, false),
            (gb.DisplayName, gb.Category, gb.PrimaryExtension, gb.Writable, gb.Readable));
        Assert.Equal(["gb", "gbk", "genbank"], gb.Extensions);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(gb));
        Assert.Equal(["science"], FormatFields.Of(gb).Select(f => f.Id));
        Assert.False(FormatFields.IsShown("gb", new HashSet<string> { "science" }));
        Assert.True(FormatFields.IsShown("gb", new HashSet<string>()));

        // Output-only: incoming GenBank files are not claimed as readable inputs.
        Assert.Null(FormatRegistry.Detect("plasmid.gb"));
        Assert.Null(FormatRegistry.Detect("plasmid.gbk"));
        Assert.Null(FormatRegistry.Detect("plasmid.genbank"));
    }

    [Fact]
    public void Built_in_genbank_preset_lives_in_the_palette_only_and_versions_target_next()
    {
        var presets = BuiltInData.CreatePresets();
        var ids = presets.Select(p => p.Id).ToList();
        var preset = Assert.Single(presets, p => p.Id == "to-gb");
        Assert.Equal("GenBank", preset.Name);
        Assert.Equal("gb", preset.TargetFormat);
        Assert.Equal(ids.IndexOf("to-nex") + 1, ids.IndexOf("to-gb"));

        Assert.DoesNotContain(BuiltInData.CreateProfiles(),
            p => p.PresetIds.Contains("to-gb") || p.BackPresetIds?.Contains("to-gb") == true);

        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["dna"]);
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["gb"]);
    }

    [Fact]
    public void Existing_libraries_learn_dna_and_genbank_preset_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        presets.RemoveAll(p => p.Id == "to-gb");
        var profiles = BuiltInData.CreateProfiles();
        var data = profiles.Single(p => p.Id == "data");
        data.Extensions.Remove("dna");

        Assert.True(SettingsMigrations.ApplyToLibrary(141, presets, profiles));
        Assert.Equal(BuiltInData.CreatePresets().Select(p => p.Id), presets.Select(p => p.Id));
        Assert.Contains("dna", data.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(141, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(142, presets, profiles));

        data.Extensions.Remove("dna");
        profiles.Insert(0, new ToolbarProfile { Id = "my-bio", Name = "Biology", Extensions = ["DNA"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(141, presets, profiles));
        Assert.DoesNotContain("dna", data.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-bio", ProfileSelector.Select(profiles, ["vector.dna"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_dna_and_genbank_preset_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 141;
        store.Presets.RemoveAll(p => p.Id == "to-gb");
        foreach (var profile in store.Profiles)
            profile.Extensions.Remove("dna");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);
        Assert.Contains(upgraded.Presets, p => p.Id == "to-gb");
        var data = upgraded.Profiles.Single(p => p.Id == "data").Extensions;
        Assert.Contains("dna", data);

        data.Remove("dna");
        upgraded.Presets.RemoveAll(p => p.Id == "to-gb");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("dna", reloaded.Profiles.Single(p => p.Id == "data").Extensions);
        Assert.Null(reloaded.FindPreset("to-gb"));
    }
}
