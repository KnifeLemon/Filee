// The Metadata window opens where it was, also after Filee restarts (#2139), and always fits the screen it opens on:
// a saved size is clamped to the window's minimum and the screen's working area, an off-screen position moves back
// inside, and a position on a screen that's gone opens centred.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Filee.App.Services;
using Filee.App.Views;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public class MetadataWindowPlacementTests
{
    private static readonly PixelRect FullHd = new(0, 0, 1920, 1040); // 1920 × 1080 less the taskbar
    private static readonly Size Designed = new(760, 820);
    private static readonly Size DesignedMin = new(520, 420);

    [Fact]
    public void Settings_json_round_trips_and_missing_reads_as_null()
    {
        var directory = Directory.CreateTempSubdirectory("filee-meta-place-").FullName;
        try
        {
            // Settings written before #2139 omit metadataWindow: it reads as null (default size, centred).
            File.WriteAllText(Path.Combine(directory, "settings.json"), $$"""{"schemaVersion": {{AppSettings.CurrentSchemaVersion}}}""");
            var store = new UserDataStore(directory);
            store.Load();
            Assert.Null(store.Settings.MetadataWindow);

            var changed = 0;
            store.SettingsChanged += (_, _) => changed++;
            store.SaveMetadataWindow(new WindowBounds { X = 180, Y = 90, Width = 640, Height = 580, Maximized = true });
            Assert.Equal(0, changed); // saved quietly, as MainWindow and UiScale are

            var reloaded = new UserDataStore(directory);
            reloaded.Load();
            var saved = Assert.IsType<WindowBounds>(reloaded.Settings.MetadataWindow);
            Assert.Equal((180, 90, 640.0, 580.0, true), (saved.X, saved.Y, saved.Width, saved.Height, saved.Maximized));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void A_saved_placement_fits_a_smaller_screen_and_respects_minimum_size()
    {
        // 1366 × 768 at 125 %: 1093 × 584 device-independent pixels of working area (the taskbar takes 38).
        var scaled = new PixelRect(0, 0, 1366, 730);
        var (size, min, position) = WindowPlacement.Fit(scaled, 1.25, null, Designed, DesignedMin);
        var roomHeight = 730 / 1.25 - 2 * WindowPlacement.Margin - WindowPlacement.Frame;
        Assert.Equal(new Size(Designed.Width, roomHeight), size); // width fits, height shrinks to the room
        Assert.Equal(DesignedMin, min); // minimum still fits both ways
        Assert.Null(position);

        // An even smaller screen where the minimum height itself must give way.
        var tiny = new PixelRect(0, 0, 600, 440);
        var (tinySize, tinyMin, _) = WindowPlacement.Fit(tiny, 1, null, Designed, DesignedMin);
        var tinyRoom = new Size(600 - 2 * WindowPlacement.Margin, 440 - 2 * WindowPlacement.Margin - WindowPlacement.Frame);
        Assert.Equal(tinyRoom, tinySize);
        Assert.Equal(new Size(DesignedMin.Width, tinyRoom.Height), tinyMin);

        // A saved size smaller than MinWidth/MinHeight (e.g. hand-edited) is clamped up to the window's minimum.
        var (clamped, clampedMin, _) = WindowPlacement.Fit(FullHd, 1, new PixelPoint(100, 100), new Size(300, 260), DesignedMin);
        Assert.Equal(DesignedMin, clamped);
        Assert.Equal(DesignedMin, clampedMin);
    }

    [Fact]
    public void An_off_screen_position_is_moved_back_inside_its_screen()
    {
        var savedSize = new Size(640, 580);
        var (size, _, position) = WindowPlacement.Fit(FullHd, 1, new PixelPoint(1600, 900), savedSize, DesignedMin);
        var at = Assert.IsType<PixelPoint>(position);
        Assert.Equal(1920 - 640, at.X);
        Assert.Equal(1040 - (int)(580 + WindowPlacement.Frame), at.Y);
        Assert.Equal(savedSize, size);

        // A second monitor on the left: its coordinates are negative.
        var left = new PixelRect(-1280, 0, 1280, 984);
        var (_, _, onLeft) = WindowPlacement.Fit(left, 1, new PixelPoint(-1350, -30), savedSize, DesignedMin);
        Assert.Equal(new PixelPoint(-1280, 0), onLeft);
    }

    [AvaloniaFact]
    public void A_gone_screen_opens_centred_on_the_primary_screen()
    {
        TestServices.EnsureInitialized("en");
        var window = new MetadataWindow();
        var placement = WindowPlacement.From(new WindowBounds { X = 3000, Y = 200, Width = 640, Height = 540 });

        // ScreenFromPoint returned null (the saved monitor is unplugged): centres on the primary screen, keeping size.
        placement.ApplyTo(window, savedScreen: null, primaryScreen: (FullHd, 1));
        Assert.Equal(WindowStartupLocation.CenterScreen, window.WindowStartupLocation);
        Assert.Equal((640.0, 540.0), (window.Width, window.Height));

        // When the screen is still attached, an off-screen position moves back inside and stays Manual.
        var offEdge = WindowPlacement.From(new WindowBounds { X = 1700, Y = 900, Width = 640, Height = 540 });
        offEdge.ApplyTo(window, savedScreen: (FullHd, 1), primaryScreen: (FullHd, 1));
        Assert.Equal(WindowStartupLocation.Manual, window.WindowStartupLocation);
        Assert.Equal(new PixelPoint(1920 - 640, 1040 - (int)(540 + WindowPlacement.Frame)), window.Position);
    }

    [AvaloniaFact]
    public void The_metadata_window_opens_where_it_was_after_filee_restarts()
    {
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var before = store.Settings.MetadataWindow;
        var folder = Directory.CreateTempSubdirectory("filee-meta-restart-").FullName;
        var file = Path.Combine(folder, "photo.jpg");
        File.WriteAllText(file, "x");
        var tool = store.FindPreset(BuiltInData.MetadataId) ?? BuiltInData.MetadataPresets().Single();
        var first = ActivatorUtilities.CreateInstance<WindowService>(AppHost.Services);
        var second = ActivatorUtilities.CreateInstance<WindowService>(AppHost.Services); // the next start
        try
        {
            store.Settings.MetadataWindow = null;
            first.ShowMetadataWindow([file], tool);
            var win = first.MetadataWindow!;
            Assert.Equal(WindowStartupLocation.CenterScreen, win.WindowStartupLocation);
            Assert.Equal((760.0, 820.0), (win.Width, win.Height));

            win.Width = 600;
            win.Height = 520;
            Pump();
            win.Close();
            Pump();

            var saved = Assert.IsType<WindowBounds>(store.Settings.MetadataWindow);
            Assert.Equal((600.0, 520.0, false), (saved.Width, saved.Height, saved.Maximized));
            var reloaded = new UserDataStore(store.Directory);
            reloaded.Load();
            Assert.Equal((600.0, 520.0), (reloaded.Settings.MetadataWindow?.Width, reloaded.Settings.MetadataWindow?.Height));

            second.ShowMetadataWindow([file], tool);
            Pump();
            Assert.Equal((600.0, 520.0), (second.MetadataWindow!.Width, second.MetadataWindow.Height));
            second.MetadataWindow.Close();
            Pump();
        }
        finally
        {
            first.MetadataWindow?.Close();
            second.MetadataWindow?.Close();
            Pump();
            store.Settings.MetadataWindow = before;
            store.SaveSettings();
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaTheory]
    [InlineData(WindowState.Maximized)]
    [InlineData(WindowState.Minimized)]
    public void Closing_maximized_or_minimized_keeps_the_saved_normal_size(WindowState state)
    {
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var before = store.Settings.MetadataWindow;
        var folder = Directory.CreateTempSubdirectory("filee-meta-state-").FullName;
        var file = Path.Combine(folder, "photo.jpg");
        File.WriteAllText(file, "x");
        var tool = store.FindPreset(BuiltInData.MetadataId) ?? BuiltInData.MetadataPresets().Single();
        var service = ActivatorUtilities.CreateInstance<WindowService>(AppHost.Services);
        try
        {
            store.Settings.MetadataWindow = new WindowBounds { X = 120, Y = 80, Width = 620, Height = 540 };
            service.ShowMetadataWindow([file], tool);
            var win = service.MetadataWindow!;
            Pump();
            win.WindowState = state;
            Pump();
            win.Close();
            Pump();

            var saved = Assert.IsType<WindowBounds>(store.Settings.MetadataWindow);
            Assert.Equal((120, 80, 620.0, 540.0, state == WindowState.Maximized),
                (saved.X, saved.Y, saved.Width, saved.Height, saved.Maximized));
        }
        finally
        {
            service.MetadataWindow?.Close();
            Pump();
            store.Settings.MetadataWindow = before;
            store.SaveSettings();
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void Closing_while_hidden_does_not_overwrite_saved_placement()
    {
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var before = store.Settings.MetadataWindow;
        var folder = Directory.CreateTempSubdirectory("filee-meta-hidden-").FullName;
        var file = Path.Combine(folder, "photo.jpg");
        File.WriteAllText(file, "x");
        var tool = store.FindPreset(BuiltInData.MetadataId) ?? BuiltInData.MetadataPresets().Single();
        var service = ActivatorUtilities.CreateInstance<WindowService>(AppHost.Services);
        try
        {
            store.Settings.MetadataWindow = new WindowBounds { X = 120, Y = 80, Width = 620, Height = 540 };
            service.ShowMetadataWindow([file], tool);
            var win = service.MetadataWindow!;
            win.Width = 700;
            win.Height = 600;
            Pump();
            win.Hide();
            win.Close();
            Pump();

            var saved = Assert.IsType<WindowBounds>(store.Settings.MetadataWindow);
            Assert.Equal((120, 80, 620.0, 540.0, false), (saved.X, saved.Y, saved.Width, saved.Height, saved.Maximized));
        }
        finally
        {
            service.MetadataWindow?.Close();
            Pump();
            store.Settings.MetadataWindow = before;
            store.SaveSettings();
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }

    private static void Pump()
    {
        for (var i = 0; i < 10; i++)
            Dispatcher.UIThread.RunJobs();
    }
}
