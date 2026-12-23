// Excalidraw drawings (.excalidraw, #2480): read-only vector format in the vector field, learned by existing libraries
// on the current settings schema without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class ExcalidrawFormatTests
{
    [Theory]
    [InlineData("drawing.excalidraw")]
    [InlineData("DRAWING.EXCALIDRAW")]
    public void Excalidraw_files_are_read_only_vector_formats(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("excalidraw", "Excalidraw", FormatCategory.Vector, false),
            (format.Id, format.DisplayName, format.Category, format.Writable));
        Assert.Equal(FormatGrade.General, FormatFields.GradeOf(format));
        Assert.Equal(["vector"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("vector", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_excalidraw_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var vector = profiles.Single(p => p.Id == "vector");
        vector.Extensions.Remove("excalidraw");

        Assert.True(SettingsMigrations.ApplyToLibrary(146, presets, profiles));
        Assert.Contains("excalidraw", vector.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(146, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(147, presets, profiles));

        vector.Extensions.Remove("excalidraw");
        profiles.Insert(0, new ToolbarProfile { Id = "my-drawings", Name = "Drawings", Extensions = ["EXCALIDRAW"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(146, presets, profiles));
        Assert.DoesNotContain("excalidraw", vector.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-drawings", ProfileSelector.Select(profiles, ["plan.excalidraw"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_excalidraw_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 146;
        foreach (var profile in store.Profiles)
            profile.Extensions.Remove("excalidraw");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var vector = upgraded.Profiles.Single(p => p.Id == "vector").Extensions;
        Assert.Contains("excalidraw", vector);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        vector.Remove("excalidraw");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("excalidraw", reloaded.Profiles.Single(p => p.Id == "vector").Extensions);
    }

    [Fact]
    public void Shared_preset_versions_lists_excalidraw_under_next()
    {
        Assert.True(SharedPresetVersions.Formats.TryGetValue("excalidraw", out var version));
        Assert.Equal(SharedPresetVersions.Next, version);
    }
}
