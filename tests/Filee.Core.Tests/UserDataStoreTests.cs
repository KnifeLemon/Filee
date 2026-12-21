using System.Text.Json;
using System.Text.Json.Nodes;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public partial class UserDataStoreTests
{
    [Fact]
    public void A_new_install_turns_off_every_field_but_developer()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        string[] expected = FormatFields.All.Where(f => f.CanTurnOff && !f.OnByDefault).Select(f => f.Id).ToArray();
        Assert.Equal(expected, store.Settings.TurnedOffFields);
        Assert.DoesNotContain("developer", store.Settings.TurnedOffFields);
        var path = Path.Combine(dir.Path, "settings.json");
        Assert.False(File.Exists(path));
        store.SaveSettings();
        Assert.Equal(expected, JsonNode.Parse(File.ReadAllText(path))!["turnedOffFields"]!.AsArray().Select(x => x!.GetValue<string>()));
        var again = new UserDataStore(dir.Path);
        again.Load();
        Assert.Equal(expected, again.Settings.TurnedOffFields);
    }

    [Fact]
    public void Links_to_the_local_network_stay_refused_until_allowed_and_the_choice_is_kept()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "settings.json");
        // Settings saved by a Filee before the option: off.
        File.WriteAllText(path, """{"schemaVersion":68,"browserDrops":{"folder":"","saveOnlyConverted":true}}""");
        var store = new UserDataStore(dir.Path);
        store.Load();
        Assert.True(store.Settings.BrowserDrops.SaveOnlyConverted);
        Assert.False(store.Settings.BrowserDrops.AllowLocalNetwork);
        Assert.False(new AppSettings().BrowserDrops.AllowLocalNetwork);

        store.Settings.BrowserDrops.AllowLocalNetwork = true;
        store.SaveSettings();
        var again = new UserDataStore(dir.Path);
        again.Load();
        Assert.True(again.Settings.BrowserDrops.AllowLocalNetwork);
        Assert.True(again.Settings.BrowserDrops.SaveOnlyConverted);
    }

    [Fact]
    public void Settings_without_turned_off_fields_start_with_every_field_on_and_keep_the_library()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        string[] slots = ["to-jpg", "to-tiff"];
        store.Profiles.Single(p => p.Id == "images").PresetIds = [.. slots];
        store.Presets.Add(new Preset { Id = "test-field-custom", TargetFormat = "png" });
        store.SaveLibrary();
        Assert.Equal(slots, store.Profiles.Single(p => p.Id == "images").PresetIds);
        Assert.Equal(slots, StoredImageSlots(dir.Path));
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"), $$"""{"schemaVersion":{{AppSettings.CurrentSchemaVersion}},"language":"ko"}""");
        var paths = new[] { "settings.json", "presets.json", "profiles.json" }.Select(f => Path.Combine(dir.Path, f)).ToArray();
        var before = paths.Select(File.ReadAllBytes).ToArray();
        var again = new UserDataStore(dir.Path);
        again.Load();
        Assert.Empty(again.Settings.TurnedOffFields);
        Assert.Equal("ko", again.Settings.Language);
        for (var i = 0; i < paths.Length; i++) Assert.Equal(before[i], File.ReadAllBytes(paths[i]));
        Assert.Equal(slots, again.Profiles.Single(p => p.Id == "images").PresetIds);
    }

    [Theory]
    [InlineData("{not json", true)]
    [InlineData("null", false)]
    public void A_settings_file_that_cannot_be_read_keeps_every_field_on(string json, bool broken)
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "settings.json");
        File.WriteAllText(path, json);
        var store = new UserDataStore(dir.Path);
        store.Load();
        Assert.Empty(store.Settings.TurnedOffFields);
        if (broken) Assert.True(File.Exists(path + ".broken"));
    }

    [Fact]
    public void Turned_off_fields_written_as_null_read_as_every_field_on()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "settings.json");
        File.WriteAllText(path, """{"schemaVersion":58,"turnedOffFields":null}""");
        var store = new UserDataStore(dir.Path);
        store.Load();
        Assert.NotNull(store.Settings.TurnedOffFields);
        Assert.Empty(store.Settings.TurnedOffFields);
        Assert.False(File.Exists(path + ".broken"));
    }

    [Fact]
    public void An_older_Filee_saving_the_settings_brings_every_field_back_on()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        Assert.NotEmpty(store.Settings.TurnedOffFields);
        string[] slots = ["to-png", "to-tiff"];
        store.Profiles.Single(p => p.Id == "images").PresetIds = [.. slots];
        store.SaveSettings();
        store.SaveLibrary();
        Assert.Equal(slots, store.Profiles.Single(p => p.Id == "images").PresetIds);
        Assert.Equal(slots, StoredImageSlots(dir.Path));
        var profilesPath = Path.Combine(dir.Path, "profiles.json");
        var before = File.ReadAllBytes(profilesPath);
        var path = Path.Combine(dir.Path, "settings.json");
        var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.True(json.Remove("turnedOffFields"));
        File.WriteAllText(path, json.ToJsonString());
        var again = new UserDataStore(dir.Path);
        again.Load();
        Assert.Empty(again.Settings.TurnedOffFields);
        Assert.False(File.Exists(path + ".broken"));
        Assert.Equal(before, File.ReadAllBytes(profilesPath));
        Assert.Equal(slots, again.Profiles.Single(p => p.Id == "images").PresetIds);
    }

    [Fact]
    public void Unknown_field_ids_are_ignored_and_kept()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "settings.json");
        File.WriteAllText(path, """{"schemaVersion":58,"turnedOffFields":["cad","no-such-field","IMAGE"]}""");
        var store = new UserDataStore(dir.Path);
        store.Load();
        string[] expected = ["cad", "no-such-field", "IMAGE"];
        Assert.Equal(expected, store.Settings.TurnedOffFields);
        var off = store.Settings.TurnedOffFieldSet();
        Assert.True(FormatFields.IsShown("png", off));
        store.SaveSettings();
        var again = new UserDataStore(dir.Path);
        again.Load();
        Assert.Equal(expected, again.Settings.TurnedOffFields);
    }

    private static string[] StoredImageSlots(string directory) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "profiles.json")))!.AsArray()
            .Single(p => p!["id"]!.GetValue<string>() == "images")!["presetIds"]!.AsArray()
            .Select(p => p!.GetValue<string>()).ToArray();

    [Theory]
    [InlineData(30)]
    [InlineData(31)]
    public void Previous_versions_learn_reported_extensions_without_taking_custom_claims(int schema)
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = schema;
        foreach (var profile in store.Profiles)
            profile.Extensions.RemoveAll(e => e is "log" or "py" or "pac" or "bat" or "command");
        store.Profiles.Insert(0, new ToolbarProfile { Id = "my-python", Name = "My code", Extensions = ["py"] });
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var text = upgraded.Profiles.Single(p => p.Id == "text");
        Assert.Contains("log", text.Extensions);
        Assert.Contains("pac", text.Extensions);
        Assert.Contains("bat", text.Extensions);
        Assert.Contains("command", text.Extensions);
        Assert.DoesNotContain("py", text.Extensions);
        Assert.Contains("py", upgraded.Profiles.Single(p => p.Id == "my-python").Extensions);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        // After upgrading, deliberately removing an extension must survive another load.
        text.Extensions.Remove("log");
        upgraded.SaveLibrary();

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.Single(reloaded.Profiles, p => p.Extensions.Contains("py"));
        Assert.DoesNotContain("log", reloaded.Profiles.Single(p => p.Id == "text").Extensions);
    }

    [Fact]
    public void A_preset_with_custom_sizing_never_writes_a_resize_name_an_older_version_rejects()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        var preset = store.Presets[0];
        preset.Image.Resize = ResizeMode.None;
        preset.Image.CustomSize = new CustomImageSize { Width = 777, Height = 333, LockAspect = true };
        store.SaveLibrary();

        // What a version without custom sizing reads: every resize stays a name it knows (so presets.json is not
        // dropped as broken and overwritten with the built-in presets) and the unknown customSize is simply skipped.
        var stored = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.Path, "presets.json")));
        foreach (var p in stored.RootElement.EnumerateArray())
        {
            var name = p.GetProperty("image").GetProperty("resize").GetString();
            Assert.Contains(name, new[] { "None", "Percent", "LongEdge", "Width" });
        }
        var image = stored.RootElement.EnumerateArray().Single(p => p.GetProperty("id").GetString() == preset.Id).GetProperty("image");
        var size = image.GetProperty("customSize");
        Assert.Equal(777, size.GetProperty("width").GetInt32());
        Assert.Equal(333, size.GetProperty("height").GetInt32());
        Assert.True(size.GetProperty("lockAspect").GetBoolean());

        // And this version reads the custom sizing back.
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        var back = reloaded.Presets.Single(p => p.Id == preset.Id);
        Assert.Equal(ResizeMode.None, back.Image.Resize);
        Assert.Equal((777, 333, true), (back.Image.CustomSize!.Width, back.Image.CustomSize!.Height, back.Image.CustomSize!.LockAspect));
    }

    [Fact]
    public void A_maximum_box_is_stored_as_sizes_an_older_version_still_reads_and_older_files_read_unchanged()
    {
        // #1270: a height-only box that never enlarges, under a size limit met by quality alone.
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        var preset = store.Presets[0];
        preset.Image.CustomSize = new CustomImageSize { Width = CustomImageSize.FreeSide, Height = 2300, LockAspect = true, ShrinkOnly = true };
        preset.Image.MaxSizeMb = 0.3;
        preset.Image.MaxSizeKeepsPixels = true;
        Assert.True(preset.Image.Clone().CustomSize!.ShrinkOnly);
        store.SaveLibrary();

        // Both sides are real sizes, never 0: an older version skips a box with a side of 0, and its editors would
        // show and save that side as 16 px. It reads 16384 x 2300 with the aspect kept, the same height limit.
        var path = Path.Combine(dir.Path, "presets.json");
        var stored = JsonDocument.Parse(File.ReadAllText(path));
        var image = stored.RootElement.EnumerateArray().Single(p => p.GetProperty("id").GetString() == preset.Id).GetProperty("image");
        var size = image.GetProperty("customSize");
        Assert.Equal((16384, 2300, true, true),
            (size.GetProperty("width").GetInt32(), size.GetProperty("height").GetInt32(), size.GetProperty("lockAspect").GetBoolean(), size.GetProperty("shrinkOnly").GetBoolean()));
        Assert.True(image.GetProperty("maxSizeKeepsPixels").GetBoolean());

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        var back = reloaded.Presets.Single(p => p.Id == preset.Id).Image;
        Assert.Equal((CustomImageSize.FreeSide, 2300, true, true), (back.CustomSize!.Width, back.CustomSize.Height, back.CustomSize.LockAspect, back.CustomSize.ShrinkOnly));
        Assert.True(back.MaxSizeKeepsPixels);

        // A file written before either option: the box keeps enlarging, and the size limit keeps shrinking pixels.
        var older = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsArray();
        foreach (var entry in older)
        {
            var options = entry!["image"]!.AsObject();
            options.Remove("maxSizeKeepsPixels");
            (options["customSize"] as System.Text.Json.Nodes.JsonObject)?.Remove("shrinkOnly");
        }
        File.WriteAllText(path, older.ToJsonString());
        var old = new UserDataStore(dir.Path);
        old.Load();
        var oldImage = old.Presets.Single(p => p.Id == preset.Id).Image;
        Assert.False(oldImage.CustomSize!.ShrinkOnly);
        Assert.False(oldImage.MaxSizeKeepsPixels);
    }

    [Fact]
    public void A_resize_mode_of_Custom_is_never_written_to_presets_json()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Presets[0].Image.Resize = ResizeMode.Custom;
        store.SaveLibrary();

        // However custom sizing reaches the model, the file keeps a resize name every version knows.
        var stored = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.Path, "presets.json")));
        foreach (var p in stored.RootElement.EnumerateArray())
        {
            var name = p.GetProperty("image").GetProperty("resize").GetString();
            Assert.Contains(name, new[] { "None", "Percent", "LongEdge", "Width" });
        }
    }

    [Fact]
    public void A_preset_with_a_minimum_short_edge_never_writes_a_resize_name_an_older_version_rejects()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        var preset = store.Presets[0];
        preset.Image.Resize = ResizeMode.None;
        preset.Image.MinShortEdge = 1080;
        store.SaveLibrary();

        // What Filee 2.1.0 reads: every resize stays a name it knows, and the unknown minShortEdge is skipped (#652).
        var stored = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.Path, "presets.json")));
        foreach (var p in stored.RootElement.EnumerateArray())
        {
            var name = p.GetProperty("image").GetProperty("resize").GetString();
            Assert.Contains(name, new[] { "None", "Percent", "LongEdge", "Width" });
        }
        var image = stored.RootElement.EnumerateArray().Single(p => p.GetProperty("id").GetString() == preset.Id).GetProperty("image");
        Assert.Equal(1080, image.GetProperty("minShortEdge").GetInt32());
        // Presets without it keep the shape they had: no "minShortEdge": null written into each one.
        Assert.All(stored.RootElement.EnumerateArray().Where(p => p.GetProperty("id").GetString() != preset.Id),
            p => Assert.False(p.GetProperty("image").TryGetProperty("minShortEdge", out _)));

        // And this version reads it back.
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        var back = reloaded.Presets.Single(p => p.Id == preset.Id);
        Assert.Equal(ResizeMode.None, back.Image.Resize);
        Assert.Equal(1080, back.Image.MinShortEdge);
        Assert.True(back.Image.EditsPicture);
        Assert.Equal(1080, back.Image.Clone().MinShortEdge);
    }

    [Fact]
    public void A_resize_mode_of_MinShortEdge_is_never_written_to_presets_json()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Presets[0].Image.Resize = ResizeMode.MinShortEdge;
        store.SaveLibrary();

        var stored = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.Path, "presets.json")));
        Assert.Equal("None", stored.RootElement[0].GetProperty("image").GetProperty("resize").GetString());
    }

    [Fact]
    public void A_resize_name_this_version_does_not_know_reads_as_no_resize()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Presets[0].Name = "mine";
        store.SaveLibrary();

        // A preset from a future version, or a hand-edited one: a resize name this version has never heard of.
        var path = Path.Combine(dir.Path, "presets.json");
        var original = File.ReadAllText(path);
        var edited = original.Replace("\"resize\": \"None\"", "\"resize\": \"Quantum\"");
        Assert.NotEqual(original, edited);
        File.WriteAllText(path, edited);

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.Equal(ResizeMode.None, reloaded.Presets[0].Image.Resize);   // the lenient converter, not a broken file
        Assert.Equal("mine", reloaded.Presets[0].Name);                    // and the library was kept, not replaced
    }

    [Fact]
    public void Groups_keep_only_conversions_once_and_at_most_six()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Presets.Add(new Preset { Id = "other", Name = "Other", Kind = PresetKind.Group, SubPresetIds = ["to-pdf"] });
        store.Presets.Add(new Preset
        {
            Id = "mine",
            Name = "Mine",
            Kind = PresetKind.Group,
            SubPresetIds = ["to-png", "gone", "to-png", "other", "to-jpg", "to-webp", "to-bmp", "to-gif", "to-ico", "to-tiff"],
        });
        store.SaveLibrary();

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();

        // A deleted preset and a group in the group are dropped, a repeat counts once, the rest is cut at six.
        var group = reloaded.FindPreset("mine")!;
        Assert.True(group.IsGroup);
        Assert.Equal(["to-png", "to-jpg", "to-webp", "to-bmp", "to-gif", "to-ico"], group.SubPresetIds);
        // No target format a Filee from before groups (which reads it as a conversion) could run it with.
        Assert.Equal(Preset.GroupTarget, group.TargetFormat);
        Assert.Null(Filee.Core.Formats.FormatRegistry.FindById(Preset.GroupTarget));
    }

    [Fact]
    public void Only_a_conversion_is_found_to_run()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Presets.Add(new Preset { Id = "web", Name = "Web", Kind = PresetKind.Group, SubPresetIds = ["to-png"] });

        Assert.NotNull(store.FindPreset("web")); // to edit it
        Assert.Null(store.FindConversion("web")); // never to run it (a watch folder pointing at it converts nothing)
        Assert.Equal("to-png", store.FindConversion("to-png")!.Id);
    }

    [Fact]
    public void A_kind_from_a_newer_Filee_reads_as_a_group_and_the_other_presets_still_load()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Presets.Add(new Preset { Id = "future", Name = "Future", Kind = PresetKind.Group, SubPresetIds = ["to-png"] });
        store.SaveLibrary();
        var path = Path.Combine(dir.Path, "presets.json");
        var json = File.ReadAllText(path);
        Assert.Contains("\"kind\": \"Group\"", json);
        File.WriteAllText(path, json.Replace("\"kind\": \"Group\"", "\"kind\": \"Chain\""));

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();

        Assert.True(reloaded.FindPreset("future")!.IsGroup); // never run as a conversion
        Assert.NotNull(reloaded.FindPreset("to-png")); // and not every preset reset to the defaults
        Assert.False(File.Exists(path + ".broken"));
    }

    [Fact]
    public void A_group_saved_by_a_Filee_from_before_groups_is_still_a_group()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Presets.Add(new Preset { Id = "old-group", Name = "Rotate", Kind = PresetKind.Group, SubPresetIds = ["to-png"] });
        store.SaveLibrary();

        // An older Filee knows neither "kind" nor "subPresetIds" and leaves them out when it saves.
        var path = Path.Combine(dir.Path, "presets.json");
        var presets = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsArray();
        var saved = presets.Single(p => (string?)p!["id"] == "old-group")!.AsObject();
        Assert.True(saved.Remove("kind"));
        Assert.True(saved.Remove("subPresetIds"));
        File.WriteAllText(path, presets.ToJsonString());

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();

        var group = reloaded.FindPreset("old-group")!;
        Assert.True(group.IsGroup); // not a conversion to "group" in the preset list, watch folders and the CLI
        Assert.Empty(group.SubPresetIds);
        Assert.Null(reloaded.FindConversion("old-group"));
    }

    [Fact]
    public void A_removed_click_gesture_is_pruned_on_load_and_the_other_settings_survive()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.Language = "ko";
        // What an older version saved as its third default gesture.
        store.Settings.Triggers.Add(new TriggerGesture
        {
            Kind = TriggerKind.Click,
            Modifiers = ModifierKeys.Ctrl | ModifierKeys.Alt,
            Button = TriggerMouseButton.Left,
            Scope = TriggerScope.Anywhere,
        });
        store.SaveSettings();

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();

        Assert.Equal("ko", reloaded.Settings.Language);
        Assert.DoesNotContain(reloaded.Settings.Triggers, g => g.Kind == TriggerKind.Click);
        Assert.Equal(TriggerGesture.Defaults().Count, reloaded.Settings.Triggers.Count);
        Assert.DoesNotContain(TriggerGesture.Defaults(), g => g.Kind == TriggerKind.Click);
    }

    [Fact]
    public void Round_trips_settings_presets_and_profiles()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.Language = "ko";
        store.Settings.Theme.Accent = "#1D9E75";
        store.Settings.Triggers[0].Modifiers = ModifierKeys.Alt | ModifierKeys.Shift;
        store.Presets.Add(new Preset { Id = "mine", Name = "Mine", TargetFormat = "webp", Image = { Quality = 42 } });
        store.Profiles[0].PresetIds.Insert(0, "mine");
        store.SaveSettings();
        store.SaveLibrary();

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();

        Assert.Equal("ko", reloaded.Settings.Language);
        Assert.Equal("#1D9E75", reloaded.Settings.Theme.Accent);
        Assert.Equal(ModifierKeys.Alt | ModifierKeys.Shift, reloaded.Settings.Triggers[0].Modifiers);
        Assert.Equal(42, reloaded.FindPreset("mine")!.Image.Quality);
        Assert.Equal("mine", reloaded.Profiles[0].PresetIds[0]);
    }

    [Fact]
    public void Dock_and_menu_bar_preferences_round_trip_independently()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        Assert.True(store.Settings.ShowInDock);
        Assert.True(store.Settings.ShowMenuBarIcon);

        store.Settings.ShowInDock = false;
        store.SaveSettings();
        var dockOff = new UserDataStore(dir.Path);
        dockOff.Load();
        Assert.False(dockOff.Settings.ShowInDock);
        Assert.True(dockOff.Settings.ShowMenuBarIcon);

        dockOff.Settings.ShowInDock = true;
        dockOff.Settings.ShowMenuBarIcon = false;
        dockOff.SaveSettings();
        var menuBarOff = new UserDataStore(dir.Path);
        menuBarOff.Load();
        Assert.True(menuBarOff.Settings.ShowInDock);
        Assert.False(menuBarOff.Settings.ShowMenuBarIcon);

        menuBarOff.Settings.ShowInDock = false;
        menuBarOff.SaveSettings();
        var bothOff = new UserDataStore(dir.Path);
        bothOff.Load();
        Assert.False(bothOff.Settings.ShowInDock);
        Assert.False(bothOff.Settings.ShowMenuBarIcon);
    }

    [Fact]
    public void Version_20_settings_upgrade_preserves_other_values_and_icon_defaults()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "settings.json");
        File.WriteAllText(path, """{ "schemaVersion": 20, "language": "ko" }""");

        var store = new UserDataStore(dir.Path);
        store.Load();

        Assert.Equal(AppSettings.CurrentSchemaVersion, store.Settings.SchemaVersion);
        Assert.Equal("ko", store.Settings.Language);
        Assert.True(store.Settings.ShowInDock);
        Assert.True(store.Settings.ShowMenuBarIcon);
        var rewritten = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(AppSettings.CurrentSchemaVersion, (int?)rewritten["schemaVersion"]);
        Assert.True((bool?)rewritten["showInDock"]);
        Assert.True((bool?)rewritten["showMenuBarIcon"]);
        Assert.Equal("ko", (string?)rewritten["language"]);

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.Equal(AppSettings.CurrentSchemaVersion, reloaded.Settings.SchemaVersion);
        Assert.Equal("ko", reloaded.Settings.Language);
        Assert.True(reloaded.Settings.ShowInDock);
        Assert.True(reloaded.Settings.ShowMenuBarIcon);
    }

    [Fact]
    public void Older_Filee_round_trip_restores_missing_icon_defaults()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.Language = "ko";
        store.Settings.ShowInDock = false;
        store.Settings.ShowMenuBarIcon = false;
        store.SaveSettings();

        var path = Path.Combine(dir.Path, "settings.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        json["schemaVersion"] = 20;
        Assert.True(json.Remove("showInDock"));
        Assert.True(json.Remove("showMenuBarIcon"));
        File.WriteAllText(path, json.ToJsonString());

        var migrated = new UserDataStore(dir.Path);
        migrated.Load();

        Assert.Equal(AppSettings.CurrentSchemaVersion, migrated.Settings.SchemaVersion);
        Assert.True(migrated.Settings.ShowInDock);
        Assert.True(migrated.Settings.ShowMenuBarIcon);
        Assert.Equal("ko", migrated.Settings.Language);
        Assert.False(File.Exists(path + ".broken"));

        var rewritten = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(AppSettings.CurrentSchemaVersion, (int?)rewritten["schemaVersion"]);
        Assert.True((bool?)rewritten["showInDock"]);
        Assert.True((bool?)rewritten["showMenuBarIcon"]);
        Assert.Equal("ko", (string?)rewritten["language"]);

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.Equal(AppSettings.CurrentSchemaVersion, reloaded.Settings.SchemaVersion);
        Assert.Equal("ko", reloaded.Settings.Language);
        Assert.True(reloaded.Settings.ShowInDock);
        Assert.True(reloaded.Settings.ShowMenuBarIcon);
    }

    [Theory]
    [InlineData("showInDock", "null")]
    [InlineData("showInDock", "\"future\"")]
    [InlineData("showInDock", "42")]
    [InlineData("showMenuBarIcon", "null")]
    [InlineData("showMenuBarIcon", "\"future\"")]
    [InlineData("showMenuBarIcon", "42")]
    public void Unexpected_icon_preference_values_default_on_without_losing_settings(string field, string value)
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.Language = "ko";
        store.Settings.ShowInDock = field == "showInDock";
        store.Settings.ShowMenuBarIcon = field == "showMenuBarIcon";
        store.SaveSettings();

        var path = Path.Combine(dir.Path, "settings.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        json[field] = System.Text.Json.Nodes.JsonNode.Parse(value);
        File.WriteAllText(path, json.ToJsonString());

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();

        Assert.Equal("ko", reloaded.Settings.Language);
        Assert.True(field == "showInDock" ? reloaded.Settings.ShowInDock : reloaded.Settings.ShowMenuBarIcon);
        Assert.False(field == "showInDock" ? reloaded.Settings.ShowMenuBarIcon : reloaded.Settings.ShowInDock);
        Assert.False(File.Exists(path + ".broken"));
    }

    [Fact]
    public void Animation_speed_is_saved_and_is_the_original_speed_for_presets_from_before_it()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        Assert.All(store.Presets, p => Assert.Equal(1, p.Image.AnimationSpeed)); // no built-in preset changes it
        store.Presets.Add(new Preset { Id = "slow", Name = "Slow", TargetFormat = "gif", Image = { AnimationSpeed = 0.5 } });
        store.Presets.Add(new Preset { Id = "old", Name = "Old", TargetFormat = "gif" });
        store.Presets.Add(new Preset { Id = "odd", Name = "Odd", TargetFormat = "gif" });
        store.SaveLibrary();

        // A Filee from before the option saved no "animationSpeed"; a hand-edited file may hold anything.
        var path = Path.Combine(dir.Path, "presets.json");
        var presets = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsArray();
        Assert.Equal(0.5, (double)presets.Single(p => (string?)p!["id"] == "slow")!["image"]!["animationSpeed"]!);
        Assert.True(presets.Single(p => (string?)p!["id"] == "old")!["image"]!.AsObject().Remove("animationSpeed"));
        presets.Single(p => (string?)p!["id"] == "odd")!["image"]!["animationSpeed"] = -3;
        File.WriteAllText(path, presets.ToJsonString());

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();

        var slow = reloaded.FindPreset("slow")!;
        Assert.Equal(0.5, slow.Image.AnimationSpeed);
        Assert.Equal(0.5, slow.Clone().Image.AnimationSpeed);
        Assert.True(slow.Image.ChangesSpeed);
        Assert.Equal(1, reloaded.FindPreset("old")!.Image.AnimationSpeed);
        Assert.False(reloaded.FindPreset("old")!.Image.ChangesSpeed);
        Assert.Equal(1, reloaded.FindPreset("odd")!.Image.PlaybackSpeed); // a speed that makes no sense plays as made
    }

    [Fact]
    public void History_is_kept_until_turned_off_and_can_be_cleared()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();

        store.AddHistory(new Filee.Core.History.HistoryEntry { JobId = "a" });
        Assert.Single(store.History);

        store.Settings.KeepHistory = false;
        store.AddHistory(new Filee.Core.History.HistoryEntry { JobId = "b" });
        Assert.Single(store.History); // not recorded

        store.ClearHistory();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.Empty(reloaded.History);
    }

    [Fact]
    public void One_history_entry_can_be_removed_and_the_rest_are_saved()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();

        var a = new Filee.Core.History.HistoryEntry { JobId = "a" };
        var b = new Filee.Core.History.HistoryEntry { JobId = "b" };
        var c = new Filee.Core.History.HistoryEntry { JobId = "c" };
        store.AddHistory(a);
        store.AddHistory(b);
        store.AddHistory(c); // newest first: c, b, a
        Assert.Equal(["c", "b", "a"], store.History.Select(e => e.JobId));

        // Removing the middle one leaves the others, and is written to disk.
        Assert.True(store.RemoveHistory(b));
        Assert.Equal(["c", "a"], store.History.Select(e => e.JobId));
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.Equal(["c", "a"], reloaded.History.Select(e => e.JobId));

        // Removing one that is no longer there changes nothing and says so.
        Assert.False(store.RemoveHistory(b));
        Assert.Equal(2, store.History.Count);
    }

    [Fact]
    public void History_keeps_the_newest_entries_up_to_the_limit()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        Assert.Equal(200, store.Settings.HistoryLimit);

        store.Settings.HistoryLimit = 60;
        for (var i = 0; i < 70; i++)
            store.AddHistory(new Filee.Core.History.HistoryEntry { JobId = $"{i}" });
        Assert.Equal(60, store.History.Count);
        Assert.Equal("69", store.History[0].JobId);
        Assert.Equal("10", store.History[^1].JobId);

        // Lowered below the smallest limit: the oldest go with the next conversion, down to that smallest limit.
        store.Settings.HistoryLimit = 0;
        store.SaveSettings();
        store.AddHistory(new Filee.Core.History.HistoryEntry { JobId = "70" });
        Assert.Equal(AppSettings.MinHistoryLimit, store.History.Count);

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.Equal(0, reloaded.Settings.HistoryLimit);
        Assert.Equal(AppSettings.MinHistoryLimit, reloaded.Settings.EffectiveHistoryLimit);
        Assert.Equal(AppSettings.MinHistoryLimit, reloaded.History.Count);
    }

    [Fact]
    public void Version_1_settings_are_upgraded_to_the_current_engine_list()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"),
            """{ "schemaVersion": 1, "enginePriority": ["magick", "word", "hancom", "libreoffice"] }""");

        var store = new UserDataStore(dir.Path);
        store.Load();

        Assert.Equal(new AppSettings().EnginePriority, store.Settings.EnginePriority);
        Assert.Equal(AppSettings.CurrentSchemaVersion, store.Settings.SchemaVersion);
    }

    [Fact]
    public void Version_3_libraries_get_the_text_profile_once()
    {
        using var dir = new TempDir();
        var old = new UserDataStore(dir.Path);
        old.Load();
        old.Profiles.RemoveAll(p => p.Id == "text"); // as written by 1.0.0
        old.Settings.SchemaVersion = 3;
        old.Settings.EnginePriority.Remove("markdown");
        old.SaveSettings();
        old.SaveLibrary();

        var store = new UserDataStore(dir.Path);
        store.Load();

        var ids = store.Profiles.Select(p => p.Id).ToList();
        Assert.Equal(ids.IndexOf("mixed") - 1, ids.IndexOf("text")); // right before the fallback
        Assert.Contains("md", store.Profiles.Single(p => p.Id == "text").Extensions);
        Assert.Equal(store.Settings.EnginePriority.IndexOf("hwpx-writer") - 1, store.Settings.EnginePriority.IndexOf("markdown"));

        // Saved right away: the next start neither migrates again nor brings back a profile the user deleted.
        store.Profiles.RemoveAll(p => p.Id == "text");
        store.SaveLibrary();
        var next = new UserDataStore(dir.Path);
        next.Load();
        Assert.DoesNotContain(next.Profiles, p => p.Id == "text");
        Assert.Equal(AppSettings.CurrentSchemaVersion, next.Settings.SchemaVersion);
    }

    [Fact]
    public void Version_4_libraries_get_the_spreadsheet_profile()
    {
        using var dir = new TempDir();
        var old = new UserDataStore(dir.Path);
        old.Load();
        // As written by 1.0.1: one documents donut for Word, Excel and PowerPoint files, Word-only PDF targets.
        old.Profiles.RemoveAll(p => p.Id is "spreadsheets" or "presentations");
        old.Profiles.Single(p => p.Id == "office").Extensions.AddRange(["xlsx", "xls", "ods", "csv", "pptx", "ppt", "odp"]);
        old.Profiles.Single(p => p.Id == "pdf").PresetIds.AddRange(["to-docx", "to-hwpx"]);
        old.Presets.RemoveAll(p => p.Id is "to-xlsx" or "to-csv");
        old.Settings.SchemaVersion = 4;
        old.Settings.EnginePriority = ["magick", "word", "markdown", "hwpx-writer", "pandoc", "libreoffice"];
        old.SaveSettings();
        old.SaveLibrary();

        var store = new UserDataStore(dir.Path);
        store.Load();

        Assert.Equal(new AppSettings().EnginePriority, store.Settings.EnginePriority);
        var ids = store.Profiles.Select(p => p.Id).ToList();
        Assert.Equal(ids.IndexOf("office") + 1, ids.IndexOf("spreadsheets"));
        Assert.DoesNotContain("presentations", ids); // the presentations donut is outside the Juanvert scope
        Assert.DoesNotContain("xlsx", store.Profiles.Single(p => p.Id == "office").Extensions);
        Assert.Contains("to-csv", store.Profiles.Single(p => p.Id == "spreadsheets").PresetIds);
        Assert.NotNull(store.FindPreset("to-xlsx"));
        Assert.DoesNotContain("to-hwpx", store.Profiles.Single(p => p.Id == "pdf").PresetIds); // Word-only target removed by v5
    }

    [Fact]
    public void Version_6_libraries_get_the_conversions_that_were_on_no_donut()
    {
        // As written by 1.3.0: the donuts below without the targets 1.3.1 added.
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.ProfilesSchema58();
        profiles.Single(p => p.Id == "pdf").PresetIds.RemoveAll(id => id is "to-md" or "to-epub");
        profiles.Single(p => p.Id == "office").PresetIds.Remove("to-png");

        Assert.True(SettingsMigrations.ApplyToLibrary(6, presets, profiles));

        // PDF to Markdown and Word to PNG are offered again; HWP and its donut stay gone, and every donut that
        // remains has its schema 58 front minus the removed slices. The one order change is the schema 7
        // offer itself: Word to PNG goes right after TXT on the office donut, ahead of HTML.
        Assert.Null(presets.SingleOrDefault(p => p.Id == "to-hwp"));
        Assert.DoesNotContain(profiles, p => p.Id == "hwp");
        var presetIds = presets.Select(p => p.Id).ToHashSet();
        foreach (var profile in profiles)
        {
            var expected = BuiltInData.ProfilesSchema58().Single(p => p.Id == profile.Id).PresetIds
                .Where(presetIds.Contains).ToList();
            if (profile.Id == "office")
            {
                expected.Remove("to-png");
                expected.Insert(expected.IndexOf("to-txt") + 1, "to-png");
            }
            Assert.Equal(expected, profile.PresetIds);
        }
        Assert.False(SettingsMigrations.ApplyToLibrary(6, presets, profiles)); // once only
    }

    [Fact]
    public void Version_8_libraries_get_the_long_image_preset_after_jpg()
    {
        // As written by 1.9.0: no "Long image" preset, and the PDF donut without the long image.
        var presets = BuiltInData.CreatePresets();
        presets.RemoveAll(p => p.Id is "pdf-long-image" or "to-heic");
        var profiles = BuiltInData.ProfilesSchema58();
        var pdf = profiles.Single(p => p.Id == "pdf");
        pdf.PresetIds.Remove("pdf-long-image");

        Assert.True(SettingsMigrations.ApplyToLibrary(8, presets, profiles));

        var longImage = presets.Single(p => p.Id == "pdf-long-image");
        Assert.True(longImage.Pdf.CombinePages);
        Assert.Equal(pdf.PresetIds.IndexOf("to-jpg") + 1, pdf.PresetIds.IndexOf("pdf-long-image"));
        // HEIC is read in Juanvert, never written: no preset for it comes back.
        Assert.Null(presets.SingleOrDefault(p => p.Id == "to-heic"));
        Assert.DoesNotContain(profiles, p => p.PresetIds.Contains("to-heic"));
        Assert.False(SettingsMigrations.ApplyToLibrary(8, presets, profiles)); // once only
    }

    [Fact]
    public void Version_9_libraries_get_the_remove_background_preset_on_no_donut()
    {
        // As written by 1.10.x: no "Remove background" preset.
        var presets = BuiltInData.CreatePresets();
        presets.RemoveAll(p => p.Id == "remove-background");
        var profiles = BuiltInData.ProfilesSchema58();

        Assert.True(SettingsMigrations.ApplyToLibrary(9, presets, profiles));

        var preset = presets.Single(p => p.Id == "remove-background");
        Assert.True(preset.Image.RemoveBackground);
        Assert.Equal("png", preset.TargetFormat);
        Assert.DoesNotContain(profiles, p => p.PresetIds.Contains("remove-background"));
        Assert.False(SettingsMigrations.ApplyToLibrary(9, presets, profiles)); // once only
    }

    [Fact]
    public void Version_12_libraries_open_the_new_image_formats_on_the_images_donut()
    {
        // As written with schema 12: the images donut knows no APNG, QOI, DICOM or .hif; a donut of the user takes DDS.
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.ProfilesSchema58();
        var images = profiles.Single(p => p.Id == "images");
        images.Extensions.RemoveAll(e => e is "apng" or "qoi" or "dcm" or "hif" or "dds");
        profiles.Insert(0, new ToolbarProfile { Id = "game", Name = "Game textures", Extensions = ["dds"] });

        Assert.True(SettingsMigrations.ApplyToLibrary(12, presets, profiles));

        Assert.Contains("apng", images.Extensions);
        Assert.Contains("qoi", images.Extensions);
        Assert.Contains("dcm", images.Extensions);
        Assert.Contains("hif", images.Extensions);
        Assert.DoesNotContain("dds", images.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(12, presets, profiles)); // once only
    }

    [Fact]
    public void Version_22_libraries_do_not_learn_mhtml_on_the_text_donut()
    {
        // As written with schema 22: no MHTML, and the user took Markdown off the text donut.
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.ProfilesSchema58();
        var text = profiles.Single(p => p.Id == "text");
        text.Extensions.RemoveAll(e => e is "mhtml" or "mht" or "md" or "markdown");

        Assert.True(SettingsMigrations.ApplyToLibrary(22, presets, profiles));

        // The text donut is narrowed to TXT, Markdown and HTML: MHTML is not learnt, and Markdown the user took
        // off stays off.
        Assert.DoesNotContain("mhtml", text.Extensions);
        Assert.DoesNotContain("mht", text.Extensions);
        Assert.DoesNotContain("md", text.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(22, presets, profiles)); // once only

        // A donut of the user that already opens .mht files keeps them; the text donut still learns nothing.
        profiles = BuiltInData.ProfilesSchema58();
        profiles.Single(p => p.Id == "text").Extensions.RemoveAll(e => e is "mhtml" or "mht");
        profiles.Insert(0, new ToolbarProfile { Id = "web", Name = "Web", Extensions = ["mht"] });
        Assert.True(SettingsMigrations.ApplyToLibrary(22, presets, profiles));
        Assert.Equal(["mht"], profiles.Single(p => p.Id == "web").Extensions);
        Assert.DoesNotContain(profiles.Single(p => p.Id == "text").Extensions,
            e => e.StartsWith("mht", StringComparison.Ordinal));
    }

    [Fact]
    public void Version_23_libraries_lose_the_presentation_donut_and_potm_with_it()
    {
        // As written with schema 23: no POTM, and the user took ODP off the presentation donut.
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.ProfilesSchema58();
        var slides = profiles.Single(p => p.Id == "presentations");
        slides.Extensions.RemoveAll(e => e is "potm" or "odp");

        Assert.True(SettingsMigrations.ApplyToLibrary(23, presets, profiles));

        // Presentations are outside the Juanvert scope: the donut is pruned, POTM is not learnt anywhere.
        Assert.DoesNotContain(profiles, p => p.Id == "presentations");
        Assert.DoesNotContain("potm", slides.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(23, presets, profiles)); // once only

        // A donut of the user that already opens .potm files keeps them.
        profiles = BuiltInData.ProfilesSchema58();
        profiles.Single(p => p.Id == "presentations").Extensions.Remove("potm");
        profiles.Insert(0, new ToolbarProfile { Id = "templates", Name = "Templates", Extensions = ["potm"] });
        Assert.True(SettingsMigrations.ApplyToLibrary(23, presets, profiles));
        Assert.Equal(["potm"], profiles.Single(p => p.Id == "templates").Extensions);
        Assert.DoesNotContain(profiles, p => p.Id == "presentations");
    }

    [Fact]
    public void Version_26_libraries_do_not_learn_ofd_on_the_office_donut()
    {
        // As written with schema 26: no OFD, and the user took RTF off the office donut.
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.ProfilesSchema58();
        var office = profiles.Single(p => p.Id == "office");
        office.Extensions.RemoveAll(e => e is "ofd" or "rtf");

        Assert.True(SettingsMigrations.ApplyToLibrary(26, presets, profiles));

        // The office donut is narrowed to the Word formats its engine reads: OFD is not learnt, and RTF the user
        // took off stays off.
        Assert.DoesNotContain("ofd", office.Extensions);
        Assert.DoesNotContain("rtf", office.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(26, presets, profiles)); // once only

        // A donut of the user that already opens .ofd files keeps them; the office donut still learns nothing.
        profiles = BuiltInData.ProfilesSchema58();
        profiles.Single(p => p.Id == "office").Extensions.Remove("ofd");
        profiles.Insert(0, new ToolbarProfile { Id = "invoices", Name = "Invoices", Extensions = ["ofd"] });
        Assert.True(SettingsMigrations.ApplyToLibrary(26, presets, profiles));
        Assert.Equal(["ofd"], profiles.Single(p => p.Id == "invoices").Extensions);
        Assert.DoesNotContain("ofd", profiles.Single(p => p.Id == "office").Extensions);
    }

    [Fact]
    public void Version_15_libraries_get_the_tracing_presets_on_the_images_donut_after_pdf()
    {
        // As written before tracing: no trace presets, and the images donut without them.
        var presets = BuiltInData.CreatePresets();
        presets.RemoveAll(p => p.Id is "trace-svg" or "trace-line-art");
        var profiles = BuiltInData.ProfilesSchema58();
        var images = profiles.Single(p => p.Id == "images");
        images.PresetIds.RemoveAll(id => id is "trace-svg" or "trace-line-art");

        Assert.True(SettingsMigrations.ApplyToLibrary(15, presets, profiles));

        Assert.Equal(TracingMode.Color, presets.Single(p => p.Id == "trace-svg").Trace.Mode);
        Assert.Equal(TracingMode.BlackAndWhite, presets.Single(p => p.Id == "trace-line-art").Trace.Mode);
        Assert.All(presets.Where(p => p.Id.StartsWith("trace-", StringComparison.Ordinal)), p => Assert.Equal("svg", p.TargetFormat));
        Assert.Equal(BuiltInData.ProfilesSchema58().Single(p => p.Id == "images").PresetIds, images.PresetIds);
        Assert.False(SettingsMigrations.ApplyToLibrary(15, presets, profiles)); // once only
    }

    [Fact]
    public void Trace_options_survive_a_save_and_load()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        var preset = store.Presets.Single(p => p.Id == "trace-svg");
        preset.Trace.Colors = 6;
        preset.Trace.Detail = 80;
        store.SaveLibrary();

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        var trace = reloaded.Presets.Single(p => p.Id == "trace-svg").Trace;
        Assert.Equal((TracingMode.Color, 6, 80), (trace.Mode, trace.Colors, trace.Detail));
        Assert.Equal(TracingMode.BlackAndWhite, reloaded.Presets.Single(p => p.Id == "trace-line-art").Trace.Mode);
    }

    [Fact]
    public void Version_16_libraries_get_rotate_and_flip_presets_and_groups_on_no_donut()
    {
        var presets = BuiltInData.CreatePresets();
        presets.RemoveAll(p => p.Id is "rotate-left" or "rotate-right" or "rotate-180" or "flip-horizontal" or "flip-vertical" or "rotate" or "flip");
        var profiles = BuiltInData.ProfilesSchema58();

        Assert.True(SettingsMigrations.ApplyToLibrary(16, presets, profiles));

        var rotate = presets.Single(p => p.Id == "rotate");
        Assert.True(rotate.IsGroup);
        Assert.Equal(["rotate-left", "rotate-right", "rotate-180"], rotate.SubPresetIds);
        Assert.Equal(ImageRotation.Left90, presets.Single(p => p.Id == "rotate-left").Image.Rotation);
        Assert.Equal(ImageFlip.Horizontal, presets.Single(p => p.Id == "flip-horizontal").Image.Flip);
        Assert.DoesNotContain(profiles, p => p.PresetIds.Any(id => id.StartsWith("rotate") || id.StartsWith("flip")));
        Assert.False(SettingsMigrations.ApplyToLibrary(16, presets, profiles)); // once only
        // Where a new library has them: after "Remove background".
        var background = presets.FindIndex(p => p.Id == "remove-background");
        Assert.Equal("rotate-left", presets[background + 1].Id);
    }

    [Fact]
    public void Version_17_libraries_do_not_get_pptx_slides_on_the_pdf_donut()
    {
        // As written with schema 17: the PDF donut before PPTX slides, TIFF still on it.
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.ProfilesSchema58();
        var pdf = profiles.Single(p => p.Id == "pdf");
        pdf.PresetIds = [.. BuiltInData.PdfDonutBefore18];

        Assert.True(SettingsMigrations.ApplyToLibrary(17, presets, profiles));

        // PPTX is outside the Juanvert scope: no slides preset comes back, TIFF keeps its slot, and the donut is
        // the old front minus the removed slices (EPUB, HWPX, HWP).
        Assert.Null(presets.SingleOrDefault(p => p.Id == "pdf-slides"));
        var presetIds = presets.Select(p => p.Id).ToHashSet();
        Assert.Equal(BuiltInData.PdfDonutBefore18.Where(presetIds.Contains), pdf.PresetIds);
        Assert.Contains("to-tiff", pdf.PresetIds);
        Assert.False(SettingsMigrations.ApplyToLibrary(17, presets, profiles)); // once only
    }

    [Fact]
    public void Version_17_settings_do_not_get_the_pdf_slides_engine()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"),
            """{ "schemaVersion": 17, "enginePriority": ["magick", "pdfium", "docx-writer", "pdf-text", "email", "pandoc", "libreoffice"] }""");

        var store = new UserDataStore(dir.Path);
        store.Load();

        Assert.DoesNotContain("pdf-slides", store.Settings.EnginePriority);
        Assert.True(store.Settings.EnginePriority.IndexOf("pdfium") < store.Settings.EnginePriority.IndexOf("pdf-text"));
        Assert.Equal(AppSettings.CurrentSchemaVersion, store.Settings.SchemaVersion);
    }

    [Fact]
    public void Version_20_settings_get_the_wic_engine_after_the_other_built_in_engines()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"),
            """{ "schemaVersion": 20, "enginePriority": ["magick", "pdfium", "hwpx-writer", "subtitle", "ffmpeg", "pandoc", "libreoffice"] }""");

        var store = new UserDataStore(dir.Path);
        store.Load();

        // Not near the top: the HWPX writer stays among the ranks that win ties.
        Assert.Contains("wic", store.Settings.EnginePriority);
        Assert.True(store.Settings.EnginePriority.IndexOf("wic") > store.Settings.EnginePriority.IndexOf("hwpx-writer"));
        Assert.Equal(AppSettings.CurrentSchemaVersion, store.Settings.SchemaVersion);
    }

    [Fact]
    public void Version_20_libraries_open_jpeg_xr_on_the_images_donut()
    {
        // As written with schema 20: no JPEG XR yet; the user took PSD off the images donut and has a donut for .wdp.
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.ProfilesSchema58();
        var images = profiles.Single(p => p.Id == "images");
        images.Extensions.RemoveAll(e => e is "jxr" or "wdp" or "hdp" or "psd");
        profiles.Insert(0, new ToolbarProfile { Id = "photos", Name = "Windows Photo Gallery", Extensions = ["wdp"] });

        Assert.True(SettingsMigrations.ApplyToLibrary(20, presets, profiles));

        Assert.Contains("jxr", images.Extensions);
        Assert.Contains("hdp", images.Extensions);
        Assert.DoesNotContain("wdp", images.Extensions);
        Assert.DoesNotContain("psd", images.Extensions); // only the new extensions are learnt
        Assert.False(SettingsMigrations.ApplyToLibrary(20, presets, profiles)); // once only
    }

    [Fact]
    public void The_close_action_is_saved_and_one_from_a_newer_Filee_reads_as_ask()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        Assert.Equal(CloseAction.Ask, store.Settings.CloseAction);
        store.Settings.CloseAction = CloseAction.Quit;
        store.SaveSettings();

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.Equal(CloseAction.Quit, reloaded.Settings.CloseAction);

        var path = Path.Combine(dir.Path, "settings.json");
        var json = File.ReadAllText(path);
        Assert.Contains("\"closeAction\": \"Quit\"", json);
        File.WriteAllText(path, json.Replace("\"closeAction\": \"Quit\"", "\"closeAction\": \"Minimize\""));
        var newer = new UserDataStore(dir.Path);
        newer.Load();
        Assert.Equal(CloseAction.Ask, newer.Settings.CloseAction);
        Assert.False(File.Exists(path + ".broken"));
    }

    [Fact]
    public void A_rotation_from_a_newer_Filee_reads_as_none_and_the_other_presets_still_load()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.SaveLibrary();
        var path = Path.Combine(dir.Path, "presets.json");
        var json = File.ReadAllText(path);
        Assert.Contains("\"rotation\": \"Left90\"", json);
        File.WriteAllText(path, json.Replace("\"rotation\": \"Left90\"", "\"rotation\": \"Transpose\"")
            .Replace("\"flip\": \"Vertical\"", "\"flip\": 7"));

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();

        Assert.Equal(ImageRotation.None, reloaded.FindPreset("rotate-left")!.Image.Rotation);
        Assert.Equal(ImageFlip.None, reloaded.FindPreset("flip-vertical")!.Image.Flip);
        Assert.Equal(ImageRotation.Right90, reloaded.FindPreset("rotate-right")!.Image.Rotation); // the rest as saved
        Assert.False(File.Exists(path + ".broken"));
    }

    [Fact]
    public void Back_from_an_older_Filee_rotate_and_flip_work_again_and_keep_the_users_changes()
    {
        // What a Filee before 17 leaves after saving: kind, members and rotation dropped, the rest as it was.
        var presets = BuiltInData.CreatePresets();
        var left = presets.Single(p => p.Id == "rotate-left");
        left.Image.Rotation = ImageRotation.None;
        left.Name = "Turn left";
        var rotate = presets.Single(p => p.Id == "rotate");
        rotate.Kind = PresetKind.Convert;
        rotate.SubPresetIds = [];
        var profiles = BuiltInData.ProfilesSchema58();

        Assert.True(SettingsMigrations.ApplyToLibrary(16, presets, profiles));

        Assert.Equal(ImageRotation.Left90, left.Image.Rotation);
        Assert.Equal("Turn left", left.Name);
        Assert.True(rotate.IsGroup);
        Assert.Equal(["rotate-left", "rotate-right", "rotate-180"], rotate.SubPresetIds);
        Assert.Equal(Preset.GroupTarget, rotate.TargetFormat);
        Assert.Single(presets, p => p.Id == "rotate-left"); // repaired, not added twice
    }

    [Fact]
    public void Version_17_libraries_get_compress_pdf_after_split_pdf_on_no_donut()
    {
        var presets = BuiltInData.CreatePresets();
        presets.RemoveAll(p => p.Id == "compress-pdf");
        var profiles = BuiltInData.ProfilesSchema58();

        Assert.True(SettingsMigrations.ApplyToLibrary(17, presets, profiles));

        var compress = presets.Single(p => p.Id == "compress-pdf");
        Assert.Equal(("pdf", PdfCompression.Ebook, false), (compress.TargetFormat, compress.Pdf.Compression, compress.Pdf.CompressWithGhostscript));
        Assert.Equal("pdf-split", presets[presets.IndexOf(compress) - 1].Id); // where a new library has it
        Assert.DoesNotContain(profiles, p => p.PresetIds.Contains("compress-pdf"));
        // The schema 58 PDF front minus the removed slices (PPTX slides, EPUB, HWPX, HWP).
        var presetIds = presets.Select(p => p.Id).ToHashSet();
        Assert.Equal(
            BuiltInData.ProfilesSchema58().Single(p => p.Id == "pdf").PresetIds.Where(presetIds.Contains),
            profiles.Single(p => p.Id == "pdf").PresetIds);
        Assert.False(SettingsMigrations.ApplyToLibrary(17, presets, profiles)); // once only
    }

    [Fact]
    public void Version_25_libraries_get_crop_tool_preset_after_remove_background_on_no_donut()
    {
        var presets = BuiltInData.CreatePresets();
        presets.RemoveAll(p => p.Id == "tool-crop");
        var profiles = BuiltInData.ProfilesSchema58();

        Assert.True(SettingsMigrations.ApplyToLibrary(25, presets, profiles));

        var crop = presets.Single(p => p.Id == "tool-crop");
        Assert.Equal(PresetKind.Tool, crop.Kind);
        Assert.Equal("remove-background", presets[presets.IndexOf(crop) - 1].Id);
        Assert.DoesNotContain(profiles, p => p.PresetIds.Contains("tool-crop"));
        Assert.False(SettingsMigrations.ApplyToLibrary(25, presets, profiles)); // once only
    }

    [Fact]
    public void Version_41_libraries_get_the_spreadsheet_print_studio_after_crop_and_on_the_back()
    {
        var presets = BuiltInData.CreatePresets();
        presets.RemoveAll(p => p.Id == "tool-sheet-studio");
        var profiles = BuiltInData.ProfilesSchema58();
        profiles.Single(p => p.Id == "spreadsheets").BackPresetIds!.Remove("tool-sheet-studio");

        Assert.True(SettingsMigrations.ApplyToLibrary(41, presets, profiles));

        var studio = presets.Single(p => p.Id == "tool-sheet-studio");
        Assert.Equal((PresetKind.Tool, "pdf"), (studio.Kind, studio.TargetFormat));
        Assert.Equal(presets.FindIndex(p => p.Id == "tool-crop") + 1, presets.IndexOf(studio)); // as in a new library
        Assert.Equal("tool-sheet-studio", profiles.Single(p => p.Id == "spreadsheets").BackPresetIds![0]);
        Assert.False(SettingsMigrations.ApplyToLibrary(41, presets, profiles));
    }

    [Fact]
    public void Version_41_libraries_keep_the_print_studio_off_the_back_when_the_front_has_it()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.ProfilesSchema58();
        var spreadsheets = profiles.Single(p => p.Id == "spreadsheets");
        spreadsheets.BackPresetIds!.Remove("tool-sheet-studio");
        spreadsheets.PresetIds.Add("tool-sheet-studio"); // the user put it on the front

        SettingsMigrations.ApplyToLibrary(41, presets, profiles);

        Assert.DoesNotContain("tool-sheet-studio", spreadsheets.BackPresetIds);
        Assert.Single(presets, p => p.Id == "tool-sheet-studio");
    }

    [Fact]
    public void Back_from_an_older_Filee_tool_crop_works_again_and_keeps_the_users_changes()
    {
        // What a Filee before 26 leaves after saving: kind read as Group, TargetFormat dropped, SubPresetIds empty, the rest as it was.
        var presets = BuiltInData.CreatePresets();
        var crop = presets.Single(p => p.Id == "tool-crop");
        crop.Kind = PresetKind.Group;
        crop.TargetFormat = Preset.GroupTarget;
        crop.SubPresetIds = [];
        crop.Name = "Trim";

        Assert.True(SettingsMigrations.ApplyToLibrary(25, presets, BuiltInData.ProfilesSchema58()));

        Assert.Equal(PresetKind.Tool, crop.Kind);
        Assert.Equal(BuiltInData.SameAsSource, crop.TargetFormat);
        Assert.Empty(crop.SubPresetIds);
        Assert.Equal("Trim", crop.Name);
        Assert.Single(presets, p => p.Id == "tool-crop");
    }

    [Fact]
    public void Back_from_an_older_Filee_compress_pdf_compresses_again_and_keeps_the_users_changes()
    {
        // What a Filee before 20 leaves after saving: the compression level dropped, the rest as it was.
        var presets = BuiltInData.CreatePresets();
        var compress = presets.Single(p => p.Id == "compress-pdf");
        compress.Pdf.Compression = PdfCompression.None;
        compress.Name = "Shrink";

        Assert.True(SettingsMigrations.ApplyToLibrary(17, presets, BuiltInData.ProfilesSchema58()));

        Assert.Equal(PdfCompression.Ebook, compress.Pdf.Compression);
        Assert.Equal("Shrink", compress.Name);
        Assert.Single(presets, p => p.Id == "compress-pdf");
    }

    [Fact]
    public void Pdf_compression_survives_a_save_and_load_and_a_newer_level_reads_as_none()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        var preset = store.Presets.Single(p => p.Id == "compress-pdf");
        preset.Pdf.Compression = PdfCompression.Print;
        preset.Pdf.CompressWithGhostscript = true;
        store.SaveLibrary();

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        var pdf = reloaded.Presets.Single(p => p.Id == "compress-pdf").Pdf;
        Assert.Equal((PdfCompression.Print, true), (pdf.Compression, pdf.CompressWithGhostscript));

        var path = Path.Combine(dir.Path, "presets.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"compression\": \"Print\"", "\"compression\": \"Extreme\""));
        var newer = new UserDataStore(dir.Path);
        newer.Load();
        Assert.Equal(PdfCompression.None, newer.FindPreset("compress-pdf")!.Pdf.Compression);
        Assert.False(File.Exists(path + ".broken"));
    }

    [Fact]
    public void Several_mixed_profiles_are_kept_and_one_is_added_when_none_is_left()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Profiles.Add(new ToolbarProfile { Id = "scans", Name = "Scans", IsFallback = true, Extensions = ["jpg", "pdf"] });
        store.SaveLibrary();

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.Equal(["mixed", "scans"], reloaded.Profiles.Where(p => p.IsFallback).Select(p => p.Id));

        reloaded.Profiles.RemoveAll(p => p.IsFallback);
        reloaded.SaveLibrary();
        var added = Assert.Single(reloaded.Profiles, p => p.IsFallback);
        Assert.Equal("mixed", added.Id);
        // The new layout, as Reset donut gives it; the fronts are the same in both layouts, the back faces are not.
        var mixed = BuiltInData.CreateProfiles().Single(p => p.IsFallback);
        Assert.Equal(mixed.PresetIds, added.PresetIds);
        Assert.Equal(mixed.BackPresetIds, added.BackPresetIds);
    }

    [Fact]
    public void Imported_mixed_profiles_stay_mixed()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Profiles.Add(new ToolbarProfile { Id = "scans", Name = "Scans", IsFallback = true, Extensions = ["jpg", "pdf"] });
        var bundle = Path.Combine(dir.Path, "bundle.json");
        store.Export(bundle);

        using var other = new TempDir();
        var target = new UserDataStore(other.Path);
        target.Load();
        target.Import(bundle);

        Assert.True(target.Profiles.Single(p => p.Id == "scans").IsFallback);
        Assert.Single(target.Profiles, p => p.Id == "mixed");
        Assert.Equal("scans", ProfileSelector.Select(target.Profiles, ["a.jpg", "b.pdf"])!.Id);
        Assert.Equal("mixed", ProfileSelector.Select(target.Profiles, ["a.jpg", "b.docx"])!.Id);
    }

    [Fact]
    public void Spreadsheet_profile_is_not_added_when_a_user_profile_takes_spreadsheets()
    {
        var profiles = BuiltInData.ProfilesSchema58().Where(p => p.Id is not ("spreadsheets" or "presentations")).ToList();
        profiles.Insert(0, new ToolbarProfile { Id = "mine", Name = "Mine", Extensions = ["xlsx"] });

        SettingsMigrations.ApplyToLibrary(4, BuiltInData.CreatePresets(), profiles);

        Assert.DoesNotContain(profiles, p => p.Id == "spreadsheets");
        Assert.DoesNotContain(profiles, p => p.Id == "presentations"); // pruned: outside the Juanvert scope
        Assert.Equal(["xlsx"], profiles[0].Extensions);
    }

    [Fact]
    public void Text_profile_is_not_added_when_a_profile_already_takes_markdown()
    {
        var profiles = BuiltInData.ProfilesSchema58().Where(p => p.Id != "text").ToList();
        profiles[0].Extensions.Add("md");

        SettingsMigrations.ApplyToLibrary(3, BuiltInData.CreatePresets(), profiles);
        Assert.DoesNotContain(profiles, p => p.Id == "text");
    }

    [Fact]
    public void Enums_are_stored_as_strings()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.SaveSettings();

        var json = File.ReadAllText(Path.Combine(dir.Path, "settings.json"));
        Assert.Contains("\"Drag\"", json);
    }

    [Fact]
    public void Corrupt_file_falls_back_to_defaults_and_is_kept()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "presets.json"), "{ not json");
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"), "{ not json");

        var store = new UserDataStore(dir.Path);
        store.Load();

        Assert.NotEmpty(store.Presets);
        Assert.True(store.Settings.ShowInDock);
        Assert.True(store.Settings.ShowMenuBarIcon);
        Assert.True(File.Exists(Path.Combine(dir.Path, "presets.json.broken")));
        Assert.True(File.Exists(Path.Combine(dir.Path, "settings.json.broken")));
    }

    [Fact]
    public void Dangling_preset_references_are_removed()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Profiles[0].PresetIds.Add("does-not-exist");
        store.SaveLibrary();

        Assert.DoesNotContain("does-not-exist", store.Profiles[0].PresetIds);
    }

    [Fact]
    public void Export_then_import_restores_presets()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Presets.Add(new Preset { Id = "shared", Name = "Shared", TargetFormat = "png" });
        var bundle = Path.Combine(dir.Path, "bundle.json");
        store.Export(bundle);

        using var other = new TempDir();
        var target = new UserDataStore(other.Path);
        target.Load();
        target.Import(bundle);

        Assert.NotNull(target.FindPreset("shared"));
        Assert.Single(target.Profiles, p => p.IsFallback);
    }

    [Fact]
    public void Version_111_libraries_learn_omv_on_the_spreadsheets_donut_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var spreadsheets = profiles.Single(p => p.Id == "spreadsheets");
        spreadsheets.Extensions.Remove("omv");

        Assert.True(SettingsMigrations.ApplyToLibrary(111, presets, profiles));
        Assert.Contains("omv", spreadsheets.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(111, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(112, presets, profiles));

        spreadsheets.Extensions.Remove("omv");
        profiles.Insert(0, new ToolbarProfile { Id = "my-jamovi", Extensions = ["OMV"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(111, presets, profiles));
        Assert.DoesNotContain("omv", spreadsheets.Extensions);
    }

    [Fact]
    public void Version_118_libraries_learn_xlsb_on_the_spreadsheets_donut_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var spreadsheets = profiles.Single(p => p.Id == "spreadsheets");
        spreadsheets.Extensions.Remove("xlsb");

        Assert.True(SettingsMigrations.ApplyToLibrary(118, presets, profiles));
        Assert.Contains("xlsb", spreadsheets.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(118, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(119, presets, profiles));

        spreadsheets.Extensions.Remove("xlsb");
        profiles.Insert(0, new ToolbarProfile { Id = "my-xlsb", Extensions = ["XLSB"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(118, presets, profiles));
        Assert.DoesNotContain("xlsb", spreadsheets.Extensions);
    }
}
