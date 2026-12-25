// Export / Import of the app settings next to the presets and toolbars: what goes in the file, what stays out, what
// an import replaces or adds, the checks a file from someone else gets, and that the preset gallery never takes them.

using System.Text.Json.Nodes;
using Filee.Core.Gallery;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class BundleSettingsTests
{
    private static UserDataStore NewStore(TempDir dir)
    {
        var store = new UserDataStore(dir.Path);
        store.Load();
        return store;
    }

    /// <summary>A store with settings that differ from the defaults, to export.</summary>
    private static UserDataStore Configured(TempDir dir)
    {
        var store = NewStore(dir);
        var s = store.Settings;
        s.Language = "de";
        s.Theme.Style = ThemeStyle.Soft;
        s.Theme.Mode = ThemeMode.Dark;
        s.Theme.Accent = "#112233";
        s.Theme.PresetKey = null;
        s.Theme.CornerRadius = 6;
        s.Theme.UseSystemFont = true;
        s.Theme.ProgressRing = ProgressRingStyle.Arc;
        s.Theme.ProgressRingSeconds = 10;
        s.Donut.OuterRadius = 200;
        s.Donut.HoleRatio = 0.5;
        s.Donut.Opacity = 0.7;
        s.Donut.ShowCaptions = false;
        s.Donut.GroupRingSize = 1.25;
        s.Donut.GroupRingSpread = 2;
        s.Donut.FlipKey = "F2";
        s.Donut.FlipWithWheel = false;
        s.Triggers = [new TriggerGesture { Id = "mine", Kind = TriggerKind.Drag, Modifiers = ModifierKeys.Shift }];
        s.ExcludedProcesses = ["game"];
        s.EnginePriority = [.. new AppSettings().EnginePriority];
        s.EnginePriority.Reverse();
        s.TurnedOffFields = ["design"];
        return store;
    }

    private static JsonObject SettingsOf(string path) => JsonNode.Parse(File.ReadAllText(path))!["settings"]!.AsObject();

    [Fact]
    public void An_export_of_the_library_alone_has_no_settings_as_before()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "bundle.json");
        Configured(dir).Export(path);

        Assert.Null(JsonNode.Parse(File.ReadAllText(path))!["settings"]);
        Assert.Equal(BundleParts.Library, UserDataStore.PartsOf(UserDataStore.ReadBundle(path)));
    }

    [Fact]
    public void An_export_of_the_settings_alone_has_no_presets_or_toolbars()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "bundle.json");
        Configured(dir).Export(path, BundleParts.Settings);

        var bundle = UserDataStore.ReadBundle(path);
        Assert.Empty(bundle.Presets);
        Assert.Empty(bundle.Profiles);
        Assert.Equal(BundleParts.Settings, UserDataStore.PartsOf(bundle));
        Assert.Equal(AppSettings.CurrentSchemaVersion, bundle.SettingsSchema);
    }

    [Fact]
    public void Only_the_listed_settings_are_written_and_nothing_tied_to_this_pc()
    {
        using var dir = new TempDir();
        var store = Configured(dir);
        store.Settings.Proxy = "http://proxy.local:8080";
        store.Settings.OpenAiServerUrl = "http://192.168.1.5:1234";
        store.Settings.WhisperExtraArguments = "--evil";
        store.Settings.UiScale = 1.5;
        store.Settings.StartWithSystem = false;
        store.Settings.DefaultOutput.CustomFolder = @"C:\Users\me\Out";
        store.Settings.BrowserDrops.AllowLocalNetwork = true;
        store.Settings.EngineOwnCopies = new Dictionary<string, string> { ["ffmpeg"] = @"C:\tools\ffmpeg.exe" };
        var path = Path.Combine(dir.Path, "bundle.json");
        store.Export(path, BundleParts.Settings);

        Assert.Equal(["donut", "enginePriority", "excludedProcesses", "language", "theme", "triggers", "turnedOffFields"],
            SettingsOf(path).Select(p => p.Key).Order().ToArray());
        var text = File.ReadAllText(path);
        foreach (var secret in new[] { "proxy.local", "192.168.1.5", "--evil", @"C:\\Users\\me\\Out", "ffmpeg.exe", "uiScale" })
            Assert.DoesNotContain(secret, text);
    }

    [Fact]
    public void Importing_on_a_new_install_brings_the_setup_over()
    {
        using var from = new TempDir();
        var path = Path.Combine(from.Path, "bundle.json");
        Configured(from).Export(path, BundleParts.All);

        using var to = new TempDir();
        var store = NewStore(to);
        var raised = 0;
        store.SettingsChanged += (_, _) => raised++;
        var result = store.Import(path, BundleParts.All);

        Assert.True(result.SettingsApplied);
        Assert.True(raised > 0);
        var s = store.Settings;
        Assert.Equal(("de", ThemeMode.Dark, "#112233", 6.0, true, 10), (s.Language, s.Theme.Mode, s.Theme.Accent, s.Theme.CornerRadius, s.Theme.UseSystemFont, s.Theme.ProgressRingSeconds));
        Assert.Equal((200.0, 0.5, 0.7, false, 1.25, 2.0, "F2", false),
            (s.Donut.OuterRadius, s.Donut.HoleRatio, s.Donut.Opacity, s.Donut.ShowCaptions, s.Donut.GroupRingSize, s.Donut.GroupRingSpread, s.Donut.FlipKey, s.Donut.FlipWithWheel));
        Assert.Equal(["design"], s.TurnedOffFields);
        Assert.Equal(ModifierKeys.Shift, Assert.Single(s.Triggers).Modifiers);
        // It was saved, so a restart keeps it.
        var reloaded = NewStore(to);
        Assert.Equal("de", reloaded.Settings.Language);
    }

    [Fact]
    public void Shortcuts_are_replaced_so_none_appears_twice_and_excluded_apps_are_added_to()
    {
        using var from = new TempDir();
        var path = Path.Combine(from.Path, "bundle.json");
        Configured(from).Export(path, BundleParts.Settings);

        using var to = new TempDir();
        var store = NewStore(to);
        var before = store.Settings.Triggers.Count;
        Assert.True(before > 1);
        store.Settings.ExcludedProcesses = ["Photoshop", "GAME"];
        store.Import(path, BundleParts.Settings);

        Assert.Single(store.Settings.Triggers);
        Assert.Equal(["Photoshop", "GAME"], store.Settings.ExcludedProcesses);

        // Importing the same file again changes nothing more.
        store.Settings.ExcludedProcesses.Add("obs");
        store.Import(path, BundleParts.Settings);
        Assert.Equal(["Photoshop", "GAME", "obs"], store.Settings.ExcludedProcesses);
        Assert.Single(store.Settings.Triggers);
    }

    [Fact]
    public void A_file_changes_only_what_it_names()
    {
        using var dir = new TempDir();
        var store = NewStore(dir);
        store.Settings.Language = "fr";
        store.Settings.Theme.Accent = "#ABCDEF";
        store.Settings.Donut.OuterRadius = 180;
        var path = dir.File("small.json", $$"""{ "settingsSchema": {{AppSettings.CurrentSchemaVersion}}, "settings": { "theme": { "mode": "Light" } } }""");

        store.Import(path, BundleParts.Settings);

        Assert.Equal(ThemeMode.Light, store.Settings.Theme.Mode);
        Assert.Equal(("fr", "#ABCDEF", 180.0), (store.Settings.Language, store.Settings.Theme.Accent, store.Settings.Donut.OuterRadius));
    }

    [Fact]
    public void An_import_that_leaves_the_settings_out_does_not_change_them()
    {
        using var from = new TempDir();
        var path = Path.Combine(from.Path, "bundle.json");
        Configured(from).Export(path, BundleParts.All);

        using var to = new TempDir();
        var store = NewStore(to);
        var language = store.Settings.Language;
        var result = store.Import(path, BundleParts.Library);

        Assert.False(result.SettingsApplied);
        Assert.Equal(language, store.Settings.Language);
        // The old call imports the presets and toolbars alone, as it always did.
        Assert.True(store.Import(path) >= 0);
        Assert.Equal(language, store.Settings.Language);
        Assert.Equal(language, NewStore(to).Settings.Language);
    }

    [Fact]
    public void Values_out_of_range_or_wrong_are_kept_in_range_or_ignored()
    {
        using var dir = new TempDir();
        var store = NewStore(dir);
        var defaults = (store.Settings.Theme.Accent, store.Settings.Language);
        var json = $$"""
            { "settingsSchema": {{AppSettings.CurrentSchemaVersion}}, "settings": {
              "language": "xx-evil",
              "theme": { "accent": "javascript:alert(1)", "cornerRadius": 9999, "progressRingSeconds": 7, "mode": 99 },
              "donut": { "outerRadius": 5000, "holeRatio": 0.99, "opacity": 0, "groupRingSize": 99, "flipKey": "ThisIsFarTooLongForAKey" },
              "turnedOffFields": ["design", "not-a-field"],
              "excludedProcesses": ["ok", "C:\\evil\\x.exe", "", "a/b"],
              "triggers": [ { "kind": "KeyChord" }, { "kind": 99 }, { "id": "x", "kind": "Drag", "dragThreshold": 5000, "holdMilliseconds": 1 } ]
            } }
            """;
        var path = dir.File("odd.json", json);

        store.Import(path, BundleParts.Settings);

        var s = store.Settings;
        Assert.Equal(defaults, (s.Theme.Accent, s.Language));
        Assert.Equal(28.0, s.Theme.CornerRadius);
        Assert.Equal(ThemeSettings.DefaultProgressRingSeconds, s.Theme.ProgressRingSeconds);
        Assert.Equal((240.0, 0.7, DonutSettings.MinOpacity, DonutSettings.MaxGroupRingSize), (s.Donut.OuterRadius, s.Donut.HoleRatio, s.Donut.Opacity, s.Donut.GroupRingSize));
        Assert.Equal(DonutSettings.DefaultFlipKey, s.Donut.FlipKey);
        Assert.Equal(["design"], s.TurnedOffFields);
        Assert.Contains("ok", s.ExcludedProcesses);
        Assert.DoesNotContain(s.ExcludedProcesses, n => n.Contains('/') || n.Contains('\\') || n.Length == 0);
        var gesture = Assert.Single(s.Triggers);
        Assert.Equal((200, 150), (gesture.DragThreshold, gesture.HoldMilliseconds));
    }

    [Fact]
    public void An_empty_shortcut_list_reads_as_the_defaults_as_on_loading()
    {
        using var dir = new TempDir();
        var store = NewStore(dir);
        store.Settings.Triggers = [new TriggerGesture { Kind = TriggerKind.Hold }];
        var path = dir.File("none.json", $$"""{ "settingsSchema": {{AppSettings.CurrentSchemaVersion}}, "settings": { "triggers": [] } }""");

        store.Import(path, BundleParts.Settings);

        Assert.Equal(TriggerGesture.Defaults().Count, store.Settings.Triggers.Count);
    }

    [Fact]
    public void Settings_from_a_newer_filee_are_refused_and_nothing_is_changed()
    {
        using var dir = new TempDir();
        var store = NewStore(dir);
        var language = store.Settings.Language;
        var path = dir.File("newer.json", $$"""{ "settingsSchema": {{AppSettings.CurrentSchemaVersion + 1}}, "settings": { "language": "de" } }""");

        Assert.Throws<SettingsFromNewerFileeException>(() => store.Import(path, BundleParts.All));
        Assert.Equal(language, store.Settings.Language);
    }

    [Fact]
    public void An_older_files_engine_order_gets_the_schema_steps_a_settings_file_gets()
    {
        using var dir = new TempDir();
        var store = NewStore(dir);
        // Schema 1 knows neither "wic" nor "geo"; loading a settings file of that age adds them.
        var path = dir.File("old.json", """{ "settingsSchema": 1, "settings": { "enginePriority": ["magick", "pandoc", "libreoffice"] } }""");

        store.Import(path, BundleParts.Settings);

        // The steps put the engines an older Filee lacked in their place (before Pandoc); an engine only added at the
        // end, for want of a step, would come after LibreOffice.
        var order = store.Settings.EnginePriority;
        Assert.Equal("magick", order[0]);
        Assert.True(order.IndexOf("wic") < order.IndexOf("pandoc"));
        Assert.True(order.IndexOf("geo") < order.IndexOf("pandoc"));
        Assert.Equal(order.Count, order.Distinct().Count());
    }

    [Fact]
    public void An_older_files_engine_order_doesnt_bring_rhwp_back()
    {
        using var dir = new TempDir();
        var store = NewStore(dir);
        var path = dir.File("rhwp.json", """{ "settingsSchema": 155, "settings": { "enginePriority": ["rhwp", "libreoffice", "magick"] } }""");

        store.Import(path, BundleParts.Settings);

        Assert.Equal(["libreoffice", "magick"], store.Settings.EnginePriority.Take(2));
        Assert.DoesNotContain("rhwp", store.Settings.EnginePriority);
    }

    [Fact]
    public void The_preset_gallery_refuses_a_file_with_settings()
    {
        var root = GalleryFiles.Node(GalleryFiles.Bundle(GalleryFiles.Photo()));
        root["settings"] = JsonNode.Parse("""{ "language": "de" }""");

        var result = SharedBundleCheck.Check(GalleryFiles.Bytes(root));

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Code == "field.unknown" && e.Path == "settings");
    }

    [Fact]
    public void Sharing_a_preset_never_adds_settings()
    {
        var photo = GalleryFiles.Photo();
        var file = GalleryExport.Build([photo], [photo], null, "de");

        Assert.True(file.Check.Ok, string.Join("\n", file.Check.Errors));
        Assert.Null(JsonNode.Parse(file.Json)!["settings"]);
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize(file.Json, FileeJsonContext.Default.PresetBundle)!.Settings);
    }
}
