// Tile size choice for Upscale (#1896): loads and saves in the preset editor (only when the Upscale section is shown)
// and in the Upscale window, falling back to Automatic for unsupported values.

using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.App.Tests;

public class UpscaleTileSizeTests
{
    [AvaloniaFact]
    public void Preset_editor_loads_and_saves_upscale_tile_size_only_when_section_is_shown()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();

        var tool = BuiltInData.UpscalePresets().Single();
        tool.Upscale.TileSize = 256;

        var editor = new PresetEditorViewModel(tool, loc);
        Assert.True(editor.ShowUpscale);
        Assert.Equal(UpscaleOptions.TileSizes, editor.UpscaleTileSizes.Select(t => t.Value).ToList());
        Assert.Equal("Automatic", editor.UpscaleTileSizes[0].Label);
        Assert.Equal("256 px", editor.UpscaleTileSize.Label);
        Assert.Equal(256, editor.UpscaleTileSize.Value);

        editor.UpscaleTileSize = editor.UpscaleTileSizes.Single(t => t.Value == 64);
        Assert.True(editor.Apply());
        Assert.Equal(64, tool.Upscale.TileSize);

        // Unsupported value from a hand-edited file falls back to Automatic (0).
        tool.Upscale.TileSize = 100;
        var fallbackEditor = new PresetEditorViewModel(tool, loc);
        Assert.Equal(0, fallbackEditor.UpscaleTileSize.Value);
        Assert.True(fallbackEditor.Apply());
        Assert.Equal(0, tool.Upscale.TileSize);

        // Non-upscale preset: Upscale section is hidden, so Apply does not save a tile size onto it.
        var png = BuiltInData.CreatePresets().Single(p => p.Id == "to-png");
        var hiddenEditor = new PresetEditorViewModel(png, loc);
        Assert.False(hiddenEditor.ShowUpscale);
        hiddenEditor.UpscaleTileSize = hiddenEditor.UpscaleTileSizes.Single(t => t.Value == 128);
        Assert.True(hiddenEditor.Apply());
        Assert.Equal(0, png.Upscale.TileSize);
    }

    [AvaloniaFact]
    public void Preset_editor_window_shows_tile_size_box_with_accessible_name()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var tool = BuiltInData.UpscalePresets().Single();
        tool.Upscale.TileSize = 128;

        var editor = new PresetEditorViewModel(tool, loc);
        var window = new PresetEditorWindow { DataContext = editor, Height = 900 };
        window.Show();
        RenderTests.Pump();
        try
        {
            var box = window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "UpscaleTileSizeBox");
            Assert.True(box.IsEffectivelyVisible);
            Assert.Equal(128, Assert.IsType<Choice<int>>(box.SelectedItem).Value);
            Assert.Equal("Tile size", AutomationProperties.GetName(box));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Upscale_window_loads_and_saves_tile_size_to_tool_preset()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var dir = Directory.CreateTempSubdirectory("filee-upscale-tile-").FullName;
        try
        {
            var store = new UserDataStore(dir);
            store.Load();
            var tool = store.FindPreset(BuiltInData.UpscaleId)!;
            tool.Upscale.TileSize = 512;

            using var vm = new UpscaleViewModel(["sample.png"], tool, loc, store, _ => (200, 100), (_, _) => { });
            Assert.Equal(UpscaleOptions.TileSizes, vm.TileSizes.Select(t => t.Value).ToList());
            Assert.Equal("Automatic", vm.TileSizes[0].Label);
            Assert.Equal(512, vm.TileSize.Value);
            Assert.Equal("512 px", vm.TileSize.Label);

            vm.TileSize = vm.TileSizes.Single(t => t.Value == 128);
            vm.Remember(vm.SelectedModel!.Id, vm.Scale, vm.TileSize.Value);

            Assert.Equal(128, tool.Upscale.TileSize);

            var reloaded = new UserDataStore(dir);
            reloaded.Load();
            Assert.Equal(128, reloaded.FindPreset(BuiltInData.UpscaleId)!.Upscale.TileSize);

            // Unsupported value falls back to Automatic (0).
            tool.Upscale.TileSize = 999;
            using var fallbackVm = new UpscaleViewModel(["sample.png"], tool, loc, store, _ => (200, 100), (_, _) => { });
            Assert.Equal(0, fallbackVm.TileSize.Value);

            var window = new UpscaleWindow { DataContext = vm };
            window.Show();
            RenderTests.Pump();
            try
            {
                var box = window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "TileSizeBox");
                Assert.True(box.IsEffectivelyVisible);
                Assert.Equal(128, Assert.IsType<Choice<int>>(box.SelectedItem).Value);
                Assert.Equal("Tile size", AutomationProperties.GetName(box));
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void Out_of_gpu_memory_refusal_formats_tile_size_placeholder_without_braces()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();

        var autoText = FailureText.Reason(loc, "error.upscale_out_of_gpu_memory", null);
        Assert.Contains("256 or 128", autoText);
        Assert.DoesNotContain("{0}", autoText);

        var tiledText = FailureText.Reason(loc, "error.upscale_out_of_gpu_memory_tile", "256");
        Assert.Contains("tiles of 256", tiledText);
        Assert.DoesNotContain("{0}", tiledText);
        Assert.DoesNotContain("(256)", tiledText);

        // Refusal keys without a {0} placeholder keep their bracketed detail.
        var framesText = FailureText.Reason(loc, "error.upscale_too_many_frames", "350 > 300");
        Assert.Equal($"{loc["error.upscale_too_many_frames"]} (350 > 300)", framesText);
    }

    [AvaloniaTheory]
    [InlineData("error.rhwp_timeout")]
    [InlineData("error.needs_shaping")]
    public void A_reason_an_older_filee_wrote_into_the_history_reads_as_a_failed_conversion(string key)
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();

        Assert.Equal($"{loc["error.conversion_failed"]} (Arabic)", FailureText.Reason(loc, key, "Arabic"));
    }
}
