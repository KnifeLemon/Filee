using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.ViewModels.Pages;
using Filee.App.Views;
using Filee.App.Views.Pages;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.App.Tests;

/// <summary>UI wiring for no-conversion donut actions (#857): palette, greying, editor, dispatch and toast.</summary>
public class DonutActionsTests
{
    private static Preset Action(string id) => BuiltInData.CreatePresets().Single(p => p.Id == id);

    private sealed class FakeAirDrop(string? reason = null) : IAirDropService
    {
        public string? UnavailableReason(IReadOnlyList<string> paths) => reason;
        public bool TryShare(IReadOnlyList<string> paths, out string? error) { error = reason; return reason is null; }
    }

    private sealed class FakeClipboard : ITextClipboard
    {
        public string? Text { get; private set; }
        public bool SetText(string text) { Text = text; return true; }
    }

    [AvaloniaFact]
    public void Actions_are_greyed_with_the_reason_when_the_platform_or_terminal_is_unavailable()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var availability = new PresetAvailability(AppHost.Get<ConverterCatalog>(), loc,
            packages: Array.Empty<EnginePackageState>(), actions: new DonutActionService(new UnsupportedAirDropService(), new FakeClipboard(),
                new TerminalLauncher(exists: _ => false, os: OSPlatform.Linux), () => OSPlatform.Linux));

        var file = Path.GetTempFileName();
        File.WriteAllText(file, "issue 857");
        FileFormat[] formats = [FormatRegistry.Get("png")];
        Assert.Equal(loc["action.airdrop_macos_only"], availability.Check(Action(Preset.AirDropShareId), formats, [file]));
        Assert.Equal(loc["action.no_terminal"], availability.Check(Action(Preset.OpenTerminalId), formats, [file]));
        Assert.Null(availability.Check(Action(Preset.CopyPathId), formats, [file]));

