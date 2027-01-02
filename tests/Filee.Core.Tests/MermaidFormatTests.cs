// Mermaid diagrams (.mermaid, #1309): read-only vector format in the vector field, learned by existing libraries on
// schema 168 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class MermaidFormatTests
{
    [Theory]
    [InlineData("flowchart.mermaid")]
    [InlineData("DIAGRAM.MERMAID")]
    [InlineData("flowchart.mmd")]
    [InlineData("DIAGRAM.MMD")]
    public void Mermaid_files_are_read_only_vector_formats(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("mermaid", "Mermaid diagram", FormatCategory.Vector, false),
            (format.Id, format.DisplayName, format.Category, format.Writable));
        Assert.Equal(FormatGrade.General, FormatFields.GradeOf(format));
        Assert.Equal(["vector"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("vector", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_mermaid_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var vector = profiles.Single(p => p.Id == "vector");
        vector.Extensions.Remove("mermaid");
        vector.Extensions.Remove("mmd");

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains("mermaid", vector.Extensions);
        Assert.Contains("mmd", vector.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(168, presets, profiles));

        vector.Extensions.Remove("mermaid");
        vector.Extensions.Remove("mmd");
        profiles.Insert(0, new ToolbarProfile { Id = "my-diagrams", Name = "Diagrams", Extensions = ["MERMAID", "MMD"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("mermaid", vector.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("mmd", vector.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-diagrams", ProfileSelector.Select(profiles, ["chart.mermaid"])?.Id);
        Assert.Equal("my-diagrams", ProfileSelector.Select(profiles, ["chart.mmd"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_mermaid_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 167;
        foreach (var profile in store.Profiles)
        {
            profile.Extensions.Remove("mermaid");
            profile.Extensions.Remove("mmd");
        }
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var vector = upgraded.Profiles.Single(p => p.Id == "vector").Extensions;
        Assert.Contains("mermaid", vector);
        Assert.Contains("mmd", vector);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        vector.Remove("mermaid");
        vector.Remove("mmd");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("mermaid", reloaded.Profiles.Single(p => p.Id == "vector").Extensions);
        Assert.DoesNotContain("mmd", reloaded.Profiles.Single(p => p.Id == "vector").Extensions);
    }

    [Fact]
    public void Shared_preset_versions_lists_mermaid_under_next()
    {
        Assert.True(SharedPresetVersions.Formats.TryGetValue("mermaid", out var version));
        Assert.Equal(SharedPresetVersions.Next, version);
    }
}
