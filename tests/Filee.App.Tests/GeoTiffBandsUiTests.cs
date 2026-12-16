// UI integration for GeoTIFF band split and stack presets (#155): Map palette tab, PresetAvailability filtering
// (tiff only + IRasterBandStacker presence), PresetEditorViewModel hiding inapplicable image controls,
// GallerySummaries, RadialViewModel Rule 4, and the multi-drop MergeOrderWindow flow for Stack bands.

using System.Buffers.Binary;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.ViewModels.Pages;
using Filee.App.Views;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Magick;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public class GeoTiffBandsUiTests
{
    private static readonly TiffTag[] BasicGeoTags =
    [
        TiffTag.Doubles(GeoTiff.ModelPixelScaleTag, 0.001, 0.001, 0.0),
        TiffTag.Doubles(GeoTiff.ModelTiepointTag, 0.0, 0.0, 0.0, -122.0, 38.0, 0.0),
    ];

    private static void Click(Window window, string name)
    {
        var button = window.FindControl<Button>(name)!;
        var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        RenderTests.Pump();
    }

    [Fact]
    public void Band_presets_go_to_the_map_tab_and_plain_tiff_stays_on_image()
    {
        var presets = BuiltInData.CreatePresets();
        var split = presets.Single(p => p.Id == "geo-split-bands");
        var stack = presets.Single(p => p.Id == "geo-stack-bands");
        var plainTiff = presets.Single(p => p.Id == "to-tiff");

        Assert.Equal(PaletteTab.Map, ToolbarPageViewModel.TabOf(split));
        Assert.Equal(PaletteTab.Map, ToolbarPageViewModel.TabOf(stack));
        Assert.Equal(PaletteTab.Image, ToolbarPageViewModel.TabOf(plainTiff));
    }

    [AvaloniaFact]
    public void Availability_offers_band_presets_only_for_tiff_and_checks_stacker()
    {
        TestServices.EnsureInitialized("en");
        var availability = AppHost.Get<PresetAvailability>();
        var loc = AppHost.Get<ILocalizer>();
        var presets = BuiltInData.CreatePresets();
        var split = presets.Single(p => p.Id == "geo-split-bands");
        var stack = presets.Single(p => p.Id == "geo-stack-bands");

        var tiff = FormatRegistry.Get("tiff");
        var png = FormatRegistry.Get("png");
        var jpg = FormatRegistry.Get("jpg");
        var hgt = FormatRegistry.Get("hgt");

        Assert.Null(availability.Check(split, [tiff]));
        Assert.NotNull(availability.Check(split, [png]));
        Assert.NotNull(availability.Check(split, [jpg]));
        Assert.NotNull(availability.Check(split, [hgt]));

        Assert.Null(availability.Check(stack, [tiff]));
        Assert.NotNull(availability.Check(stack, [png]));
        Assert.NotNull(availability.Check(stack, [jpg]));
        Assert.NotNull(availability.Check(stack, [hgt]));

        // Without an IRasterBandStacker engine, stack is unavailable even for TIFF.
        var emptyAvailability = new PresetAvailability(new ConverterCatalog([]), loc, []);
        Assert.Equal(loc["error.no_route"], emptyAvailability.Check(stack, [tiff]));
    }

    [AvaloniaFact]
    public void Editor_hides_image_card_keeps_tiff_compression_visible_and_preserves_mode()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var noneOff = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var id in new[] { "geo-split-bands", "geo-stack-bands" })
        {
            var preset = BuiltInData.CreatePresets().Single(p => p.Id == id).Clone();
            var expectedMode = preset.Image.RasterBands;
            var vm = new PresetEditorViewModel(preset, loc, noneOff);

            Assert.False(vm.ShowImage);
            Assert.True(vm.ShowTiff);
            Assert.True(vm.ShowRasterBandsTiff);
            Assert.False(vm.ShowQuality);
            Assert.False(vm.ShowAskCompressionImage);
            Assert.False(vm.ShowRasterColours);
            Assert.False(vm.ShowPdf);

            var window = new PresetEditorWindow { DataContext = vm, Height = 900 };
            window.Show();
            RenderTests.Pump();
            try
            {
                var card = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "RasterBandsTiffCard");
                var box = window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "RasterBandsTiffCompressionBox");
                Assert.True(card.IsVisible);
                Assert.True(box.IsEffectivelyVisible);
            }
            finally
            {
                window.Close();
            }

            vm.TiffCompression = vm.TiffCompressions.Single(c => c.Value == TiffCompression.Zip);
            Assert.True(vm.Apply());
            Assert.Equal(expectedMode, preset.Image.RasterBands);
            Assert.Equal(TiffCompression.Zip, preset.Image.TiffCompression);
        }

        var stack = BuiltInData.CreatePresets().Single(p => p.Id == "geo-stack-bands");
        Assert.Contains(loc["gallery.option.merge"], GallerySummaries.Describe(stack, [stack], loc).Options);
    }

    [AvaloniaFact]
    public void Editor_retargeting_band_preset_away_from_tiff_shows_image_card_and_drops_raster_bands_on_save()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var noneOff = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var id in new[] { "geo-split-bands", "geo-stack-bands" })
        {
            var preset = BuiltInData.CreatePresets().Single(p => p.Id == id).Clone();
            var vm = new PresetEditorViewModel(preset, loc, noneOff);
            Assert.False(vm.ShowImage);
            Assert.True(vm.ShowRasterBandsTiff);

            vm.Target = vm.Targets.Single(t => t.Value == "png");
            Assert.True(vm.ShowImage);
            Assert.False(vm.ShowRasterBandsTiff);
            Assert.True(vm.ShowRasterColours);

            Assert.True(vm.Apply());
            Assert.Equal("png", preset.TargetFormat);
            Assert.Equal(RasterBands.Off, preset.Image.RasterBands);
        }
    }

    [AvaloniaFact]
    public void Radial_hides_band_presets_for_tif_when_maps_is_off()
    {
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var loc = AppHost.Get<LocalizationService>();
        var availability = AppHost.Get<PresetAvailability>();

        var savedOff = store.Settings.TurnedOffFields.ToList();
        var images = store.Profiles.Single(p => p.Id == "images");
        var savedFront = images.PresetIds.ToList();
        try
        {
            store.Settings.TurnedOffFields = ["geo"];
            images.PresetIds = ["to-png", "geo-split-bands", "geo-stack-bands"];

            var vm = new RadialViewModel(store, loc, availability);
            vm.Load(["/d/scene.tif"], clickMode: true);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["to-png"], vm.Presets.Select(p => p.Id));
        }
        finally
        {
            store.Settings.TurnedOffFields = savedOff;
            images.PresetIds = savedFront;
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Multi_drop_stack_opens_merge_order_window_and_stacks_in_chosen_order_or_cancels(bool cancel)
    {
        TestServices.EnsureInitialized("en");
        var folder = Directory.CreateTempSubdirectory("filee-stack-order-").FullName;
        var store = AppHost.Get<UserDataStore>();
        var profile = store.Profiles.Single(p => p.Id == "images");
        var previousFront = profile.PresetIds;
        var previousOff = store.Settings.TurnedOffFields.ToList();
        var preset = store.FindPreset("geo-stack-bands")!;
        var previousOutput = preset.Output;
        var conversions = AppHost.Get<ConversionService>();
        var before = conversions.Jobs.Select(j => j.Job.Id).ToHashSet();
        var radial = AppHost.Get<RadialController>();
        var windows = AppHost.Get<WindowService>();
        var ct = TestContext.Current.CancellationToken;
        try
        {
            string MakeBand(string name, short value)
            {
                var path = Path.Combine(folder, name);
                var plane = new byte[4 * 2];
                for (var i = 0; i < 4; i++)
                    BinaryPrimitives.WriteInt16LittleEndian(plane.AsSpan(i * 2, 2), value);
                TiffWriter.Write(path, [plane], 2, 2, TiffSampleKind.Int16, TiffCompression.None, 72, BasicGeoTags, ct);
                return path;
            }

            var b1 = MakeBand("b1.tif", 100);
            var b2 = MakeBand("b2.tif", 200);
            var outDir = Directory.CreateDirectory(Path.Combine(folder, "out")).FullName;

            store.Settings.TurnedOffFields = store.Settings.TurnedOffFields.Where(f => f != "geo").ToList();
            profile.PresetIds = ["geo-stack-bands"];
            preset.Output = new() { Location = OutputLocation.CustomFolder, CustomFolder = outDir, FileNamePattern = "{name}_stacked" };

            radial.ShowForFiles(450, 400, [b1, b2]);
            var donut = radial.Window!.DonutControl;
            Assert.True(donut.HandleKey(Key.Right));
            Assert.True(donut.HandleKey(Key.Enter));
            RenderTests.Pump();

            var dialog = Assert.IsType<MergeOrderWindow>(windows.MergeOrder);
            var vm = Assert.IsType<MergeOrderViewModel>(dialog.DataContext);
            Assert.False(radial.IsVisible);
            Assert.False(vm.MergesImages);
            Assert.Equal([b1, b2], vm.OrderedFiles);

            // Reorder so b2 is first, b1 is second.
            Click(dialog, "MoveDown");
            Assert.Equal([b2, b1], vm.OrderedFiles);
            Click(dialog, cancel ? "CancelMerge" : "StartMerge");

            if (cancel)
            {
                await Task.Delay(50, ct);
                Dispatcher.UIThread.RunJobs();
                Assert.DoesNotContain(conversions.Jobs, j => !before.Contains(j.Job.Id));
                Assert.Empty(Directory.EnumerateFiles(outDir, "*.tiff"));
            }
            else
            {
                JobViewModel? started = null;
                for (var i = 0; i < 200; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    started = conversions.Jobs.FirstOrDefault(j => !before.Contains(j.Job.Id));
                    if (started?.Job.State is JobState.Completed or JobState.Failed)
                        break;
                    await Task.Delay(20, ct);
                }
                Assert.NotNull(started);
                Assert.Equal(JobState.Completed, started.Job.State);
                Assert.Equal([b2, b1], started.Job.Files.Select(f => f.SourcePath));

                var stackedPath = Assert.Single(started.Job.Outputs);
                Assert.Equal("b2_stacked.tiff", Path.GetFileName(stackedPath));
                var stacked = GeoTiff.TryReadRaw(stackedPath, ct);
                Assert.NotNull(stacked);
                Assert.Equal(2, stacked!.Bands.Length);
                Assert.Equal((short)200, BinaryPrimitives.ReadInt16LittleEndian(stacked.Bands[0].AsSpan(0, 2)));
                Assert.Equal((short)100, BinaryPrimitives.ReadInt16LittleEndian(stacked.Bands[1].AsSpan(0, 2)));
            }
        }
        finally
        {
            windows.MergeOrder?.Close();
            radial.Close(animate: false);
            profile.PresetIds = previousFront;
            store.Settings.TurnedOffFields = previousOff;
            preset.Output = previousOutput;
            Directory.Delete(folder, true);
        }
    }
}
