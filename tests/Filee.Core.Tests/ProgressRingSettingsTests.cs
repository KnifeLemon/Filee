// The "Progress ring" choice in settings.json (Settings → Theme): the arc for new settings and for settings from
// before it (it needs no schema step), and kept once the dial of ticks is chosen.

using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class ProgressRingSettingsTests
{
    private static UserDataStore NewStore(TempDir dir)
    {
        var store = new UserDataStore(dir.Path);
        store.Load();
        return store;
    }

    [Fact]
    public void New_settings_keep_the_arc()
    {
        using var dir = new TempDir();
        Assert.Equal(ProgressRingStyle.Arc, NewStore(dir).Settings.Theme.ProgressRing);
    }

    [Fact]
    public void Settings_from_before_it_keep_the_arc_and_the_choice_is_saved()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"),
            $$"""{ "schemaVersion": {{AppSettings.CurrentSchemaVersion}}, "theme": { "cornerRadius": 8, "accent": "#1D9E75" } }""");
        var store = NewStore(dir);
        Assert.Equal(ProgressRingStyle.Arc, store.Settings.Theme.ProgressRing);
        Assert.Equal(8, store.Settings.Theme.CornerRadius);

        store.Settings.Theme.ProgressRing = ProgressRingStyle.Ticks;
        store.SaveSettings();
        var reloaded = NewStore(dir);
        Assert.Equal(ProgressRingStyle.Ticks, reloaded.Settings.Theme.ProgressRing);
        Assert.Equal("#1D9E75", reloaded.Settings.Theme.Accent);
        Assert.Equal(ProgressRingStyle.Ticks, reloaded.Settings.Theme.Clone().ProgressRing);
    }

    [Fact]
    public void New_settings_keep_the_ring_for_5_seconds()
    {
        using var dir = new TempDir();
        Assert.Equal(5, NewStore(dir).Settings.Theme.ProgressRingSeconds);
    }

    [Fact]
    public void Settings_from_before_the_ring_time_read_5_seconds_and_the_choice_is_saved()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"),
            $$"""{ "schemaVersion": {{AppSettings.CurrentSchemaVersion}}, "theme": { "cornerRadius": 8, "progressRing": "Ticks" } }""");
        var store = NewStore(dir);
        Assert.Equal(5, store.Settings.Theme.ProgressRingSeconds);
        Assert.Equal(ProgressRingStyle.Ticks, store.Settings.Theme.ProgressRing);

        foreach (var seconds in new[] { 10, 15, 0 })
        {
            store.Settings.Theme.ProgressRingSeconds = seconds;
            store.SaveSettings();
            var reloaded = NewStore(dir);
            Assert.Equal(seconds, reloaded.Settings.Theme.ProgressRingSeconds);
            Assert.Equal(seconds, reloaded.Settings.Theme.Clone().ProgressRingSeconds);
            Assert.Equal(ProgressRingStyle.Ticks, reloaded.Settings.Theme.ProgressRing);
        }
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(10, 10)]
    [InlineData(15, 15)]
    [InlineData(0, 0)]
    [InlineData(-3, 5)]
    [InlineData(7, 5)]
    [InlineData(600, 5)]
    public void Only_the_offered_ring_times_are_kept(int stored, int expected) =>
        Assert.Equal(expected, ThemeSettings.NormalizeProgressRingSeconds(stored));
}
