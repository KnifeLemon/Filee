// Shelf service, window, palette actions, tray entry and donut integration.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.Services.Triggers;
using Filee.App.ViewModels;
using Filee.App.ViewModels.Pages;
using Filee.App.Views;
using Filee.App.Views.Pages;
using Filee.Core.Files;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;
using Filee.Core.Web;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public sealed class ShelfAppTests
{
    private static UserDataStore Store => AppHost.Get<UserDataStore>();
    private static ShelfService Shelf => AppHost.Get<ShelfService>();

    [AvaloniaFact]
    public void Tray_menu_has_a_show_shelf_entry()
    {
        TestServices.EnsureInitialized("en");
        var app = Application.Current!;
        var directory = Directory.CreateTempSubdirectory("filee-shelf-tray-").FullName;
        try
        {
            var store = new UserDataStore(directory);
            store.Load();
            var service = new TrayService(store, AppHost.Get<ILocalizer>(), new NullPlatformServices(),
                AppHost.Get<WindowService>(), AppHost.Get<UpdateService>());
            try
            {
                service.Create(app);
                var tray = Assert.Single(TrayIcon.GetIcons(app)!);
                var first = Assert.IsType<NativeMenuItem>(tray.Menu!.Items[0]);
                Assert.Equal(AppHost.Get<ILocalizer>()["tray.show_shelf"], first.Header);
            }
            finally { service.Dispose(); }
        }
        finally { Directory.Delete(directory, true); }
    }

    [AvaloniaFact]
    public void Actions_tab_holds_both_shelf_actions_and_judges_them_usable()
    {
        TestServices.EnsureInitialized("en");
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = f.PageWithPalette("png");
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(vm.Tabs, t => t.Id == PaletteTab.Actions);
        Assert.Equal(PaletteTab.Actions, ToolbarPageViewModel.TabOf(f.Preset(Preset.AddToShelfId)));
        Assert.Equal(PaletteTab.Actions, ToolbarPageViewModel.TabOf(f.Preset(Preset.ShowShelfId)));
        var chips = vm.VisiblePalette.Where(c => c.PresetId is Preset.AddToShelfId or Preset.ShowShelfId).ToList();
        Assert.Equal(2, chips.Count);
        Assert.All(chips, chip => Assert.Equal(PresetUse.Usable, chip.Use));
        Assert.All(chips, chip => Assert.Null(chip.Caption));
        var action = f.Preset(Preset.AddToShelfId);
        Assert.Null(f.Availability.Check(action, [FormatRegistry.Get("png")]));
        var tip = PresetFormatTip.Build(action, f.Availability, f.Catalog.CreatePlanner(), f.Loc);
        Assert.Equal(f.Loc["preset.add_to_shelf"], tip.Title);
        Assert.Equal(f.Loc["shelf.tip.add"], tip.MakesBefore);
    }

    [AvaloniaFact]
    public void Shelf_service_shows_minimally_and_persists_place_and_pin()
    {
        TestServices.EnsureInitialized("en");
        var directory = Directory.CreateTempSubdirectory("filee-shelf-place-").FullName;
        try
        {
            var store = new UserDataStore(directory);
            store.Load();
            using var service = new ShelfService(store, AppHost.Get<ILocalizer>(), new NullPlatformServices(),
                AppHost.Get<WebDownloader>(), NullLogger<ShelfService>.Instance);
            service.Load();
            Assert.Empty(service.Shelf.Items);
            service.Show();
            RenderTests.Pump();
            var window = service.Window!;
            Assert.True(window.IsVisible);
            Assert.True(window.Topmost);
            Assert.False(window.ShowActivated);
            var placed = store.Settings.ShelfWindow;
            Assert.NotNull(placed);
            Assert.True(placed.Width >= 280);
            service.TogglePin();
            Assert.False(store.Settings.ShelfPinned);
            Assert.False(window.Topmost);
            service.TogglePin();
            Assert.True(window.Topmost);
            service.Hide();
            RenderTests.Pump();
            Assert.False(window.IsVisible);
            Assert.NotNull(store.Settings.ShelfWindow);
        }
        finally { Directory.Delete(directory, true); }
    }

    [AvaloniaFact]
    public void Shelf_window_marks_missing_rows_and_keyboard_removes_and_undoes()
    {
        TestServices.EnsureInitialized("en");
        var directory = Directory.CreateTempSubdirectory("filee-shelf-rows-").FullName;
        try
        {
            var file = Path.Combine(directory, "IMG_2041.jpg");
            File.WriteAllBytes(file, [0xFF, 0xD8, 0xFF]);
            var missing = Path.Combine(directory, "Logo final.svg");
            using var service = new ShelfService(AppHost.Get<UserDataStore>(), AppHost.Get<ILocalizer>(),
                new NullPlatformServices(), AppHost.Get<WebDownloader>(), NullLogger<ShelfService>.Instance);
            service.Load();
            service.Shelf.Apply(new ShelfState());
            service.Shelf.Add([file, missing], exists: p => p == file);
            service.ViewModel.RefreshRows();
            service.Show();
            RenderTests.Pump();
            var window = service.Window!;
            Assert.Equal(2, service.ViewModel.Rows.Count);
            Assert.False(service.ViewModel.Rows[0].Missing);
            Assert.True(service.ViewModel.Rows[1].Missing);
            Assert.Equal("Not found", service.ViewModel.Rows[1].Subtitle);
            var list = window.FindControl<ListBox>("RowsList")!;
            Assert.Equal(2, list.Items.Count);

            list.SelectedIndex = 0;
            list.Focus();
            window.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.Delete,
            });
            RenderTests.Pump();
            Assert.Single(service.ViewModel.Rows);
            Assert.True(File.Exists(file));
            Dispatcher.UIThread.RunJobs();
            Assert.True(service.Shelf.CanUndo);
            service.Undo();
            RenderTests.Pump();
            Assert.Equal(2, service.ViewModel.Rows.Count);
        }
        finally
        {
            Shelf.Shelf.Apply(new ShelfState());
            Shelf.ViewModel.RefreshRows();
            Shelf.Hide();
            Directory.Delete(directory, true);
        }
    }

    [AvaloniaFact]
    public void Drag_gesture_modifier_checks_the_configured_drag_gesture()
    {
        TestServices.EnsureInitialized("en");
        var settings = new AppSettings();
        Assert.False(ShelfService.HasDragModifier(KeyModifiers.None, settings));
        var expected = OperatingSystem.IsMacOS() ? KeyModifiers.Alt : KeyModifiers.Control;
        Assert.True(ShelfService.HasDragModifier(expected, settings));
        Assert.False(ShelfService.HasDragModifier(expected == KeyModifiers.Control ? KeyModifiers.Shift : KeyModifiers.Control, settings));
    }

    [AvaloniaFact]
    public void File_uris_work_for_windows_and_unix_paths()
    {
        if (OperatingSystem.IsWindows())
        {
            var windows = ShelfWindow.FileUri(@"C:\photos\a b.png");
            Assert.Equal("file:///C:/photos/a b.png", windows.ToString());
            Assert.StartsWith("file:///C:/photos/", windows.AbsoluteUri);
        }
        if (!OperatingSystem.IsWindows())
            Assert.Equal("file:///home/user/a.png", ShelfWindow.FileUri("/home/user/a.png").ToString());
    }

    [AvaloniaFact]
    public void Donut_add_to_shelf_action_parks_dropped_files()
    {
        TestServices.EnsureInitialized("en");
        Motion.Configure(false, () => false);
        var images = Store.Profiles.Single(p => p.Id == "images");
        var front = images.PresetIds.ToList();
        var back = images.BackPresetIds?.ToList();
        var folder = Directory.CreateTempSubdirectory("filee-shelf-action-").FullName;
        var provider = new TriggerServiceLifecycleTests.DelayedProvider();
        provider.AllowExit.Set();
        using var triggers = TriggerServiceLifecycleTests.Create(provider, () => { });
        var radial = new RadialController(AppHost.Get<RadialViewModel>(), AppHost.Get<ConversionService>(),
            AppHost.Get<WindowService>(), Store, AppHost.Get<IPlatformServices>(), triggers,
            NullLogger<RadialController>.Instance, Shelf);
        try
        {
            images.PresetIds = [Preset.AddToShelfId];
            var file = Path.Combine(folder, "IMG_2041.jpg");
            File.WriteAllBytes(file, [0xFF, 0xD8, 0xFF]);
            radial.ShowForDrag(400, 400);
            var window = radial.Window!;
            RenderTests.Pump();
            var donut = window.DonutControl;
            var at = DonutGeometry.PointAt(new Point(donut.Bounds.Width / 2, donut.Bounds.Height / 2),
                donut.OuterRadius * 0.7, DonutGeometry.MidAngle(0, 1));
            var inWindow = donut.TranslatePoint(at, window)!.Value;
            var data = new DataTransfer();
            data.Add(DataTransferItem.CreateFile(window.StorageProvider.TryGetFileFromPathAsync(ShelfWindow.FileUri(file)).GetAwaiter().GetResult()!));
            window.DragDrop(inWindow, RawDragEventType.DragEnter, data, DragDropEffects.Copy, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Preset.AddToShelfId, AppHost.Get<RadialViewModel>().PresetAt(donut.HitTest(at).Index, -1)!.Id);
            window.DragDrop(inWindow, RawDragEventType.Drop, data, DragDropEffects.Copy, RawInputModifiers.Control);
            RenderTests.Pump();
            for (var i = 0; i < 20 && Shelf.Shelf.Count == 0; i++)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(20);
            }
            Assert.Contains(file, Shelf.Shelf.Items.Select(item => item.Path));
            Assert.True(File.Exists(file));
        }
        finally
        {
            radial.Close(animate: false);
            images.PresetIds = front;
            images.BackPresetIds = back;
            Shelf.Shelf.Apply(new ShelfState());
            Shelf.ViewModel.RefreshRows();
            Shelf.Hide();
            Directory.Delete(folder, true);
        }
    }

    [AvaloniaFact]
    public void Shelf_renders_real_files_for_visual_review()
    {
        TestServices.EnsureInitialized("en");
        var directory = Directory.CreateTempSubdirectory("filee-shelf-visual-").FullName;
        try
        {
            var a = Path.Combine(directory, "IMG_2041.jpg");
            var b = Path.Combine(directory, "IMG_2045.jpg");
            var pdf = Path.Combine(directory, "Q3 report.pdf");
            var folder = Path.Combine(directory, "Invoices 2026");
            Directory.CreateDirectory(folder);
            var video = Path.Combine(directory, "Beach day.mp4");
            var gone = Path.Combine(directory, "Logo final.svg");
            WritePng(a, Avalonia.Media.Color.FromRgb(88, 116, 178));
            WritePng(b, Avalonia.Media.Color.FromRgb(120, 180, 210));
            File.WriteAllText(pdf, "PDF");
            File.WriteAllText(video, "MP4");
            using var service = new ShelfService(AppHost.Get<UserDataStore>(), AppHost.Get<ILocalizer>(),
                new NullPlatformServices(), AppHost.Get<WebDownloader>(), NullLogger<ShelfService>.Instance);
            service.Load();
            service.Shelf.Apply(new ShelfState());
            service.Shelf.Add([a, b, pdf, folder, video, gone], exists: p => p != gone);
            service.ViewModel.RefreshRows();
            service.Show();
            RenderTests.Pump();
            var window = service.Window!;
            window.Height = 450;
            RenderTests.Pump();
            for (var i = 0; i < 20 && service.ViewModel.Rows.Any(r => r.ThumbnailPending); i++)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(20);
            }
            RenderTests.Pump();
            Assert.All(service.ViewModel.Rows.Take(2), r => Assert.NotNull(r.Thumbnail));
            RenderTests.Save(window, "issue-874-shelf-files.png");
            Assert.Equal(6, window.VisibleRows().Count);
            service.Shelf.Apply(new ShelfState());
            service.ViewModel.RefreshRows();
            RenderTests.Pump();
            RenderTests.Save(window, "issue-874-shelf-empty.png");
        }
        finally
        {
            Shelf.Shelf.Apply(new ShelfState());
            Shelf.ViewModel.RefreshRows();
            Shelf.Hide();
            Directory.Delete(directory, true);
        }
    }

    private static void WritePng(string path, Avalonia.Media.Color color)
    {
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(96, 96));
        using (var context = bitmap.CreateDrawingContext())
        {
            context.FillRectangle(new Avalonia.Media.SolidColorBrush(color), new Rect(0, 0, 96, 96));
            context.FillRectangle(Avalonia.Media.Brushes.CornflowerBlue, new Rect(16, 56, 64, 24));
        }
        using var stream = File.Create(path);
        bitmap.Save(stream, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    [AvaloniaFact]
    public void Toolbar_placed_action_renders_for_visual_review()
    {
        TestServices.EnsureInitialized("en");
        using var f = new PresetAvailabilityTests.Fixture();
        var images = f.Store.Profiles.Single(p => p.Id == "images");
        var back = images.BackPresetIds?.ToList();
        try
        {
            images.BackPresetIds = [Preset.AddToShelfId, .. (back ?? []).Take(5)];
            using var vm = new ToolbarPageViewModel(f.Store, f.Loc, AppHost.Get<WindowService>(), f.Availability,
                f.Catalog, NullLogger<ToolbarPageViewModel>.Instance);
            vm.SelectedProfile = vm.Profiles.First(p => ReferenceEquals(p.Profile, images));
            vm.EditingBack = true;
            Dispatcher.UIThread.RunJobs();
            var window = new Window { Content = new ToolbarPage { DataContext = vm }, Width = 1080, Height = 820 };
            window.Show();
            RenderTests.Pump();
            RenderTests.Save(window, "issue-874-placed-action.png");
            window.Close();
        }
        finally { images.BackPresetIds = back; }
    }

    [AvaloniaFact]
    public void Toolbar_actions_tab_renders_for_visual_review()
    {
        TestServices.EnsureInitialized("en");
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = f.PageWithPalette("png");
        Dispatcher.UIThread.RunJobs();
        var tabs = vm.Tabs;
        vm.SelectedTab = tabs.First(t => t.Id == PaletteTab.Actions);
        var window = new Window { Content = new ToolbarPage { DataContext = vm }, Width = 1080, Height = 820 };
        window.Show();
        RenderTests.Pump();
        RenderTests.Save(window, "issue-874-palette-actions.png");
        window.Close();
    }
}