        var mac = new PresetAvailability(AppHost.Get<ConverterCatalog>(), loc, packages: Array.Empty<EnginePackageState>(),
            actions: new DonutActionService(new FakeAirDrop(), new FakeClipboard(),
                new TerminalLauncher(exists: _ => true, os: OSPlatform.OSX), () => OSPlatform.OSX));
        Assert.Null(mac.Check(Action(Preset.AirDropShareId), formats, [file]));
        Assert.Null(mac.Check(Action(Preset.OpenTerminalId), formats, [file]));
        Assert.Equal(loc["action.airdrop_unavailable"],
            new PresetAvailability(AppHost.Get<ConverterCatalog>(), loc, packages: Array.Empty<EnginePackageState>(),
                actions: new DonutActionService(new FakeAirDrop("action.airdrop_unavailable"), new FakeClipboard(),
                    new TerminalLauncher(), () => OSPlatform.OSX)).Check(Action(Preset.AirDropShareId), formats, [file]));
    }

    [AvaloniaFact]
    public void Palette_shows_an_Actions_tab_and_actions_go_on_a_back_face_or_in_a_group()
    {
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var vm = new ToolbarPageViewModel(store, AppHost.Get<ILocalizer>(), AppHost.Get<WindowService>(),
            AppHost.Get<PresetAvailability>(), AppHost.Get<ConverterCatalog>(), NullLogger<ToolbarPageViewModel>.Instance);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(ToolbarPageViewModel.TabDefinitions, t => t.Id == PaletteTab.Actions);
        Assert.Equal(PaletteTab.Actions, ToolbarPageViewModel.TabOf(Action(Preset.CopyPathId)));
        Assert.Contains(Action(Preset.CopyPathId).Id, vm.VisiblePalette.Select(c => c.PresetId));

        // A front face refuses an action with its own reason; the back accepts it.
        vm.EditingBack = false;
        Assert.False(vm.Insert(Preset.CopyPathId, 0));
        Assert.Equal(AppHost.Get<ILocalizer>()["presets.actions_back"], vm.Message);
        vm.EditingBack = true;
        var backBefore = vm.SliceCount;
        Assert.True(vm.Insert(Preset.CopyPathId, 0));
        Assert.Equal(backBefore + 1, vm.SliceCount);
    }

    [AvaloniaFact]
    public void Action_editor_offers_only_the_label_and_icon()
    {
        TestServices.EnsureInitialized("en");
        var action = Action(Preset.CopyPathId);
        var editor = new PresetEditorViewModel(action, AppHost.Get<ILocalizer>());
        Assert.True(editor.IsAction);
        Assert.False(editor.ShowConversionOutput);
        editor.Name = "Paths, please";
        Assert.True(editor.Apply());
        Assert.Equal("Paths, please", action.Name);
        Assert.Equal(Preset.ActionTarget, action.TargetFormat);
        Assert.Equal(PresetKind.Action, action.Kind);
    }

    [AvaloniaFact]
    public void Toast_shows_action_notices_and_dismisses_them()
    {
        TestServices.EnsureInitialized("en");
        var conversions = AppHost.Get<ConversionService>();
        var before = conversions.ActionNotices.Count;
        var scheduled = new List<TimeSpan>();
        var original = conversions.ScheduleToastDismissal;
        try
        {
            conversions.ScheduleToastDismissal = (action, delay) =>
            {
                scheduled.Add(delay);
                action();
                return new DummyDisposable();
            };
            conversions.ShowActionNotice("Copied 3 paths");
            Assert.Equal(before, conversions.ActionNotices.Count);
            Assert.Equal(TimeSpan.FromSeconds(4), Assert.Single(scheduled));
        }
        finally { conversions.ScheduleToastDismissal = original; }
    }

    private sealed class DummyDisposable : IDisposable { public void Dispose() { } }

    [AvaloniaFact]
    public void Dropping_on_a_copy_path_slice_runs_the_action_and_uses_the_real_file_paths()
    {
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var root = Directory.CreateTempSubdirectory("filee-donut-action-");
        try
        {
            var a = Path.Combine(root.FullName, "one.png");
            var b = Path.Combine(root.FullName, "two.png");
            File.WriteAllText(a, "one");
            File.WriteAllText(b, "two");
            var clipboard = new FakeClipboard();
            var actions = new DonutActionService(new UnsupportedAirDropService(), clipboard, new TerminalLauncher(),
                () => OperatingSystem.IsWindows() ? OSPlatform.Windows : OSPlatform.Linux);
            var conversions = AppHost.Get<ConversionService>();
            var triggers = TriggerServiceLifecycleTests.Create(new TriggerServiceLifecycleTests.DelayedProvider(), () => { });
            var profile = store.Profiles.Single(p => p.Id == "images");
            var before = profile.BackPresetIds;
            profile.BackPresetIds = [Preset.CopyPathId];
            try
            {
                var vm = new RadialViewModel(store, AppHost.Get<ILocalizer>(), AppHost.Get<PresetAvailability>());
                vm.Load([a, b], clickMode: true, backFace: true);
                Assert.Equal(Preset.CopyPathId, vm.PresetAt(0, -1)?.Id);
                var radial = new RadialController(vm, conversions, AppHost.Get<WindowService>(), store,
                    AppHost.Get<IPlatformServices>(), triggers, NullLogger<RadialController>.Instance, actions,
                    AppHost.Get<ILocalizer>());
                var convert = typeof(RadialController).GetMethod("Convert", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var noticesBefore = conversions.ActionNotices.Count;
                convert.Invoke(radial, [0, -1, (IReadOnlyList<string>)[a, b], null]);
                Assert.Equal(noticesBefore + 1, conversions.ActionNotices.Count);
                Assert.Contains("Copied 2 paths", conversions.ActionNotices[0].Text);
                var expected = OperatingSystem.IsWindows()
                    ? $"\"{Path.GetFullPath(a)}\"\r\n\"{Path.GetFullPath(b)}\""
                    : Path.GetFullPath(a) + "\n" + Path.GetFullPath(b);
                Assert.Equal(expected, clipboard.Text);
            }
            finally
            {
                profile.BackPresetIds = before;
                triggers.Dispose();
            }
        }
        finally { root.Delete(true); }
    }

    [AvaloniaFact]
    public void Visuals_show_the_action_slices_and_the_actions_palette_tab()
    {
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var loc = AppHost.Get<ILocalizer>();
        var first = Path.Combine(Directory.CreateTempSubdirectory("filee-actions-visual-").FullName, "dummy.pdf");
        File.WriteAllText(first, "%PDF-1.4\n");
        var profile = store.Profiles.Single(p => p.Id == "pdf");
        var before = profile.BackPresetIds;
        profile.BackPresetIds = [Preset.AirDropShareId, Preset.CopyPathId, Preset.OpenTerminalId];
        var wasMotion = Motion.Enabled;
        Motion.Set(false);
        Window? window = null;
        try
        {
            var radial = new RadialViewModel(store, loc, AppHost.Get<PresetAvailability>());
            radial.Load([first], clickMode: true, backFace: true);
            Assert.Equal(3, radial.Items.Count);
            var donut = new DonutMenu { Items = radial.Items, CenterTitle = "dummy.pdf", OuterRadius = 150 };
            window = new Window { Width = 420, Height = 420, Content = donut };
            window.Show();
            RenderTests.Pump();
            RenderTests.Save(window, "issue-857-donut-actions.png");
            window.Close();
            window = null;
            // With the actions placed, they leave the palette: restore the profile so the Actions tab shows them.
            profile.BackPresetIds = before;

            var vm = new ToolbarPageViewModel(store, loc, AppHost.Get<WindowService>(),
                AppHost.Get<PresetAvailability>(), AppHost.Get<ConverterCatalog>(), NullLogger<ToolbarPageViewModel>.Instance);
            vm.EditingBack = true;
            Dispatcher.UIThread.RunJobs();
            vm.SelectedTab = vm.Tabs.Single(t => t.Id == PaletteTab.Actions);
            window = new Window { Width = 1080, Height = 820, Content = new ToolbarPage { DataContext = vm } };
            window.Show();
            RenderTests.Pump();
            RenderTests.Save(window, "issue-857-actions-palette.png");
        }
        finally
        {
            window?.Close();
            Motion.Set(wasMotion);
            profile.BackPresetIds = before;
            Directory.Delete(Path.GetDirectoryName(first)!, true);
        }
    }

    [AvaloniaFact]
    public void Toast_action_notice_renders_in_the_window()
    {
        TestServices.EnsureInitialized("en");
        var conversions = AppHost.Get<ConversionService>();
        var scheduled = new List<TimeSpan>();
        var original = conversions.ScheduleToastDismissal;
        try
        {
            conversions.ScheduleToastDismissal = (_, delay) => { scheduled.Add(delay); return new DummyDisposable(); };
            conversions.ShowActionNotice("Copied 3 paths");
            var window = new ToastWindow { DataContext = conversions };
            window.Show();
            for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
            Assert.True(window.IsVisible);
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            using var stream = File.Create(TestServices.ScreenshotPath("issue-857-toast.png"));
            frame.Save(stream, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            window.Close();
            conversions.ActionNotices.Clear();
        }
        finally { conversions.ScheduleToastDismissal = original; }
    }
}
