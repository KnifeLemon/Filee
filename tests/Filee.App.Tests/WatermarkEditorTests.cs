// The preset editor's Watermark card (#2093): off until a logo is chosen, the logo copied into Filee's data folder and
// named by the preset, the settings saved for picture targets only, a preset whose logo is still to choose kept with
// its settings and marked, and a file that can't be a logo refused when it is chosen.

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using ImageMagick;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public sealed class WatermarkEditorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("filee-watermark-editor-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static (Preset Preset, PresetEditorViewModel Vm) Editor(string id = "to-jpg", Action<Preset>? change = null)
    {
        TestServices.EnsureInitialized("en");
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == id);
        change?.Invoke(preset);
        return (preset, new PresetEditorViewModel(preset, AppHost.Get<ILocalizer>()));
    }

    private string LogoFile(string name = "studio-logo.png", string colour = "#FFFFFF")
    {
        var path = Path.Combine(_dir, name);
        using var logo = new MagickImage(new MagickColor(colour), 60, 30);
        logo.Write(path, MagickFormat.Png);
        return path;
    }

    [AvaloniaFact]
    public void A_preset_without_a_watermark_opens_with_the_card_off_and_saves_none()
    {
        var (preset, vm) = Editor();

        Assert.False(vm.LogoWatermark.IsOn);
        Assert.True(vm.Apply());
        Assert.Null(preset.Image.Watermark);
    }

    [AvaloniaFact]
    public async Task A_chosen_logo_is_copied_and_the_settings_are_saved()
    {
        var (preset, vm) = Editor();
        var card = vm.LogoWatermark;

        Assert.True(await card.ChooseAsync(LogoFile()));
        card.SelectedSpot = card.Spots.Single(s => s.Position == WatermarkPosition.TopLeft);
        (card.Size, card.Margin, card.Opacity) = (30, 6, 70);
        card.Colour = card.Colours.Single(c => c.Value == WatermarkColour.Black);
        Assert.True(vm.Apply());

        var saved = Assert.IsType<WatermarkOptions>(preset.Image.Watermark);
        Assert.True(WatermarkLogos.IsName(saved.Logo));
        Assert.True(File.Exists(WatermarkLogos.PathOf(saved.Logo)));
        Assert.Equal("studio-logo.png", saved.LogoName);
        Assert.Equal((WatermarkPosition.TopLeft, 30, 6, 70, WatermarkColour.Black),
            (saved.Position, saved.Size, saved.Margin, saved.Opacity, saved.Colour));
        Assert.False(card.LogoMissing);
    }

    [AvaloniaFact]
    public async Task The_cross_takes_the_watermark_off()
    {
        var (preset, vm) = Editor();
        Assert.True(await vm.LogoWatermark.ChooseAsync(LogoFile()));

        vm.LogoWatermark.Clear();

        Assert.False(vm.LogoWatermark.IsOn);
        Assert.True(vm.Apply());
        Assert.Null(preset.Image.Watermark);
    }

    [AvaloniaFact]
    public void A_shared_preset_keeps_its_watermark_settings_and_asks_for_the_logo()
    {
        var (preset, vm) = Editor(change: p => p.Image.Watermark = new WatermarkOptions { Size = 40, Position = WatermarkPosition.Top });

        Assert.True(vm.LogoWatermark.IsOn);
        Assert.True(vm.LogoWatermark.LogoMissing);
        Assert.True(vm.Apply());
        Assert.Equal((null, 40, WatermarkPosition.Top),
            (preset.Image.Watermark?.Logo, preset.Image.Watermark?.Size, preset.Image.Watermark?.Position));
    }

    /// <summary>Waits for the card's previews to be drawn again after <paramref name="before"/>.</summary>
    private static async Task<Avalonia.Media.Imaging.Bitmap> NextPreview(WatermarkCardViewModel card, Avalonia.Media.Imaging.Bitmap? before)
    {
        for (var i = 0; i < 200 && (card.TallPreview is null || ReferenceEquals(card.TallPreview, before)); i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            RenderTests.Pump();
        }
        Assert.False(card.TallPreview is null || ReferenceEquals(card.TallPreview, before), "the preview wasn't drawn again");
        return card.TallPreview!;
    }

    private static int RedPixels(Avalonia.Media.Imaging.Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream);
        using var image = new MagickImage(stream.ToArray());
        var rgb = image.GetPixels().ToByteArray(PixelMapping.RGB)!;
        var red = 0;
        for (var i = 0; i + 2 < rgb.Length; i += 3)
            if (rgb[i] > 200 && rgb[i + 1] < 60 && rgb[i + 2] < 60)
                red++;
        return red;
    }

    [AvaloniaFact]
    public async Task A_change_to_the_settings_draws_the_previews_without_reading_the_logo_again()
    {
        // The logo is read once for the previews, not twice each time a setting changes: a 3000-pixel one took about
        // half a second each time.
        var (_, vm) = Editor();
        var card = vm.LogoWatermark;
        Assert.True(await card.ChooseAsync(LogoFile("red.png", "#FF0000")));
        var first = await NextPreview(card, null);
        var red = RedPixels(first);   // the bitmap is let go once the next one is drawn
        Assert.True(red > 0);

        File.WriteAllBytes(WatermarkLogos.PathOf(card.Logo)!, [1, 2, 3]);
        card.Size = 40;
        var second = await NextPreview(card, first);

        Assert.True(RedPixels(second) > red);
    }

    [AvaloniaFact]
    public async Task A_logo_whose_copy_was_deleted_is_marked_missing()
    {
        var (_, chooser) = Editor();
        Assert.True(await chooser.LogoWatermark.ChooseAsync(LogoFile("gone.png", "#203040")));
        var logo = chooser.LogoWatermark.Logo;
        File.Delete(WatermarkLogos.PathOf(logo)!);

        var (_, vm) = Editor(change: p => p.Image.Watermark = new WatermarkOptions { Logo = logo, LogoName = "gone.png" });

        Assert.True(vm.LogoWatermark.IsOn);
        Assert.True(vm.LogoWatermark.LogoMissing);
        // The preview shows the pictures alone, and Filee carries on.
        for (var i = 0; i < 100 && vm.LogoWatermark.TallPreview is null; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            RenderTests.Pump();
        }
        Assert.NotNull(vm.LogoWatermark.TallPreview);
        Assert.NotNull(vm.LogoWatermark.WidePreview);
        Assert.Null(vm.LogoWatermark.LogoThumbnail);
    }

    [AvaloniaFact]
    public async Task An_SVG_logo_keeps_its_name_and_is_kept_as_a_picture()
    {
        var (_, vm) = Editor();
        var svg = Path.Combine(_dir, "brand.svg");
        File.WriteAllText(svg, "<svg xmlns='http://www.w3.org/2000/svg' width='40' height='20'><rect width='40' height='20' fill='#FF0000'/></svg>");

        Assert.True(await vm.LogoWatermark.ChooseAsync(svg));

        Assert.Equal("brand.svg", vm.LogoWatermark.LogoName);
        Assert.EndsWith(".png", vm.LogoWatermark.Logo);
        Assert.True(File.Exists(WatermarkLogos.PathOf(vm.LogoWatermark.Logo)));
    }

    private string BigLogo()
    {
        var path = Path.Combine(_dir, "big.png");
        using var logo = new MagickImage(MagickColors.Red, 3000, 3000);
        logo.Write(path, MagickFormat.Png);
        return path;
    }

    [AvaloniaFact]
    public async Task The_cross_pressed_while_a_logo_is_read_keeps_the_watermark_off()
    {
        var (_, vm) = Editor();

        var choosing = vm.LogoWatermark.ChooseAsync(BigLogo());
        vm.LogoWatermark.Clear();
        await choosing;

        Assert.False(vm.LogoWatermark.IsOn);
        Assert.Null(vm.LogoWatermark.Logo);
    }

    [AvaloniaFact]
    public async Task The_logo_chosen_last_is_kept_though_one_chosen_before_it_is_read_after()
    {
        var (_, vm) = Editor();

        var first = vm.LogoWatermark.ChooseAsync(BigLogo());
        var second = vm.LogoWatermark.ChooseAsync(LogoFile());
        await Task.WhenAll(first, second);

        Assert.Equal("studio-logo.png", vm.LogoWatermark.LogoName);
    }

    [AvaloniaFact]
    public async Task A_file_that_can_t_be_a_logo_is_refused_and_the_logo_before_it_stays()
    {
        var (preset, vm) = Editor();
        Assert.True(await vm.LogoWatermark.ChooseAsync(LogoFile()));
        var before = vm.LogoWatermark.Logo;
        var fake = Path.Combine(_dir, "notes.png");
        File.WriteAllText(fake, "not a picture");

        Assert.False(await vm.LogoWatermark.ChooseAsync(fake));
        Assert.False(await vm.LogoWatermark.ChooseAsync(Path.Combine(_dir, "photo.jpg")));
        Assert.False(await vm.LogoWatermark.ChooseAsync(Path.Combine(_dir, "gone.png")));   // a logo deleted meanwhile
        var huge = Path.Combine(_dir, "huge.png");   // over 3000 pixels wide, though small on disk
        using (var picture = new MagickImage(MagickColors.Red, 3001, 100))
            picture.Write(huge, MagickFormat.Png);
        Assert.False(await vm.LogoWatermark.ChooseAsync(huge));

        Assert.Equal(before, vm.LogoWatermark.Logo);
        Assert.Equal("studio-logo.png", vm.LogoWatermark.LogoName);
        Assert.Equal(AppHost.Get<ILocalizer>()["watermark.choose_failed"], vm.LogoWatermark.ChooseError);
    }

    private static (Window Window, PresetEditorView View) Shown(PresetEditorViewModel vm)
    {
        var view = new PresetEditorView { DataContext = vm };
        var window = new Window { Content = new ScrollViewer { Content = view }, Width = 900, Height = 3200 };
        window.Show();
        RenderTests.Pump();
        return (window, view);
    }

    [AvaloniaFact]
    public async Task The_place_is_chosen_with_the_arrow_keys()
    {
        var (_, vm) = Editor();
        Assert.True(await vm.LogoWatermark.ChooseAsync(LogoFile()));
        var (window, view) = Shown(vm);
        var spots = view.FindControl<ListBox>("WatermarkSpots")!;
        Assert.True(spots.ContainerFromIndex(8)!.Focus());   // where Tab lands: the chosen place

        WatermarkPosition After(Key key)
        {
            window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();
            // The keyboard focus goes with the place, so a screen reader reads the place chosen.
            var at = vm.LogoWatermark.Spots.ToList().IndexOf(vm.LogoWatermark.SelectedSpot);
            Assert.True(spots.ContainerFromIndex(at)!.IsFocused);
            return vm.LogoWatermark.SelectedSpot.Position;
        }

        // Bottom right to start with; the grid is 3 × 3 in reading order, the same in every language.
        Assert.Equal(WatermarkPosition.Right, After(Key.Up));
        Assert.Equal(WatermarkPosition.Centre, After(Key.Left));
        Assert.Equal(WatermarkPosition.Bottom, After(Key.Down));
        Assert.Equal(WatermarkPosition.BottomRight, After(Key.Right));
        Assert.Equal(WatermarkPosition.BottomRight, After(Key.Right));   // stays at the edge
        Assert.Equal(WatermarkPosition.TopLeft, After(Key.Home));
        Assert.Equal(WatermarkPosition.BottomRight, After(Key.End));
        Assert.Equal(WatermarkPosition.Right, After(Key.Up));
        Assert.Equal(WatermarkPosition.Centre, After(Key.Left));
        Assert.Equal(WatermarkPosition.Centre, After(Key.Space));   // Space keeps the place the arrows chose
        window.Close();
    }

    [AvaloniaFact]
    public async Task Tab_goes_from_choose_to_the_cross_as_they_read()
    {
        var (_, vm) = Editor();
        Assert.True(await vm.LogoWatermark.ChooseAsync(LogoFile()));
        var (window, view) = Shown(vm);
        var choose = view.FindControl<Button>("WatermarkChoose")!;
        var remove = view.FindControl<Button>("WatermarkRemove")!;

        choose.Focus();
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();

        Assert.True(remove.IsFocused);
        window.Close();
    }

    [AvaloniaFact]
    public void A_refused_or_missing_logo_is_said_to_screen_readers()
    {
        var (_, vm) = Editor();
        var (window, view) = Shown(vm);

        foreach (var name in new[] { "WatermarkChooseError", "WatermarkMissing" })
            Assert.Equal(Avalonia.Automation.AutomationLiveSetting.Polite,
                Avalonia.Automation.AutomationProperties.GetLiveSetting(view.FindControl<TextBlock>(name)!));
        window.Close();
    }

    [AvaloniaFact]
    public void A_watermark_with_no_logo_chosen_is_not_offered_again_as_it_was()
    {
        // A shared preset leaves the logo out: retried with the same settings, the files fail again. The way on is to
        // choose the logo in the preset and convert them again.
        TestServices.EnsureInitialized("en");
        var job = new Filee.Core.Conversion.ConversionJob(["C:/one.png"], Editor().Preset, "To JPG");
        job.Files[0].State = Filee.Core.Conversion.FileState.Failed;
        job.Files[0].ErrorKey = "error.watermark_no_logo";
        typeof(Filee.Core.Conversion.ConversionJob).GetProperty(nameof(job.State))!.SetValue(job, Filee.Core.Conversion.JobState.Failed);
        JobViewModel Toast() => new(job, AppHost.Get<ILocalizer>(), AppHost.Get<Filee.Core.Platform.IPlatformServices>(), _ => { }, retry: _ => { });

        Assert.False(Toast().CanRetry);
        // A copy that went away can be chosen again (the same file is the same copy), and the files retried.
        job.Files[0].ErrorKey = "error.watermark_logo";
        Assert.True(Toast().CanRetry);
    }

    [AvaloniaFact]
    public void Recent_conversions_and_watch_folders_don_t_offer_files_with_no_logo_again_as_they_were()
    {
        // Both retry with the preset the job ran with, whose logo is still missing: the files would fail again.
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var conversions = AppHost.Get<ConversionService>();
        var folder = Directory.CreateTempSubdirectory("filee-watermark-retry-").FullName;
        var photo = Path.Combine(folder, "photo.png");
        File.WriteAllBytes(photo, [0x89, 0x50, 0x4E, 0x47]);
        var rule = new Filee.Core.Watching.WatchRule { Folder = folder, PresetId = "to-png", Enabled = false };
        var entry = new Filee.Core.History.HistoryEntry
        {
            WatchRuleId = rule.Id,
            FinishedAt = DateTime.Now,
            State = Filee.Core.Conversion.JobState.Failed,
            Sources = [photo],
            Failures = [new() { Source = photo, ErrorKey = "error.watermark_no_logo" }],
            Preset = Editor().Preset,
        };
        store.Settings.WatchFolders.Add(rule);
        store.AddHistory(entry);
        try
        {
            bool Card() => new ViewModels.Pages.HistoryItemViewModel(entry, AppHost.Get<ILocalizer>(),
                AppHost.Get<Filee.Core.Platform.IPlatformServices>(), conversions).CanRetry;
            bool Watch()
            {
                using var page = new ViewModels.Pages.WatchFoldersPageViewModel(store, AppHost.Get<WatchFolderService>(),
                    AppHost.Get<ILocalizer>(), conversions);
                return page.Rules.Single(r => r.Rule == rule).CanRetryResults;
            }

            Assert.False(Card());
            Assert.False(Watch());
            // Any other reason is offered, as before.
            entry.Failures[0].ErrorKey = "error.conversion_failed";
            Assert.True(Card());
            Assert.True(Watch());
        }
        finally
        {
            store.Settings.WatchFolders.Remove(rule);
            store.ClearHistory();
            Directory.Delete(folder, true);
        }
    }

    [AvaloniaFact]
    public void Retry_converts_again_only_the_files_that_didn_t_fail_for_want_of_a_logo()
    {
        // A job with a file that failed for want of a logo and one that failed for another reason: Retry is offered
        // for the second, and sends only it. The first would fail again.
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var conversions = AppHost.Get<ConversionService>();
        var folder = Directory.CreateTempSubdirectory("filee-watermark-retry-").FullName;
        var noLogo = Path.Combine(folder, "logo-less.png");
        var broken = Path.Combine(folder, "broken.png");
        File.WriteAllBytes(noLogo, [0x89, 0x50, 0x4E, 0x47]);
        File.WriteAllBytes(broken, [0x89, 0x50, 0x4E, 0x47]);
        var rule = new Filee.Core.Watching.WatchRule { Folder = folder, PresetId = "to-png", Enabled = false };
        var entry = new Filee.Core.History.HistoryEntry
        {
            WatchRuleId = rule.Id,
            FinishedAt = DateTime.Now,
            State = Filee.Core.Conversion.JobState.Failed,
            Sources = [noLogo, broken],
            Failures = [new() { Source = noLogo, ErrorKey = "error.watermark_no_logo" },
                        new() { Source = broken, ErrorKey = "error.conversion_failed" }],
            Preset = Editor().Preset,
        };
        store.Settings.WatchFolders.Add(rule);
        store.AddHistory(entry);
        var retried = new List<IReadOnlyList<string>>();
        var previousRetry = conversions.WatchRetry;
        conversions.WatchRetry = (_, files, _) =>
        {
            retried.Add(files);
            return Task.CompletedTask;
        };
        try
        {
            var card = new ViewModels.Pages.HistoryItemViewModel(entry, AppHost.Get<ILocalizer>(),
                AppHost.Get<Filee.Core.Platform.IPlatformServices>(), conversions);
            Assert.True(card.CanRetry);
            card.RetryCommand.Execute(null);

            using (var page = new ViewModels.Pages.WatchFoldersPageViewModel(store, AppHost.Get<WatchFolderService>(),
                       AppHost.Get<ILocalizer>(), conversions))
            {
                var watch = page.Rules.Single(r => r.Rule == rule);
                Assert.True(watch.CanRetryResults);
                watch.RetryResultsCommand.Execute(null);
            }

            Assert.Equal(2, retried.Count);
            Assert.All(retried, files => Assert.Equal([broken], files));

            // The job toast too.
            var job = new Filee.Core.Conversion.ConversionJob([noLogo, broken], Editor().Preset, "To PNG");
            job.Files[0].State = job.Files[1].State = Filee.Core.Conversion.FileState.Failed;
            job.Files[0].ErrorKey = "error.watermark_no_logo";
            job.Files[1].ErrorKey = "error.conversion_failed";
            var toast = new JobViewModel(job, AppHost.Get<ILocalizer>(),
                AppHost.Get<Filee.Core.Platform.IPlatformServices>(), _ => { }, retry: _ => { });
            Assert.Equal([broken], toast.FailedSources);
        }
        finally
        {
            conversions.WatchRetry = previousRetry;
            store.Settings.WatchFolders.Remove(rule);
            store.ClearHistory();
            Directory.Delete(folder, true);
        }
    }

    [AvaloniaFact]
    public void Another_target_than_pictures_saves_no_watermark()
    {
        var (preset, vm) = Editor("to-mp4", p => p.Image.Watermark = new WatermarkOptions { Logo = "0123456789abcdef0123456789abcdef.png" });

        Assert.False(vm.ShowImage);
        Assert.True(vm.Apply());
        Assert.Null(preset.Image.Watermark);
    }

    [AvaloniaFact]
    public async Task Replacing_the_originals_with_a_watermark_is_pointed_out()
    {
        var (_, vm) = Editor();
        vm.ReplaceOriginal = true;
        Assert.False(vm.ShowWatermarkOriginalsHint);

        Assert.True(await vm.LogoWatermark.ChooseAsync(LogoFile()));

        Assert.True(vm.ShowWatermarkOriginalsHint);
        vm.ReplaceOriginal = false;
        Assert.False(vm.ShowWatermarkOriginalsHint);
        vm.TrashOriginal = true;
        Assert.True(vm.ShowWatermarkOriginalsHint);
    }

    /// <summary>The gallery's summary of a preset names its watermark and where it sits (#2093).</summary>
    [AvaloniaFact]
    public void The_gallery_summary_names_the_watermark_and_its_place()
    {
        var (preset, _) = Editor(change: p => p.Image.Watermark = new WatermarkOptions { Position = WatermarkPosition.TopLeft });

        Assert.Contains("Watermark: Top left", GallerySummaries.Describe(preset, [preset], AppHost.Get<ILocalizer>()).Options);
    }

    /// <summary>A logo like a studio's: a white ring with a peak in it, on transparency.</summary>
    private string StudioLogo()
    {
        var path = Path.Combine(_dir, "studio-north-logo.png");
        using var logo = new MagickImage(MagickColors.Transparent, 400, 400);
        new ImageMagick.Drawing.Drawables()
            .StrokeColor(MagickColors.White).StrokeWidth(28).FillColor(MagickColors.Transparent).Circle(200, 200, 200, 30)
            .StrokeWidth(0).FillColor(MagickColors.White)
            .Polygon(new PointD(95, 270), new PointD(170, 150), new PointD(215, 215), new PointD(250, 175), new PointD(310, 270))
            .Draw(logo);
        logo.Write(path, MagickFormat.Png);
        return path;
    }

    public static TheoryData<string, bool, double> Looks => new()
    {
        { "en", false, 900 }, { "en", true, 900 }, { "en", false, 440 }, { "de", false, 440 },
        { "ja", true, 900 }, { "zh-CN", false, 900 }, { "ar", false, 900 }, { "ar", true, 440 }, { "fr", false, 440 },
        { "ru", true, 440 }, { "ko", false, 440 }, { "th", false, 440 }, { "bn-BD", false, 440 }, { "fa", true, 900 },
    };

    /// <summary>
    /// The card on the Presets page (wide) and in the preset dialog (narrow), light and dark, long languages and right
    /// to left: every label, slider value and the two previews inside the card, the previews drawn with the logo.
    /// </summary>
    [AvaloniaTheory]
    [MemberData(nameof(Looks))]
    public async Task Screenshot(string language, bool dark, double width)
    {
        TestServices.EnsureInitialized(language);
        var theme = AppHost.Get<ThemeService>();
        theme.Apply(new ThemeSettings { Mode = dark ? ThemeMode.Dark : ThemeMode.Light }, language);
        try
        {
            var preset = BuiltInData.CreatePresets().Single(p => p.Id == "to-jpg");
            var vm = new PresetEditorViewModel(preset, AppHost.Get<ILocalizer>());
            Assert.True(await vm.LogoWatermark.ChooseAsync(StudioLogo()));
            var view = new PresetEditorView { DataContext = vm };
            var window = new Window { Content = new ScrollViewer { Content = view }, Width = width, Height = 3200 };
            theme.ApplyWindowClass(window);
            window.Show();
            for (var i = 0; i < 100 && (vm.LogoWatermark.TallPreview is null || vm.LogoWatermark.LogoThumbnail is null); i++)
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
                RenderTests.Pump();
            }
            Assert.NotNull(vm.LogoWatermark.TallPreview);
            RenderTests.Pump();

            var card = view.FindControl<Border>("WatermarkCard")!;
            Assert.True(card.IsEffectivelyVisible);
            foreach (var text in card.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible))
                Assert.True(text.TextWrapping == Avalonia.Media.TextWrapping.Wrap || text.DesiredSize.Width <= text.Bounds.Width + 0.5
                    || text.TextTrimming != Avalonia.Media.TextTrimming.None, $"'{text.Text}' is cut off");
            var origin = Avalonia.VisualExtensions.TranslatePoint(card, default, window)!.Value;
            var name = $"watermark-card-{language}-{(dark ? "dark" : "light")}-{width}.png";
            RenderTests.Save(window, name);
            var path = TestServices.ScreenshotPath(name);
            using var frame = new MagickImage(path);
            var scale = frame.Width / window.Bounds.Width;
            // The card's rows of the window, its full width (right to left mirrors the card's place).
            frame.Crop(new MagickGeometry(0, (int)(origin.Y * scale), frame.Width, (uint)(card.Bounds.Height * scale)));
            frame.ResetPage();
            frame.Write(path);
            window.Close();
        }
        finally
        {
            theme.Apply(new ThemeSettings(), "en");
        }
    }
}
