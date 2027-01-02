// The Shelf's list rules and persistence: once per path, order kept, follow or mark on refresh, undo, atomic save.

using System.Text.Json;
using Filee.Core.Files;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Xunit;

namespace Filee.Core.Tests;

public sealed class ShelfTests
{
    [Fact]
    public void Add_keeps_each_path_once_and_in_order()
    {
        var dir = Directory.CreateTempSubdirectory("filee-shelf-order-").FullName;
        try
        {
            var a = Path.Combine(dir, "a.txt");
            var b = Path.Combine(dir, "b.txt");
            File.WriteAllText(a, "a");
            File.WriteAllText(b, "b");
            var shelf = new Shelf();
            var changes = 0;
            shelf.Changed += (_, _) => changes++;
            var added = shelf.Add([a, b, a, Path.Combine(dir, ".") + Path.DirectorySeparatorChar + "a.txt", "", "  "]);
            Assert.Equal(2, added);
            Assert.Equal([a, b], shelf.Items.Select(i => i.Path));
            Assert.Equal(1, changes);
            Assert.All(shelf.Items, i => Assert.False(i.Missing));
            Assert.Equal("a.txt", shelf.Items[0].Name);
            Assert.Equal(Path.GetFileName(dir), shelf.Items[0].FolderName);
            Assert.Equal(dir, shelf.Items[0].Folder);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Remove_clear_and_undo_never_touch_files_on_disk()
    {
        var dir = Directory.CreateTempSubdirectory("filee-shelf-safe-").FullName;
        try
        {
            var a = Path.Combine(dir, "a.txt");
            var b = Path.Combine(dir, "b.txt");
            File.WriteAllText(a, "a");
            File.WriteAllText(b, "b");
            var shelf = new Shelf();
            shelf.Add([a, b]);
            Assert.True(shelf.Remove(shelf.Items[0].Id));
            Assert.Equal([b], shelf.Items.Select(i => i.Path));
            Assert.True(File.Exists(a) && File.Exists(b));
            Assert.True(shelf.Undo());
            Assert.Equal([a, b], shelf.Items.Select(i => i.Path));
            Assert.True(shelf.Clear());
            Assert.Empty(shelf.Items);
            Assert.True(File.Exists(a) && File.Exists(b));
            Assert.True(shelf.Undo());
            Assert.Equal([a, b], shelf.Items.Select(i => i.Path));
            Assert.True(shelf.Undo());
            Assert.Empty(shelf.Items);
            Assert.False(shelf.Undo());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Refresh_follows_bookmarks_and_marks_missing_items()
    {
        var dir = Directory.CreateTempSubdirectory("filee-shelf-refresh-").FullName;
        try
        {
            var old = Path.Combine(dir, "old.txt");
            var moved = Path.Combine(dir, "moved.txt");
            var gone = Path.Combine(dir, "gone.txt");
            File.WriteAllText(old, "a");
            File.WriteAllText(moved, "a");
            var shelf = new Shelf();
            shelf.Add([old, gone], _ => "bookmark");
            var changed = shelf.Refresh(File.Exists, b => b == "bookmark" ? moved : null);
            Assert.True(changed);
            Assert.Equal([moved, gone], shelf.Items.Select(i => i.Path));
            Assert.Equal("bookmark", shelf.Items[0].Bookmark);
            Assert.False(shelf.Items[0].Missing);
            Assert.True(shelf.Items[1].Missing);
            Assert.Equal([moved], shelf.Available.Select(i => i.Path));
            Assert.False(shelf.Refresh(File.Exists, _ => null));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Undo_stack_is_bounded()
    {
        var shelf = new Shelf();
        for (var i = 0; i < Shelf.MaxUndoSteps + 10; i++)
        {
            shelf.Add([$"C:\\shelf\\{i}.txt"], exists: _ => true);
            shelf.Clear();
        }
        Assert.True(shelf.CanUndo);
        var undone = 0;
        while (shelf.Undo()) undone++;
        Assert.Equal(Shelf.MaxUndoSteps, undone);
    }

    [Fact]
    public void Large_and_malformed_lists_stay_bounded_and_valid()
    {
        var shelf = new Shelf();
        var paths = Enumerable.Range(0, Shelf.MaxItems + 250).Select(i => $"C:\\shelf\\file-{i}.txt").ToList();
        paths.AddRange(["", "   ", "C:\\", "/", "\0invalid"]);
        shelf.Add(paths, exists: _ => true);
        Assert.Equal(Shelf.MaxItems, shelf.Count);
        Assert.Equal(Shelf.MaxItems, shelf.Items.Select(i => i.Path).Distinct().Count());
        var restored = new Shelf();
        restored.Apply(shelf.ToState());
        Assert.Equal(Shelf.MaxItems, restored.Count);
    }

    [Fact]
    public void Shelf_json_roundtrips_atomically_beside_settings()
    {
        var dir = Directory.CreateTempSubdirectory("filee-shelf-store-").FullName;
        try
        {
            var store = new UserDataStore(dir);
            var shelf = new Shelf();
            shelf.Add(["C:\\one.txt", "C:\\two.txt"], _ => "bookmark-1", _ => true);
            shelf.Items[1].Missing = true;
            store.SaveShelf(shelf.ToState());
            var path = Path.Combine(dir, "shelf.json");
            Assert.True(File.Exists(path));
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal(1, doc.RootElement.GetProperty("version").GetInt32());
            var loaded = new Shelf();
            loaded.Apply(store.LoadShelf());
            Assert.Equal([shelf.Items[0].Path, shelf.Items[1].Path], loaded.Items.Select(i => i.Path));
            Assert.Equal("bookmark-1", loaded.Items[0].Bookmark);
            Assert.True(loaded.Items[1].Missing);
            Assert.False(File.Exists(path + ".tmp"));

            File.WriteAllText(path, "{ broken json");
            Assert.Empty(store.LoadShelf().Items);
            Assert.True(File.Exists(path + ".broken"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Schema_168_adds_shelf_actions_without_changing_donuts()
    {
        var presets = BuiltInData.CreatePresets().Where(p => p.Kind != PresetKind.Action).ToList();
        var profiles = BuiltInData.CreateProfiles();
        var before = profiles.ToDictionary(p => p.Id, p => (p.PresetIds, p.BackPresetIds));
        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains(presets, p => p.Id == Preset.AddToShelfId && p.IsAction && p.TargetFormat == Preset.ActionTarget);
        Assert.Contains(presets, p => p.Id == Preset.ShowShelfId && p.IsAction && p.TargetFormat == Preset.ActionTarget);
        Assert.Equal(before, profiles.ToDictionary(p => p.Id, p => (p.PresetIds, p.BackPresetIds)));
        Assert.False(SettingsMigrations.ApplyToLibrary(168, presets, profiles));
    }

    [Fact]
    public void Action_presets_are_always_shown_and_have_no_format_target()
    {
        var actions = BuiltInData.ShelfActions();
        Assert.Equal(2, actions.Count);
        foreach (var action in actions)
        {
            Assert.True(action.IsAction);
            Assert.False(action.IsTool);
            Assert.True(FormatFields.IsShown(action, FormatFields.All.Select(f => f.Id).ToHashSet()));
            Assert.True(BuiltInData.AcceptsFolders(action));
        }
        Assert.Contains(nameof(PresetKind.Action), Gallery.SharedPresetRules.Kinds);
    }
}
