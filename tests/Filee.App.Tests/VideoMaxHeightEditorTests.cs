// The preset editor's custom maximum height (#2103): non-step heights open as Custom, choosing Custom prefills the
// current height (or 1080 from Original), invalid heights block saving only while shown.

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
public class VideoMaxHeightEditorTests
{
    private static (Preset Preset, PresetEditorViewModel Vm) VideoEditor(int maxHeight = 0)
    {
        TestServices.EnsureInitialized("en");
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "to-mp4");
        preset.Media.MaxHeight = maxHeight;
        return (preset, new PresetEditorViewModel(preset, AppHost.Get<ILocalizer>()));
    }

    private static Choice<int> CustomChoice(PresetEditorViewModel vm) =>
        vm.MaxHeights.Single(h => h.Value == PresetEditorViewModel.CustomMaxHeightValue);

    [AvaloniaFact]
    public void Non_step_height_opens_with_custom_selected_and_prefilled()
    {
        var (preset, vm) = VideoEditor(maxHeight: 1280);

        Assert.Equal(PresetEditorViewModel.CustomMaxHeightValue, vm.MaxHeight.Value);
        Assert.Equal(AppHost.Get<ILocalizer>()["presets.max_height.custom"], vm.MaxHeight.Label);
        Assert.True(vm.ShowCustomMaxHeight);
        Assert.Equal(1280, vm.CustomMaxHeight);
        Assert.DoesNotContain(vm.MaxHeights, h => h.Value == 1280);
        Assert.Equal(PresetEditorViewModel.CustomMaxHeightValue, vm.MaxHeights[^1].Value);
        Assert.True(vm.IsValid);
        Assert.Null(vm.CustomMaxHeightError);

        // Gallery summary reads naturally for custom heights.
        Assert.Contains("Up to 1280p", GallerySummaries.Describe(preset, [preset], AppHost.Get<ILocalizer>()).Options);
    }

    [AvaloniaFact]
    public void Choosing_custom_prefills_from_current_step_and_saves_typed_value()
    {
        var (preset, vm) = VideoEditor(maxHeight: 0);
        Assert.False(vm.ShowCustomMaxHeight);

        // From Original, Custom prefills 1080.
        vm.MaxHeight = CustomChoice(vm);
        Assert.True(vm.ShowCustomMaxHeight);
        Assert.Equal(1080, vm.CustomMaxHeight);

        // From a fixed step, Custom prefills that step.
        vm.MaxHeight = vm.MaxHeights.Single(h => h.Value == 720);
        Assert.False(vm.ShowCustomMaxHeight);
        vm.MaxHeight = CustomChoice(vm);
        Assert.Equal(720, vm.CustomMaxHeight);

        vm.CustomMaxHeight = 1280;
        Assert.True(vm.IsValid);
        Assert.True(vm.Apply());
        Assert.Equal(1280, preset.Media.MaxHeight);
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-10)]
    [InlineData(15)]
    [InlineData(8641)]
    [InlineData(9000)]
    public void Out_of_range_custom_height_is_invalid_and_does_not_save(int? invalidHeight)
    {
        var (preset, vm) = VideoEditor(maxHeight: 720);
        vm.MaxHeight = CustomChoice(vm);
        vm.CustomMaxHeight = invalidHeight;

        Assert.False(vm.IsValid);
        Assert.NotNull(vm.CustomMaxHeightError);
        Assert.False(vm.Apply());
        Assert.Equal(720, preset.Media.MaxHeight);
    }

    [AvaloniaTheory]
    [InlineData(MediaOptions.MinHeightLimit)]
    [InlineData(1281)]
    [InlineData(MediaOptions.MaxHeightLimit)]
    public void Boundary_and_odd_custom_heights_are_valid_and_save(int height)
    {
        var (preset, vm) = VideoEditor();
        vm.MaxHeight = CustomChoice(vm);
        vm.CustomMaxHeight = height;

        Assert.True(vm.IsValid);
        Assert.Null(vm.CustomMaxHeightError);
        Assert.True(vm.Apply());
        Assert.Equal(height, preset.Media.MaxHeight);
    }

    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(480)]
    [InlineData(720)]
    [InlineData(1080)]
    [InlineData(1440)]
    [InlineData(2160)]
    public void Fixed_step_saves_as_before(int step)
    {
        var (preset, vm) = VideoEditor(maxHeight: 1280);
        vm.MaxHeight = vm.MaxHeights.Single(h => h.Value == step);

        Assert.False(vm.ShowCustomMaxHeight);
        Assert.True(vm.IsValid);
        Assert.True(vm.Apply());
        Assert.Equal(step, preset.Media.MaxHeight);
    }

    [AvaloniaFact]
    public void Hidden_max_height_does_not_block_validation()
    {
        var (preset, vm) = VideoEditor(maxHeight: 1280);
        vm.CustomMaxHeight = 9000;
        Assert.False(vm.IsValid);

        // Switching to a non-video target hides MaxHeight: validation clears, and the value kept is brought into range.
        vm.Target = vm.Targets.Single(t => t.Value == "mp3");
        Assert.False(vm.ShowMaxHeight);
        Assert.Null(vm.CustomMaxHeightError);
        Assert.True(vm.IsValid);
        Assert.True(vm.Apply());
        Assert.Equal(MediaOptions.MaxHeightLimit, preset.Media.MaxHeight);
    }

    [AvaloniaFact]
    public void Live_photo_keeps_and_validates_custom_max_height_while_shown()
    {
        TestServices.EnsureInitialized("en");
        var preset = BuiltInData.LivePhotoPresets().First();
        preset.Media.MaxHeight = 1000;
        var vm = new PresetEditorViewModel(preset, AppHost.Get<ILocalizer>());

        Assert.True(vm.IsLivePhoto);
        Assert.Equal(PresetEditorViewModel.CustomMaxHeightValue, vm.MaxHeight.Value);
        Assert.Equal(1000, vm.CustomMaxHeight);
        Assert.True(vm.Apply());
        Assert.Equal(1000, preset.Media.MaxHeight);

        vm.CustomMaxHeight = 9000;
        Assert.False(vm.IsValid);
        Assert.NotNull(vm.CustomMaxHeightError);

        // Turning Live Photo off hides MaxHeight: validation clears, and the value kept is brought into range.
        vm.LivePhotoChoice = vm.LivePhotoKinds.Single(k => k.Value == LivePhotoKind.None);
        Assert.False(vm.IsLivePhoto);
        Assert.Null(vm.CustomMaxHeightError);
        Assert.True(vm.IsValid);
        Assert.True(vm.Apply());
        Assert.Equal(MediaOptions.MaxHeightLimit, preset.Media.MaxHeight);
    }

    [AvaloniaFact]
    public void Custom_max_height_box_shows_only_when_custom_is_selected()
    {
        var (_, vm) = VideoEditor(maxHeight: 1280);
        var window = new PresetEditorWindow { DataContext = vm, Height = 1200 };
        window.Show();
        RenderTests.Pump();
        try
        {
            var box = window.GetVisualDescendants().OfType<NumericUpDown>().Single(c => c.Name == "CustomMaxHeight");
            Assert.True(box.IsEffectivelyVisible);
            Assert.Equal("1280", box.Text);

            vm.MaxHeight = vm.MaxHeights.Single(h => h.Value == 1080);
            RenderTests.Pump();
            Assert.False(box.IsEffectivelyVisible);

            vm.MaxHeight = CustomChoice(vm);
            RenderTests.Pump();
            Assert.True(box.IsEffectivelyVisible);
            Assert.Equal("1080", box.Text);

            box.Value = null;
            RenderTests.Pump();
            Assert.False(vm.IsValid);
            Assert.NotNull(vm.CustomMaxHeightError);
            var error = window.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.IsEffectivelyVisible && t.Classes.Contains("danger") && t.Text == vm.CustomMaxHeightError);
            Assert.False(string.IsNullOrWhiteSpace(error.Text));
        }
        finally
        {
            window.Close();
        }
    }
}
