// The palette tabs, the search and the chip input on the real ToolbarPage: what the user sees and can do in the
// "available presets" column (tests/Filee.App.Tests/ToolbarEditorTests.cs checks the view model behind it).

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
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
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public class ToolbarPaletteViewTests
{
    [AvaloniaFact]
    public async Task Dragging_a_chip_near_the_top_edge_scrolls_up_on_the_real_dispatcher_timer()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        f.Store.Presets.Clear();
        for (var i = 0; i < 60; i++)
            f.Store.Presets.Add(new Preset { Id = $"scroll-{i}", Name = $"Scroll fixture preset {i:00}", TargetFormat = "jpg" });
        using var vm = f.PageWithPalette("png");
        Dispatcher.UIThread.RunJobs();
        using var view = new View(vm);
        view.Window.Height = 560;
        RenderTests.Pump();
        var scroller = (ScrollViewer)view.Window.Content!;
        var chip = view.Chip("scroll-59");
        chip.BringIntoView();
        RenderTests.Pump();
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height);
        Assert.True(scroller.Offset.Y > 0);
        var from = view.Center(chip);
        var hit = view.Window.InputHitTest(from) as Visual;
        Assert.True(hit == chip || chip.IsVisualAncestorOf(hit));
        view.Window.MouseDown(from, MouseButton.Left);
        view.Window.MouseMove(from.WithY(from.Y - 8), RawInputModifiers.LeftMouseButton);
        RenderTests.Pump();
        Assert.True(view.Ghost.IsVisible);
        var y0 = scroller.Offset.Y;
        var edge = scroller.TranslatePoint(new Point(scroller.Viewport.Width / 2, 12), view.Window)!.Value;
        view.Window.MouseMove(edge, RawInputModifiers.LeftMouseButton);
        var count = 0;
        var done = new TaskCompletionSource();
        var timer = ToolbarPage.CreateScrollTimer(TimeSpan.FromMilliseconds(16), () =>
        {
            if (++count == 10)
                done.TrySetResult();
        });
        timer.Start();
        try
        {
            await done.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(10, count);
            Assert.True(view.Ghost.IsVisible);
            Console.WriteLine($"Real timer deliveries: {count}; outer offset before: {y0}; after: {scroller.Offset.Y}; extent: {scroller.Extent.Height}; viewport: {scroller.Viewport.Height}");
            Assert.True(scroller.Offset.Y < y0, $"Expected upward scrolling: before={y0}, after={scroller.Offset.Y}, counter={count}");
        }
        finally
        {
            timer.Stop();
            view.Window.MouseUp(edge, MouseButton.Left);
        }
    }
    private sealed class ManualScrollTicks
    {
        private sealed class Registration(TimeSpan interval, Action tick)
        {
            public readonly TimeSpan Interval = interval;
            public readonly Action Tick = tick;
            public TimeSpan Due;
            public bool Active;
            public int Starts;
            public int Deliveries;
        }

        private readonly List<Registration> _registrations = [];
        private TimeSpan _now;
        public int RegistrationCount => _registrations.Count;
        public int ActiveCount => _registrations.Count(r => r.Active);
        public int StartCount(int index = 0) => _registrations[index].Starts;
        public int DeliveryCount(int index = 0) => _registrations[index].Deliveries;

        public (Action Start, Action Stop) CreateTimer(TimeSpan interval, Action tick)
        {
            var registration = new Registration(interval, tick);
            _registrations.Add(registration);
            return (() =>
            {
                registration.Starts++;
                if (registration.Active)
                    return;
                registration.Active = true;
                registration.Due = _now + interval;
            }, () => registration.Active = false);
        }

        public void Advance(TimeSpan elapsed)
        {
            var until = _now + elapsed;
            while (true)
            {
                var next = TimeSpan.MaxValue;
                foreach (var registration in _registrations)
                    if (registration.Active && registration.Due < next)
                        next = registration.Due;
                if (next > until)
                    break;
                _now = next;
                foreach (var registration in _registrations)
                {
                    if (!registration.Active || registration.Due != next)
                        continue;
                    registration.Due += registration.Interval;
                    registration.Deliveries++;
                    registration.Tick();
                }
            }
            _now = until;
        }
    }

    private static readonly TimeSpan ScrollPeriod = TimeSpan.FromMilliseconds(16);
    private static readonly TimeSpan TenScrollPeriods = TimeSpan.FromMilliseconds(160);

    private static void ScrollPresets(PresetAvailabilityTests.Fixture f)
    {
        f.Store.Presets.Clear();
        for (var i = 0; i < 60; i++)
            f.Store.Presets.Add(new Preset { Id = $"scroll-{i}", Name = $"Scroll fixture preset {i:00}", TargetFormat = "jpg" });
        f.Store.Presets.Add(new Preset
        {
            Id = "scroll-group",
            Name = "Scroll fixture group",
            Kind = PresetKind.Group,
            SubPresetIds = ["scroll-0", "scroll-1", "scroll-2"]
        });
        f.Store.Presets.Add(new Preset
        {
            Id = "scroll-palette-group",
            Name = "Scroll palette group",
            Kind = PresetKind.Group,
            SubPresetIds = ["scroll-3"]
        });
    }

    private static ToolbarPageViewModel ScrollPage(PresetAvailabilityTests.Fixture f, out ToolbarProfile profile)
    {
        ScrollPresets(f);
        profile = Profile("scroll-profile", "png");
        profile.PresetIds = ["scroll-0", "scroll-group", "scroll-1"];
        profile.BackPresetIds = ["scroll-0", "scroll-group", "scroll-1"];
        var vm = f.Page(profile);
        Dispatcher.UIThread.RunJobs();
        return vm;
    }

    private static Point InWindow(View view, Point inScroller) => view.Scroller.TranslatePoint(inScroller, view.Window)!.Value;
    private static Point Edge(View view, bool bottom = false) => InWindow(view,
        new Point(view.Scroller.Viewport.Width / 2, bottom ? view.Scroller.Viewport.Height - 12 : 12));

    private static void AssertHit(View view, Control target, Point at)
    {
        // Hit testing uses the rendered scene, not just the newly arranged control bounds.
        RenderTests.Pump();
        var hit = view.Window.InputHitTest(at) as Visual;
        Assert.True(hit == target || target.IsVisualAncestorOf(hit), $"Expected {target.Name} at {at}, hit {hit?.GetType().Name}");
    }

    private static void StartBottomChip(View view)
    {
        var chip = view.Chip("scroll-59");
        chip.BringIntoView();
        RenderTests.Pump();
        Assert.True(view.Scroller.Extent.Height > view.Scroller.Viewport.Height);
        Assert.True(view.Scroller.Offset.Y > 0);
        var from = view.Center(chip);
        AssertHit(view, chip, from);
        view.Window.MouseDown(from, MouseButton.Left);
        view.Window.MouseMove(from.WithY(from.Y - 8), RawInputModifiers.LeftMouseButton);
        Assert.True(view.Ghost.IsVisible);
    }

    private static int DonutField(View view, string name) =>
        (int)typeof(DonutMenu).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(view.Donut)!;

    private static void AssertCleared(View view, ManualScrollTicks driver)
    {
        Assert.Equal(0, driver.ActiveCount);
        Assert.False(view.Ghost.IsVisible);
        Assert.Equal(-1, DonutField(view, "_previewSlot"));
        Assert.Equal(-1, DonutField(view, "_dimmedIndex"));
        Assert.DoesNotContain("over", view.Box.Classes);
    }

    private static void AssertStopped(View view, ManualScrollTicks driver)
    {
        AssertCleared(view, driver);
        view.Window.UpdateLayout();
        var offset = view.Scroller.Offset;
        var delivered = driver.DeliveryCount();
        driver.Advance(TenScrollPeriods);
        Assert.Equal(delivered, driver.DeliveryCount());
        Assert.Equal(offset, view.Scroller.Offset);
    }

    private static void AdvanceWithPositiveControl(ManualScrollTicks driver)
    {
        var count = 0;
        var timer = driver.CreateTimer(ScrollPeriod, () => count++);
        timer.Start();
        driver.Advance(TenScrollPeriods);
        timer.Stop();
        Assert.Equal(10, count);
    }

    [Fact]
    public void Manual_scroll_driver_delivers_only_started_timers_for_ten_periods()
    {
        var driver = new ManualScrollTicks();
        var count = 0;
        var timer = driver.CreateTimer(ScrollPeriod, () => count++);
        Assert.Equal(1, driver.RegistrationCount);
        driver.Advance(TenScrollPeriods);
        Assert.Equal(0, count);
        timer.Start();
        driver.Advance(TimeSpan.FromMilliseconds(8));
        timer.Start();
        driver.Advance(TimeSpan.FromMilliseconds(152));
        Assert.Equal(10, count);
        Assert.Equal(10, driver.DeliveryCount());
        timer.Stop();
        driver.Advance(TenScrollPeriods);
        Assert.Equal(10, count);
        Assert.Equal(0, driver.ActiveCount);
        var stoppedDuringTick = 0;
        Action stop = null!;
        var reentrant = driver.CreateTimer(ScrollPeriod, () => { stoppedDuringTick++; stop(); });
        stop = reentrant.Stop;
        reentrant.Start();
        driver.Advance(TenScrollPeriods);
        Assert.Equal(1, stoppedDuringTick);
    }

    private static async Task ObserveRealTicks()
    {
        var count = 0;
        var done = new TaskCompletionSource();
        var timer = ToolbarPage.CreateScrollTimer(ScrollPeriod, () =>
        {
            if (++count == 10)
                done.TrySetResult();
        });
        timer.Start();
        try
        {
            await done.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(10, count);
        }
        finally { timer.Stop(); }
    }

    [AvaloniaFact]
    public async Task Default_scroll_timer_stops_delivering_after_stop()
    {
        var count = 0;
        var timer = ToolbarPage.CreateScrollTimer(ScrollPeriod, () => count++);
        timer.Start();
        try
        {
            await ObserveRealTicks();
            Assert.True(count > 0);
        }
        finally { timer.Stop(); }
        var stoppedAt = count;
        await ObserveRealTicks();
        Assert.Equal(stoppedAt, count);
    }

    [AvaloniaTheory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void Dragging_a_chip_or_slice_near_the_top_or_bottom_edge_scrolls_until_the_bounds(bool chip, bool bottom)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ScrollPage(f, out _);
        var driver = new ManualScrollTicks();
        using var view = new View(vm, driver.CreateTimer, height: 560);
        Assert.Equal(1, driver.RegistrationCount);
        Assert.Equal(0, driver.ActiveCount);
        if (chip)
            StartBottomChip(view);
        else
            view.DragSlice(0, Edge(view, bottom));
        Assert.Equal(1, driver.StartCount());
        Assert.Equal(1, driver.ActiveCount);
        var max = view.Scroller.Extent.Height - view.Scroller.Viewport.Height;
        Assert.True(max > 28);
        view.Scroller.Offset = view.Scroller.Offset.WithY(max / 2);
        view.Scroller.UpdateLayout();
        var edge = Edge(view, bottom);
        view.Window.MouseMove(edge, RawInputModifiers.LeftMouseButton);
        var y0 = view.Scroller.Offset.Y;
        AdvanceWithPositiveControl(driver);
        Assert.Equal(10, driver.DeliveryCount());
        Assert.Equal(y0 + (bottom ? 140 : -140), view.Scroller.Offset.Y, 5);

        foreach (var pause in new[] { new Point(view.Scroller.Viewport.Width / 2, view.Scroller.Viewport.Height / 2),
            new Point(-1, 12), new Point(view.Scroller.Viewport.Width, 12), new Point(200, -1), new Point(200, view.Scroller.Viewport.Height) })
        {
            view.Window.MouseMove(InWindow(view, pause), RawInputModifiers.LeftMouseButton);
            var paused = view.Scroller.Offset;
            driver.Advance(TenScrollPeriods);
            Assert.Equal(paused, view.Scroller.Offset);
            Assert.True(view.Ghost.IsVisible);
        }
        view.Window.MouseMove(edge, RawInputModifiers.LeftMouseButton);
        var resumed = view.Scroller.Offset.Y;
        driver.Advance(ScrollPeriod);
        Assert.Equal(resumed + (bottom ? 14 : -14), view.Scroller.Offset.Y, 5);
        driver.Advance(TimeSpan.FromMilliseconds(16 * (Math.Ceiling(max / 14) + 1)));
        Assert.Equal(bottom ? max : 0, view.Scroller.Offset.Y, 5);
        var boundary = view.Scroller.Offset;
        driver.Advance(TenScrollPeriods);
        Assert.Equal(boundary, view.Scroller.Offset);
        view.Window.MouseUp(edge, MouseButton.Left);
        AssertStopped(view, driver);
    }

    [AvaloniaFact]
    public void A_page_that_fits_keeps_its_offset_during_an_active_edge_drag()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ScrollPage(f, out _);
        var driver = new ManualScrollTicks();
        using var view = new View(vm, driver.CreateTimer, height: 4000);
        Assert.True(view.Scroller.Extent.Height <= view.Scroller.Viewport.Height);
        view.DragSlice(0, Edge(view));
        Assert.Equal(1, driver.ActiveCount);
        driver.Advance(TenScrollPeriods);
        Assert.Equal(0, view.Scroller.Offset.Y);
        view.Window.MouseUp(Edge(view), MouseButton.Left);
        AssertStopped(view, driver);
    }

    private static Point DonutSlot(View view, int slot, int count)
    {
        var center = new Point(view.Donut.Bounds.Width / 2, view.Donut.Bounds.Height / 2);
        return view.Donut.TranslatePoint(DonutGeometry.PointAt(center, view.Donut.OuterRadius * 0.75,
            DonutGeometry.MidAngle(slot, count)), view.Window)!.Value;
    }

    private static int ExpectedSlot(View view, Point inWindow, bool adding)
    {
        var point = view.Window.TranslatePoint(inWindow, view.Donut)!.Value;
        var center = new Point(view.Donut.Bounds.Width / 2, view.Donut.Bounds.Height / 2);
        var count = view.Donut.Items!.Count;
        var hit = view.Donut.HitTest(point);
        return hit.Kind == DonutHitKind.Center ? adding ? count : -1
            : hit.Kind is DonutHitKind.Segment or DonutHitKind.EditButton
                ? DonutGeometry.IndexAt(DonutGeometry.AngleOf(center, point), adding ? count + 1 : count) : -1;
    }

    [AvaloniaTheory]
    [InlineData("insert")]
    [InlineData("move")]
    [InlineData("remove")]
    public void Auto_scroll_under_a_still_pointer_updates_ghost_preview_and_drop_target(string operation)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ScrollPage(f, out var profile);
        var driver = new ManualScrollTicks();
        using var view = new View(vm, driver.CreateTimer, height: 560);
        var adding = operation == "insert";
        if (adding)
            StartBottomChip(view);
        else
        {
            view.DragSlice(0, Edge(view, true));
            if (operation == "move")
            {
                view.Scroller.Offset = view.Scroller.Offset.WithY(600);
                view.Scroller.UpdateLayout();
            }
        }
        var root = view.Page.FindControl<Grid>("Root")!;
        var x = operation == "remove" ? view.Center(view.Box).X : view.Center(view.Donut).X;
        var pointer = Edge(view, operation == "remove").WithX(x);
        view.Window.MouseMove(pointer, RawInputModifiers.LeftMouseButton);
        var initialOffset = view.Scroller.Offset.Y;
        var previousSlot = DonutField(view, "_previewSlot");
        var changedPreview = false;
        var reached = false;
        for (var tick = 0; tick < 250; tick++)
        {
            driver.Advance(ScrollPeriod);
            var expected = ExpectedSlot(view, pointer, adding);
            var overPalette = new Rect(view.Box.Bounds.Size).Contains(view.Window.TranslatePoint(pointer, view.Box)!.Value);
            var removing = !adding && overPalette;
            Assert.Equal(removing ? -1 : expected, DonutField(view, "_previewSlot"));
            Assert.Equal(removing, view.Box.Classes.Contains("over"));
            changedPreview |= previousSlot != DonutField(view, "_previewSlot");
            // Layout the ghost after checking the target, so this cannot repair stale target coordinates.
            view.Ghost.UpdateLayout();
            var inRoot = view.Window.TranslatePoint(pointer, root)!.Value;
            var wanted = root.TranslatePoint(inRoot + new Point(12, 12), view.Window)!.Value;
            var actual = view.Ghost.TranslatePoint(default, view.Window)!.Value;
            Assert.Equal(wanted.X, actual.X, 5);
            Assert.Equal(wanted.Y, actual.Y, 5);
            Assert.True(view.Ghost.IsVisible);
            if (operation == "remove" ? removing : expected >= 0 && (adding || expected != 0))
            {
                var before = profile.PresetIds.ToList();
                if (adding)
                    before.Insert(expected, "scroll-59");
                else if (operation == "remove")
                    before.RemoveAt(0);
                else
                {
                    var moved = before[0];
                    before.RemoveAt(0);
                    before.Insert(expected, moved);
                }
                view.Window.MouseUp(pointer, MouseButton.Left);
                Assert.Equal(before, profile.PresetIds);
                Assert.Equal(before, view.Donut.Items!.Select(i => i.Id));
                reached = true;
                break;
            }
        }
        Assert.True(reached);
        Assert.NotEqual(initialOffset, view.Scroller.Offset.Y);
        Assert.True(changedPreview || operation == "remove");
        AssertStopped(view, driver);
    }

    [AvaloniaTheory]
    [InlineData("front", "preset", false)]
    [InlineData("front", "preset", true)]
    [InlineData("back", "preset", false)]
    [InlineData("back", "preset", true)]
    [InlineData("group", "preset", false)]
    [InlineData("group", "preset", true)]
    [InlineData("front", "group", false)]
    [InlineData("front", "group", true)]
    [InlineData("back", "group", false)]
    [InlineData("back", "group", true)]
    [InlineData("front", "slice", false)]
    [InlineData("front", "slice", true)]
    [InlineData("back", "slice", false)]
    [InlineData("back", "slice", true)]
    [InlineData("front", "group slice", false)]
    [InlineData("front", "group slice", true)]
    [InlineData("group", "slice", false)]
    [InlineData("group", "slice", true)]
    public void Auto_scroll_completes_every_toolbar_drag_path(string face, string source, bool holeOrRemove)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ScrollPage(f, out var profile);
        if (face == "back")
            vm.EditingBack = true;
        if (face == "group")
            vm.OpenGroupAt(1);
        var driver = new ManualScrollTicks();
        using var view = new View(vm, driver.CreateTimer, height: 560);
        var list = face == "group" ? f.Preset("scroll-group").SubPresetIds : face == "back" ? profile.BackPresetIds! : profile.PresetIds;
        var expected = list.ToList();
        var chip = source is "preset" or "group";
        var id = source == "group" ? "scroll-palette-group" : "scroll-59";
        var fromIndex = source == "group slice" ? 1 : 0;
        if (chip)
        {
            var border = view.Chip(id);
            border.BringIntoView();
            RenderTests.Pump();
            var from = view.Center(border);
            AssertHit(view, border, from);
            view.Window.MouseDown(from, MouseButton.Left);
            view.Window.MouseMove(Edge(view, source == "group"), RawInputModifiers.LeftMouseButton);
        }
        else
            view.DragSlice(fromIndex, Edge(view, true));
        Assert.True(view.Ghost.IsVisible);
        var y0 = view.Scroller.Offset.Y;
        driver.Advance(TenScrollPeriods);
        Assert.NotEqual(y0, view.Scroller.Offset.Y);
        // Return the destination to view using only the active drag's edge timer.
        var removing = !chip && holeOrRemove;
        var destination = removing ? Edge(view, true).WithX(view.Center(view.Box).X) : Edge(view).WithX(view.Center(view.Donut).X);
        view.Window.MouseMove(destination, RawInputModifiers.LeftMouseButton);
        if (removing)
        {
            driver.Advance(TenScrollPeriods);
            destination = Edge(view, true).WithX(view.Center(view.Box).X);
        }
        else
            driver.Advance(TimeSpan.FromMilliseconds(16 * 250));
        view.Window.UpdateLayout();
        if (!removing)
            destination = holeOrRemove ? view.Center(view.Donut) : DonutSlot(view, chip ? 1 : 2, expected.Count + (chip ? 1 : 0));
        AssertHit(view, removing ? view.Box : view.Donut, destination);
        view.Window.MouseMove(destination, RawInputModifiers.LeftMouseButton);
        if (removing)
        {
            Assert.Contains("over", view.Box.Classes);
            expected.RemoveAt(fromIndex);
        }
        else if (chip)
        {
            var slot = holeOrRemove ? expected.Count : 1;
            Assert.Equal(slot, DonutField(view, "_previewSlot"));
            expected.Insert(slot, id);
        }
        else
        {
            Assert.Equal(2, DonutField(view, "_previewSlot"));
            var moved = expected[fromIndex];
            expected.RemoveAt(fromIndex);
            expected.Insert(2, moved);
        }
        view.Window.MouseUp(destination, MouseButton.Left);
        Assert.Equal(expected, list);
        Assert.Equal(expected, view.Donut.Items!.Select(i => i.Id));
        AssertStopped(view, driver);
    }

    [AvaloniaTheory]
    [InlineData("hover")]
    [InlineData("short press")]
    [InlineData("unavailable")]
    [InlineData("right click")]
    [InlineData("double click")]
    [InlineData("enter")]
    [InlineData("apps")]
    [InlineData("shift f10")]
    public void Non_drag_interactions_do_not_start_auto_scroll(string interaction)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ScrollPage(f, out _);
        var driver = new ManualScrollTicks();
        using var view = new View(vm, driver.CreateTimer, height: 560);
        var windows = OpenMain();
        try
        {
            if (interaction == "unavailable")
            {
                f.Preset("scroll-59").TargetFormat = "wav";
                f.Store.SaveLibrary();
                vm.PaletteSearch = "Scroll fixture preset 59";
                RenderTests.Pump();
            }
            var border = view.Chip("scroll-59");
            border.BringIntoView();
            RenderTests.Pump();
            var at = view.Center(border);
            AssertHit(view, border, at);
            switch (interaction)
            {
                case "hover": view.Window.MouseMove(Edge(view)); break;
                case "short press":
                    view.Window.MouseDown(at, MouseButton.Left);
                    view.Window.MouseMove(at + new Point(2, 2), RawInputModifiers.LeftMouseButton);
                    break;
                case "unavailable":
                    Assert.False(((PaletteChip)border.DataContext!).CanAdd);
                    view.Window.MouseDown(at, MouseButton.Left);
                    view.Window.MouseMove(Edge(view), RawInputModifiers.LeftMouseButton);
                    break;
                case "right click": view.Click(border, MouseButton.Right); break;
                case "double click": DoubleTap(border); break;
                default:
                    Assert.True(border.Focus());
                    view.Window.KeyPress(interaction == "enter" ? Key.Enter : interaction == "apps" ? Key.Apps : Key.F10,
                        interaction == "shift f10" ? RawInputModifiers.Shift : RawInputModifiers.None, PhysicalKey.None, null);
                    break;
            }
            Assert.Equal(0, driver.StartCount());
            Assert.Equal(0, driver.ActiveCount);
            var offset = view.Scroller.Offset;
            AdvanceWithPositiveControl(driver);
            Assert.Equal(offset, view.Scroller.Offset);
            Assert.False(view.Ghost.IsVisible);
            view.Window.MouseUp(at, MouseButton.Left);
        }
        finally { CloseMain(windows); }
    }

    [AvaloniaTheory]
    [InlineData("release")]
    [InlineData("capture loss")]
    [InlineData("press again")]
    [InlineData("face")]
    [InlineData("profile")]
    [InlineData("slices")]
    [InlineData("detach")]
    public void Ending_or_leaving_a_drag_stops_auto_scroll_and_clears_visuals(string ending)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ScrollPage(f, out _);
        var driver = new ManualScrollTicks();
        using var view = new View(vm, driver.CreateTimer, height: 560);
        view.DragSlice(0, Edge(view, true));
        driver.Advance(ScrollPeriod);
        Assert.True(view.Scroller.Offset.Y > 0);
        switch (ending)
        {
            case "release": view.Window.MouseUp(Edge(view, true), MouseButton.Left); break;
            case "capture loss": view.Pressed!.Capture(null); break;
            case "press again":
                view.Donut.RaiseEvent(new PointerPressedEventArgs(view.Donut, view.Pressed!, view.Window, Edge(view), 0,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
                break;
            case "face": vm.EditingBack = true; break;
            case "profile":
                var other = Profile("scroll-other", "png");
                f.Store.Profiles.Add(other);
                vm.Profiles.Add(new ProfileItemViewModel(other, f.Loc));
                vm.SelectedProfile = vm.Profiles[^1];
                break;
            case "slices": vm.RemoveAt(0); break;
            case "detach": view.Scroller.Content = null; break;
        }
        RenderTests.Pump();
        AssertStopped(view, driver);
        view.Window.MouseUp(Edge(view), MouseButton.Left);
        if (ending == "detach")
            view.Scroller.Content = view.Page;
        RenderTests.Pump();
        StartBottomChip(view);
        Assert.Equal(1, driver.ActiveCount);
        view.Window.MouseMove(Edge(view), RawInputModifiers.LeftMouseButton);
        var y0 = view.Scroller.Offset.Y;
        driver.Advance(ScrollPeriod);
        Assert.True(view.Scroller.Offset.Y < y0);
        view.Window.MouseUp(Edge(view), MouseButton.Left);
        AssertStopped(view, driver);
    }

    private static Pointer StartPenSlice(View view, Point to)
    {
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Pen, true);
        var from = view.Slice(0);
        AssertHit(view, view.Donut, from);
        view.Donut.RaiseEvent(new PointerPressedEventArgs(view.Donut, pointer, view.Window, from, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
        MovePen(view, pointer, to);
        Assert.Null(pointer.Captured);
        Assert.True(view.Ghost.IsVisible);
        return pointer;
    }

    private static void MovePen(View view, IPointer pointer, Point at) => view.Donut.RaiseEvent(
        new PointerEventArgs(InputElement.PointerMovedEvent, view.Donut, pointer, view.Window, at, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));

    [AvaloniaFact]
    public void Leaving_the_page_stops_an_uncaptured_pen_drag_without_capture_loss()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ScrollPage(f, out _);
        var driver = new ManualScrollTicks();
        using var view = new View(vm, driver.CreateTimer, height: 560);
        var lost = 0;
        view.Page.FindControl<Grid>("Root")!.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => lost++, RoutingStrategies.Direct);
        var pointer = StartPenSlice(view, Edge(view, true));
        Assert.Equal(1, driver.ActiveCount);
        driver.Advance(ScrollPeriod);
        Assert.True(view.Scroller.Offset.Y > 0);
        Assert.Null(pointer.Captured);
        Assert.Null(vm.OpenGroup);
        Assert.False(vm.IsAdjustingLook);
        Assert.Equal(0, lost);
        view.Scroller.Content = null;
        Assert.Equal(0, lost);
        RenderTests.Pump();
        Assert.Null(pointer.Captured);
        AssertStopped(view, driver);
    }

    [AvaloniaFact]
    public void Deactivating_the_window_stops_auto_scroll_and_clears_drag_visuals()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ScrollPage(f, out _);
        var driver = new ManualScrollTicks();
        using var view = new View(vm, driver.CreateTimer, height: 560);
        StartBottomChip(view);
        view.Window.MouseMove(Edge(view), RawInputModifiers.LeftMouseButton);
        var y0 = view.Scroller.Offset.Y;
        driver.Advance(ScrollPeriod);
        Assert.True(view.Scroller.Offset.Y < y0);
        var owner = view.Pressed!;
        var lost = 0;
        view.Page.FindControl<Grid>("Root")!.AddHandler(InputElement.PointerCaptureLostEvent, (_, e) =>
        {
            if (e.Pointer == owner)
                lost++;
        }, RoutingStrategies.Direct);
        var deactivated = 0;
        var activated = 0;
        view.Window.Deactivated += (_, _) => deactivated++;
        view.Window.Activated += (_, _) => activated++;
        Assert.True(view.Window.IsActive);
        view.Window.Hide();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, deactivated);
        Assert.False(view.Window.IsActive);
        Assert.Same(view.Window, TopLevel.GetTopLevel(view.Page));
        Assert.Equal(0, lost);
        AssertStopped(view, driver);
        view.Window.Show();
        view.Window.Activate();
        Dispatcher.UIThread.RunJobs();
        Assert.True(activated > 0);
        Assert.True(view.Window.IsActive);
        Assert.Equal(0, lost);
        view.Window.MouseUp(Edge(view), MouseButton.Left);
        StartBottomChip(view);
        Assert.Equal(1, driver.ActiveCount);
        view.Window.MouseMove(Edge(view), RawInputModifiers.LeftMouseButton);
        y0 = view.Scroller.Offset.Y;
        driver.Advance(ScrollPeriod);
        Assert.True(view.Scroller.Offset.Y < y0);
        view.Window.MouseUp(Edge(view), MouseButton.Left);
        AssertStopped(view, driver);
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Changing_the_edited_group_ends_a_drag_without_changing_either_list(bool leaving, bool chip)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ScrollPage(f, out var profile);
        if (leaving)
            vm.OpenGroupAt(1);
        var driver = new ManualScrollTicks();
        using var view = new View(vm, driver.CreateTimer, height: 560);
        var front = profile.PresetIds.ToList();
        var back = profile.BackPresetIds!.ToList();
        var group = f.Preset("scroll-group");
        var children = group.SubPresetIds.ToList();
        Assert.Equal(front[0], children[0]);
        var lost = 0;
        if (chip)
        {
            StartBottomChip(view);
            view.Window.MouseMove(Edge(view), RawInputModifiers.LeftMouseButton);
        }
        else
            view.DragSlice(0, Edge(view, true));
        var y0 = view.Scroller.Offset.Y;
        driver.Advance(ScrollPeriod);
        Assert.NotEqual(y0, view.Scroller.Offset.Y);
        view.Page.FindControl<Grid>("Root")!.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => lost++, RoutingStrategies.Direct);
        if (leaving)
            vm.CloseGroupCommand.Execute(null);
        else
            vm.OpenGroupAt(1);
        Assert.Equal(0, lost);
        RenderTests.Pump();
        AssertStopped(view, driver);
        view.Donut.BringIntoView();
        RenderTests.Pump();
        var destination = view.Center(view.Donut);
        AssertHit(view, view.Donut, destination);
        view.Window.MouseUp(destination, MouseButton.Left);
        Assert.Equal(front, profile.PresetIds);
        Assert.Equal(back, profile.BackPresetIds);
        Assert.Equal(children, group.SubPresetIds);
    }

    [AvaloniaFact]
    public void Narrow_window_scrolls_the_outer_viewer_while_keeping_horizontal_offset_and_scaled_donut_drop()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ScrollPage(f, out var profile);
        var driver = new ManualScrollTicks();
        using var view = new View(vm, driver.CreateTimer, width: 740, height: 560);
        var editor = view.Page.FindControl<ScrollViewer>("EditorScroller")!;
        Assert.True(editor.Extent.Width > editor.Viewport.Width);
        editor.Offset = editor.Offset.WithX(40);
        editor.UpdateLayout();
        var horizontal = editor.Offset.X;
        Assert.True(horizontal > 0);
        var fit = view.Page.FindControl<Viewbox>("DonutFit")!;
        Assert.True(fit.Bounds.Width < view.Donut.Bounds.Width);
        StartBottomChip(view);
        horizontal = editor.Offset.X;
        Assert.True(horizontal > 0);
        view.Window.MouseMove(Edge(view), RawInputModifiers.LeftMouseButton);
        var y0 = view.Scroller.Offset.Y;
        driver.Advance(TenScrollPeriods);
        Assert.True(view.Scroller.Offset.Y < y0);
        Assert.Equal(horizontal, editor.Offset.X);
        driver.Advance(TimeSpan.FromMilliseconds(16 * 250));
        var destination = DonutSlot(view, 1, profile.PresetIds.Count + 1);
        AssertHit(view, view.Donut, destination);
        view.Window.MouseMove(destination, RawInputModifiers.LeftMouseButton);
        Assert.Equal(1, DonutField(view, "_previewSlot"));
        view.Window.MouseUp(destination, MouseButton.Left);
        Assert.Equal(["scroll-0", "scroll-59", "scroll-group", "scroll-1"], profile.PresetIds);
        Assert.Equal(profile.PresetIds, view.Donut.Items!.Select(i => i.Id));
        Assert.Equal(horizontal, editor.Offset.X);
        AssertStopped(view, driver);
    }

    [AvaloniaFact]
    public void Main_window_hosts_toolbar_page_inside_outer_page_scroller()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        var (window, page, _) = DonutEditorTests.Open();
        try { Assert.Same(window.FindControl<ScrollViewer>("PageScroller"), page.FindAncestorOfType<ScrollViewer>()); }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dragging_the_preview_window_handle_does_not_scroll_the_toolbar_page(bool group)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ScrollPage(f, out _);
        var driver = new ManualScrollTicks();
        using var view = new View(vm, driver.CreateTimer, height: 560);
        if (group)
            vm.OpenGroupAt(1);
        else
            vm.AdjustLookCommand.Execute(null);
        RenderTests.Pump();
        var preview = view.Page.Preview!;
        Assert.True(preview.IsVisible);
        var middle = new Point(preview.Bounds.Width / 2, preview.Bounds.Height / 2);
        preview.MouseDown(middle, MouseButton.Left);
        preview.Position = new PixelPoint(preview.Position.X + 30, preview.Position.Y + 30);
        preview.MouseMove(middle, RawInputModifiers.LeftMouseButton);
        Assert.True(preview.IsDragging);
        var y0 = view.Scroller.Offset.Y;
        AdvanceWithPositiveControl(driver);
        Assert.Equal(0, driver.StartCount());
        Assert.Equal(y0, view.Scroller.Offset.Y);
        preview.MouseUp(middle, MouseButton.Left);
        Assert.False(view.Ghost.IsVisible);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Auto_scroll_in_open_group_editing_works_while_the_preview_window_is_open(bool slice)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ScrollPage(f, out _);
        vm.OpenGroupAt(1);
        var driver = new ManualScrollTicks();
        using var view = new View(vm, driver.CreateTimer, height: 560);
        Assert.True(view.Page.Preview!.IsVisible);
        if (slice)
            view.DragSlice(0, Edge(view, true));
        else
        {
            StartBottomChip(view);
            view.Window.MouseMove(Edge(view), RawInputModifiers.LeftMouseButton);
        }
        var y0 = view.Scroller.Offset.Y;
        driver.Advance(TenScrollPeriods);
        Assert.NotEqual(y0, view.Scroller.Offset.Y);
        view.Window.MouseMove(Edge(view), RawInputModifiers.LeftMouseButton);
        driver.Advance(TimeSpan.FromMilliseconds(16 * 250));
        var destination = slice ? DonutSlot(view, 2, 3) : view.Center(view.Donut);
        AssertHit(view, view.Donut, destination);
        view.Window.MouseMove(destination, RawInputModifiers.LeftMouseButton);
        view.Window.MouseUp(destination, MouseButton.Left);
        Assert.Equal(slice ? ["scroll-1", "scroll-2", "scroll-0"] : ["scroll-0", "scroll-1", "scroll-2", "scroll-59"],
            f.Preset("scroll-group").SubPresetIds);
        Assert.True(view.Page.Preview.IsVisible);
        AssertStopped(view, driver);
    }

    [AvaloniaFact]
    public void Auto_scroll_cancels_active_smooth_scroll_without_rebound()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ScrollPage(f, out _);
        var motion = Motion.Enabled;
        var driver = new ManualScrollTicks();
        using var view = new View(vm, driver.CreateTimer, height: 560);
        try
        {
            Motion.Set(true);
            Assert.True(Motion.Enabled);
            SmoothScroll.SetIsEnabled(view.Scroller, true);
            Assert.True(SmoothScroll.GetIsEnabled(view.Scroller));
            StartBottomChip(view);
            view.Scroller.Offset = view.Scroller.Offset.WithY(view.Scroller.Offset.Y - 100);
            view.Scroller.UpdateLayout();
            var wheel = view.Chip("scroll-50");
            wheel.BringIntoView();
            view.Scroller.UpdateLayout();
            var at = view.Center(wheel);
            AssertHit(view, wheel, at);
            Assert.DoesNotContain(wheel.GetSelfAndVisualAncestors(), v => v is DonutMenu or Slider or NumericUpDown or ComboBox or CropCanvas or HideCanvas);
            Assert.Equal(Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, view.Page.FindControl<ScrollViewer>("EditorScroller")!.VerticalScrollBarVisibility);
            view.Window.MouseMove(Edge(view), RawInputModifiers.LeftMouseButton);
            // Route from the verified palette hit without pumping a render frame between wheel and scroll tick.
            wheel.RaiseEvent(new PointerWheelEventArgs(wheel, view.Pressed!, view.Window, at, 0,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None, new Vector(0, -1)));
            var states = typeof(SmoothScroll).GetField("States", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
            object?[] arguments = [view.Scroller, null];
            Assert.True((bool)states.GetType().GetMethod("TryGetValue")!.Invoke(states, arguments)!);
            var state = arguments[1]!;
            var active = state.GetType().GetField("Active")!;
            Assert.True((bool)active.GetValue(state)!);
            var y0 = view.Scroller.Offset.Y;
            Assert.InRange(y0, 15, view.Scroller.Extent.Height - view.Scroller.Viewport.Height - 15);
            var delivered = driver.DeliveryCount();
            driver.Advance(ScrollPeriod);
            Assert.Equal(delivered + 1, driver.DeliveryCount());
            Assert.InRange(y0 - view.Scroller.Offset.Y, double.Epsilon, 14);
            Assert.False((bool)active.GetValue(state)!);
            var after = view.Scroller.Offset;
            RenderTests.Pump();
            Assert.Equal(after, view.Scroller.Offset);
            view.Window.MouseUp(Edge(view), MouseButton.Left);
            RenderTests.Pump();
            Assert.Equal(after, view.Scroller.Offset);
            AssertStopped(view, driver);
        }
        finally { Motion.Set(motion); }
    }

    [AvaloniaFact]
    public void Pen_primary_drag_uses_auto_scroll_and_ignores_foreign_pointer()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ScrollPage(f, out var profile);
        var driver = new ManualScrollTicks();
        using var view = new View(vm, driver.CreateTimer, height: 560);
        var pointer = StartPenSlice(view, Edge(view, true));
        var foreign = new Pointer(Pointer.GetNextFreeId(), PointerType.Pen, false);
        var root = view.Page.FindControl<Grid>("Root")!;
        MovePen(view, foreign, Edge(view));
        root.RaiseEvent(new PointerCaptureLostEventArgs(root, foreign));
        driver.Advance(TenScrollPeriods);
        Assert.Equal(140, view.Scroller.Offset.Y);
        Assert.True(view.Ghost.IsVisible);
        Assert.Equal(1, driver.StartCount());
        Assert.Equal(1, driver.ActiveCount);
        MovePen(view, pointer, Edge(view));
        // RaiseEvent does not flush input-induced layout; measure timer movement after that layout settles.
        view.Scroller.UpdateLayout();
        var y0 = view.Scroller.Offset.Y;
        driver.Advance(TenScrollPeriods);
        Assert.Equal(Math.Max(0, y0 - 140), view.Scroller.Offset.Y);
        var before = profile.PresetIds.ToList();
        root.RaiseEvent(new PointerCaptureLostEventArgs(root, pointer));
        AssertStopped(view, driver);
        Assert.Equal(before, profile.PresetIds);
    }

    /// <summary>A ToolbarPage for a fixture view model in a window, and the controls of its palette column.</summary>
    private sealed class View : IDisposable
    {
        public View(ToolbarPageViewModel vm, Func<TimeSpan, Action, (Action Start, Action Stop)>? createScrollTimer = null,
            double width = 1080, double height = 820)
        {
            Page = createScrollTimer is null ? new ToolbarPage() : new ToolbarPage(createScrollTimer);
            Page.DataContext = vm;
            // In a scroll viewer, as the main window shows this page (MainWindowViewModel.PageScroll).
            Window = new Window { Width = width, Height = height, Content = new ScrollViewer { Content = Page } };
            Window.Show();
            RenderTests.Pump();
            if (createScrollTimer is not null)
            {
                // Selecting a profile can bring its row into view; edge fixtures start with the donut visible.
                Scroller.Offset = default;
                RenderTests.Pump();
            }
            Page.AddHandler(InputElement.PointerPressedEvent, (_, e) => Pressed = e.Pointer, RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        public ToolbarPage Page { get; }
        public ScrollViewer Scroller => (ScrollViewer)Window.Content!;
        public Window Window { get; }
        public ListBox Tabs => Page.FindControl<ListBox>("PaletteTabs")!;
        public TextBox Search => Page.FindControl<TextBox>("PaletteSearchBox")!;
        public Border Box => Page.FindControl<Border>("PaletteBox")!;
        public Border Ghost => Page.FindControl<Border>("Ghost")!;
        public DonutMenu Donut => Page.FindControl<DonutMenu>("Donut")!;
        public Border FaceSwitch => Page.FindControl<Border>("FaceSwitch")!;

        /// <summary>The pointer of the last press on the page.</summary>
        public IPointer? Pressed { get; private set; }

        /// <summary>The chips shown in the palette box, in their order on screen.</summary>
        public List<Border> ChipBorders => Box.GetVisualDescendants().OfType<Border>()
            .Where(b => b.Classes.Contains("chip") && b.DataContext is PaletteChip).ToList();

        public List<string> Chips => ChipBorders.Select(b => ((PaletteChip)b.DataContext!).PresetId).ToList();
        public Border Chip(string id) => ChipBorders.Single(b => ((PaletteChip)b.DataContext!).PresetId == id);
        public List<PaletteTab> TabIds => Tabs.Items.Cast<PaletteTabItem>().Select(t => t.Id).ToList();
        public PaletteTab? Selected => (Tabs.SelectedItem as PaletteTabItem)?.Id;

        public Point Center(Control control) =>
            control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), Window)!.Value;

        public void Click(Control control, MouseButton button = MouseButton.Left)
        {
            var point = Center(control);
            Window.MouseDown(point, button);
            Window.MouseUp(point, button);
            RenderTests.Pump();
        }

        /// <summary>Clicks the tab of that kind in the tab row.</summary>
        public void ClickTab(PaletteTab tab)
        {
            Assert.True(Tabs.IsEffectivelyVisible);
            var item = Tabs.Items.Cast<PaletteTabItem>().Single(t => t.Id == tab);
            Click((ListBoxItem)Tabs.ContainerFromItem(item)!);
            Assert.Equal(tab, Selected);
        }

        public void Type(string text)
        {
            Assert.True(Search.Focus());
            Search.SelectAll();
            Window.KeyTextInput(text);
            RenderTests.Pump();
            Assert.Equal(text, Search.Text);
        }

        public void ClearSearch()
        {
            Search.Clear();
            RenderTests.Pump();
        }

        /// <summary>Presses on the chip, moves into the donut's hole (a drop there appends) and lets go.</summary>
        public bool DragToDonut(Border chip)
        {
            // Below the window's bottom edge (how far down depends on the font): scrolled to, as a user would.
            chip.BringIntoView();
            RenderTests.Pump();
            var from = Center(chip);
            var to = Center(Donut);
            var hit = Window.InputHitTest(from) as Visual;
            Assert.True(hit is not null && (hit == chip || chip.IsVisualAncestorOf(hit)),
                $"press at {from} hits {hit?.GetType().Name}");
            Window.MouseDown(from, MouseButton.Left);
            Window.MouseMove(to);
            RenderTests.Pump();
            var dragging = Ghost.IsVisible;
            Window.MouseUp(to, MouseButton.Left);
            RenderTests.Pump();
            return dragging;
        }

        /// <summary>Presses the left button on the donut, which is what the point must hit.</summary>
        public void Press(Point at)
        {
            var hit = Window.InputHitTest(at) as Visual;
            Assert.True(hit is not null && (hit == Donut || Donut.IsVisualAncestorOf(hit)), $"press at {at} hits {hit?.GetType().Name}");
            Window.MouseDown(at, MouseButton.Left);
            RenderTests.Pump();
        }

        /// <summary>The middle of a slice of the donut shown now, in the window.</summary>
        public Point Slice(int index)
        {
            var center = new Point(Donut.Bounds.Width / 2, Donut.Bounds.Height / 2);
            var at = DonutGeometry.PointAt(center, Donut.OuterRadius * 0.7, DonutGeometry.MidAngle(index, Donut.Items!.Count));
            Assert.Equal(index, Donut.HitTest(at).Index);
            return Donut.TranslatePoint(at, Window)!.Value;
        }

        /// <summary>Holds the left button on a slice and takes it to a point.</summary>
        public void DragSlice(int index, Point to)
        {
            Press(Slice(index));
            Window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            RenderTests.Pump();
            Assert.True(Ghost.IsVisible);
        }

        /// <summary>Holds the left button on a chip and takes it to the donut's hole.</summary>
        public void DragChip(Border chip)
        {
            Window.MouseDown(Center(chip), MouseButton.Left);
            Window.MouseMove(Center(Donut), RawInputModifiers.LeftMouseButton);
            RenderTests.Pump();
            Assert.True(Ghost.IsVisible);
        }

        public void Dispose() => Window.Close();
    }

    /// <summary>
    /// The library without the Annotate, Add background, Metadata, Upscale and Shift dates tools: every picture donut
    /// offers them in its Edit tab, and every PDF, video or sound donut the Metadata tool, which a test of the tools
    /// would otherwise always see.
    /// </summary>
    // "Save as it is" (#1617), a copy to folder, is usable for every file and would sit in every palette these tests list.
    private static void WithoutPictureEditTools(PresetAvailabilityTests.Fixture f) =>
        f.Store.Presets.RemoveAll(p => p.IsAnnotateTool || p.IsBackgroundTool || p.IsMetadataTool || p.IsUpscaleTool || p.IsCleanTool
                                       || p.IsShiftDatesTool || p.IsCopyToFolder);

    private static ToolbarProfile Profile(string id, params string[] extensions) => new()
    {
        Id = id,
        Name = id,
        Extensions = [.. extensions],
        PresetIds = [],
        BackPresetIds = [],
    };

    private static void DoubleTap(Border chip) => chip.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, null!));

    // The editors need a visible owner (see PresetAvailabilityTests).
    private static WindowService OpenMain()
    {
        var windows = AppHost.Get<WindowService>();
        Assert.Null(windows.Main);
        windows.ShowMain();
        return windows;
    }

    private static void CloseMain(WindowService windows)
    {
        windows.Main?.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(windows.Main);
    }

    private static void SaveInEditor(WindowService windows, string target)
    {
        Dispatcher.UIThread.RunJobs();
        var editor = Assert.Single(windows.Main!.OwnedWindows.OfType<PresetEditorWindow>());
        var model = Assert.IsType<PresetEditorViewModel>(editor.DataContext);
        model.Target = model.Targets.Single(t => t.Value == target);
        Dispatcher.UIThread.RunJobs();
        editor.GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.True(editor.Saved);
    }

    [AvaloniaFact]
    public void All_is_the_first_selected_tab()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = f.PageWithPalette("png");
        Dispatcher.UIThread.RunJobs();
        using var view = new View(vm);

        Assert.True(view.Tabs.IsEffectivelyVisible);
        Assert.Equal([PaletteTab.All, PaletteTab.Image, PaletteTab.Media, PaletteTab.Edit], view.TabIds);
        Assert.Same(view.Tabs.Items[0], view.Tabs.SelectedItem);
        Assert.True(((ListBoxItem)view.Tabs.ContainerFromIndex(0)!).IsSelected);
        Assert.Equal(f.Loc["toolbar.tab.all"], ((PaletteTabItem)view.Tabs.Items[0]!).Label);
        Assert.Contains("test-jpg", view.Chips);
        Assert.Contains("test-mp4", view.Chips);

        // A donut with no extensions (nothing to judge, so every kind at once): All is chosen there too.
        var everything = Profile("tabs-all");
        f.Store.Profiles.Add(everything);
        vm.Profiles.Add(new ProfileItemViewModel(everything, f.Loc));
        var profiles = view.Page.GetVisualDescendants().OfType<ListBox>().Single(l => l.Classes.Contains("soft"));
        profiles.SelectedItem = vm.Profiles[^1];
        RenderTests.Pump();
        Assert.Equal(Enum.GetValues<PaletteTab>(), view.TabIds);
        Assert.True(view.Tabs.IsEffectivelyVisible);
        Assert.Same(view.Tabs.Items[0], view.Tabs.SelectedItem);
        Assert.Equal(PaletteTab.All, vm.SelectedTab!.Id);
    }

    [AvaloniaFact]
    public void Empty_tabs_and_redundant_row_disappear()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        WithoutPictureEditTools(f);
        // Nothing converts a WAV here: only the groups are left, and no tab row.
        using var vm = f.Page(Profile("tabs-wav", "wav"));
        Dispatcher.UIThread.RunJobs();
        using var view = new View(vm);
        Assert.False(view.Tabs.IsVisible);
        Assert.Equal(["pdf-edit", "pdf-nup", "rotate", "flip", "crop-video", "embroidery-formats", "test-group"], view.Chips);

        // PDF: one kind (Documents) that would only repeat All. Two tabs, but the row stays hidden.
        // (Without the PDF page tools, which would add the Edit kind.)
        f.Store.Presets.RemoveAll(p => p.Id.StartsWith("tool-pdf-", StringComparison.Ordinal));
        f.Store.Profiles.Add(Profile("tabs-pdf", "pdf"));
        vm.Profiles.Add(new ProfileItemViewModel(f.Store.Profiles[^1], f.Loc));
        vm.SelectedProfile = vm.Profiles[^1];
        Dispatcher.UIThread.RunJobs();
        RenderTests.Pump();
        Assert.Equal([PaletteTab.All, PaletteTab.Document], view.TabIds);
        Assert.False(view.Tabs.IsVisible);
        Assert.Equal(PaletteTab.All, view.Selected);
        Assert.Equal(["pdf-edit", "pdf-nup", "rotate", "flip", "crop-video", "embroidery-formats", "test-group", "merge-pdf", "test-merge"], view.Chips);

        // PNG: several kinds, so the row shows.
        f.Store.Profiles.Add(Profile("tabs-png", "png"));
        vm.Profiles.Add(new ProfileItemViewModel(f.Store.Profiles[^1], f.Loc));
        vm.SelectedProfile = vm.Profiles[^1];
        Dispatcher.UIThread.RunJobs();
        RenderTests.Pump();
        Assert.True(view.Tabs.IsEffectivelyVisible);
        Assert.Equal([PaletteTab.All, PaletteTab.Image, PaletteTab.Media, PaletteTab.Edit], view.TabIds);

        // Two tabs that differ: a match of no kind and a PNG one. All has both, Image only the PNG one, so the row shows.
        f.Store.Presets.AddRange(
        [
            new() { Id = "test-odd", Name = "Odd pair unregistered", TargetFormat = "not-registered" },
            new() { Id = "test-odd-png", Name = "Odd pair PNG", TargetFormat = "png" },
        ]);
        f.Store.Profiles.Add(Profile("tabs-odd", "png"));
        vm.Profiles.Add(new ProfileItemViewModel(f.Store.Profiles[^1], f.Loc));
        vm.SelectedProfile = vm.Profiles[^1];
        Dispatcher.UIThread.RunJobs();
        RenderTests.Pump();
        view.Type("Odd pair");
        Assert.Equal([PaletteTab.All, PaletteTab.Image], view.TabIds);
        Assert.True(view.Tabs.IsEffectivelyVisible);
        Assert.Equal(PaletteTab.All, view.Selected);
        Assert.Equal(["test-odd", "test-odd-png"], view.Chips.Order());
        view.ClickTab(PaletteTab.Image);
        Assert.Equal(PaletteTab.Image, vm.SelectedTab!.Id);
        Assert.True(((ListBoxItem)view.Tabs.ContainerFromIndex(1)!).IsFocused);
        Assert.Equal(["test-odd-png"], view.Chips);

        // Back to the WAV donut: the row hides again, and Tab from the search box never lands on one of its tabs.
        vm.SelectedProfile = vm.Profiles.Single(p => p.Profile.Id == "tabs-wav");
        view.ClearSearch();
        Assert.False(view.Tabs.IsVisible);
        Assert.True(view.Search.Focus());
        for (var i = 0; i < 4; i++)
        {
            view.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            view.Window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            RenderTests.Pump();
            var focused = view.Window.FocusManager?.GetFocusedElement() as Visual;
            Assert.False(focused is not null && (focused == view.Tabs || view.Tabs.IsVisualAncestorOf(focused)),
                $"focus on {focused?.GetType().Name} in the hidden tab row");
        }
    }

    [AvaloniaFact]
    public void Audio_donut_tabs_follow_its_real_presets()
    {
        // The built-in audio donut with the real converters. Its presets change as built-ins are added, so this checks
        // the rules rather than a fixed list: each kind tab holds exactly All's chips of that kind, and the row shows
        // only when more than one kind is left.
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        using var vm = new ToolbarPageViewModel(store, AppHost.Get<ILocalizer>(), AppHost.Get<WindowService>(),
            AppHost.Get<PresetAvailability>(), AppHost.Get<ConverterCatalog>(), NullLogger<ToolbarPageViewModel>.Instance);
        vm.SelectedProfile = vm.Profiles.Single(p => p.Profile.Id == "audio");
        Dispatcher.UIThread.RunJobs();
        using var view = new View(vm);
        var groups = store.Presets.Where(p => p.IsGroup).Select(p => p.Id).ToList();

        Assert.Equal(PaletteTab.All, view.Selected);
        Assert.Equal(PaletteTab.All, vm.SelectedTab!.Id);
        var all = view.Chips.ToList();
        Assert.Equal(groups, all.Take(groups.Count));
        var presets = all.Skip(groups.Count).ToList();
        Assert.NotEmpty(presets);
        PaletteTab KindOf(string id) => ToolbarPageViewModel.TabOf(store.FindPreset(id)!);
        var kinds = ToolbarPageViewModel.TabDefinitions.Select(d => d.Id).Where(t => presets.Any(id => KindOf(id) == t)).ToList();
        Assert.Equal([PaletteTab.All, .. kinds], view.TabIds);
        Assert.Equal(kinds.Count > 1, view.Tabs.IsVisible);

        foreach (var kind in kinds)
        {
            vm.SelectedTab = vm.Tabs.Single(t => t.Id == kind);
            RenderTests.Pump();
            Assert.Equal([.. groups, .. presets.Where(id => KindOf(id) == kind)], view.Chips);
        }
    }

    [AvaloniaFact]
    public void Groups_lead_every_tab_and_tools_use_edit()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        f.Store.Presets.AddRange(
        [
            new() { Id = "tool-join", Kind = PresetKind.Tool, TargetFormat = "mp4" },
            new() { Id = "test-same", TargetFormat = BuiltInData.SameAsSource },
            // A target no format is registered for: in All only, under no kind.
            new() { Id = "test-unregistered", TargetFormat = "not-registered" },
        ]);
        // No extensions: nothing is judged, every kind has presets.
        using var vm = f.Page(Profile("tabs-all"));
        using var view = new View(vm);
        var groups = f.Store.Presets.Where(p => p.IsGroup).Select(p => p.Id).ToList();
        Assert.Equal(Enum.GetValues<PaletteTab>(), view.TabIds);

        var shown = new Dictionary<PaletteTab, List<string>>();
        foreach (var tab in Enum.GetValues<PaletteTab>())
        {
            view.ClickTab(tab);
            var chips = view.Chips;
            Assert.Equal(groups, chips.Take(groups.Count));
            Assert.DoesNotContain(chips.Skip(groups.Count), id => groups.Contains(id));
            shown[tab] = chips.Skip(groups.Count).ToList();
        }
        foreach (var tool in new[] { "tool-crop", "tool-clip", "tool-join", "test-same" })
        {
            Assert.Contains(tool, shown[PaletteTab.Edit]);
            Assert.DoesNotContain(tool, shown[PaletteTab.Media]);
            Assert.DoesNotContain(tool, shown[PaletteTab.Image]);
        }
        Assert.Contains("to-png", shown[PaletteTab.Image]);
        Assert.Contains("remove-background", shown[PaletteTab.Image]);
        Assert.DoesNotContain("to-png", shown[PaletteTab.Edit]);
        Assert.Contains("to-pdf", shown[PaletteTab.Document]);
        Assert.Contains("to-zip", shown[PaletteTab.Archive]);

        // Every chip with a kind is under exactly one tab; together they are All without the chips of no kind.
        var kinds = shown.Where(s => s.Key != PaletteTab.All).SelectMany(s => s.Value).ToList();
        Assert.Equal(kinds.Count, kinds.Distinct().Count());
        var noKind = shown[PaletteTab.All].Except(kinds).ToList();
        Assert.Contains("test-unregistered", noKind);
        Assert.All(noKind, id =>
        {
            var preset = f.Preset(id);
            Assert.False(preset.IsTool);
            Assert.NotEqual(BuiltInData.SameAsSource, preset.TargetFormat);
            Assert.Null(FormatRegistry.FindById(preset.TargetFormat));
        });
        Assert.Equal(shown[PaletteTab.All].Except(noKind).Order(), kinds.Order());
    }

    [AvaloniaFact]
    public void Search_finds_hidden_presets_across_tabs()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        f.Preset("test-wav").Name = "Hidden WAV sample";
        // A second match of another kind keeps the tab row up while searching (one kind alone would hide it).
        f.Preset("test-jpg").Name = "Hidden JPG sample";
        using var vm = f.PageWithPalette("png");
        Dispatcher.UIThread.RunJobs();
        using var view = new View(vm);
        Assert.True(vm.HasJudgement("test-palette", "test-wav"));
        Assert.DoesNotContain("test-wav", view.Chips);
        Assert.Contains(PaletteTab.Media, view.TabIds);

        view.ClickTab(PaletteTab.Image);
        Assert.Contains("test-jpg", view.Chips);
        Assert.Contains("Hidden WAV", f.Loc.DisplayName(f.Preset("test-wav")));
        view.Type("Hidden");
        Assert.Equal([PaletteTab.All, PaletteTab.Image, PaletteTab.Media], view.TabIds);
        Assert.Equal(PaletteTab.Image, view.Selected);
        Assert.Equal(["test-jpg"], view.Chips);

        view.ClickTab(PaletteTab.Media);
        Assert.Equal(["test-wav"], view.Chips);
        var chip = view.Chip("test-wav");
        Assert.Contains("dimmed", chip.Classes);
        Assert.Equal(0.55, chip.Opacity);
        Assert.Equal(f.Loc["error.no_route"], ToolTip.GetTip(chip));
        Assert.False(((PaletteChip)chip.DataContext!).CanAdd);

        // Cleared: hidden again; Media stays (the engine-gated MP4 presets) and so does the choice.
        view.ClearSearch();
        Assert.DoesNotContain("test-wav", view.Chips);
        Assert.Contains("test-mp4", view.Chips);
        Assert.Equal(PaletteTab.Media, view.Selected);
    }

    [AvaloniaFact]
    public void External_library_save_restores_selected_tab_after_rejudging()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        f.Preset("test-wav").Name = "Hidden WAV sample";
        f.Preset("test-jpg").Name = "Hidden JPG sample";
        using var vm = f.PageWithPalette("png");
        Dispatcher.UIThread.RunJobs();
        using var view = new View(vm);
        var groups = f.Store.Presets.Where(p => p.IsGroup).Select(p => p.Id).ToList();

        // Before the save: the search shows both, the WAV one dimmed under Media, the JPG one under Image.
        view.Type("Hidden");
        Assert.Equal("Hidden", view.Search.Text);
        Assert.Equal([PaletteTab.All, PaletteTab.Image, PaletteTab.Media], view.TabIds);
        view.ClickTab(PaletteTab.Media);
        var wav = view.Chip("test-wav");
        Assert.Equal(PresetUse.Unusable, ((PaletteChip)wav.DataContext!).Use);
        Assert.Contains("dimmed", wav.Classes);
        Assert.Equal(0.55, wav.Opacity);
        Assert.Equal(f.Loc["error.no_route"], ToolTip.GetTip(wav));
        view.ClickTab(PaletteTab.Image);
        Assert.Equal(["test-jpg"], view.Chips.Except(groups));
        view.ClearSearch();
        view.ClickTab(PaletteTab.Image);

        // Saved elsewhere (the open donut's editor): every judgement goes. Until they are made again, no unjudged chip
        // and no empty Image tab: All is chosen. No jobs run here (they would judge), only the layout.
        f.Preset("test-wav").TargetFormat = "jpg";
        f.Store.SaveLibrary();
        view.Window.UpdateLayout();
        Assert.Equal("", view.Search.Text);
        Assert.DoesNotContain(PaletteTab.Image, view.TabIds);
        Assert.Equal(PaletteTab.All, view.Selected);
        Assert.Equal(PaletteTab.All, vm.SelectedTab!.Id);
        Assert.Equal(groups, view.Chips);

        // Judged again: Image is back with its chips, and chosen again.
        Dispatcher.UIThread.RunJobs();
        view.Window.UpdateLayout();
        Assert.Contains(PaletteTab.Image, view.TabIds);
        Assert.Equal(PaletteTab.Image, view.Selected);
        Assert.Equal(PaletteTab.Image, vm.SelectedTab!.Id);
        Assert.Contains("test-jpg", view.Chips);
        Assert.Contains("test-wav", view.Chips);

        // Searched again: both are Image presets now, so the row would only repeat All. It hides and All is chosen.
        view.Type("Hidden");
        Dispatcher.UIThread.RunJobs();
        RenderTests.Pump();
        Assert.Equal("Hidden", view.Search.Text);
        Assert.Equal([PaletteTab.All, PaletteTab.Image], view.TabIds);
        Assert.False(view.Tabs.IsVisible);
        Assert.Equal(PaletteTab.All, view.Selected);
        Assert.Equal(["test-jpg", "test-wav"], view.Chips.Except(groups).Order());
        var session = f.Availability.ForPalette([PresetAvailabilityTests.Fixture.Format("png")]);
        foreach (var id in new[] { "test-jpg", "test-wav" })
        {
            var expected = session.Judge(f.Preset(id));
            var border = view.Chip(id);
            var chip = (PaletteChip)border.DataContext!;
            Assert.Equal(expected.Use, chip.Use);
            Assert.Equal(expected.Use != PresetUse.Usable, border.Classes.Contains("dimmed"));
            Assert.Equal(expected.Use != PresetUse.Usable ? 0.55 : 1, border.Opacity);
            // A usable chip's tip lists the formats it takes (#548); a dimmed one keeps its reason.
            if (expected.Use == PresetUse.Usable)
                Assert.IsType<PresetFormatTip>(ToolTip.GetTip(border));
            else
                Assert.Equal(expected.Reason, ToolTip.GetTip(border));
        }
        Assert.Equal(PresetUse.Usable, ((PaletteChip)view.Chip("test-wav").DataContext!).Use);
    }

    [AvaloniaFact]
    public void Profile_change_resets_tab_but_face_flip_keeps_it()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        WithoutPictureEditTools(f);
        var jpg = Profile("tabs-jpg", "jpg");
        using var vm = f.Page(jpg);
        var png = Profile("tabs-png", "png");
        f.Store.Profiles.Add(png);
        vm.Profiles.Add(new ProfileItemViewModel(png, f.Loc));
        Dispatcher.UIThread.RunJobs();
        using var view = new View(vm);
        var faces = view.Page.FindControl<Border>("FaceSwitch")!.GetVisualDescendants().OfType<RadioButton>().ToList();
        var profiles = view.Page.GetVisualDescendants().OfType<ListBox>().Single(l => l.Classes.Contains("soft"));
        Assert.Equal([PaletteTab.All, PaletteTab.Media, PaletteTab.Edit], view.TabIds);
        // PNG judged once: going there later shows its tabs (Video & audio too) at once, so only the reset makes it All.
        profiles.SelectedItem = vm.Profiles.Single(p => p.Profile == png);
        Dispatcher.UIThread.RunJobs();
        profiles.SelectedItem = vm.Profiles.Single(p => p.Profile == jpg);
        RenderTests.Pump();
        Assert.Equal([PaletteTab.All, PaletteTab.Media, PaletteTab.Edit], view.TabIds);
        // The profile sits under every built-in one, and bringing its row into view scrolled the face switch away.
        view.Scroller.Offset = default;
        RenderTests.Pump();

        view.ClickTab(PaletteTab.Media);
        view.Click(faces[1]);
        Assert.True(vm.EditingBack);
        Assert.Equal(PaletteTab.Media, view.Selected);
        Assert.Equal(["pdf-edit", "pdf-nup", "rotate", "flip", "crop-video", "embroidery-formats", "test-group", "extract-motion", "test-motion"], view.Chips);
        view.Click(faces[0]);
        Assert.False(vm.EditingBack);
        Assert.Equal(PaletteTab.Media, view.Selected);

        profiles.SelectedItem = vm.Profiles.Single(p => p.Profile == png);
        RenderTests.Pump();
        Assert.Contains(PaletteTab.Media, view.TabIds);
        Assert.True(view.Tabs.IsEffectivelyVisible);
        Assert.Equal(PaletteTab.All, view.Selected);
        Assert.Contains("test-jpg", view.Chips);

        // Back on JPG: All again. Its only edit presets go on the donut, the Edit tab empties and All takes over.
        profiles.SelectedItem = vm.Profiles.Single(p => p.Profile == jpg);
        RenderTests.Pump();
        Assert.Equal(PaletteTab.All, view.Selected);
        view.ClickTab(PaletteTab.Edit);
        Assert.Equal(["pdf-edit", "pdf-nup", "rotate", "flip", "crop-video", "embroidery-formats", "test-group", "tool-crop", "tool-image-edit", "tool-hide"], view.Chips);
        DoubleTap(view.Chip("tool-crop"));
        RenderTests.Pump();
        Assert.Equal(["tool-crop"], jpg.PresetIds);
        DoubleTap(view.Chip("tool-image-edit"));
        RenderTests.Pump();
        Assert.Equal(["tool-crop", "tool-image-edit"], jpg.PresetIds);
        DoubleTap(view.Chip("tool-hide"));
        RenderTests.Pump();
        Assert.Equal(["tool-crop", "tool-image-edit", "tool-hide"], jpg.PresetIds);
        Assert.DoesNotContain(PaletteTab.Edit, view.TabIds);
        Assert.Equal(PaletteTab.All, view.Selected);
        Assert.Equal(["pdf-edit", "pdf-nup", "rotate", "flip", "crop-video", "embroidery-formats", "test-group", "extract-motion", "test-motion"], view.Chips);
    }

    [AvaloniaFact]
    public void Unusable_blocks_add_but_allows_edit()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        f.Preset("test-wav").Name = "Hidden WAV sample";
        using var vm = f.PageWithPalette("png");
        Dispatcher.UIThread.RunJobs();
        using var view = new View(vm);
        List<string> Slices() => vm.SelectedProfile!.Profile.PresetIds;
        view.Type("Hidden WAV");
        var unusable = view.Chip("test-wav");
        var chip = (PaletteChip)unusable.DataContext!;
        Assert.Equal(PresetUse.Unusable, chip.Use);
        Assert.False(chip.CanAdd);
        Assert.Contains("dimmed", unusable.Classes);
        Assert.Equal(0.55, unusable.Opacity);
        Assert.Equal(f.Loc["error.no_route"], ToolTip.GetTip(unusable));

        // Neither a double-click nor a drag onto the donut adds it; the drag doesn't even start.
        DoubleTap(unusable);
        RenderTests.Pump();
        Assert.Empty(Slices());
        Assert.False(view.DragToDonut(unusable));
        Assert.Empty(Slices());

        // A right-click still opens its editor.
        var windows = OpenMain();
        try
        {
            view.Click(unusable, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            var editor = Assert.Single(windows.Main!.OwnedWindows.OfType<PresetEditorWindow>());
            Assert.IsType<PresetEditorViewModel>(editor.DataContext);
            editor.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(windows.Main!.OwnedWindows.OfType<PresetEditorWindow>());
        }
        finally { CloseMain(windows); }

        // A preset that only needs an engine download goes on by drag and by double-click.
        view.ClearSearch();
        var needsPackage = view.Chip("test-mp4");
        Assert.Equal(PresetUse.NeedsPackage, ((PaletteChip)needsPackage.DataContext!).Use);
        Assert.True(view.DragToDonut(needsPackage));
        Assert.Equal(["test-mp4"], Slices());
        var other = view.Chip("to-mp4");
        Assert.Equal(PresetUse.NeedsPackage, ((PaletteChip)other.DataContext!).Use);
        DoubleTap(other);
        RenderTests.Pump();
        Assert.Equal(["test-mp4", "to-mp4"], Slices());
    }

    /// <summary>A page on a donut of three slices, tall enough to show the whole palette beside the donut.</summary>
    private static ToolbarPageViewModel ThreeSlices(PresetAvailabilityTests.Fixture f, out ToolbarProfile profile)
    {
        profile = Profile("test-shown", "png");
        profile.PresetIds = ["test-mp4", "test-wav", "test-pack"];
        var vm = f.Page(profile);
        Dispatcher.UIThread.RunJobs();
        return vm;
    }

    private static View TallView(ToolbarPageViewModel vm)
    {
        var view = new View(vm);
        view.Window.Height = 1800;
        RenderTests.Pump();
        return view;
    }

    private static void Release(View view, Point at, MouseButton button = MouseButton.Left)
    {
        view.Window.MouseUp(at, button);
        RenderTests.Pump();
    }

    // A real mouse reports the buttons it holds in the modifiers. Avalonia then sends a second button's press and
    // release as moves, and only the last release of all as a release, whichever button that is.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Another_button_during_a_drag_leaves_the_drop_to_the_last_release(bool leftFirst)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ThreeSlices(f, out var shown);
        using var view = TallView(vm);
        var before = shown.PresetIds.ToList();
        var palette = view.Center(view.Box);

        view.DragSlice(1, palette);
        view.Window.MouseDown(palette, MouseButton.Right, RawInputModifiers.LeftMouseButton);
        RenderTests.Pump();
        Assert.True(view.Ghost.IsVisible);
        if (leftFirst)
            view.Window.MouseUp(palette, MouseButton.Left, RawInputModifiers.RightMouseButton);
        else
            view.Window.MouseUp(palette, MouseButton.Right, RawInputModifiers.LeftMouseButton);
        RenderTests.Pump();
        Assert.True(view.Ghost.IsVisible);
        Assert.Equal(before, shown.PresetIds);

        Release(view, palette, leftFirst ? MouseButton.Right : MouseButton.Left);

        Assert.False(view.Ghost.IsVisible);
        Assert.Equal(["test-mp4", "test-pack"], shown.PresetIds);
    }

    // A press that reaches the page as a press means no other button is down: the drag's release never came.
    [AvaloniaTheory]
    [InlineData(MouseButton.Right, true)]
    [InlineData(MouseButton.Right, false)]
    [InlineData(MouseButton.Left, true)]
    [InlineData(MouseButton.Left, false)]
    public void A_press_after_a_lost_release_only_ends_a_slice_drag(MouseButton button, bool onSlice)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        var windows = OpenMain();
        try
        {
            using var vm = ThreeSlices(f, out var shown);
            using var view = TallView(vm);
            var before = shown.PresetIds.ToList();
            var at = onSlice ? view.Slice(2) : view.Center(view.Box);

            view.DragSlice(1, at);
            view.Window.MouseDown(at, button);
            RenderTests.Pump();
            var ghostAfterPress = view.Ghost.IsVisible;
            Release(view, at, button);

            Assert.Equal(before, shown.PresetIds);
            Assert.False(ghostAfterPress);
            Assert.False(view.Ghost.IsVisible);
            Assert.DoesNotContain("over", view.Box.Classes);
            Assert.Empty(windows.Main!.OwnedWindows.OfType<PresetEditorWindow>());
        }
        finally { CloseMain(windows); }
    }

    [AvaloniaTheory]
    [InlineData(MouseButton.Right)]
    [InlineData(MouseButton.Left)]
    public void A_press_after_a_lost_release_only_ends_a_chip_drag(MouseButton button)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        var windows = OpenMain();
        try
        {
            using var vm = f.PageWithPalette("png");
            Dispatcher.UIThread.RunJobs();
            using var view = TallView(vm);
            var hole = view.Center(view.Donut);

            view.DragChip(view.Chip("test-jpg"));
            view.Window.MouseDown(hole, button);
            RenderTests.Pump();
            var ghostAfterPress = view.Ghost.IsVisible;
            Release(view, hole, button);

            Assert.Empty(vm.DonutItems);
            Assert.False(ghostAfterPress);
            Assert.False(view.Ghost.IsVisible);
            Assert.Empty(windows.Main!.OwnedWindows.OfType<PresetEditorWindow>());
        }
        finally { CloseMain(windows); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Losing_the_capture_ends_a_drag_and_the_next_one_works(bool chip)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ThreeSlices(f, out var shown);
        using var view = TallView(vm);
        var before = shown.PresetIds.ToList();
        var palette = view.Center(view.Box);
        var hole = view.Center(view.Donut);

        if (chip)
            view.DragChip(view.Chip("test-jpg"));
        else
            view.DragSlice(1, palette);
        view.Pressed!.Capture(null);
        RenderTests.Pump();
        var ghostAfterLoss = view.Ghost.IsVisible;
        var removing = view.Box.Classes.Contains("over");
        view.Window.MouseMove(chip ? hole : palette);
        RenderTests.Pump();
        var ghostAfterMove = view.Ghost.IsVisible;
        Release(view, chip ? hole : palette);

        Assert.Equal(before, shown.PresetIds);
        Assert.False(ghostAfterLoss);
        Assert.False(ghostAfterMove);
        Assert.False(removing);

        view.DragSlice(1, palette);
        Release(view, palette);
        Assert.Equal(["test-mp4", "test-pack"], shown.PresetIds);
    }

    [AvaloniaFact]
    public void Losing_the_capture_lets_go_of_a_slice_pressed_but_not_yet_dragged()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ThreeSlices(f, out var shown);
        using var view = TallView(vm);
        var before = shown.PresetIds.ToList();
        var next = view.Slice(2);

        view.Press(view.Slice(1));
        view.Pressed!.Capture(null);
        view.Window.MouseMove(next);
        RenderTests.Pump();
        var ghost = view.Ghost.IsVisible;
        Release(view, next);

        Assert.False(ghost);
        Assert.Equal(before, shown.PresetIds);
    }

    // The rebuild takes the pressed chip out of the tree and its panel gets the capture; Root is never told.
    [AvaloniaFact]
    public void A_chip_drag_goes_on_when_the_palette_is_rebuilt_under_it()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = f.PageWithPalette("png");
        Dispatcher.UIThread.RunJobs();
        using var view = TallView(vm);
        var chip = view.Chip("test-jpg");
        var hole = view.Center(view.Donut);

        view.DragChip(chip);
        f.Catalog.Refresh();
        RenderTests.Pump();

        Assert.DoesNotContain(chip, view.ChipBorders);
        Assert.True(view.Ghost.IsVisible);
        view.Window.MouseMove(hole + new Point(2, 2), RawInputModifiers.LeftMouseButton);
        RenderTests.Pump();
        Assert.True(view.Ghost.IsVisible);
        Release(view, hole + new Point(2, 2));

        Assert.False(view.Ghost.IsVisible);
        Assert.Equal("test-jpg", Assert.Single(vm.DonutItems).Id);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_finger_on_the_screen_leaves_a_mouse_drag_alone(bool onChip)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ThreeSlices(f, out var shown);
        using var view = TallView(vm);
        var before = shown.PresetIds.ToList();
        var palette = view.Center(view.Box);
        var from = onChip ? view.Center(view.Chip("test-jpg")) : view.Slice(2);
        var to = onChip ? palette + new Point(40, 0) : view.Slice(0);

        view.DragSlice(1, palette);
        var ghostAt = Canvas.GetLeft(view.Ghost);
        var finger = view.Window.TouchBegin(from);
        RenderTests.Pump();
        view.Window.TouchMove(finger, to);
        RenderTests.Pump();
        view.Window.TouchEnd(finger, to);
        RenderTests.Pump();

        Assert.Equal(before, shown.PresetIds);
        Assert.True(view.Ghost.IsVisible);
        Assert.Equal(ghostAt, Canvas.GetLeft(view.Ghost));
        Release(view, palette);
        Assert.Equal(["test-mp4", "test-pack"], shown.PresetIds);
    }

    [AvaloniaFact]
    public void A_mouse_passing_over_the_donut_leaves_a_finger_on_a_slice_alone()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ThreeSlices(f, out var shown);
        using var view = TallView(vm);
        var before = shown.PresetIds.ToList();

        var finger = view.Window.TouchBegin(view.Slice(1));
        RenderTests.Pump();
        view.Window.MouseMove(view.Slice(1));
        view.Window.MouseMove(view.Slice(2));
        RenderTests.Pump();
        var ghostFromMouse = view.Ghost.IsVisible;
        view.Window.TouchEnd(finger, view.Slice(1));
        RenderTests.Pump();

        Assert.False(ghostFromMouse);
        Assert.False(view.Ghost.IsVisible);
        Assert.Equal(before, shown.PresetIds);
    }

    [AvaloniaFact]
    public void A_finger_on_another_slice_leaves_a_pressed_slice_to_the_mouse()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ThreeSlices(f, out var shown);
        using var view = TallView(vm);
        var palette = view.Center(view.Box);

        view.Press(view.Slice(1));
        var finger = view.Window.TouchBegin(view.Slice(2));
        RenderTests.Pump();
        view.Window.TouchEnd(finger, view.Slice(2));
        RenderTests.Pump();
        view.Window.MouseMove(palette, RawInputModifiers.LeftMouseButton);
        RenderTests.Pump();
        Assert.True(view.Ghost.IsVisible);
        Release(view, palette);

        Assert.Equal(["test-mp4", "test-pack"], shown.PresetIds);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_mouse_opens_no_editor_during_a_finger_drag(bool onChip)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        // "Double size" (#2143) and "Shift dates" (#2094) would add chips that push the palette past this page
        f.Store.Presets.RemoveAll(p => p.Id == "double-size" || p.IsShiftDatesTool);
        var windows = OpenMain();
        try
        {
            using var vm = ThreeSlices(f, out _);
            using var view = TallView(vm);
            var at = onChip ? view.Center(view.Chip("test-jpg")) : view.Slice(2);

            var finger = view.Window.TouchBegin(view.Slice(1));
            RenderTests.Pump();
            view.Window.TouchMove(finger, view.Slice(0));
            RenderTests.Pump();
            Assert.True(view.Ghost.IsVisible);
            view.Window.MouseDown(at, MouseButton.Right);
            view.Window.MouseUp(at, MouseButton.Right);
            RenderTests.Pump();

            Assert.Empty(windows.Main!.OwnedWindows.OfType<PresetEditorWindow>());
            view.Window.TouchEnd(finger, view.Slice(0));
            RenderTests.Pump();
        }
        finally { CloseMain(windows); }
    }

    [AvaloniaTheory]
    [InlineData(Key.Enter, RawInputModifiers.None)]
    [InlineData(Key.F10, RawInputModifiers.Shift)]
    [InlineData(Key.Apps, RawInputModifiers.None)]
    public void A_chip_ignores_its_keys_during_a_drag(Key key, RawInputModifiers modifiers)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        var windows = OpenMain();
        try
        {
            using var vm = f.PageWithPalette("png");
            Dispatcher.UIThread.RunJobs();
            using var view = TallView(vm);
            var chip = view.Chip("test-jpg");

            view.DragChip(chip);
            Assert.True(chip.Focus());
            view.Window.KeyPress(key, modifiers, PhysicalKey.None, null);
            RenderTests.Pump();

            Assert.Empty(vm.DonutItems);
            Assert.Empty(windows.Main!.OwnedWindows.OfType<PresetEditorWindow>());
            Release(view, view.Center(view.Box));
        }
        finally { CloseMain(windows); }
    }

    [AvaloniaFact]
    public void A_double_tap_on_a_chip_adds_nothing_during_a_drag()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ThreeSlices(f, out var shown);
        using var view = TallView(vm);
        var before = shown.PresetIds.ToList();
        var chip = view.Center(view.Chip("test-jpg"));

        view.DragSlice(1, view.Center(view.Box));
        for (var tap = 0; tap < 2; tap++)
        {
            var finger = view.Window.TouchBegin(chip);
            view.Window.TouchEnd(finger, chip);
            RenderTests.Pump();
        }

        Assert.Equal(before, shown.PresetIds);
        Assert.True(view.Ghost.IsVisible);
        Release(view, view.Center(view.Box));
    }

    [AvaloniaFact]
    public void A_double_click_on_a_chip_still_adds_it()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ThreeSlices(f, out var shown);
        using var view = TallView(vm);
        var chip = view.Chip("test-jpg");
        var at = view.Center(chip);

        // The second press raises the gesture, with a drag pending that hasn't started.
        view.Window.MouseDown(at, MouseButton.Left);
        DoubleTap(chip);
        view.Window.MouseUp(at, MouseButton.Left);
        RenderTests.Pump();

        Assert.Equal(["test-mp4", "test-wav", "test-pack", "test-jpg"], shown.PresetIds);
        Assert.False(view.Ghost.IsVisible);
    }

    [AvaloniaFact]
    public void A_finger_in_the_hole_leaves_the_slices_to_the_mouse()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ThreeSlices(f, out var shown);
        using var view = TallView(vm);
        var palette = view.Center(view.Box);

        var finger = view.Window.TouchBegin(view.Center(view.Donut));
        RenderTests.Pump();
        view.DragSlice(1, palette);
        Release(view, palette);
        view.Window.TouchEnd(finger, view.Center(view.Donut));
        RenderTests.Pump();

        Assert.Equal(["test-mp4", "test-pack"], shown.PresetIds);
    }

    [AvaloniaFact]
    public void The_mouse_leaving_the_donut_drops_its_hover_while_a_finger_holds_a_slice()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ThreeSlices(f, out _);
        using var view = TallView(vm);

        var finger = view.Window.TouchBegin(view.Slice(1));
        RenderTests.Pump();
        view.Window.MouseMove(view.Slice(2));
        RenderTests.Pump();
        Assert.Equal(2, view.Donut.ActiveIndex);
        view.Window.MouseMove(view.Center(view.Box));
        RenderTests.Pump();

        Assert.Equal(-1, view.Donut.ActiveIndex);
        view.Window.TouchEnd(finger, view.Slice(1));
        RenderTests.Pump();
    }

    [AvaloniaFact]
    public void Leaving_the_page_ends_a_drag()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ThreeSlices(f, out var shown);
        using var view = TallView(vm);
        var before = shown.PresetIds.ToList();
        var palette = view.Center(view.Box);
        var scroller = (ScrollViewer)view.Window.Content!;

        view.DragSlice(1, palette);
        scroller.Content = null;
        RenderTests.Pump();
        Release(view, palette);
        scroller.Content = view.Page;
        RenderTests.Pump();

        Assert.False(view.Ghost.IsVisible);
        Assert.Equal(before, shown.PresetIds);
    }

    // On a page that can scroll, a finger's drag can turn into scrolling the page, which takes the capture.
    [AvaloniaFact]
    public void A_finger_that_scrolls_the_page_ends_its_drag()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = ThreeSlices(f, out var shown);
        using var view = new View(vm);
        view.Window.Height = 500;
        RenderTests.Pump();
        var before = shown.PresetIds.ToList();
        var from = view.Slice(0);
        var hit = view.Window.InputHitTest(from) as Visual;
        Assert.True(hit == view.Donut || view.Donut.IsVisualAncestorOf(hit), $"press at {from} hits {hit?.GetType().Name}");

        var finger = view.Window.TouchBegin(from);
        RenderTests.Pump();
        view.Window.TouchMove(finger, from - new Point(0, 12));
        RenderTests.Pump();
        view.Window.TouchMove(finger, from - new Point(0, 60));
        RenderTests.Pump();
        var ghost = view.Ghost.IsVisible;
        var scrolled = ((ScrollViewer)view.Window.Content!).Offset.Y;
        view.Window.TouchEnd(finger, from - new Point(0, 60));
        RenderTests.Pump();

        Assert.True(scrolled > 0);
        Assert.False(ghost);
        Assert.False(view.Ghost.IsVisible);
        Assert.Equal(before, shown.PresetIds);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_finger_drags_as_the_mouse_does_on_a_page_that_fits(bool chip)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        // "Save as it is" (#1617), "Frames to video" (#2033), "Double size" (#2143) and "Shift dates" (#2094) would add
        // chips to the palette these drags cross
        f.Store.Presets.RemoveAll(p => p.IsCopyToFolder || p.Id is BuiltInData.FramesToVideoId or "double-size" || p.IsShiftDatesTool);
        using var vm = ThreeSlices(f, out var shown);
        using var view = TallView(vm);
        var to = chip ? view.Center(view.Donut) : view.Center(view.Box);

        var finger = view.Window.TouchBegin(chip ? view.Center(view.Chip("test-jpg")) : view.Slice(1));
        RenderTests.Pump();
        view.Window.TouchMove(finger, to);
        RenderTests.Pump();
        Assert.True(view.Ghost.IsVisible);
        view.Window.TouchEnd(finger, to);
        RenderTests.Pump();

        Assert.False(view.Ghost.IsVisible);
        Assert.Equal(chip ? ["test-mp4", "test-wav", "test-pack", "test-jpg"] : ["test-mp4", "test-pack"], shown.PresetIds);
    }

    [AvaloniaFact]
    public async Task New_group_and_unplaced_preset_select_visible_tab()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        f.Preset("test-jpg").Name = "Sample JPG";
        f.Preset("test-mp4").Name = "Sample MP4";
        var profile = Profile("tabs-new", "png");
        profile.PresetIds.AddRange(["to-webp", "to-tiff", "to-bmp", "to-ico", "to-gif", "to-avif", "to-heic", "to-pdf",
            "to-docx", "to-txt", "to-md"]);
        Assert.Equal(ToolbarProfile.MaxSlices - 1, profile.PresetIds.Count);
        using var vm = f.Page(profile);
        Dispatcher.UIThread.RunJobs();
        using var view = new View(vm);
        var groups = f.Store.Presets.Where(p => p.IsGroup).Select(p => p.Id).ToList();

        // A group made while searching: the search clears, the tab stays, and the group heads its chips.
        view.ClickTab(PaletteTab.Image);
        view.Type("Sample");
        Assert.Equal([PaletteTab.All, PaletteTab.Image, PaletteTab.Media], view.TabIds);
        Assert.Equal(PaletteTab.Image, view.Selected);
        Assert.Equal(["test-jpg"], view.Chips);
        var group = new Preset { Id = "test-new-group", Kind = PresetKind.Group, SubPresetIds = ["test-jpg"] };
        vm.AddGroup(group);
        RenderTests.Pump();
        Assert.Equal("", view.Search.Text);
        Assert.Equal(PaletteTab.Image, view.Selected);
        Assert.Equal([.. groups, group.Id], view.Chips.Take(groups.Count + 1));

        var windows = OpenMain();
        try
        {
            // A free slot: the new preset goes on the donut, and the tab stays.
            var saving = vm.NewPresetCommand.ExecuteAsync(null);
            SaveInEditor(windows, "mp4");
            await saving.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            RenderTests.Pump();
            Assert.Equal(f.Store.Presets[^1].Id, profile.PresetIds[^1]);
            Assert.Equal(PaletteTab.Image, view.Selected);

            // A full donut: the new preset stays in the palette and its tab is chosen for it.
            Assert.Equal(ToolbarProfile.MaxSlices, profile.PresetIds.Count);
            saving = vm.NewPresetCommand.ExecuteAsync(null);
            SaveInEditor(windows, "mp4");
            await saving.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            RenderTests.Pump();
            var kept = f.Store.Presets[^1];
            Assert.DoesNotContain(kept.Id, profile.PresetIds);
            Assert.Equal(PaletteTab.Media, view.Selected);
            Assert.Contains(kept.Id, view.Chips);
            Assert.Equal("", view.Search.Text);

            // One this donut can't run: searched for by its name, so it shows (dimmed).
            saving = vm.NewPresetCommand.ExecuteAsync(null);
            SaveInEditor(windows, "wav");
            await saving.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            RenderTests.Pump();
            var unusable = f.Store.Presets[^1];
            Assert.Equal(f.Loc.DisplayName(unusable), view.Search.Text);
            Assert.Contains("dimmed", view.Chip(unusable.Id).Classes);
            Assert.False(((PaletteChip)view.Chip(unusable.Id).DataContext!).CanAdd);
            // Its name finds Media presets only: no tab row, so All (every tab of a hidden row is All's list).
            Assert.Equal([PaletteTab.All, PaletteTab.Media], view.TabIds);
            Assert.False(view.Tabs.IsVisible);
            Assert.Equal(PaletteTab.All, view.Selected);
            Assert.Equal(PaletteTab.All, vm.SelectedTab!.Id);

            // The same name on an image preset too: the search keeps two kinds, the row shows and the new preset's tab is chosen.
            f.Preset("test-jpg").Name = f.Loc.DisplayName(unusable) + " JPG";
            saving = vm.NewPresetCommand.ExecuteAsync(null);
            SaveInEditor(windows, "wav");
            await saving.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            RenderTests.Pump();
            var second = f.Store.Presets[^1];
            Assert.Equal(f.Loc.DisplayName(second), view.Search.Text);
            Assert.Equal([PaletteTab.All, PaletteTab.Image, PaletteTab.Media], view.TabIds);
            Assert.True(view.Tabs.IsEffectivelyVisible);
            Assert.Equal(PaletteTab.Media, view.Selected);
            Assert.Equal(PaletteTab.Media, vm.SelectedTab!.Id);
            Assert.Contains("dimmed", view.Chip(second.Id).Classes);
            Assert.DoesNotContain("test-jpg", view.Chips);
        }
        finally { CloseMain(windows); }
    }

    /// <summary>A page on a donut of three slices, with another donut of three to switch to during a hold.</summary>
    private static (ToolbarPageViewModel Vm, ToolbarProfile Shown, ToolbarProfile Other) TwoDonuts(PresetAvailabilityTests.Fixture f)
    {
        var shown = Profile("test-shown", "png");
        shown.PresetIds = ["test-mp4", "test-wav", "test-pack"];
        var other = Profile("test-other", "jpg");
        other.PresetIds = ["test-merge", "test-motion", "test-rotate-png"];
        f.Store.Profiles.Add(other);
        return (f.Page(shown), shown, other);
    }

    private static void SwitchTo(ToolbarPageViewModel vm, ToolbarProfile profile)
    {
        vm.SelectedProfile = vm.Profiles.Single(p => ReferenceEquals(p.Profile, profile));
        RenderTests.Pump();
    }

    [AvaloniaTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Another_profile_ends_a_slice_drag_so_the_drop_leaves_its_donut_alone(bool onPalette, bool sameSlice)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        var (page, shown, other) = TwoDonuts(f);
        if (sameSlice)
            other.PresetIds[1] = shown.PresetIds[1];
        using var vm = page;
        Dispatcher.UIThread.RunJobs();
        using var view = new View(vm);
        var (shownBefore, otherBefore) = (shown.PresetIds.ToList(), other.PresetIds.ToList());

        view.Press(view.Slice(1));
        view.Window.MouseMove(view.Slice(2));
        RenderTests.Pump();
        Assert.True(view.Ghost.IsVisible);

        SwitchTo(vm, other);
        var ghostAfterSwitch = view.Ghost.IsVisible;

        var drop = onPalette ? view.Center(view.Box) : view.Slice(0);
        view.Window.MouseMove(drop);
        RenderTests.Pump();
        var ghostAtDrop = view.Ghost.IsVisible;
        var removing = view.Box.Classes.Contains("over");
        view.Window.MouseUp(drop, MouseButton.Left);
        RenderTests.Pump();

        Assert.Equal(otherBefore, other.PresetIds);
        Assert.Equal(shownBefore, shown.PresetIds);
        Assert.False(ghostAfterSwitch);
        Assert.False(ghostAtDrop);
        Assert.False(removing);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Other_slices_let_go_of_a_slice_pressed_but_not_yet_dragged(bool otherFace)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        var (page, shown, other) = TwoDonuts(f);
        shown.BackPresetIds = ["test-merge", "test-motion", "test-rotate-png"];
        using var vm = page;
        Dispatcher.UIThread.RunJobs();
        using var view = new View(vm);
        var (shownBefore, backBefore, otherBefore) = (shown.PresetIds.ToList(), shown.BackPresetIds.ToList(), other.PresetIds.ToList());

        view.Press(view.Slice(1));

        if (otherFace)
        {
            vm.EditingBack = true;
            RenderTests.Pump();
        }
        else
            SwitchTo(vm, other);

        var drop = view.Center(view.Box);
        view.Window.MouseMove(drop);
        RenderTests.Pump();
        var ghostAtDrop = view.Ghost.IsVisible;
        view.Window.MouseUp(drop, MouseButton.Left);
        RenderTests.Pump();

        Assert.Equal(otherBefore, other.PresetIds);
        Assert.Equal(shownBefore, shown.PresetIds);
        Assert.Equal(backBefore, shown.BackPresetIds);
        Assert.False(ghostAtDrop);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Resetting_the_donut_lets_go_of_a_slice_that_moved(bool dragging)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = f.PageWithPalette("png");
        var images = vm.Profiles.Single(p => p.Profile.Id == "images");
        var defaults = images.Profile.PresetIds.ToList();
        // Every slice on another position than its default one, so the reset moves the pressed one.
        images.Profile.PresetIds = [.. defaults.Skip(1), defaults[0]];
        vm.SelectedProfile = images;
        Dispatcher.UIThread.RunJobs();
        using var view = new View(vm);

        view.Press(view.Slice(1));
        if (dragging)
        {
            view.Window.MouseMove(view.Slice(2));
            RenderTests.Pump();
            Assert.True(view.Ghost.IsVisible);
        }

        vm.Reset(images);
        RenderTests.Pump();

        var drop = view.Center(view.Box);
        view.Window.MouseMove(drop);
        RenderTests.Pump();
        var ghostAtDrop = view.Ghost.IsVisible;
        view.Window.MouseUp(drop, MouseButton.Left);
        RenderTests.Pump();

        Assert.Equal(defaults, images.Profile.PresetIds);
        Assert.False(ghostAtDrop);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_rebuild_with_the_same_slices_keeps_the_slice_in_hand(bool dragging)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        var (page, shown, _) = TwoDonuts(f);
        using var vm = page;
        Dispatcher.UIThread.RunJobs();
        using var view = new View(vm);

        view.Press(view.Slice(1));
        if (dragging)
        {
            view.Window.MouseMove(view.Slice(2));
            RenderTests.Pump();
        }

        var slices = vm.DonutItems;
        f.Catalog.Refresh();
        RenderTests.Pump();
        Assert.NotSame(slices, vm.DonutItems);

        // Keep the removal target away from the page edge: this test exercises rebuild retention, not auto-scroll.
        var drop = view.Box.TranslatePoint(new Point(view.Box.Bounds.Width / 2, 24), view.Window)!.Value;
        view.Window.MouseMove(drop);
        RenderTests.Pump();
        Assert.True(view.Ghost.IsVisible);
        view.Window.MouseUp(drop, MouseButton.Left);
        RenderTests.Pump();

        Assert.Equal(["test-mp4", "test-pack"], shown.PresetIds);
    }

    [AvaloniaFact]
    public void Another_profile_ends_a_chip_drag_so_the_drop_adds_nothing()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        var (page, _, other) = TwoDonuts(f);
        using var vm = page;
        Dispatcher.UIThread.RunJobs();
        using var view = new View(vm);
        var otherBefore = other.PresetIds.ToList();

        var chip = view.Chip("test-jpg");
        chip.BringIntoView();
        RenderTests.Pump();
        var drop = view.Center(view.Donut);
        view.Window.MouseDown(view.Center(chip), MouseButton.Left);
        view.Window.MouseMove(drop);
        RenderTests.Pump();
        Assert.True(view.Ghost.IsVisible);

        SwitchTo(vm, other);
        var ghostAfterSwitch = view.Ghost.IsVisible;

        view.Window.MouseUp(drop, MouseButton.Left);
        RenderTests.Pump();

        Assert.Equal(otherBefore, other.PresetIds);
        Assert.False(ghostAfterSwitch);
    }

    [AvaloniaFact]
    public void A_finger_dragging_a_slice_ends_when_the_mouse_picks_another_donut()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        // "Save as it is" (#1617), "Frames to video" (#2033), "Double size" (#2143) and "Shift dates" (#2094) would add
        // chips to the palette these drags cross
        f.Store.Presets.RemoveAll(p => p.IsCopyToFolder || p.Id is BuiltInData.FramesToVideoId or "double-size" || p.IsShiftDatesTool);
        var (page, shown, other) = TwoDonuts(f);
        using var vm = page;
        Dispatcher.UIThread.RunJobs();
        using var view = new View(vm);
        view.Window.Height = 1800;
        RenderTests.Pump();
        var (shownBefore, otherBefore) = (shown.PresetIds.ToList(), other.PresetIds.ToList());
        var palette = view.Center(view.Box);

        var finger = view.Window.TouchBegin(view.Slice(1));
        RenderTests.Pump();
        view.Window.TouchMove(finger, palette);
        RenderTests.Pump();
        Assert.True(view.Ghost.IsVisible);
        SwitchTo(vm, other);
        view.Window.TouchEnd(finger, palette);
        RenderTests.Pump();

        Assert.False(view.Ghost.IsVisible);
        Assert.Equal(otherBefore, other.PresetIds);
        Assert.Equal(shownBefore, shown.PresetIds);
    }

    private static ToolbarPageViewModel FacesPage(PresetAvailabilityTests.Fixture f, out ToolbarProfile profile, params string[] back)
    {
        profile = Profile("test-shown", "png");
        profile.PresetIds = ["test-mp4", "test-wav", "test-pack"];
        profile.BackPresetIds = [.. back];
        var vm = f.Page(profile);
        Dispatcher.UIThread.RunJobs();
        return vm;
    }

    private static Point SwitchSegment(View view, int index) =>
        view.Center(view.FaceSwitch.GetVisualDescendants().OfType<RadioButton>().ElementAt(index));

    // The colour of a solid brush with its opacity folded into the alpha.
    private static Color BrushColor(IBrush? brush)
    {
        var solid = (ISolidColorBrush)brush!;
        return Color.FromArgb((byte)Math.Round(solid.Color.A * solid.Opacity), solid.Color.R, solid.Color.G, solid.Color.B);
    }

    // The border a face switch half draws in its template: its fill and its outline.
    private static Border FaceBorder(RadioButton half) => half.GetVisualDescendants().OfType<Border>().First();

    // A slice dropped on either half of the Front / Back switch goes to the end of the other face; the face being
    // edited stays, and the half of the face it would go to shows as the drop target while the slice is over it.
    [AvaloniaTheory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public void A_slice_dropped_on_the_face_switch_goes_to_the_end_of_the_other_face(bool editingBack, int half)
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = FacesPage(f, out var profile, "test-jpg", "test-merge");
        vm.EditingBack = editingBack;
        Dispatcher.UIThread.RunJobs();
        using var view = TallView(vm);
        var (edited, other) = editingBack ? (profile.BackPresetIds!.ToList(), profile.PresetIds.ToList())
            : (profile.PresetIds.ToList(), profile.BackPresetIds!.ToList());
        var moved = edited[1];
        edited.RemoveAt(1);
        other.Add(moved);

        view.DragSlice(1, SwitchSegment(view, half));

        var halves = view.FaceSwitch.GetVisualDescendants().OfType<RadioButton>().ToList();
        Assert.Contains("over", view.FaceSwitch.Classes);
        Assert.Equal(-1, DonutField(view, "_previewSlot"));
        var (target, kept) = (halves[editingBack ? 0 : 1], halves[editingBack ? 1 : 0]);
        Assert.Equal(BrushColor(view.Page.FindResource("AccentSoftBrush") as IBrush), BrushColor(target.Background));
        Assert.Equal(BrushColor(view.Page.FindResource("AccentBrush") as IBrush), BrushColor(FaceBorder(target).BorderBrush));
        Assert.Equal(BrushColor(view.Page.FindResource("AccentBrush") as IBrush), BrushColor(kept.Background));
        Assert.Equal(Colors.Transparent, BrushColor(FaceBorder(kept).BorderBrush));
        Release(view, SwitchSegment(view, half));

        Assert.Equal(editingBack ? other : edited, profile.PresetIds);
        Assert.Equal(editingBack ? edited : other, profile.BackPresetIds);
        Assert.Equal(editingBack, vm.EditingBack);
        Assert.DoesNotContain("over", view.FaceSwitch.Classes);
        Assert.False(view.Ghost.IsVisible);
    }

    [AvaloniaFact]
    public void A_drop_on_the_face_switch_the_other_face_cannot_take_leaves_both_faces_and_the_highlight_cleared()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        for (var i = 0; i < ToolbarProfile.MaxSlices; i++)
            f.Store.Presets.Add(new Preset { Id = $"test-fill-{i}", TargetFormat = "jpg" });
        using var vm = FacesPage(f, out var profile, [.. Enumerable.Range(0, ToolbarProfile.MaxSlices).Select(i => $"test-fill-{i}")]);
        using var view = TallView(vm);
        var (front, back) = (profile.PresetIds.ToList(), profile.BackPresetIds!.ToList());
        var onSwitch = SwitchSegment(view, 1);

        // Out again: no highlight, and the donut shows where the slice would go.
        view.DragSlice(1, onSwitch);
        Assert.Contains("over", view.FaceSwitch.Classes);
        view.Window.MouseMove(view.Center(view.Donut), RawInputModifiers.LeftMouseButton);
        RenderTests.Pump();
        Assert.DoesNotContain("over", view.FaceSwitch.Classes);

        view.Window.MouseMove(onSwitch, RawInputModifiers.LeftMouseButton);
        RenderTests.Pump();
        Assert.Contains("over", view.FaceSwitch.Classes);
        Release(view, onSwitch);

        var loc = AppHost.Get<ILocalizer>();
        Assert.Equal(front, profile.PresetIds);
        Assert.Equal(back, profile.BackPresetIds);
        Assert.DoesNotContain("over", view.FaceSwitch.Classes);
        Assert.Equal(loc.Format("toolbar.max_reached", ToolbarProfile.MaxSlices), vm.Message);
        Assert.Contains(view.Page.GetVisualDescendants().OfType<TextBlock>(),
            t => t.Classes.Contains("danger") && t.Text == vm.Message && t.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void A_chip_dragged_over_the_face_switch_is_no_drop_target_there()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = FacesPage(f, out var profile);
        using var view = TallView(vm);
        var (front, back) = (profile.PresetIds.ToList(), profile.BackPresetIds!.ToList());
        var onSwitch = SwitchSegment(view, 1);

        view.DragChip(view.Chip("test-jpg"));
        view.Window.MouseMove(onSwitch, RawInputModifiers.LeftMouseButton);
        RenderTests.Pump();
        Assert.DoesNotContain("over", view.FaceSwitch.Classes);
        Release(view, onSwitch);

        Assert.Equal(front, profile.PresetIds);
        Assert.Equal(back, profile.BackPresetIds);
    }

    [AvaloniaFact]
    public void A_slice_dragged_to_where_the_face_switch_was_is_no_drop_target_while_a_group_is_open()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        using var vm = FacesPage(f, out var profile, "test-jpg");
        Assert.True(vm.Insert("test-group", 0));
        Dispatcher.UIThread.RunJobs();
        using var view = TallView(vm);
        var where = SwitchSegment(view, 1);
        var (front, back, members) = (profile.PresetIds.ToList(), profile.BackPresetIds!.ToList(), f.Preset("test-group").SubPresetIds.ToList());

        vm.OpenGroupAt(0);
        RenderTests.Pump();
        Assert.False(view.FaceSwitch.IsVisible);
        Assert.True(new Rect(view.FaceSwitch.Bounds.Size).Contains(view.Window.TranslatePoint(where, view.FaceSwitch)!.Value));
        view.DragSlice(0, where);
        Assert.DoesNotContain("over", view.FaceSwitch.Classes);
        Release(view, where);

        Assert.Equal(front, profile.PresetIds);
        Assert.Equal(back, profile.BackPresetIds);
        Assert.Equal(members, f.Preset("test-group").SubPresetIds);
    }

    [AvaloniaFact]
    public void A_finger_holding_a_slice_lets_go_when_the_slices_shift_under_it()
    {
        using var f = new PresetAvailabilityTests.Fixture();
        var (page, shown, _) = TwoDonuts(f);
        using var vm = page;
        Dispatcher.UIThread.RunJobs();
        using var view = new View(vm);
        view.Window.Height = 1800;
        RenderTests.Pump();
        var palette = view.Center(view.Box);

        var finger = view.Window.TouchBegin(view.Slice(2));
        RenderTests.Pump();
        vm.Insert("test-jpg", 0);
        RenderTests.Pump();
        view.Window.TouchMove(finger, palette);
        RenderTests.Pump();
        view.Window.TouchEnd(finger, palette);
        RenderTests.Pump();

        Assert.Equal(["test-jpg", "test-mp4", "test-wav", "test-pack"], shown.PresetIds);
    }
}
