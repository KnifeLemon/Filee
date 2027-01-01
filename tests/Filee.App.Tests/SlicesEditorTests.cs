// "Slice into picture tiles" (#1701) in the preset editor: its card shows for a PNG target, keeps each option on the
// preset, and clears the options when turned off or when the target is no longer PNG.

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Localization;
using Filee.Core.Presets;

namespace Filee.App.Tests;

public sealed class SlicesEditorTests
{
    [AvaloniaFact]
    public void The_card_saves_reopens_and_shows_only_for_a_png_target()
    {
        TestServices.EnsureInitialized();
        var preset = new Preset { Id = "test-slices", Name = "Slice", TargetFormat = "png" };
        var window = Open(preset);
        try
        {
            Assert.True(Card(window).IsEffectivelyVisible);
            Assert.False(Editor(window).Slices.IsOn);
            var vm = Editor(window);
            vm.Slices.IsOn = true;
            vm.Slices.Ratio = "9:16";
            vm.Slices.Background = "#ABCDEF";
            vm.Slices.MaxTiles = 12;
            vm.Slices.OverlapPercent = 10;
            vm.Slices.ScalePercent = 75;
            Save(window);

            Assert.Equal("9:16", preset.Image.Slices!.Ratio);
            Assert.Equal("#ABCDEF", preset.Image.Slices.Background);
            Assert.Equal(12, preset.Image.Slices.MaxTiles);
            Assert.Equal(10, preset.Image.Slices.OverlapPercent);
            Assert.Equal(75, preset.Image.Slices.ScalePercent);
        }
        finally { window.Close(); }

        window = Open(preset);
        try
        {
            var vm = Editor(window);
            Assert.True(vm.Slices.IsOn);
            Assert.Equal("9:16", vm.Slices.Ratio);
            Assert.Equal(12, vm.Slices.MaxTiles);
            Assert.Equal(ImageSlicesOptions.Ratios, vm.Slices.Ratios);
            vm.Target = vm.Targets.Single(c => c.Value == "jpg");
            RenderTests.Pump();
            Assert.False(Card(window).IsEffectivelyVisible);
            Save(window);
            Assert.Null(preset.Image.Slices);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_built_in_slice_preset_opens_with_its_own_options_and_can_be_turned_off()
    {
        TestServices.EnsureInitialized();
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "slice-2-35-1");
        var window = Open(preset);
        try
        {
            var vm = Editor(window);
            Assert.True(vm.ShowSlices);
            Assert.True(vm.Slices.IsOn);
            Assert.Equal("2.35:1", vm.Slices.Ratio);
            Assert.Equal(ImageSlicesOptions.Ratios, vm.Slices.Ratios);
            vm.Slices.IsOn = false;
            Save(window);
            Assert.Null(preset.Image.Slices);
        }
        finally { window.Close(); }
    }

    private static PresetEditorWindow Open(Preset preset)
    {
        var window = new PresetEditorWindow { DataContext = new PresetEditorViewModel(preset, AppHost.Get<ILocalizer>()), Width = 560 };
        window.Show();
        RenderTests.Pump();
        return window;
    }

    private static PresetEditorViewModel Editor(PresetEditorWindow window) => Assert.IsType<PresetEditorViewModel>(window.DataContext);

    private static Border Card(PresetEditorWindow window) =>
        window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "SlicesCard");

    private static void Save(PresetEditorWindow window)
    {
        window.GetVisualDescendants().OfType<Button>()
            .Single(button => Equals(button.Content, AppHost.Get<ILocalizer>()["common.save"]))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        RenderTests.Pump();
        Assert.True(window.Saved);
    }
}
