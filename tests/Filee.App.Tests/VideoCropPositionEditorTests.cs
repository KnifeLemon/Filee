// The preset editor's "Crop position" (#1602): shown for a ratio crop only, saved only while shown, loaded back.

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Localization;
using Filee.Core.Presets;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public class VideoCropPositionEditorTests
{
    private static (Preset Preset, PresetEditorViewModel Vm) CropEditor(string id = "crop-video-1-1", string position = "")
    {
        TestServices.EnsureInitialized("en");
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == id);
        preset.Media.CropPosition = position;
        return (preset, new PresetEditorViewModel(preset, AppHost.Get<ILocalizer>()));
    }

    private static Choice<string> Position(PresetEditorViewModel vm, string value) => vm.CropPositions.Single(c => c.Value == value);

    [AvaloniaFact]
    public void The_nine_positions_are_offered_with_the_centre_first_and_named()
    {
        var (_, vm) = CropEditor();
        var loc = AppHost.Get<ILocalizer>();

        Assert.Equal(VideoCrop.Positions, vm.CropPositions.Select(c => c.Value));
        Assert.Equal("", vm.CropPosition.Value);
        Assert.Equal(loc["presets.crop_position.center"], vm.CropPosition.Label);
        Assert.All(vm.CropPositions, c => Assert.False(string.IsNullOrWhiteSpace(c.Label) || c.Label.StartsWith("presets.", StringComparison.Ordinal), c.Value));
        Assert.Equal(vm.CropPositions.Count, vm.CropPositions.Select(c => c.Label).Distinct().Count());
    }

    [AvaloniaFact]
    public void The_position_is_shown_for_a_ratio_only()
    {
        var (_, vm) = CropEditor();
        Assert.True(vm.ShowCropFrame);
        Assert.True(vm.ShowCropPosition);

        vm.CropFrame = vm.CropFrames.Single(c => c.Value == VideoCrop.Auto);
        Assert.True(vm.ShowCropFrame);
        Assert.False(vm.ShowCropPosition);

        vm.CropFrame = vm.CropFrames.Single(c => c.Value == "4:5");
        Assert.True(vm.ShowCropPosition);

        var (_, auto) = CropEditor("crop-video-auto");
        Assert.False(auto.ShowCropPosition);

        // Not a crop preset at all.
        TestServices.EnsureInitialized("en");
        var other = new PresetEditorViewModel(BuiltInData.CreatePresets().Single(p => p.Id == "to-mp4"), AppHost.Get<ILocalizer>());
        Assert.False(other.ShowCropFrame);
        Assert.False(other.ShowCropPosition);
    }

    [AvaloniaFact]
    public void A_chosen_position_is_saved_and_loaded_back()
    {
        var (preset, vm) = CropEditor();
        vm.CropFrame = vm.CropFrames.Single(c => c.Value == "4:5");
        vm.CropPosition = Position(vm, "top-left");
        Assert.True(vm.Apply());
        Assert.Equal("4:5", preset.Media.CropFrame);
        Assert.Equal("top-left", preset.Media.CropPosition);

        var reopened = new PresetEditorViewModel(preset, AppHost.Get<ILocalizer>());
        Assert.Equal("top-left", reopened.CropPosition.Value);
        Assert.True(reopened.ShowCropPosition);
    }

    [AvaloniaFact]
    public void The_position_is_dropped_when_the_frame_has_none_to_place()
    {
        var (preset, vm) = CropEditor("crop-video-1-1", "right");
        Assert.Equal("right", vm.CropPosition.Value);

        // Remove black bars has no box to place: the position is not kept.
        vm.CropFrame = vm.CropFrames.Single(c => c.Value == VideoCrop.Auto);
        Assert.True(vm.Apply());
        Assert.Equal(VideoCrop.Auto, preset.Media.CropFrame);
        Assert.Equal("", preset.Media.CropPosition);
    }

    [AvaloniaFact]
    public void A_preset_that_does_not_crop_never_saves_a_position()
    {
        TestServices.EnsureInitialized("en");
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "to-mp4");
        preset.Media.CropPosition = "left";
        var vm = new PresetEditorViewModel(preset, AppHost.Get<ILocalizer>());
        Assert.True(vm.Apply());
        Assert.Equal("", preset.Media.CropPosition);
    }

    [AvaloniaFact]
    public void An_unknown_saved_position_opens_as_the_centre()
    {
        var (_, vm) = CropEditor("crop-video-1-1", "middle");
        Assert.Equal("", vm.CropPosition.Value);
    }

    [AvaloniaFact]
    public void Cropping_without_encoding_is_offered_for_a_crop_only_saved_and_loaded_back()
    {
        var (preset, vm) = CropEditor();
        Assert.False(vm.CropWithoutEncoding);
        vm.CropWithoutEncoding = true;
        Assert.True(vm.Apply());
        Assert.True(preset.Media.CropWithoutEncoding);
        Assert.True(new PresetEditorViewModel(preset, AppHost.Get<ILocalizer>()).CropWithoutEncoding);

        var other = BuiltInData.CreatePresets().Single(p => p.Id == "to-mp4");
        other.Media.CropWithoutEncoding = true;
        var plain = new PresetEditorViewModel(other, AppHost.Get<ILocalizer>());
        Assert.False(plain.ShowCropFrame);
        Assert.True(plain.Apply());
        Assert.False(other.Media.CropWithoutEncoding);
    }

    [AvaloniaFact]
    public void The_position_box_follows_the_frame_in_the_window()
    {
        var (_, vm) = CropEditor();
        var window = new PresetEditorWindow { DataContext = vm, Height = 1200 };
        window.Show();
        RenderTests.Pump();
        try
        {
            var name = AppHost.Get<ILocalizer>()["presets.crop_position"];
            var boxes = window.GetVisualDescendants().OfType<ComboBox>()
                .Where(c => Avalonia.Automation.AutomationProperties.GetName(c) == name).ToList();
            var box = Assert.Single(boxes);
            Assert.True(box.IsEffectivelyVisible);

            vm.CropFrame = vm.CropFrames.Single(c => c.Value == VideoCrop.Auto);
            RenderTests.Pump();
            Assert.False(box.IsEffectivelyVisible);

            vm.CropFrame = vm.CropFrames.Single(c => c.Value == "16:9");
            RenderTests.Pump();
            Assert.True(box.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }
}
