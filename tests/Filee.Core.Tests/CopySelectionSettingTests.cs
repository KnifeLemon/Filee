// The "copy the selection with Ctrl + C" switch of a keyboard shortcut (TriggerGesture.CopySelection): off by default,
// no upgrade turns it on, and it is saved.

using System.Text.Json.Nodes;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class CopySelectionSettingTests
{
    [Fact]
    public void No_default_or_upgraded_shortcut_sends_keys()
    {
        Assert.All(TriggerGesture.Defaults(), g => Assert.False(g.CopySelection));
        var settings = new AppSettings { SchemaVersion = 54, Triggers = [new TriggerGesture { Kind = TriggerKind.KeyChord, Key = "Space" }] };

        SettingsMigrations.Apply(settings);

        Assert.All(settings.Triggers, g => Assert.False(g.CopySelection));
    }

    [Fact]
    public void The_switch_is_saved_and_read_back()
    {
        var chosen = new TriggerGesture { Kind = TriggerKind.KeyChord, Key = "Space", CopySelection = true };
        Assert.True(chosen.Clone().CopySelection);

        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.Triggers = [chosen];
        store.SaveSettings();

        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(dir.Path, "settings.json")))!;
        Assert.True(json["triggers"]![0]!["copySelection"]!.GetValue<bool>());
        var again = new UserDataStore(dir.Path);
        again.Load();
        Assert.True(Assert.Single(again.Settings.Triggers).CopySelection);
    }
}
