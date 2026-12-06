// The preset editor's target list offers only formats Filee can write: read-only FON (#177) is a source, never a target.

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.App.Tests;

public class PresetEditorTargetTests
{
    [AvaloniaFact]
    public void Preset_editor_target_box_excludes_fon_and_shows_ttf()
    {
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var editor = new PresetEditorViewModel(store.FindPreset("to-ttf")!, AppHost.Get<ILocalizer>());
        var window = new PresetEditorWindow { DataContext = editor, Height = 900 };
        window.Show();
        for (var i = 0; i < 20; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        try
        {
            var box = window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "TargetBox");
            var targets = box.Items.OfType<Choice<string>>().Select(c => c.Value).ToList();
            Assert.NotEmpty(targets);
            Assert.DoesNotContain("fon", targets);
            Assert.Single(targets, t => t == "ttf");
            Assert.Equal("ttf", ((Choice<string>)box.SelectedItem!).Value);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// #2045: JPEG XL shows the quality slider, size range and "Ask every time" in the preset editor, keeps its
    /// default quality of 85, and round-trips edits through Apply and presets.json.
    /// </summary>
    [AvaloniaFact]
    public void Preset_editor_shows_quality_for_jxl_and_round_trips_through_save()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var folder = Directory.CreateTempSubdirectory("filee-jxl-quality-").FullName;
        try
        {
            var store = new UserDataStore(folder);
            store.Load();
            var preset = store.FindPreset("to-jxl")!;
            Assert.Equal(85, preset.Image.Quality);

            // Opening and saving without edits keeps the built-in default of 85.
            var editor = new PresetEditorViewModel(preset, loc);
            Assert.True(editor.ShowImage);
            Assert.True(editor.ShowQuality);
            Assert.True(editor.ShowImageSize);
            Assert.True(editor.ShowAskCompressionImage);
            Assert.Equal(85, editor.Quality);
            Assert.True(editor.Apply());
            Assert.Equal(85, preset.Image.Quality);

            // Switching from PNG to JPEG XL turns ShowQuality on; saving keeps the chosen quality, size limit and asking.
            editor.Target = editor.Targets.Single(t => t.Value == "png");
            Assert.False(editor.ShowQuality);
            editor.Target = editor.Targets.Single(t => t.Value == "jxl");
            Assert.True(editor.ShowQuality);
            editor.Quality = 100;
            editor.ImageMaxSize = 1.5m;
            editor.AskCompression = true;
            Assert.True(editor.Apply());
            Assert.Equal((100, 1.5, true), (preset.Image.Quality, preset.Image.MaxSizeMb, preset.AskCompression));

            store.SaveLibrary();
            var reloaded = new UserDataStore(folder);
            reloaded.Load();
            var read = reloaded.FindPreset("to-jxl")!;
            Assert.Equal((100, 1.5, true), (read.Image.Quality, read.Image.MaxSizeMb, read.AskCompression));
            var reopened = new PresetEditorViewModel(read, loc);
            Assert.True(reopened.ShowQuality);
            Assert.Equal((100, 1.5m, true), (reopened.Quality, reopened.ImageMaxSize, reopened.AskCompression));
            Assert.Contains($"{loc["presets.quality"]} 100", GallerySummaries.Describe(read, [read], loc).Options);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
