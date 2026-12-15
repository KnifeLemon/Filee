// draw.io diagrams (.drawio, .dio, #1220): read-only vector format in the vector field, learned by existing libraries
// on schema 122 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class DrawIoFormatTests
{
    [Theory]
    [InlineData("architecture.drawio")]
    [InlineData("FLOWCHART.DRAWIO")]
    [InlineData("network.dio")]
    [InlineData("DIAGRAM.DIO")]
    public void Drawio_files_are_read_only_vector_formats(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("drawio", "draw.io diagram", FormatCategory.Vector, false),
            (format.Id, format.DisplayName, format.Category, format.Writable));
        Assert.Equal(FormatGrade.General, FormatFields.GradeOf(format));
        Assert.Equal(["vector"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("vector", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_drawio_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var vector = profiles.Single(p => p.Id == "vector");
        vector.Extensions.Remove("drawio");
        vector.Extensions.Remove("dio");

        Assert.True(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.Contains("drawio", vector.Extensions);
        Assert.Contains("dio", vector.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(122, presets, profiles));

        vector.Extensions.Remove("drawio");
        vector.Extensions.Remove("dio");
        profiles.Insert(0, new ToolbarProfile { Id = "my-diagrams", Name = "Diagrams", Extensions = ["DRAWIO"] });
        Assert.True(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.DoesNotContain("drawio", vector.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("dio", vector.Extensions);
        Assert.Equal("my-diagrams", ProfileSelector.Select(profiles, ["plan.drawio"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_drawio_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 121;
        foreach (var profile in store.Profiles)
        {
            profile.Extensions.Remove("drawio");
            profile.Extensions.Remove("dio");
        }
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var vector = upgraded.Profiles.Single(p => p.Id == "vector").Extensions;
        Assert.Contains("drawio", vector);
        Assert.Contains("dio", vector);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        vector.Remove("drawio");
        vector.Remove("dio");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        var after = reloaded.Profiles.Single(p => p.Id == "vector").Extensions;
        Assert.DoesNotContain("drawio", after);
        Assert.DoesNotContain("dio", after);
    }

    [Fact]
    public void Shared_preset_versions_lists_drawio_under_next()
    {
        Assert.True(SharedPresetVersions.Formats.TryGetValue("drawio", out var version));
        Assert.Equal(SharedPresetVersions.Next, version);
    }
}
