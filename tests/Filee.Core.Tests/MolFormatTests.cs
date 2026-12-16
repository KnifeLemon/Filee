// MDL MOL V2000 chemical structures (.mol, #954): read-only vector format in the science field, learned by existing
// libraries on schema 121 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class MolFormatTests
{
    [Theory]
    [InlineData("benzene.mol")]
    [InlineData("ETHANOL.MOL")]
    public void Mol_files_are_read_only_vector_formats_in_science(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("mol", "MOL", FormatCategory.Vector, false), (format.Id, format.DisplayName, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["science"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("vector", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_mol_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var vector = profiles.Single(p => p.Id == "vector");
        vector.Extensions.Remove("mol");

        Assert.True(SettingsMigrations.ApplyToLibrary(120, presets, profiles));
        Assert.Contains("mol", vector.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(120, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));

        vector.Extensions.Remove("mol");
        profiles.Insert(0, new ToolbarProfile { Id = "my-chem", Name = "Chemistry", Extensions = ["MOL"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(120, presets, profiles));
        Assert.DoesNotContain("mol", vector.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-chem", ProfileSelector.Select(profiles, ["benzene.mol"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_mol_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 120;
        foreach (var profile in store.Profiles)
            profile.Extensions.Remove("mol");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var vector = upgraded.Profiles.Single(p => p.Id == "vector").Extensions;
        Assert.Contains("mol", vector);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        vector.Remove("mol");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("mol", reloaded.Profiles.Single(p => p.Id == "vector").Extensions);
    }
}
