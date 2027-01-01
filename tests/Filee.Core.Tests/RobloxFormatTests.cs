// Roblox places and models (#2267): read-only specialist archives on the archives donut, in the Games and Developer
// fields, and .luau script sources as text; existing libraries learn them on settings schema 168.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class RobloxFormatTests
{
    [Theory]
    [InlineData("place.rbxl", "rbxl", "Roblox place (RBXL)")]
    [InlineData("PLACE.RBXL", "rbxl", "Roblox place (RBXL)")]
    [InlineData("place.rbxlx", "rbxlx", "Roblox place (RBXLX)")]
    [InlineData("model.rbxm", "rbxm", "Roblox model (RBXM)")]
    [InlineData("model.rbxmx", "rbxmx", "Roblox model (RBXMX)")]
    public void Roblox_files_are_read_only_archive_formats(string file, string id, string displayName)
    {
        var format = FormatRegistry.Detect(file);
        Assert.NotNull(format);
        Assert.Equal((id, displayName, FormatCategory.Archive, false, true),
            (format.Id, format.DisplayName, format.Category, format.Writable, format.Readable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["game", "developer"], FormatFields.Of(format).Select(field => field.Id));
        Assert.Equal("archives", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Theory]
    [InlineData("main.luau")]
    [InlineData("MAIN.LUAU")]
    public void Luau_script_sources_are_text_files(string file)
    {
        var format = FormatRegistry.Detect(file);
        Assert.NotNull(format);
        Assert.Equal(("txt", FormatCategory.Text), (format.Id, format.Category));
        Assert.Equal("text", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void Roblox_hides_only_when_games_and_developer_are_both_off()
    {
        Assert.True(FormatFields.IsShown("rbxl", new HashSet<string> { "game" }));
        Assert.True(FormatFields.IsShown("rbxl", new HashSet<string> { "developer" }));
        Assert.False(FormatFields.IsShown("rbxl", new HashSet<string> { "game", "developer" }));
    }

    [Fact]
    public void Shared_presets_need_the_next_release_for_roblox_and_luau()
    {
        foreach (var id in new[] { "rbxl", "rbxlx", "rbxm", "rbxmx" })
            Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats[id]);
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Extensions["luau"]);
    }

    [Fact]
    public void Version_167_libraries_learn_roblox_and_luau_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var archives = profiles.Single(p => p.Id == "archives");
        var text = profiles.Single(p => p.Id == "text");
        archives.Extensions.RemoveAll(e => e.StartsWith("rbx", StringComparison.Ordinal));
        text.Extensions.Remove("luau");

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.All(["rbxl", "rbxlx", "rbxm", "rbxmx"], extension => Assert.Contains(extension, archives.Extensions));
        Assert.Contains("luau", text.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));

        archives.Extensions.RemoveAll(e => e.StartsWith("rbx", StringComparison.Ordinal));
        text.Extensions.Remove("luau");
        profiles.Insert(0, new ToolbarProfile { Id = "my-roblox", Name = "Roblox", Extensions = ["RBXL", "RBXLX", "RBXM", "RBXMX", "LUAU"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("rbxl", archives.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("luau", text.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-roblox", ProfileSelector.Select(profiles, ["place.rbxl"])?.Id);
        Assert.Equal("my-roblox", ProfileSelector.Select(profiles, ["main.luau"])?.Id);
    }

    [Fact]
    public void Saved_libraries_at_schema_167_learn_roblox_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 167;
        foreach (var profile in store.Profiles)
            profile.Extensions.RemoveAll(e => e is "rbxl" or "rbxlx" or "rbxm" or "rbxmx" or "luau");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var archives = upgraded.Profiles.Single(p => p.Id == "archives").Extensions;
        var text = upgraded.Profiles.Single(p => p.Id == "text").Extensions;
        Assert.All(["rbxl", "rbxlx", "rbxm", "rbxmx"], extension => Assert.Contains(extension, archives));
        Assert.Contains("luau", text);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);
        Assert.True(AppSettings.CurrentSchemaVersion >= 168);

        archives.RemoveAll(e => e.StartsWith("rbx", StringComparison.Ordinal));
        text.Remove("luau");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("rbxl", reloaded.Profiles.Single(p => p.Id == "archives").Extensions);
        Assert.DoesNotContain("luau", reloaded.Profiles.Single(p => p.Id == "text").Extensions);
    }
}
