// Translate (#1160) is out of Juanvert's scope, engine and all: a library saved by an older Filee loses the built-in
// Translate preset and every donut slot that pointed at it in the prune of schema 143, a Translate preset the user
// renamed stays (it is theirs now), the upgraded library is saved at once, and Translate never comes back.

using System.Text.Json;
using System.Text.Json.Nodes;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class TranslatePresetMigrationTests
{
    private const string Id = "translate";

    private static UserDataStore Saved(TempDir dir)
    {
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.SaveSettings();
        store.SaveLibrary();
        return store;
    }

    /// <summary>
    /// A library as an older Filee saved it: the built-in Translate preset (id, empty name and name key as it
    /// shipped, or renamed by the user) and a slot for it on the first donut's back face.
    /// </summary>
    private static void OldLibrary(TempDir dir, int schema, bool renamed = false)
    {
        Saved(dir);
        var presetsPath = Path.Combine(dir.Path, "presets.json");
        var presets = JsonNode.Parse(File.ReadAllText(presetsPath))!.AsArray();
        var translate = JsonNode.Parse(presets[0]!.ToJsonString())!.AsObject();
        translate["id"] = Id;
        translate["name"] = renamed ? "To Korean" : "";
        translate["nameKey"] = renamed ? null : "preset.translate";
        translate["targetFormat"] = BuiltInData.SameAsSource;
        translate["translate"] = new JsonObject
        {
            ["enabled"] = true,
            ["targetLanguage"] = renamed ? "ko" : "en",
            ["sourceLanguage"] = "auto",
            ["model"] = null,
        };
        translate["output"]!.AsObject()["fileNamePattern"] = "{name}_translated";
        presets.Add(translate);
        File.WriteAllText(presetsPath, presets.ToJsonString());

        var profilesPath = Path.Combine(dir.Path, "profiles.json");
        var profiles = JsonNode.Parse(File.ReadAllText(profilesPath))!.AsArray();
        var first = profiles[0]!.AsObject();
        var back = first["backPresetIds"] as JsonArray ?? [];
        back.Add(Id);
        first["backPresetIds"] = back;
        File.WriteAllText(profilesPath, profiles.ToJsonString());

        var settingsPath = Path.Combine(dir.Path, "settings.json");
        var settings = JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
        settings["schemaVersion"] = schema;
        File.WriteAllText(settingsPath, settings.ToJsonString());
    }

    private static UserDataStore Loaded(TempDir dir)
    {
        var store = new UserDataStore(dir.Path);
        store.Load();
        return store;
    }

    private static string Json(IEnumerable<Preset> presets) =>
        JsonSerializer.Serialize(presets.ToList(), FileeJsonContext.Default.ListPreset);

    private static string Json(List<ToolbarProfile> profiles) =>
        JsonSerializer.Serialize(profiles, FileeJsonContext.Default.ListToolbarProfile);

    private static bool HasSlot(IEnumerable<ToolbarProfile> profiles, string id) =>
        profiles.Any(p => p.PresetIds.Contains(id) || p.BackPresetIds?.Contains(id) == true);

    [Theory]
    [InlineData(54)] // 2.2.0
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(66)]
    [InlineData(67)]
    [InlineData(68)] // the last schema before Translate existed: it is not added, and the prune leaves none
    public void Old_library_loses_the_removed_Translate_preset_and_its_slots(int schema)
    {
        using var dir = new TempDir();
        OldLibrary(dir, schema);

        var store = Loaded(dir);

        Assert.Null(store.FindPreset(Id));
        Assert.False(HasSlot(store.Profiles, Id));
        Assert.NotNull(store.FindPreset("to-png")); // the rest of the library is untouched by the prune
        Assert.Equal(AppSettings.CurrentSchemaVersion, store.Settings.SchemaVersion);
    }

    [Fact]
    public void A_renamed_Translate_preset_is_the_users_and_stays()
    {
        using var dir = new TempDir();
        OldLibrary(dir, 68, renamed: true);

        var store = Loaded(dir);

        var translate = store.FindPreset(Id);
        Assert.NotNull(translate);
        Assert.Equal("To Korean", translate.Name);
        Assert.Equal("ko", translate.Translate.TargetLanguage);
        Assert.True(HasSlot(store.Profiles, Id));
    }

    [Theory]
    [InlineData(54)]
    [InlineData(68)]
    public void Upgraded_library_is_saved_and_reloads_unchanged(int schema)
    {
        using var dir = new TempDir();
        OldLibrary(dir, schema);
        var store = Loaded(dir);
        var presets = Json(store.Presets);
        var profiles = Json(store.Profiles);

        var again = Loaded(dir);
        Assert.Equal(presets, Json(again.Presets));
        Assert.Equal(profiles, Json(again.Profiles));
        Assert.Null(again.FindPreset(Id));

        var presetsFile = File.ReadAllText(Path.Combine(dir.Path, "presets.json"));
        var profilesFile = File.ReadAllText(Path.Combine(dir.Path, "profiles.json"));
        again.SaveLibrary();
        Assert.Equal(presetsFile, File.ReadAllText(Path.Combine(dir.Path, "presets.json")));
        Assert.Equal(profilesFile, File.ReadAllText(Path.Combine(dir.Path, "profiles.json")));
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, again.Presets, again.Profiles));
    }

    [Fact]
    public void Translate_deleted_after_schema_69_stays_deleted()
    {
        using var dir = new TempDir();
        var store = Saved(dir);
        var settings = JsonNode.Parse(File.ReadAllText(Path.Combine(dir.Path, "settings.json")))!;
        settings["schemaVersion"] = 69;
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"), settings.ToJsonString());

        store.Presets.RemoveAll(p => p.Id == Id);
        store.SaveLibrary();

        Assert.Null(Loaded(dir).FindPreset(Id));
    }
}
