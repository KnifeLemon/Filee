// The before/after picture preview in "Choose the compression" (#2092): the exact size of the picture shown is the
// real encoded output, the split and zoom work for real, many files step through with arrows, and the same view opens
// from the preset editor. Screenshots are rendered for light, dark and right-to-left languages.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Conversion;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using ImageMagick;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public class AskCompressionPreviewTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Photo(string folder, string name, uint width = 1600, uint height = 1200, uint quality = 95)
    {
        using var image = new MagickImage("gradient:#C04020-#2060C0", width, height);
        image.AddNoise(NoiseType.Gaussian, 0.4);
        image.Quality = quality;
        var path = Path.Combine(folder, name);
        image.Write(path, MagickFormat.Jpeg);
        return path;
    }

    private static async Task<AskCompressionWindow> WaitForWindow(WindowService windows)
    {
        for (var i = 0; i < 400; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (windows.AskCompression is { IsVisible: true } open)
            {
                RenderTests.Pump();
                return open;
            }
            await Task.Delay(10, Ct);
        }
        throw new TimeoutException("The compression window didn't open");
    }

    private static async Task WaitForExact(AskCompressionViewModel vm)
    {
        for (var i = 0; i < 600 && (vm.ExactBytes is null || vm.IsComputingExact || vm.BeforeImage is null || vm.AfterImage is null); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10, Ct);
        }
        RenderTests.Pump();
        Assert.True(vm.ExactBytes is not null && !vm.IsComputingExact && vm.BeforeImage is not null && vm.AfterImage is not null,
            $"exact={vm.ExactBytes}, working={vm.IsComputingExact}, error={vm.ErrorText}");
    }

    private static async Task<long> RealBytes(ConversionService conversions, string photo, Preset applied)
    {
        var job = await conversions.RunAsync([photo], applied);
        Assert.NotNull(job);
        Assert.Equal(JobState.Completed, job.State);
        return new FileInfo(job.Outputs.Single()).Length;
    }

    private static void Press(Window window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        RenderTests.Pump();
    }

    /// <summary>
    /// One picture: the size on the card is the exact size the conversion writes, "Working out the exact size…" shows
    /// while a new quality is encoded, and "Compress image" never raises a JPG's own quality.
    /// </summary>
    [AvaloniaFact]
    public async Task The_shown_size_is_the_real_encoded_size_at_the_slider_quality()
    {
        TestServices.EnsureInitialized();
        var folder = Directory.CreateTempSubdirectory("filee-preview-").FullName;
        var store = AppHost.Get<UserDataStore>();
        var profile = store.Profiles.Single(p => p.Id == "images");
        var previous = profile.PresetIds;
        var preset = store.FindPreset("compress-image")!;
        var (previousOutput, previousImage) = (preset.Output, preset.Image.Clone());
        var conversions = AppHost.Get<ConversionService>();
        var radial = AppHost.Get<RadialController>();
        var windows = AppHost.Get<WindowService>();
        try
        {
            var photo = Photo(folder, "holiday.jpg");
            var sourceBytes = new FileInfo(photo).Length;
            profile.PresetIds = ["compress-image"];
            preset.Output = new() { Location = OutputLocation.CustomFolder, CustomFolder = folder, FileNamePattern = "{name}_small", OnlyIfSmaller = true };
            radial.ShowForFiles(450, 400, [photo]);
            Assert.True(radial.Window!.DonutControl.HandleKey(Key.Right));
            Assert.True(radial.Window!.DonutControl.HandleKey(Key.Enter));

            var dialog = await WaitForWindow(windows);
            var vm = Assert.IsType<AskCompressionViewModel>(dialog.DataContext);
            Assert.True(vm.IsPicturePreview);
            Assert.True(dialog.FindControl<Control>("PreviewBody")!.IsEffectivelyVisible);
            Assert.False(dialog.FindControl<Control>("CompactBody")!.IsEffectivelyVisible);
            Assert.True(dialog.FindControl<Control>("PreviewEstimateCard") is { IsEffectivelyVisible: false });
            Assert.Equal(AskedCompression.SizeText(sourceBytes), vm.BeforeLabel.Split('·').Last().Trim());
            await WaitForExact(vm);

            var applied = AskedCompression.Apply(preset, vm.Result());
            Assert.Equal(await RealBytes(conversions, photo, applied), vm.ExactBytes);
            Assert.Equal(75, vm.ExactQuality);

            vm.Quality = 25;
            Assert.True(vm.IsComputingExact);
            Assert.Equal(AppHost.Get<ILocalizer>()["compression.working"], vm.ThisPictureText);
            Assert.StartsWith("Quality 25 · …", vm.AfterLabel);
            await WaitForExact(vm);

            var appliedLow = AskedCompression.Apply(preset, vm.Result());
            Assert.Equal(await RealBytes(conversions, photo, appliedLow), vm.ExactBytes);
            Assert.True(vm.ExactBytes < new FileInfo(photo).Length);
            Assert.Contains(AskedCompression.SizeText(vm.ExactBytes.Value), vm.AfterLabel);
            Assert.Contains("%", vm.ThisPictureText);

            dialog.FindControl<Slider>("PreviewQualitySlider")!.Focus();
            Press(dialog, Key.Enter);
            Assert.False(dialog.IsVisible);
        }
        finally
        {
            windows.AskCompression?.Close();
            radial.Close(animate: false);
            profile.PresetIds = previous;
            preset.Output = previousOutput;
            preset.Image = previousImage;
            store.SaveLibrary();
            Delete(folder);
        }
    }

    private static void Delete(string folder)
    {
        for (var i = 0; i < 30; i++)
        {
            try
            {
                Directory.Delete(folder, true);
                return;
            }
            catch (IOException) when (i < 29)
            {
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>Many pictures: the arrows step through them, each gets its own exact size, the total stays an estimate.</summary>
    [AvaloniaFact]
    public async Task Many_pictures_step_through_with_arrows_and_keep_one_total_estimate()
    {
        TestServices.EnsureInitialized();
        var folder = Directory.CreateTempSubdirectory("filee-preview-many-").FullName;
        var loc = AppHost.Get<ILocalizer>();
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "compress-image");
        var first = Photo(folder, "a.jpg", 1200, 900);
        var second = Photo(folder, "b.jpg", 1800, 1200);
        using var vm = new AskCompressionViewModel(preset, [first, second],
            new FileInfo(first).Length + new FileInfo(second).Length,
            (_, _) => Task.FromResult<long?>(400_000), loc, TimeSpan.Zero,
            new CompressionPreviewOptions([first, second]));
        var dialog = new AskCompressionWindow { DataContext = vm };
        try
        {
            dialog.Show();
            await WaitForExact(vm);
            Assert.True(vm.ShowAllEstimate);
            Assert.Equal("About 400 KB", vm.EstimateText.Split('(')[0].TrimEnd());
            Assert.Equal(loc.Format("compression.counter", 1, 2), vm.CounterText);
            Assert.False(vm.CanGoPrev);
            Assert.True(vm.CanGoNext);
            var firstBytes = vm.ExactBytes!.Value;
            Assert.StartsWith("Original · ", vm.BeforeLabel);

            vm.NextCommand.Execute(null);
            Assert.Equal(1, vm.CurrentIndex);
            await WaitForExact(vm);
            Assert.NotEqual(firstBytes, vm.ExactBytes!.Value);
            Assert.Equal(loc.Format("compression.counter", 2, 2), vm.CounterText);
            Assert.False(vm.CanGoNext);
            Assert.True(vm.CanGoPrev);

            vm.PrevCommand.Execute(null);
            Assert.Equal(0, vm.CurrentIndex);
            await WaitForExact(vm);
            Assert.Equal(firstBytes, vm.ExactBytes);
        }
        finally
        {
            dialog.Close();
            Directory.Delete(folder, true);
        }
    }

    /// <summary>
    /// Split by mouse or arrow keys, Fit / 100 % / 200 % zoom with pan, and Before / Split / After all act on the
    /// linked pair of pictures.
    /// </summary>
    [AvaloniaFact]
    public async Task Split_zoom_pan_and_compare_modes_work()
    {
        TestServices.EnsureInitialized();
        var folder = Directory.CreateTempSubdirectory("filee-preview-zoom-").FullName;
        var loc = AppHost.Get<ILocalizer>();
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "compress-image");
        var photo = Photo(folder, "holiday.jpg", 2400, 1800);
        using var vm = new AskCompressionViewModel(preset, [photo], new FileInfo(photo).Length,
            (_, _) => Task.FromResult<long?>(null), loc, TimeSpan.Zero, new CompressionPreviewOptions([photo]));
        var dialog = new AskCompressionWindow { DataContext = vm };
        try
        {
            dialog.Show();
            await WaitForExact(vm);
            RenderTests.Pump();
            var compare = dialog.FindControl<CompareView>("Compare")!;
            RenderTests.Pump();
            var picture = compare.PreviewPicture;
            var area = compare.PreviewAreaPanel;
            Assert.True(picture.Bounds.Width > 0);

            // Drag across the middle of the picture.
            Point On(double fx, double fy) => picture.TranslatePoint(
                new Point(picture.Bounds.Width * fx, picture.Bounds.Height * fy), dialog)!.Value;
            dialog.MouseDown(On(0.5, 0.5), MouseButton.Left);
            dialog.MouseMove(On(0.3, 0.5));
            dialog.MouseUp(On(0.3, 0.5), MouseButton.Left);
            Assert.InRange(vm.SplitPosition, 0.28, 0.32);

            // Arrow keys move the split when the compare area has focus.
            area.Focus();
            var beforeKey = vm.SplitPosition;
            dialog.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.None, null);
            Assert.True(vm.SplitPosition > beforeKey);

            var fitSize = vm.BeforeImage!.PixelSize;
            vm.Zoom = CompareZoom.Hundred;
            for (var i = 0; i < 200 && vm.BeforeImage!.PixelSize == fitSize; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10, Ct);
            }
            Assert.NotEqual(fitSize, vm.BeforeImage!.PixelSize);
            var zoomed = vm.BeforeImage!.PixelSize;
            vm.Pan(new Vector(60, 0));
            for (var i = 0; i < 200 && vm.BeforeImage!.PixelSize == zoomed; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10, Ct);
            }
            vm.Zoom = CompareZoom.TwoHundred;
            vm.Compare = RawCompare.After;
            RenderTests.Pump();
            Assert.False(compare.FindControl<Image>("BeforePicture")!.IsVisible);
            Assert.True(compare.FindControl<Image>("AfterPicture")!.IsVisible);
            vm.Compare = RawCompare.Before;
            RenderTests.Pump();
            Assert.True(compare.FindControl<Image>("BeforePicture")!.IsVisible);
            Assert.False(compare.FindControl<Image>("AfterPicture")!.IsVisible);
        }
        finally
        {
            dialog.Close();
            Directory.Delete(folder, true);
        }
    }

    public static TheoryData<string, bool> Looks => new()
    {
        { "en", false }, { "en", true }, { "de", true }, { "ja", false }, { "zh-CN", true }, { "ar", false },
    };

    /// <summary>The preview window fits light, dark, long languages and right-to-left, without ever mirroring the picture.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Looks))]
    public async Task The_preview_window_fits_in_every_look(string language, bool dark)
    {
        TestServices.EnsureInitialized(language);
        var theme = AppHost.Get<ThemeService>();
        theme.Apply(new ThemeSettings { Mode = dark ? ThemeMode.Dark : ThemeMode.Light }, language);
        var loc = AppHost.Get<ILocalizer>();
        var folder = Directory.CreateTempSubdirectory("filee-preview-look-").FullName;
        try
        {
            var photo = Photo(folder, "DSC_4213.jpg", 1600, 1200);
            var preset = BuiltInData.CreatePresets().Single(p => p.Id == "compress-image");
            using var vm = new AskCompressionViewModel(preset, [photo], new FileInfo(photo).Length,
                (_, _) => Task.FromResult<long?>(null), loc, TimeSpan.Zero, new CompressionPreviewOptions([photo]));
            var dialog = new AskCompressionWindow { DataContext = vm };
            try
            {
                dialog.Show();
                await WaitForExact(vm);
                Rect Box(Control control) => new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(dialog)!.Value);
                var bounds = new Rect(dialog.Bounds.Size);
                foreach (var name in new[] { "Compare", "PreviewFilesText", "PreviewSizeNow", "PreviewQualitySlider", "ExactText", "ExactHint", "PreviewRememberChoice", "StartCompression", "CancelCompression" })
                {
                    var control = dialog.FindControl<Control>(name)!;
                    var box = Box(control);
                    Assert.True(box.Width > 0 && bounds.Contains(box), $"{name} {box} outside {bounds}");
                }
                var compare = dialog.FindControl<CompareView>("Compare")!;
                var beforeTag = Box(compare.FindControl<Border>("BeforeTag")!);
                var afterTag = Box(compare.FindControl<Border>("AfterTag")!);
                Assert.True(beforeTag.Left < afterTag.Left, "Before must stay on the left of the picture even in RTL");
                RenderTests.Save(dialog, $"issue-2092-{language}-{(dark ? "dark" : "light")}.png");
            }
            finally
            {
                dialog.Close();
            }
        }
        finally
        {
            theme.Apply(new ThemeSettings(), language);
            Directory.Delete(folder, true);
        }
    }

    /// <summary>The preset editor's "Adjust with a preview…" uses the same view and brings the chosen quality back.</summary>
    [AvaloniaFact]
    public void The_preset_editor_opens_the_same_preview()
    {
        TestServices.EnsureInitialized();
        var loc = AppHost.Get<ILocalizer>();
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "compress-image");
        var vm = new PresetEditorViewModel(preset, loc);
        Assert.True(vm.ShowQualityPreview);
        var editor = new PresetEditorWindow { DataContext = vm };
        try
        {
            editor.Show();
            RenderTests.Pump();
            Assert.True(editor.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "AdjustQualityPreview").IsEffectivelyVisible);
        }
        finally
        {
            editor.Close();
        }
        var copy = vm.ForQualityPreview();
        Assert.Equal(preset.Image.Quality, copy.Image.Quality);
        vm.Quality = 42;
        Assert.Equal(42, vm.ForQualityPreview().Image.Quality);
        Assert.Equal(75, preset.Image.Quality); // previewing did not alter the editor's preset
    }
}
