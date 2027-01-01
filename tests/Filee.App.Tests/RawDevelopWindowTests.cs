// "Develop RAW" (#1551): opened from the donut by a preset that adjusts each picture (the RAWs go to the window, other
// files convert at once), the preview developed live (before and after, the latest settings shown), one set of settings
// for all pictures or one each, Save converting with them, Skip, Esc, a RAW that can't be read, Save to preset; opened
// from the preset editor's Camera RAW card (Use these settings goes back to the editor); the card itself.

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Conversion;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Core.Web;
using Filee.Engines.Tests;
using ImageMagick;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public sealed class RawDevelopWindowTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("filee-raw-develop-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Dng(string name, int width = 120, int height = 80)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, GraphicsBuilders.LinearDng(width, height, 1));
        return path;
    }

    private string Png(string name)
    {
        var path = Path.Combine(_folder, name);
        using var image = new MagickImage(new MagickColor(100, 120, 140), 40, 30);
        image.Write(path, MagickFormat.Png);
        return path;
    }

    private static Preset Preset(RawDevelopOptions? raw = null) => new()
    {
        Id = "raw-test",
        Name = "RAW to JPG",
        TargetFormat = "jpg",
        Image = new ImageOptions { Raw = raw, AdjustEachRaw = true },
    };

    internal static void Wait(Func<bool> done, int seconds = 10)
    {
        for (var i = 0; i < seconds * 200 && !done(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        Assert.True(done());
    }

    /// <summary>The mean of a bitmap's colour channels, 0 to 255.</summary>
    internal static double Mean(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        var stride = size.Width * 4;
        var buffer = Marshal.AllocHGlobal(stride * size.Height);
        try
        {
            bitmap.CopyPixels(new PixelRect(size), buffer, stride * size.Height, stride);
            var bytes = new byte[stride * size.Height];
            Marshal.Copy(buffer, bytes, 0, bytes.Length);
            return Enumerable.Range(0, bytes.Length).Where(i => i % 4 != 3).Average(i => (double)bytes[i]);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static double Mean(string path)
    {
        using var image = new MagickImage(path);
        return image.GetPixels().ToByteArray(PixelMapping.RGB)!.Average(v => (double)v);
    }

    private (RawDevelopWindow Window, RawDevelopViewModel Vm) OpenOn(IReadOnlyList<string> files, Preset preset, Action<string, Preset> export)
    {
        TestServices.EnsureInitialized();
        var vm = new RawDevelopViewModel(files, preset, AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), export);
        var window = new RawDevelopWindow { DataContext = vm, Width = 1180, Height = 780 };
        window.Show();
        Wait(() => !vm.IsReading || vm.IsFinished);
        RenderTests.Pump();
        return (window, vm);
    }

    private static void Press(Window window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        if (window.IsVisible)
            window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
        RenderTests.Pump();
    }

    /// <summary>
    /// A RAW and a PNG dropped on a preset that adjusts each picture: the window opens on the RAW alone and the PNG
    /// converts at once; Enter converts the RAW with the settings chosen (darker at −1 EV than without), Esc converts
    /// nothing.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dropping_RAWs_opens_Develop_RAW_and_converts_the_other_files_at_once(bool cancel)
    {
        TestServices.EnsureInitialized();
        var store = AppHost.Get<UserDataStore>();
        var profile = store.Profiles.Single(p => p.Id == "images");
        var previous = profile.PresetIds;
        var preset = Preset();
        preset.Output = new() { Location = OutputLocation.CustomFolder, CustomFolder = _folder };
        store.Presets.Add(preset);
        var conversions = AppHost.Get<ConversionService>();
        var before = conversions.Jobs.Select(j => j.Job.Id).ToHashSet();
        var radial = AppHost.Get<RadialController>();
        var windows = AppHost.Get<WindowService>();
        try
        {
            var raw = Dng("shot.dng");
            var photo = Png("photo.png");
            profile.PresetIds = ["raw-test"];
            radial.ShowForFiles(450, 400, [raw, photo]);
            Assert.True(radial.Window!.DonutControl.HandleKey(Key.Right));
            Assert.True(radial.Window.DonutControl.HandleKey(Key.Enter));

            Wait(() => windows.RawDevelopWindow is { IsVisible: true });
            var window = windows.RawDevelopWindow!;
            var vm = Assert.IsType<RawDevelopViewModel>(window.DataContext);
            Assert.Equal(("shot.dng", false), (vm.CurrentFileName, vm.HasMultipleFiles));
            // The PNG converts at once; nothing of the RAW yet.
            Wait(() => conversions.Jobs.Any(j => !before.Contains(j.Job.Id) && j.Job.State == JobState.Completed));
            var started = conversions.Jobs.Where(j => !before.Contains(j.Job.Id)).ToList();
            Assert.Equal(["photo.png"], started.SelectMany(j => j.Job.Sources).Select(Path.GetFileName));

            Wait(() => !vm.IsReading);
            vm.Slider("raw.exposure").Value = -1;
            Wait(() => !vm.IsReading);
            Press(window, cancel ? Avalonia.Input.Key.Escape : Avalonia.Input.Key.Enter);
            Assert.False(window.IsVisible);
            if (cancel)
            {
                await Task.Delay(100, Ct);
                Dispatcher.UIThread.RunJobs();
                Assert.Single(conversions.Jobs, j => !before.Contains(j.Job.Id));
                return;
            }

            Wait(() => conversions.Jobs.Count(j => !before.Contains(j.Job.Id) && j.Job.State is JobState.Completed or JobState.Failed) == 2);
            var job = conversions.Jobs.Single(j => !before.Contains(j.Job.Id) && j.Job.Sources.Contains(raw)).Job;
            Assert.Equal(JobState.Completed, job.State);
            var plain = conversions.Start([raw], AskedRaw.Apply(preset, new RawDevelopOptions()))!;
            Wait(() => plain.Job.State is JobState.Completed or JobState.Failed);
            Assert.True(Mean(job.Outputs.Single()) < Mean(plain.Job.Outputs.Single()) - 10);
            // The saved preset still asks, and still has no settings of its own.
            Assert.Equal((true, 0.0), (preset.Image.AdjustEachRaw, preset.Image.RawSettings.Exposure));
        }
        finally
        {
            windows.RawDevelopWindow?.Close();
            radial.Close(animate: false);
            profile.PresetIds = previous;
            store.Presets.Remove(preset);
        }
    }

    /// <summary>
    /// The drop as the donut gave it: a donut opened for the Home page is told of every job, the RAW's too, when it is
    /// saved in the window.
    /// </summary>
    [AvaloniaFact]
    public void The_donut_is_told_of_the_RAW_s_job_too()
    {
        TestServices.EnsureInitialized();
        var store = AppHost.Get<UserDataStore>();
        var profile = store.Profiles.Single(p => p.Id == "images");
        var previous = profile.PresetIds;
        var preset = Preset();
        preset.Output = new() { Location = OutputLocation.CustomFolder, CustomFolder = _folder };
        store.Presets.Add(preset);
        var radial = AppHost.Get<RadialController>();
        var windows = AppHost.Get<WindowService>();
        var told = new List<ConversionJob>();
        try
        {
            var raw = Dng("shot.dng");
            profile.PresetIds = ["raw-test"];
            radial.ShowForFiles(450, 400, [raw, Png("photo.png")], onJob: told.Add);
            Assert.True(radial.Window!.DonutControl.HandleKey(Key.Right));
            Assert.True(radial.Window.DonutControl.HandleKey(Key.Enter));
            Wait(() => windows.RawDevelopWindow is { IsVisible: true });
            var window = windows.RawDevelopWindow!;
            var vm = (RawDevelopViewModel)window.DataContext!;
            Wait(() => !vm.IsReading);
            Press(window, Avalonia.Input.Key.Enter);
            Wait(() => told.Count == 2);
            Assert.Equal(["photo.png", "shot.dng"], told.SelectMany(j => j.Sources).Select(Path.GetFileName).Order());
        }
        finally
        {
            windows.RawDevelopWindow?.Close();
            radial.Close(animate: false);
            profile.PresetIds = previous;
            store.Presets.Remove(preset);
        }
    }

    /// <summary>
    /// From the Home page's list, each job takes its own files' cards: a picture that converts at once doesn't take the
    /// RAW still open in Develop RAW with it, and the RAW's card leaves when its own job completes.
    /// </summary>
    [AvaloniaFact]
    public void The_Home_list_keeps_a_RAW_until_its_own_job_completes()
    {
        TestServices.EnsureInitialized();
        var store = AppHost.Get<UserDataStore>();
        var profile = store.Profiles.Single(p => p.Id == "images");
        var previous = profile.PresetIds;
        var preset = Preset();
        preset.Output = new() { Location = OutputLocation.CustomFolder, CustomFolder = _folder };
        store.Presets.Add(preset);
        var radial = AppHost.Get<RadialController>();
        var windows = AppHost.Get<WindowService>();
        var staged = AppHost.Get<StagedFiles>();
        var conversions = AppHost.Get<ConversionService>();
        var before = conversions.Jobs.Select(j => j.Job.Id).ToHashSet();
        try
        {
            var raw = Dng("shot.dng");
            staged.Clear();
            staged.Add([raw, Png("photo.png")]);
            staged.MarkSent([.. staged.Cards]);
            profile.PresetIds = ["raw-test"];
            radial.ShowForFiles(450, 400, staged.Paths, keepOrder: true, onJob: staged.ConversionStarted);
            Assert.True(radial.Window!.DonutControl.HandleKey(Key.Right));
            Assert.True(radial.Window.DonutControl.HandleKey(Key.Enter));
            Wait(() => windows.RawDevelopWindow is { IsVisible: true });
            Wait(() => conversions.Jobs.Any(j => !before.Contains(j.Job.Id) && j.Job.State == JobState.Completed), 30);
            Wait(() => staged.Cards.Count == 1);
            Assert.Equal(raw, staged.Cards.Single().Path);

            var vm = (RawDevelopViewModel)windows.RawDevelopWindow!.DataContext!;
            Wait(() => !vm.IsReading);
            Press(windows.RawDevelopWindow!, Avalonia.Input.Key.Enter);
            Wait(() => staged.Cards.Count == 0, 30);
        }
        finally
        {
            windows.RawDevelopWindow?.Close();
            radial.Close(animate: false);
            staged.Clear();
            profile.PresetIds = previous;
            store.Presets.Remove(preset);
        }
    }

    /// <summary>
    /// Results that go on the clipboard are one batch: each picture saved in the window would replace the last, so the
    /// drop converts at once with the preset's settings, as files from a browser do.
    /// </summary>
    [AvaloniaFact]
    public void Results_for_the_clipboard_convert_at_once()
    {
        TestServices.EnsureInitialized();
        var store = AppHost.Get<UserDataStore>();
        var profile = store.Profiles.Single(p => p.Id == "images");
        var previous = profile.PresetIds;
        var preset = Preset(new RawDevelopOptions { Exposure = -1 });
        preset.Output = new() { Location = OutputLocation.CustomFolder, CustomFolder = _folder };
        store.Presets.Add(preset);
        var radial = AppHost.Get<RadialController>();
        var windows = AppHost.Get<WindowService>();
        var told = new List<ConversionJob>();
        try
        {
            profile.PresetIds = ["raw-test"];
            radial.ShowForFiles(450, 400, [Dng("shot.dng"), Png("photo.png")], toClipboard: true, onJob: told.Add);
            Assert.True(radial.Window!.DonutControl.HandleKey(Key.Right));
            Assert.True(radial.Window.DonutControl.HandleKey(Key.Enter));
            Wait(() => told.Count == 1);
            Assert.Null(windows.RawDevelopWindow);
            Assert.Equal(["photo.png", "shot.dng"], told[0].Sources.Select(Path.GetFileName).Order());
            Assert.Equal(-1, told[0].Preset.Image.Raw!.Exposure);
        }
        finally
        {
            windows.RawDevelopWindow?.Close();
            radial.Close(animate: false);
            profile.PresetIds = previous;
            store.Presets.Remove(preset);
        }
    }

    /// <summary>
    /// Files from a browser aren't adjusted one by one, after "Choose the compression" too: they convert with the
    /// preset's settings.
    /// </summary>
    [AvaloniaFact]
    public async Task A_RAW_from_a_browser_gets_no_window_after_the_compression_window()
    {
        TestServices.EnsureInitialized();
        var store = AppHost.Get<UserDataStore>();
        var profile = store.Profiles.Single(p => p.Id == "images");
        var previous = profile.PresetIds;
        var preset = Preset();
        preset.AskCompression = true;
        preset.Output = new() { Location = OutputLocation.CustomFolder, CustomFolder = _folder };
        store.Presets.Add(preset);
        var conversions = AppHost.Get<ConversionService>();
        var before = conversions.Jobs.Select(j => j.Job.Id).ToHashSet();
        var radial = AppHost.Get<RadialController>();
        var windows = AppHost.Get<WindowService>();
        var drop = new WebDrop([WebDropItem.FromBytes("shot.dng", File.ReadAllBytes(Dng("shot.dng")))], WebDrop.DefaultWorkRoot);
        try
        {
            profile.PresetIds = ["raw-test"];
            radial.ShowForFiles(450, 400, drop.Placeholders, web: drop);
            Assert.True(radial.Window!.DonutControl.HandleKey(Key.Right));
            Assert.True(radial.Window.DonutControl.HandleKey(Key.Enter));
            Wait(() => windows.AskCompression is { IsVisible: true });
            var compression = windows.AskCompression!;
            await Task.Delay(50, Ct);
            Press(compression, Avalonia.Input.Key.Enter);
            Wait(() => conversions.Jobs.Any(j => !before.Contains(j.Job.Id)));
            Assert.Null(windows.RawDevelopWindow);
        }
        finally
        {
            windows.AskCompression?.Close();
            windows.RawDevelopWindow?.Close();
            radial.Close(animate: false);
            profile.PresetIds = previous;
            store.Presets.Remove(preset);
        }
    }

    /// <summary>
    /// "Ask every time" where to save: the save dialog comes first, once for the drop, as after "Choose the
    /// compression"; cancelling it (as a headless test always does) opens no window and converts nothing.
    /// </summary>
    [AvaloniaFact]
    public async Task The_save_dialog_comes_before_the_window()
    {
        TestServices.EnsureInitialized();
        var store = AppHost.Get<UserDataStore>();
        var profile = store.Profiles.Single(p => p.Id == "images");
        var previous = profile.PresetIds;
        var preset = Preset();
        preset.Output = new() { Location = OutputLocation.CustomFolder, CustomFolder = _folder, AskEveryTime = true };
        store.Presets.Add(preset);
        var conversions = AppHost.Get<ConversionService>();
        var before = conversions.Jobs.Select(j => j.Job.Id).ToHashSet();
        var radial = AppHost.Get<RadialController>();
        var windows = AppHost.Get<WindowService>();
        try
        {
            profile.PresetIds = ["raw-test"];
            radial.ShowForFiles(450, 400, [Dng("shot.dng"), Png("photo.png")]);
            Assert.True(radial.Window!.DonutControl.HandleKey(Key.Right));
            Assert.True(radial.Window.DonutControl.HandleKey(Key.Enter));
            for (var i = 0; i < 50; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10, Ct);
            }
            Assert.Null(windows.RawDevelopWindow);
            Assert.DoesNotContain(conversions.Jobs, j => !before.Contains(j.Job.Id));
        }
        finally
        {
            windows.RawDevelopWindow?.Close();
            radial.Close(animate: false);
            profile.PresetIds = previous;
            store.Presets.Remove(preset);
        }
    }

    /// <summary>
    /// "Ask every time" for the compression too: its window comes first, for the whole drop, then "Develop RAW" on the
    /// RAW, which converts at the quality chosen there. Neither ask is lost to the other.
    /// </summary>
    [AvaloniaFact]
    public async Task The_compression_window_comes_first_then_Develop_RAW()
    {
        TestServices.EnsureInitialized();
        var store = AppHost.Get<UserDataStore>();
        var profile = store.Profiles.Single(p => p.Id == "images");
        var previous = profile.PresetIds;
        var preset = Preset();
        preset.AskCompression = true;
        preset.Output = new() { Location = OutputLocation.CustomFolder, CustomFolder = _folder };
        store.Presets.Add(preset);
        var conversions = AppHost.Get<ConversionService>();
        var before = conversions.Jobs.Select(j => j.Job.Id).ToHashSet();
        var radial = AppHost.Get<RadialController>();
        var windows = AppHost.Get<WindowService>();
        try
        {
            profile.PresetIds = ["raw-test"];
            radial.ShowForFiles(450, 400, [Dng("shot.dng")]);
            Assert.True(radial.Window!.DonutControl.HandleKey(Key.Right));
            Assert.True(radial.Window.DonutControl.HandleKey(Key.Enter));
            Wait(() => windows.AskCompression is { IsVisible: true });
            var compression = windows.AskCompression!;
            ((AskCompressionViewModel)compression.DataContext!).Quality = 40;
            await Task.Delay(50, Ct);
            Press(compression, Avalonia.Input.Key.Enter);

            Wait(() => windows.RawDevelopWindow is { IsVisible: true });
            var window = windows.RawDevelopWindow!;
            var vm = (RawDevelopViewModel)window.DataContext!;
            Wait(() => !vm.IsReading);
            Assert.DoesNotContain(conversions.Jobs, j => !before.Contains(j.Job.Id));
            Press(window, Avalonia.Input.Key.Enter);
            Wait(() => conversions.Jobs.Any(j => !before.Contains(j.Job.Id)));
            Assert.Equal(40, conversions.Jobs.Single(j => !before.Contains(j.Job.Id)).Job.Preset.Image.Quality);
        }
        finally
        {
            windows.AskCompression?.Close();
            windows.RawDevelopWindow?.Close();
            radial.Close(animate: false);
            profile.PresetIds = previous;
            store.Presets.Remove(preset);
        }
    }

    /// <summary>
    /// "Choose pages" too: a PDF dropped with a RAW on a picture preset asks for its pages first, then "Develop RAW"
    /// opens on the RAW. Neither ask is lost to the other.
    /// </summary>
    [AvaloniaFact]
    public void The_pages_window_comes_first_then_Develop_RAW()
    {
        TestServices.EnsureInitialized();
        var store = AppHost.Get<UserDataStore>();
        // A PDF and a picture together open the donut of another profile: the preset is on every one.
        var previous = store.Profiles.ToDictionary(p => p, p => p.PresetIds);
        var preset = Preset();
        preset.Pdf.AskPageRange = true;
        preset.Output = new() { Location = OutputLocation.CustomFolder, CustomFolder = _folder };
        store.Presets.Add(preset);
        var radial = AppHost.Get<RadialController>();
        var windows = AppHost.Get<WindowService>();
        try
        {
            var pdf = Path.Combine(_folder, "book.pdf");
            using (var document = new PdfSharp.Pdf.PdfDocument())
            {
                document.AddPage();
                document.Save(pdf);
            }
            foreach (var profile in store.Profiles)
                profile.PresetIds = ["raw-test"];
            radial.ShowForFiles(450, 400, [Dng("shot.dng"), pdf]);
            Assert.True(radial.Window!.DonutControl.HandleKey(Key.Right));
            Assert.True(radial.Window.DonutControl.HandleKey(Key.Enter));
            Wait(() => windows.AskPages is { IsVisible: true });
            Assert.Null(windows.RawDevelopWindow);
            Press(windows.AskPages!, Avalonia.Input.Key.Enter);
            Wait(() => windows.RawDevelopWindow is { IsVisible: true });
            Assert.Equal("shot.dng", ((RawDevelopViewModel)windows.RawDevelopWindow!.DataContext!).CurrentFileName);
        }
        finally
        {
            windows.AskPages?.Close();
            windows.RawDevelopWindow?.Close();
            radial.Close(animate: false);
            foreach (var (profile, ids) in previous)
                profile.PresetIds = ids;
            store.Presets.Remove(preset);
        }
    }

    /// <summary>
    /// As in "Add background": the arrows go along a row of choices (Before / Split / After, the picture, the white
    /// balance) and choose, round and round; Enter still saves.
    /// </summary>
    [AvaloniaFact]
    public void The_arrows_go_along_a_row_of_choices()
    {
        var saved = new List<string>();
        var (window, vm) = OpenOn([Dng("shot.dng")], Preset(), (path, _) => saved.Add(path));
        try
        {
            window.CompareArea.FindControl<RadioButton>("SplitChoice")!.Focus(NavigationMethod.Tab);
            Press(window, Avalonia.Input.Key.Right);
            Assert.Equal(RawCompare.After, vm.Compare);
            Press(window, Avalonia.Input.Key.Right);
            Assert.Equal(RawCompare.Before, vm.Compare);
            Press(window, Avalonia.Input.Key.Left);
            Assert.Equal(RawCompare.After, vm.Compare);

            vm.IsAutoWhiteBalance = true;
            Wait(() => !vm.IsReading);
            window.FindControl<RadioButton>("AutoWhiteBalanceChoice")!.Focus(NavigationMethod.Tab);
            Press(window, Avalonia.Input.Key.Left);
            Assert.False(vm.IsAutoWhiteBalance);
            Wait(() => !vm.IsReading);

            // An open list (the demosaicing) keeps its own keys: Esc closes the list, not the window.
            var demosaic = window.GetVisualDescendants().OfType<ComboBox>().Single();
            demosaic.Focus(NavigationMethod.Tab);
            demosaic.IsDropDownOpen = true;
            RenderTests.Pump();
            Press(window, Avalonia.Input.Key.Escape);
            Assert.True(window.IsVisible);
            Assert.False(demosaic.IsDropDownOpen);

            Assert.Empty(saved);
            Press(window, Avalonia.Input.Key.Enter);
            Assert.Single(saved);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// The RAW is read again only for what LibRaw is told: going back to what it was first read with reads nothing, nor
    /// does asking again for a camera JPEG the file hasn't got. A list cleared some other way keeps its choice.
    /// </summary>
    [AvaloniaFact]
    public void Going_back_reads_the_RAW_no_more()
    {
        TestServices.EnsureInitialized();
        var reads = new List<RawDevelopOptions>();
        var vm = new RawDevelopViewModel([Dng("shot.dng")], Preset(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), (_, _) => { },
            decode: (path, options) =>
            {
                lock (reads)
                    reads.Add(options.Clone());
                return Filee.Engines.Magick.RawPreview.Decode(path, options, 200);
            });
        try
        {
            // Each change ends on a new picture, read or not.
            void Settle(Action change, int count)
            {
                var shown = vm.AfterImage;
                change();
                Wait(() => !vm.IsReading && vm.AfterImage != shown);
                Assert.Equal(count, reads.Count);
            }
            Wait(() => !vm.IsReading && vm.AfterImage is not null);
            Assert.Single(reads);
            Settle(() => vm.IsAutoWhiteBalance = true, 2);
            Settle(() => vm.IsAutoWhiteBalance = false, 2);
            Settle(() => vm.IsAutoWhiteBalance = true, 2);
            Settle(() => vm.IsAutoWhiteBalance = false, 2);
            Settle(() => vm.IsCameraJpeg = true, 3);
            Assert.True(vm.CameraJpegMissing);
            Settle(() => vm.IsCameraJpeg = false, 3);
            Settle(() => vm.IsCameraJpeg = true, 3);
            Assert.True(vm.CameraJpegMissing);
            // Without a camera JPEG, Auto is the RAW with Auto, read already.
            Settle(() => vm.IsAutoWhiteBalance = true, 3);
            Settle(() => vm.IsCameraJpeg = false, 3);
            Settle(() => vm.IsAutoWhiteBalance = false, 3);

            var dht = vm.DemosaicMethods.Single(m => m.Value == RawDemosaic.Dht);
            Settle(() => vm.Demosaic = dht, 4);
            vm.Demosaic = null!;
            Assert.Same(dht, vm.Demosaic);
            Assert.Equal(RawDemosaic.Dht, vm.Current.Demosaic);
        }
        finally
        {
            vm.Dispose();
        }
    }

    /// <summary>
    /// A file whose settings need a second read (here auto white balance) is read as before and with the settings one
    /// after the other, never both at once: each is a full-size decode, and a 100 MP RAW read twice at once would hold
    /// about twice the memory (KnifeLemon's review of #2069).
    /// </summary>
    [AvaloniaFact]
    public void The_two_reads_of_a_file_run_one_after_the_other()
    {
        TestServices.EnsureInitialized();
        var (running, most, reads) = (0, 0, 0);
        var vm = new RawDevelopViewModel([Dng("shot.dng")], Preset(new RawDevelopOptions { WhiteBalance = RawWhiteBalance.Auto }),
            AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), (_, _) => { },
            decode: (path, options) =>
            {
                var now = Interlocked.Increment(ref running);
                InterlockedMax(ref most, now);
                try
                {
                    Thread.Sleep(300);
                    return Filee.Engines.Magick.RawPreview.Decode(path, options, 200);
                }
                finally
                {
                    Interlocked.Decrement(ref running);
                    Interlocked.Increment(ref reads);
                }
            });
        try
        {
            Wait(() => !vm.IsReading && vm.AfterImage is not null && vm.BeforeImage is not null);
            Assert.Equal(2, Volatile.Read(ref reads));
            Assert.Equal(1, Volatile.Read(ref most));
        }
        finally
        {
            vm.Dispose();
        }

        static void InterlockedMax(ref int target, int value)
        {
            int seen;
            while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
            {
            }
        }
    }

    /// <summary>
    /// "Save to preset" that can't write the library says so in the words the Presets page uses, and leaves the preset
    /// as it was, so a later save of anything else doesn't write the settings after all.
    /// </summary>
    [AvaloniaFact]
    public void Save_to_preset_that_can_t_be_written_says_so_and_changes_nothing()
    {
        TestServices.EnsureInitialized();
        var loc = AppHost.Get<ILocalizer>();
        var folder = Directory.CreateTempSubdirectory("filee-raw-library-").FullName;
        var store = new UserDataStore(folder);
        var preset = Preset();
        store.Presets.Add(preset);
        Directory.CreateDirectory(Path.Combine(folder, "presets.json.tmp")); // writing the library fails
        var vm = new RawDevelopViewModel([Dng("shot.dng")], preset, loc, store, (_, _) => { });
        var window = new RawDevelopWindow { DataContext = vm };
        window.Show();
        try
        {
            Wait(() => !vm.IsReading);
            vm.Slider("raw.saturation").Value = 25;
            vm.SaveToPresetCommand.Execute(null);
            Assert.StartsWith(loc.Format("presets.save_failed", "")[..10], vm.StatusNotice);
            Assert.True(vm.StatusIsProblem); // shown as a problem, as Add background's
            Assert.NotEqual(loc["error.conversion_failed"], vm.StatusNotice);
            Assert.Equal(0, preset.Image.RawSettings.Saturation);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, true);
        }
    }

    /// <summary>
    /// A preset that doesn't adjust each picture converts a dropped RAW at once, with its settings (−1 EV: darker than
    /// the RAW converted without them).
    /// </summary>
    [AvaloniaFact]
    public void Without_adjusting_each_a_RAW_converts_at_once()
    {
        TestServices.EnsureInitialized();
        var store = AppHost.Get<UserDataStore>();
        var profile = store.Profiles.Single(p => p.Id == "images");
        var previous = profile.PresetIds;
        var preset = Preset(new RawDevelopOptions { Exposure = -1 });
        preset.Image.AdjustEachRaw = false;
        preset.Output = new() { Location = OutputLocation.CustomFolder, CustomFolder = _folder };
        store.Presets.Add(preset);
        var conversions = AppHost.Get<ConversionService>();
        var before = conversions.Jobs.Select(j => j.Job.Id).ToHashSet();
        var radial = AppHost.Get<RadialController>();
        var windows = AppHost.Get<WindowService>();
        try
        {
            profile.PresetIds = ["raw-test"];
            var raw = Dng("shot.dng");
            radial.ShowForFiles(450, 400, [raw]);
            Assert.True(radial.Window!.DonutControl.HandleKey(Key.Right));
            Assert.True(radial.Window.DonutControl.HandleKey(Key.Enter));
            Wait(() => conversions.Jobs.Any(j => !before.Contains(j.Job.Id) && j.Job.State is JobState.Completed or JobState.Failed));
            Assert.Null(windows.RawDevelopWindow);
            var job = conversions.Jobs.Single(j => !before.Contains(j.Job.Id)).Job;
            Assert.Equal(JobState.Completed, job.State);
            var plain = Path.Combine(_folder, "plain.jpg");
            using (var images = Filee.Engines.Magick.ImageReader.Read(raw, "raw", new Preset { TargetFormat = "jpg" }))
                images[0].Write(plain, MagickFormat.Jpeg);
            Assert.True(Mean(job.Outputs.Single()) < Mean(plain) - 10);
        }
        finally
        {
            radial.Close(animate: false);
            profile.PresetIds = previous;
            store.Presets.Remove(preset);
        }
    }

    /// <summary>
    /// A slider develops the preview at once (darker after, before as it was); turning white balance to Auto reads the
    /// RAW again. Several changes in a row show the last.
    /// </summary>
    [AvaloniaFact]
    public void The_preview_follows_the_sliders()
    {
        var (window, vm) = OpenOn([Dng("shot.dng")], Preset(), (_, _) => { });
        try
        {
            var before = Mean(vm.BeforeImage!);
            Assert.Equal(before, Mean(vm.AfterImage!), 1);
            vm.Slider("raw.exposure").Value = 1;
            vm.Slider("raw.exposure").Value = 0.5;
            vm.Slider("raw.exposure").Value = -1;
            Wait(() => !vm.IsReading && vm.AfterImage is not null);
            Wait(() => Mean(vm.AfterImage!) < before - 10);
            Assert.Equal(before, Mean(vm.BeforeImage!), 1);
            using (new RenderTests.CultureScope("en-US"))
                Assert.Equal("−1.00 EV", vm.Slider("raw.exposure").Text);
            using (new RenderTests.CultureScope("de-DE")) // the regional format's decimal comma
                Assert.Equal("−1,00 EV", vm.Slider("raw.exposure").Text);

            vm.IsAutoWhiteBalance = true;
            Assert.True(vm.IsReading);
            Wait(() => !vm.IsReading);
            Assert.Equal(RawWhiteBalance.Auto, vm.Current.WhiteBalance);
            Assert.True(vm.SaveCommand.CanExecute(null));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// Save waits for the picture: while the RAW is read for the settings chosen it can't be pressed (nor Enter), so
    /// nothing converts with settings never shown.
    /// </summary>
    [AvaloniaFact]
    public void Save_waits_while_the_RAW_is_read()
    {
        TestServices.EnsureInitialized();
        var saved = new List<string>();
        using var gate = new ManualResetEventSlim(true);
        var vm = new RawDevelopViewModel([Dng("shot.dng")], Preset(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(),
            (path, _) => saved.Add(path), decode: (path, options) =>
            {
                gate.Wait(TimeSpan.FromSeconds(10));
                return Filee.Engines.Magick.RawPreview.Decode(path, options, 200);
            });
        var window = new RawDevelopWindow { DataContext = vm, Width = 1180, Height = 780 };
        window.Show();
        try
        {
            Wait(() => !vm.IsReading && vm.SaveCommand.CanExecute(null));
            gate.Reset();
            vm.IsAutoWhiteBalance = true; // read again
            Wait(() => vm.IsReading);
            Assert.False(vm.SaveCommand.CanExecute(null));
            Press(window, Avalonia.Input.Key.Enter);
            Assert.Empty(saved);
            gate.Set();
            Wait(() => !vm.IsReading && vm.SaveCommand.CanExecute(null));
            Press(window, Avalonia.Input.Key.Enter);
            Assert.Single(saved);
        }
        finally
        {
            gate.Set();
            window.Close();
        }
    }

    /// <summary>The mean of the window's pixels in <paramref name="box"/> (window coordinates).</summary>
    private static double Mean(Window window, Rect box)
    {
        using var frame = window.CaptureRenderedFrame()!;
        var scale = frame.PixelSize.Width / window.Bounds.Width;
        var rect = new PixelRect((int)(box.X * scale), (int)(box.Y * scale), Math.Max(1, (int)(box.Width * scale)), Math.Max(1, (int)(box.Height * scale)));
        var stride = rect.Width * 4;
        var buffer = Marshal.AllocHGlobal(stride * rect.Height);
        try
        {
            frame.CopyPixels(rect, buffer, stride * rect.Height, stride);
            var bytes = new byte[stride * rect.Height];
            Marshal.Copy(buffer, bytes, 0, bytes.Length);
            return Enumerable.Range(0, bytes.Length).Where(i => i % 4 != 3).Average(i => (double)bytes[i]);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// Split shows before left of the line and after right of it, wherever it is dragged; Before and After show one
    /// each. The picture is darker after (−2 EV).
    /// </summary>
    [AvaloniaFact]
    public void Split_shows_before_on_the_left_of_the_line()
    {
        var (window, vm) = OpenOn([Dng("shot.dng", 240, 160)], Preset(), (_, _) => { });
        try
        {
            vm.Slider("raw.exposure").Value = -2;
            Wait(() => !vm.IsReading && Mean(vm.AfterImage!) < Mean(vm.BeforeImage!) - 20);
            var picture = window.PreviewPicture;
            Rect Shown()
            {
                RenderTests.Pump();
                var area = window.FindControl<Panel>("PreviewArea")!;
                var scale = Math.Min(area.Bounds.Width / picture.Bounds.Width, area.Bounds.Height / picture.Bounds.Height);
                return new Rect(picture.TranslatePoint(default, window)!.Value, picture.Bounds.Size * scale);
            }
            double Strip(Rect shown, double from, double to) =>
                Mean(window, new Rect(shown.X + shown.Width * from, shown.Y + shown.Height * 0.3, shown.Width * (to - from), shown.Height * 0.4));

            foreach (var split in new[] { 0.5, 0.25, 0.8 })
            {
                vm.SplitPosition = split;
                var shown = Shown();
                var left = Strip(shown, split - 0.12, split - 0.04);
                var right = Strip(shown, split + 0.04, split + 0.12);
                Assert.True(left > right + 20, $"split at {split}: before {left:F0}, after {right:F0}");
            }

            vm.SetCompareCommand.Execute(RawCompare.After);
            var after = Shown();
            var afterLeft = Strip(after, 0.05, 0.3);
            vm.SetCompareCommand.Execute(RawCompare.Before);
            Assert.True(Strip(Shown(), 0.05, 0.3) > afterLeft + 20);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// With "same settings" on, the next picture opens with the settings of the one before; off, each keeps its own,
    /// and each Save converts with the settings of its picture. Skip converts nothing; after the last, the window
    /// closes.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Same_settings_for_all_pictures_or_one_each(bool same)
    {
        var exported = new List<(string File, Preset Preset)>();
        var (window, vm) = OpenOn([Dng("one.dng"), Dng("two.dng"), Dng("three.dng")], Preset(), (f, p) => exported.Add((Path.GetFileName(f), p)));
        try
        {
            Assert.True(vm.HasMultipleFiles);
            vm.SameSettings = same;
            vm.Slider("raw.contrast").Value = 40;
            Wait(() => !vm.IsReading);
            vm.SaveCommand.Execute(null);
            Wait(() => vm.CurrentIndex == 1 && !vm.IsReading);
            Assert.Equal(same ? 40 : 0, vm.Slider("raw.contrast").Value);
            vm.Slider("raw.contrast").Value = -20;
            Wait(() => !vm.IsReading);
            vm.SkipCommand.Execute(null);
            Wait(() => vm.CurrentIndex == 2 && !vm.IsReading);
            Assert.Equal(same ? -20 : 0, vm.Slider("raw.contrast").Value);
            vm.SaveCommand.Execute(null);
            Wait(() => !window.IsVisible);

            Assert.Equal(["one.dng", "three.dng"], exported.Select(e => e.File));
            Assert.Equal(40, exported[0].Preset.Image.Raw!.Contrast);
            Assert.Equal(same ? -20 : 0, exported[1].Preset.Image.Raw!.Contrast);
            Assert.All(exported, e => Assert.False(e.Preset.Image.AdjustEachRaw));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A RAW that can't be read is skipped with a note; at the end the summary says so until closed.</summary>
    [AvaloniaFact]
    public void A_RAW_that_can_t_be_read_ends_on_a_summary()
    {
        var broken = Path.Combine(_folder, "broken.nef");
        File.WriteAllBytes(broken, [1, 2, 3, 4]);
        var exported = new List<string>();
        var (window, vm) = OpenOn([broken, Dng("good.dng")], Preset(), (f, _) => exported.Add(Path.GetFileName(f)));
        try
        {
            Wait(() => vm.CurrentIndex == 1 && !vm.IsReading);
            Assert.Contains("broken.nef", vm.StatusNotice);
            Assert.True(vm.StatusIsProblem);
            vm.SaveCommand.Execute(null);
            Wait(() => vm.IsFinished);
            Assert.True(window.IsVisible);
            Assert.Equal((1, 1, 0), (vm.DoneCount, vm.FailedCount, vm.SkippedCount));
            Assert.Equal(["good.dng"], exported);
            Press(window, Avalonia.Input.Key.Enter);
            Assert.False(window.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// Two RAWs of the same name from two folders: saving the second keeps the first one's failure, so the window
    /// still ends on the summary.
    /// </summary>
    [AvaloniaFact]
    public void A_problem_stays_the_picture_s_own_when_another_has_its_name()
    {
        var other = Directory.CreateDirectory(Path.Combine(_folder, "other")).FullName;
        var broken = Path.Combine(other, "shot.dng");
        File.WriteAllBytes(broken, [1, 2, 3, 4]);
        var (window, vm) = OpenOn([broken, Dng("shot.dng")], Preset(), (_, _) => { });
        try
        {
            Wait(() => vm.CurrentIndex == 1 && !vm.IsReading);
            vm.SaveCommand.Execute(null);
            Wait(() => vm.IsFinished || !window.IsVisible);
            Assert.True(window.IsVisible);
            Assert.Equal((1, 1), (vm.DoneCount, vm.FailedCount));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// A save clears only its own picture's failure from the notice: another picture's failure, once the user has moved
    /// past it, doesn't come back on the next picture.
    /// </summary>
    [AvaloniaFact]
    public void A_save_brings_back_no_other_picture_s_problem()
    {
        var broken = Path.Combine(_folder, "broken.nef");
        File.WriteAllBytes(broken, [1, 2, 3, 4]);
        var (window, vm) = OpenOn([broken, Dng("good.dng"), Dng("last.dng")], Preset(), (_, _) => { });
        try
        {
            Wait(() => vm.CurrentIndex == 1 && vm.AfterImage is not null && !vm.IsReading);
            Assert.True(vm.StatusIsProblem);
            vm.Slider("raw.exposure").Value = -1;
            Wait(() => !vm.IsReading && vm.SaveCommand.CanExecute(null));
            vm.SaveCommand.Execute(null);
            Wait(() => vm.CurrentIndex == 2 && !vm.IsReading);
            Assert.Equal(("", false), (vm.StatusNotice, vm.StatusIsProblem));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// Skip waits while the RAW is read, as Add background's does: a read that then fails is the picture's own, and the
    /// next picture is shown, not passed over.
    /// </summary>
    [AvaloniaFact]
    public void Skip_while_a_RAW_is_read_passes_over_no_picture()
    {
        TestServices.EnsureInitialized();
        var broken = Path.Combine(_folder, "broken.nef");
        File.WriteAllBytes(broken, [1, 2, 3, 4]);
        using var gate = new ManualResetEventSlim();
        var vm = new RawDevelopViewModel([broken, Dng("good.dng"), Dng("last.dng")], Preset(), AppHost.Get<ILocalizer>(),
            AppHost.Get<UserDataStore>(), (_, _) => { }, decode: (path, options) =>
            {
                if (path == broken)
                    gate.Wait(TimeSpan.FromSeconds(10));
                return Filee.Engines.Magick.RawPreview.Decode(path, options, 200);
            });
        try
        {
            Assert.True(vm.IsReading);
            vm.SkipCommand.Execute(null);
            Assert.Equal((0, "broken.nef"), (vm.CurrentIndex, vm.CurrentFileName)); // Skip waited
            gate.Set();
            Wait(() => vm.AfterImage is not null && !vm.IsReading);
            Assert.Equal("good.dng", vm.CurrentFileName);
            Assert.Contains("broken.nef", vm.StatusNotice);
        }
        finally
        {
            vm.Dispose();
        }
    }

    /// <summary>
    /// The window often runs a copy of the preset (after the save dialog or "Choose the compression"): Save to preset
    /// keeps the settings in the library's own, and names it as the Presets page does, a built-in's name too.
    /// </summary>
    [AvaloniaFact]
    public void Save_to_preset_from_a_copy_keeps_them_in_the_library_s_preset()
    {
        TestServices.EnsureInitialized();
        var store = AppHost.Get<UserDataStore>();
        var loc = AppHost.Get<ILocalizer>();
        var preset = Preset();
        preset.Name = "";
        preset.NameKey = "preset.half_size";
        store.Presets.Add(preset);
        var (window, vm) = OpenOn([Dng("shot.dng")], preset.Clone(), (_, _) => { });
        try
        {
            vm.Slider("raw.saturation").Value = 25;
            vm.SaveToPresetCommand.Execute(null);
            Assert.Equal(25, store.FindPreset("raw-test")!.Image.Raw!.Saturation);
            Assert.Equal(loc.Format("raw.saved_to_preset", loc["preset.half_size"]), vm.StatusNotice);
        }
        finally
        {
            window.Close();
            store.Presets.Remove(preset);
            store.SaveLibrary();
        }
    }

    /// <summary>
    /// Save to preset keeps the settings shown in the saved preset, which still asks for each picture.
    /// </summary>
    [AvaloniaFact]
    public void Save_to_preset_keeps_the_settings_in_the_preset()
    {
        TestServices.EnsureInitialized();
        var store = AppHost.Get<UserDataStore>();
        var preset = Preset();
        store.Presets.Add(preset);
        var (window, vm) = OpenOn([Dng("shot.dng")], preset, (_, _) => { });
        try
        {
            vm.Slider("raw.saturation").Value = 25;
            vm.SaveToPresetCommand.Execute(null);
            Assert.Equal((25, true), (store.FindPreset("raw-test")!.Image.Raw!.Saturation, store.FindPreset("raw-test")!.Image.AdjustEachRaw));
            Assert.Equal(AppHost.Get<ILocalizer>().Format("raw.saved_to_preset", "RAW to JPG"), vm.StatusNotice);
            Assert.False(vm.StatusIsProblem);
            Assert.True(window.IsVisible);
        }
        finally
        {
            window.Close();
            store.Presets.Remove(preset);
            store.SaveLibrary();
        }
    }

    /// <summary>
    /// "Save to preset" while the preset editor is open on the same preset: saving the editor afterwards keeps the
    /// settings saved from the window when its card wasn't changed, and writes the card's when it was (KnifeLemon's
    /// review of #2069).
    /// </summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Saving_the_editor_after_save_to_preset_keeps_the_newer_settings(bool cardChanged)
    {
        TestServices.EnsureInitialized();
        var store = AppHost.Get<UserDataStore>();
        var preset = Preset(new RawDevelopOptions { Exposure = 1 });
        store.Presets.Add(preset);
        var editor = new PresetEditorViewModel(preset, AppHost.Get<ILocalizer>());
        var (window, vm) = OpenOn([Dng("shot.dng")], preset, (_, _) => { });
        try
        {
            vm.Slider("raw.saturation").Value = 25;
            vm.SaveToPresetCommand.Execute(null);
            if (cardChanged)
                editor.UseRawSettings(new RawDevelopOptions { Contrast = 10 });

            Assert.True(editor.Apply());

            var raw = store.FindPreset("raw-test")!.Image.Raw!;
            Assert.Equal(cardChanged ? (0, 0.0, 10) : (25, 1.0, 0), (raw.Saturation, raw.Exposure, raw.Contrast));
        }
        finally
        {
            window.Close();
            store.Presets.Remove(preset);
            store.SaveLibrary();
        }
    }

    /// <summary>
    /// From the preset editor: the window opens on the RAW chosen with the card's settings; Use these settings gives
    /// the settings back to the card (its summary shows them), Esc changes nothing; nothing is converted either way.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void From_the_editor_the_settings_go_back_to_the_card(bool cancel)
    {
        TestServices.EnsureInitialized();
        var loc = AppHost.Get<ILocalizer>();
        var editor = new PresetEditorViewModel(Preset(new RawDevelopOptions { Contrast = 10 }), loc);
        var conversions = AppHost.Get<ConversionService>();
        var jobs = conversions.Jobs.Count;
        var owner = new Window();
        owner.Show();
        var window = AppHost.Get<WindowService>().ShowRawDevelopWindow(Dng("mine.dng"), editor.RawSettings, editor.UseRawSettings, owner);
        var vm = (RawDevelopViewModel)window.DataContext!;
        try
        {
            Wait(() => !vm.IsReading);
            Assert.Equal((10.0, false, true), (vm.Slider("raw.contrast").Value, vm.HasMultipleFiles, vm.IsForPreset));
            Assert.Equal(loc["raw.use_settings"], vm.SaveText);
            vm.Slider("raw.exposure").Value = 0.5;
            Wait(() => !vm.IsReading);
            Press(window, cancel ? Avalonia.Input.Key.Escape : Avalonia.Input.Key.Enter);
            Assert.False(window.IsVisible);
            Assert.Equal(cancel ? $"{loc["raw.contrast"]} +10" : $"{loc["raw.exposure"]} +0.50 EV · {loc["raw.contrast"]} +10", editor.RawSummary);
            Assert.Equal(jobs, conversions.Jobs.Count);
        }
        finally
        {
            window.Close();
            owner.Close();
        }
    }

    /// <summary>
    /// From the editor the window belongs to the editor's own window, above it and in front of it while it is open (the
    /// editor can't be saved or closed under it), and a drop's "Develop RAW" doesn't close it.
    /// </summary>
    [AvaloniaFact]
    public void From_the_editor_the_window_belongs_to_the_editor()
    {
        TestServices.EnsureInitialized();
        var editor = new PresetEditorViewModel(Preset(), AppHost.Get<ILocalizer>());
        var owner = new Window { Width = 560, Height = 680 };
        owner.Show();
        var windows = AppHost.Get<WindowService>();
        var window = windows.ShowRawDevelopWindow(Dng("mine.dng"), editor.RawSettings, editor.UseRawSettings, owner);
        try
        {
            Assert.Same(owner, window.Owner);
            windows.ShowRawDevelopWindow([Dng("dropped.dng")], Preset(), (_, _) => { });
            Wait(() => windows.RawDevelopWindow is { IsVisible: true });
            Assert.NotSame(window, windows.RawDevelopWindow);
            Assert.True(window.IsVisible);
        }
        finally
        {
            windows.RawDevelopWindow?.Close();
            window.Close();
            owner.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("jpg", true)]
    [InlineData("png", true)]
    [InlineData(BuiltInData.SameAsSource, false)] // a RAW kept a RAW: nothing writes one
    [InlineData("pdf", false)]
    [InlineData("mp4", false)]
    public void The_card_shows_for_picture_targets(string target, bool shows)
    {
        TestServices.EnsureInitialized();
        var editor = new PresetEditorViewModel(new Preset { Id = "x", Name = "x", TargetFormat = target }, AppHost.Get<ILocalizer>());
        Assert.Equal(shows, editor.ShowCameraRaw);
    }

    /// <summary>
    /// As <see cref="Preset.DevelopsRaw"/>: a TIFF preset working on raster bands has no Camera RAW card.
    /// </summary>
    [AvaloniaFact]
    public void The_card_hides_for_raster_bands()
    {
        TestServices.EnsureInitialized();
        var preset = new Preset { Id = "x", Name = "x", TargetFormat = "tiff", Image = new ImageOptions { RasterBands = RasterBands.Split } };
        Assert.False(new PresetEditorViewModel(preset, AppHost.Get<ILocalizer>()).ShowCameraRaw);
    }

    /// <summary>
    /// In Arabic and Persian the card's line keeps each value's sign in front of its number ("+30", not "30+"), as the
    /// window's value labels do.
    /// </summary>
    [AvaloniaFact]
    public void The_card_s_values_keep_their_sign_in_front_in_right_to_left_languages()
    {
        TestServices.EnsureInitialized("ar");
        try
        {
            var loc = AppHost.Get<ILocalizer>();
            var editor = new PresetEditorViewModel(Preset(new RawDevelopOptions { Contrast = 30, Exposure = -0.5 }), loc);
            // Ordinal: a culture's comparison ignores the marks.
            Assert.Contains($"{loc["raw.contrast"]} \u200E+30\u200E", editor.RawSummary, StringComparison.Ordinal);
            Assert.Contains("\u200E−0.50 EV\u200E", editor.RawSummary, StringComparison.Ordinal);
        }
        finally
        {
            TestServices.EnsureInitialized("en");
        }
    }

    /// <summary>
    /// "Adjust each picture" isn't offered where all the pictures become one file (a multi-page TIFF, joined pictures):
    /// it wouldn't ask there.
    /// </summary>
    [AvaloniaFact]
    public void Adjusting_each_is_not_offered_where_the_pictures_become_one_file()
    {
        TestServices.EnsureInitialized();
        var loc = AppHost.Get<ILocalizer>();
        var tiff = new PresetEditorViewModel(new Preset { Id = "x", Name = "x", TargetFormat = "tiff" }, loc);
        Assert.True(tiff.ShowRawAdjustEach);
        tiff.MultiPageTiff = true;
        Assert.False(tiff.ShowRawAdjustEach);
        var joined = new Preset { Id = "j", Name = "j", TargetFormat = "png", Image = new ImageOptions { JoinIntoOne = true } };
        Assert.False(new PresetEditorViewModel(joined, loc).ShowRawAdjustEach);
    }

    /// <summary>
    /// The window's Reset, as the card's: the settings go back to changing nothing, the picture chosen stays.
    /// </summary>
    [AvaloniaFact]
    public void Reset_keeps_the_picture_chosen()
    {
        TestServices.EnsureInitialized();
        using var vm = new RawDevelopViewModel(Dng("reset.dng"), new RawDevelopOptions { Picture = RawPicture.CameraJpeg, Exposure = 1 },
            AppHost.Get<ILocalizer>(), _ => { });
        vm.ResetCommand.Execute(null);
        Assert.Equal((true, 0.0), (vm.IsCameraJpeg, vm.Slider("raw.exposure").Value));
    }

    /// <summary>
    /// Under the camera's JPEG the preview still adjusts the settings for a file without one: it opens on the RAW data,
    /// and what it gives back keeps the camera's JPEG chosen on the card.
    /// </summary>
    [AvaloniaFact]
    public void The_preview_adjusts_the_fallback_under_the_camera_JPEG()
    {
        TestServices.EnsureInitialized();
        var editor = new PresetEditorViewModel(Preset(new RawDevelopOptions { Picture = RawPicture.CameraJpeg, Exposure = 1 }),
            AppHost.Get<ILocalizer>());
        var window = new Window { Content = new PresetEditorView { DataContext = editor }, Width = 560, Height = 680 };
        window.Show();
        try
        {
            var loc = AppHost.Get<ILocalizer>();
            RenderTests.Pump();
            Assert.True(window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, loc["raw.adjust_preview"])).IsVisible);
            var opened = editor.RawSettingsForPreview;
            Assert.Equal((RawPicture.Develop, 1.0), (opened.Picture, opened.Exposure));
            opened.Exposure = -1;
            editor.UsePreviewSettings(opened);
            Assert.Equal((true, RawPicture.CameraJpeg, -1.0), (editor.IsRawCameraJpeg, editor.RawSettings.Picture, editor.RawSettings.Exposure));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// The card saves its settings and "adjust each" with the preset; settings that change nothing and don't ask aren't
    /// written; with the camera's JPEG the settings for a file without one still show, and Reset keeps the picture
    /// chosen; Reset leaves "adjust each" alone.
    /// </summary>
    [AvaloniaFact]
    public void The_card_saves_with_the_preset()
    {
        TestServices.EnsureInitialized();
        var loc = AppHost.Get<ILocalizer>();
        var preset = new Preset { Id = "x", Name = "x", TargetFormat = "jpg" };
        RawDevelopOptions? Saved(PresetEditorViewModel editor)
        {
            Assert.True(editor.Apply());
            return preset.Image.Raw;
        }
        var editor = new PresetEditorViewModel(preset, loc);
        Assert.Equal(loc["raw.summary_none"], editor.RawSummary);
        Assert.Null(Saved(editor));

        editor.UseRawSettings(new RawDevelopOptions { Whites = 12, WhiteBalance = RawWhiteBalance.Auto, Demosaic = RawDemosaic.ModifiedAhd });
        Assert.Equal($"{loc["raw.summary_auto_wb"]} · {loc["raw.whites"]} +12 · AAHD", editor.RawSummary);
        editor.RawAdjustEach = true;
        var saved = Saved(editor)!;
        Assert.Equal((12, RawWhiteBalance.Auto, true), (saved.Whites, saved.WhiteBalance, preset.Image.AdjustEachRaw));
        // Opened again, the card shows what was saved.
        var again = new PresetEditorViewModel(preset, loc);
        Assert.Equal((true, editor.RawSummary), (again.RawAdjustEach, again.RawSummary));

        editor.ResetRawCommand.Execute(null);
        Assert.Equal((null, true), (Saved(editor), preset.Image.AdjustEachRaw));
        editor.RawAdjustEach = false;
        Assert.Null(Saved(editor));
        Assert.False(preset.Image.AdjustEachRaw);

        // The camera's JPEG: the settings still show, for a file without one at full size.
        editor.UseRawSettings(new RawDevelopOptions { Picture = RawPicture.CameraJpeg, Whites = 12 });
        Assert.Equal(RawPicture.CameraJpeg, editor.RawPicture.Value);
        Assert.True(editor.IsRawCameraJpeg);
        Assert.Equal($"{loc["raw.whites"]} +12", editor.RawSummary);
        Assert.Equal(RawPicture.CameraJpeg, Saved(editor)!.Picture);
        editor.ResetRawCommand.Execute(null);
        Assert.Equal((RawPicture.CameraJpeg, loc["raw.summary_none"]), (editor.RawPicture.Value, editor.RawSummary));
        Assert.Equal(RawPicture.CameraJpeg, Saved(editor)!.Picture);
        Assert.Equal(loc["raw.summary_none"], RawDevelopViewModel.SettingsLine(new RawDevelopOptions { Picture = RawPicture.CameraJpeg }, loc));
    }
}
