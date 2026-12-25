// Verifies that retrying gestures waits for the previous native hook to release its shared callback, that
// Wayland's relative mouse motion still starts a drag gesture, and that Tab is reported (to flip the drag donut) only
// while asked for; and that on macOS a press takes the modifiers the system reports when the hook's mask lost them
// (another app holding Secure Input).

using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Filee.App.Services.Triggers;
using Filee.Core.Platform;
using Filee.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using SharpHook;
using SharpHook.Data;
using SharpHook.Providers;

namespace Filee.App.Tests;

public sealed class TriggerServiceLifecycleTests
{
    [AvaloniaFact]
    public async Task Retry_waits_for_old_native_cleanup_and_keeps_new_callback()
    {
        var provider = new DelayedProvider();
        var keys = 0;
        using var service = Create(provider, () => Interlocked.Increment(ref keys));
        service.Start();
        Assert.True(SpinWait.SpinUntil(() => provider.Runs == 1, 2000));
        var cancellation = TestContext.Current.CancellationToken;
        var stopping = Task.Factory.StartNew(service.Dispose, cancellation, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            Assert.True(provider.StopRequested.Wait(2000, cancellation));
            Assert.NotSame(stopping, await Task.WhenAny(stopping, Task.Delay(75, cancellation)));
        }
        finally
        {
            provider.AllowExit.Set();
            await stopping.WaitAsync(TimeSpan.FromSeconds(2), cancellation);
        }
        Assert.False(provider.HasCallback);
        service.Start();
        Assert.True(SpinWait.SpinUntil(() => provider.Runs == 2, 2000));
        provider.PressKey();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref keys) == 1, 2000));
        Assert.True(service.IsRunning);
        Assert.True(provider.HasCallback);
    }

    [AvaloniaFact]
    public async Task Input_arriving_while_the_hook_stops_is_not_refused()
    {
        // #358: quitting from the tray, the mouse keeps moving while the native hook stops. SharpHook's Dispose closes
        // its event queue before stopping the hook, so such a move threw on the hook thread and stalled the cursor.
        var provider = new DelayedProvider();
        using var service = Create(provider, () => { });
        service.Start();
        Assert.True(SpinWait.SpinUntil(() => provider.Runs == 1, 2000));
        var cancellation = TestContext.Current.CancellationToken;
        var stopping = Task.Factory.StartNew(service.Dispose, cancellation, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            Assert.True(provider.StopRequested.Wait(2000, cancellation));
            provider.PostMouse(EventType.MouseMoved, 10, 20, EventMask.None);
        }
        finally
        {
            provider.AllowExit.Set();
            await stopping.WaitAsync(TimeSpan.FromSeconds(2), cancellation);
        }
        Assert.Null(service.Error);
        Assert.False(service.IsRunning);
    }

    [AvaloniaFact]
    public void Repeated_retries_keep_delivering_input()
    {
        var provider = new DelayedProvider();
        provider.AllowExit.Set();
        var keys = 0;
        using var service = Create(provider, () => Interlocked.Increment(ref keys));
        for (var i = 1; i <= 30; i++)
        {
            service.Start();
            Assert.True(SpinWait.SpinUntil(() => provider.Runs == i, 2000));
            provider.PressKey();
            var expected = i;
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref keys) == expected, 2000));
            service.Dispose();
        }
        Assert.Equal(30, keys);
    }

    [AvaloniaFact]
    public void Failed_stop_does_not_start_a_second_hook()
    {
        var provider = new DelayedProvider { FailStop = true };
        provider.AllowExit.Set();
        using var service = Create(provider, () => { });
        service.Start();
        Assert.True(SpinWait.SpinUntil(() => provider.Runs == 1, 2000));
        try
        {
            service.Dispose();
            Assert.NotNull(service.Error);
            service.Start();
            Assert.Equal(1, provider.Runs);
        }
        finally
        {
            provider.StopRequested.Set();
            service.Dispose();
        }
    }

    [Fact]
    public void Input_after_the_event_queue_closed_never_throws_on_the_hook_thread()
    {
        // #528: a stop that fails leaves the native hook running with its queue closed. SharpHook's own event loop
        // hook then threw on the OS hook thread for the next mouse move, which ended Filee.
        var provider = new DelayedProvider();
        var hook = new QueuedGlobalHook(provider);
        var moves = 0;
        hook.MouseMoved += (_, _) => Interlocked.Increment(ref moves);
        var run = new Thread(() => hook.Run()) { IsBackground = true };
        run.Start();
        Assert.True(SpinWait.SpinUntil(() => provider.Runs == 1, 2000));
        provider.PostMouse(EventType.MouseMoved, 1, 1, EventMask.None);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref moves) == 1, 2000));

        provider.FailStop = true;
        Assert.Throws<HookException>(hook.Dispose);
        provider.PostMouse(EventType.MouseMoved, 2, 2, EventMask.None); // threw here before
        provider.PostKey(EventType.KeyPressed, KeyCode.VcA);

        provider.FailStop = false;
        provider.StopRequested.Set();
        provider.AllowExit.Set();
        Assert.True(run.Join(2000));
        Assert.Equal(1, Volatile.Read(ref moves));
    }

    private const EventMask Held = EventMask.LeftCtrl | EventMask.Button1;

    [AvaloniaFact]
    public void Wayland_relative_motion_adds_to_the_cursor_estimate_that_presses_start_from()
    {
        // Wayland reports presses at (0, 0) and a mouse only moves relatively; LastCursor must not take the estimate.
        var (provider, service, started) = StartGesture(wayland: true);

        provider.PostMouse(EventType.MouseMovedRelative, 500, 400, EventMask.None); // estimate before the press
        provider.PostMouse(EventType.MousePressed, 0, 0, Held);
        provider.PostMouse(EventType.MouseDraggedRelative, 3, 0, Held); // under the drag threshold
        provider.PostMouse(EventType.MouseDraggedRelative, 3, 1, Held); // 6 from the press: over it

        var e = WaitForStart(started);
        Assert.Equal((506, 401), (e.X, e.Y));
        Assert.Equal((0, 0), service.LastCursor);
    }

    [AvaloniaFact]
    public void Wayland_absolute_pointer_moves_set_the_estimate()
    {
        // Tablets and virtual machines still send absolute moves, while their presses arrive at (0, 0).
        var (provider, service, started) = StartGesture(wayland: true);

        provider.PostMouse(EventType.MouseMoved, 100, 200, EventMask.None);
        provider.PostMouse(EventType.MousePressed, 0, 0, Held);
        provider.PostMouse(EventType.MouseDragged, 101, 200, Held); // 1 from the press: must not start
        provider.PostMouse(EventType.MouseDragged, 110, 200, Held);

        var e = WaitForStart(started);
        Assert.Equal((110, 200), (e.X, e.Y));
        Assert.Equal((110, 200), service.LastCursor);
    }

    [AvaloniaFact]
    public void A_press_takes_the_modifiers_the_platform_reports_when_the_hook_mask_lost_them()
    {
        // macOS while another app holds Secure Input: the hook's mask has the button but no modifier, while the system
        // still reports Ctrl held.
        var (provider, _, started) = StartGesture(wayland: false, modifiers: ModifierKeys.Ctrl);
        provider.PostMouse(EventType.MousePressed, 50, 60, EventMask.Button1);
        provider.PostMouse(EventType.MouseDragged, 60, 60, EventMask.Button1);
        Assert.Equal((60, 60), (WaitForStart(started).X, WaitForStart(started).Y));
    }

    [AvaloniaFact]
    public void A_modifier_pressed_after_the_button_counts_when_the_platform_reports_it()
    {
        var platform = new NullPlatformServicesForHooks { Modifiers = ModifierKeys.None };
        var (provider, _, started) = StartGesture(wayland: false, platform: platform);
        provider.PostMouse(EventType.MousePressed, 50, 60, EventMask.Button1);
        Assert.Null(Settle(started)); // the press is handled (on the hook's thread) before Ctrl goes down
        platform.Modifiers = ModifierKeys.Ctrl; // Ctrl pressed while the button is held; the hook's mask doesn't show it
        provider.PostMouse(EventType.MouseDragged, 52, 60, EventMask.Button1);
        provider.PostMouse(EventType.MouseDragged, 60, 60, EventMask.Button1);
        WaitForStart(started);
    }

    [AvaloniaFact]
    public void Without_a_platform_reading_the_hook_mask_decides()
    {
        // Windows and Linux report nothing: a press without the modifier in its mask arms nothing, one with it drags.
        var (provider, _, started) = StartGesture(wayland: false);
        provider.PostMouse(EventType.MousePressed, 50, 60, EventMask.Button1);
        provider.PostMouse(EventType.MouseDragged, 60, 60, EventMask.Button1);
        provider.PostMouse(EventType.MouseReleased, 60, 60, EventMask.None);
        Assert.Null(Settle(started));
        provider.PostMouse(EventType.MousePressed, 50, 60, Held);
        provider.PostMouse(EventType.MouseDragged, 60, 60, Held);
        WaitForStart(started);
    }

    [AvaloniaFact]
    public void Off_Wayland_presses_and_the_cursor_keep_their_coordinates()
    {
        var (provider, service, started) = StartGesture(wayland: false);

        provider.PostMouse(EventType.MousePressed, 50, 60, Held);
        provider.PostMouse(EventType.MouseDragged, 60, 60, Held);

        var e = WaitForStart(started);
        Assert.Equal((60, 60), (e.X, e.Y));
        Assert.Equal((60, 60), service.LastCursor);
    }

    [AvaloniaFact]
    public void Tab_is_reported_only_while_watched_and_once_per_press()
    {
        var provider = new DelayedProvider();
        provider.AllowExit.Set();
        using var service = Create(provider, () => { });
        var flips = 0;
        service.FlipKeyPressed += (_, _) => flips++;
        service.Start();
        Assert.True(SpinWait.SpinUntil(() => provider.Runs == 1, 2000));

        // The donut is closed: Tab is none of Filee's business.
        provider.PostKey(EventType.KeyPressed, KeyCode.VcTab);
        provider.PostKey(EventType.KeyReleased, KeyCode.VcTab);
        Assert.Equal(0, Settle(() => flips));

        service.WatchFlipKey = true;
        provider.PostKey(EventType.KeyPressed, KeyCode.VcTab, EventMask.LeftCtrl); // the drag's modifier still held
        Assert.Equal(1, Settle(() => flips));
        provider.PostKey(EventType.KeyPressed, KeyCode.VcTab); // the key repeating while held: no second flip
        provider.PostKey(EventType.KeyPressed, KeyCode.VcA);
        Assert.Equal(1, Settle(() => flips));
        provider.PostKey(EventType.KeyReleased, KeyCode.VcTab);
        provider.PostKey(EventType.KeyPressed, KeyCode.VcTab);
        Assert.Equal(2, Settle(() => flips));

        service.WatchFlipKey = false;
        provider.PostKey(EventType.KeyReleased, KeyCode.VcTab);
        provider.PostKey(EventType.KeyPressed, KeyCode.VcTab);
        Assert.Equal(2, Settle(() => flips));
    }

    /// <summary>Runs the work the hook posted to the UI thread for a moment, then reads the value.</summary>
    [AvaloniaFact]
    public void A_drag_over_a_web_browser_counts_as_over_the_file_manager()
    {
        var platform = new NullPlatformServicesForHooks { FileManager = false, Process = "msedge" };
        using var service = new TriggerService(platform, NullLogger<TriggerService>.Instance);
        var drag = new TriggerGesture { Kind = TriggerKind.Drag, Scope = TriggerScope.FileManager };
        Assert.True(service.InScope(drag, 10, 10));
        // Click and key gestures read the file manager's selection, which a browser doesn't have.
        Assert.False(service.InScope(new TriggerGesture { Kind = TriggerKind.Hold, Scope = TriggerScope.FileManager }, 10, 10));
        Assert.False(service.InScope(new TriggerGesture { Kind = TriggerKind.KeyChord, Scope = TriggerScope.FileManager }, 10, 10));
        foreach (var browser in new[] { "chrome", "firefox", "Safari", "Google Chrome", "whale.exe" })
        {
            platform.Process = browser;
            Assert.True(service.InScope(drag, 10, 10), browser);
        }
        platform.Process = "notepad";
        Assert.False(service.InScope(drag, 10, 10));
        // An excluded browser stays excluded.
        platform.Process = "msedge";
        var settings = new AppSettings { ExcludedProcesses = ["msedge.exe"] };
        service.Apply(settings);
        Assert.False(service.InScope(drag, 10, 10));
    }

    private const EventMask CtrlAlt = EventMask.LeftCtrl | EventMask.LeftAlt;

    private static TriggerGesture CtrlAltSpace(TriggerScope scope) =>
        new() { Kind = TriggerKind.KeyChord, Modifiers = ModifierKeys.Ctrl | ModifierKeys.Alt, Key = "Space", Scope = scope };

    [AvaloniaTheory]
    [InlineData(TriggerScope.FileManager)]
    [InlineData(TriggerScope.Anywhere)]
    public void The_default_shortcut_is_held_back_from_a_file_manager_only(TriggerScope scope)
    {
        // #2509: Explorer deselects the focused file on Ctrl + Space, also with Alt held.
        var platform = new NullPlatformServicesForHooks();
        using var service = Create(new DelayedProvider(), () => { }, platform: platform);
        var settings = new AppSettings { Triggers = [CtrlAltSpace(scope)] };
        service.Apply(settings);

        Assert.True(service.HoldsBack(KeyCode.VcSpace, CtrlAlt));
        Assert.False(service.HoldsBack(KeyCode.VcSpace, EventMask.LeftCtrl)); // Explorer's own Ctrl + Space
        Assert.False(service.HoldsBack(KeyCode.VcSpace, EventMask.None));
        Assert.False(service.HoldsBack(KeyCode.VcA, CtrlAlt));

        (platform.FileManager, platform.Process) = (false, "notepad");
        Assert.False(service.HoldsBack(KeyCode.VcSpace, CtrlAlt));

        (platform.FileManager, platform.Process) = (true, "explorer");
        settings.Paused = true;
        service.Apply(settings);
        Assert.False(service.HoldsBack(KeyCode.VcSpace, CtrlAlt));
    }

    [Fact]
    public void A_key_held_back_stays_so_until_its_release_and_still_reaches_filee()
    {
        var provider = new DelayedProvider();
        provider.AllowExit.Set();
        var asked = 0;
        using var hook = new QueuedGlobalHook(provider) { HoldBack = (code, mask) => { asked++; return code == KeyCode.VcSpace && mask == CtrlAlt; } };
        var pressed = 0;
        hook.KeyPressed += (_, _) => Interlocked.Increment(ref pressed);
        var run = new Thread(() => hook.Run()) { IsBackground = true };
        run.Start();
        Assert.True(SpinWait.SpinUntil(() => provider.Runs == 1, 2000));

        Assert.True(provider.PostKey(EventType.KeyPressed, KeyCode.VcSpace, CtrlAlt));
        Assert.True(provider.PostKey(EventType.KeyPressed, KeyCode.VcSpace, EventMask.LeftAlt)); // a repeat, Ctrl let go: Alt + Space opens a menu
        Assert.False(provider.PostKey(EventType.KeyPressed, KeyCode.VcA, CtrlAlt));
        Assert.False(provider.PostKey(EventType.KeyReleased, KeyCode.VcA, CtrlAlt));
        Assert.True(provider.PostKey(EventType.KeyReleased, KeyCode.VcSpace));
        Assert.False(provider.PostKey(EventType.KeyPressed, KeyCode.VcSpace));
        Assert.False(provider.PostKey(EventType.KeyReleased, KeyCode.VcSpace));
        Assert.Equal(3, asked); // not for the repeat
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref pressed) == 4, 2000));
    }

    internal static T Settle<T>(Func<T> read)
    {
        for (var i = 0; i < 20; i++)
        {
            Thread.Sleep(10);
            Dispatcher.UIThread.RunJobs();
        }
        return read();
    }

    private static (DelayedProvider Provider, TriggerService Service, Func<GestureEventArgs?> Started) StartGesture(bool wayland,
        ModifierKeys? modifiers = null, NullPlatformServicesForHooks? platform = null)
    {
        var provider = new DelayedProvider();
        provider.AllowExit.Set();
        var service = Create(provider, () => { }, wayland,
            platform ?? new NullPlatformServicesForHooks { PressCarriesPosition = !wayland, Modifiers = modifiers });
        // Ctrl + left drag on every OS: the default drag gesture uses Option on macOS, which these presses don't hold.
        service.Apply(new AppSettings { Triggers = [new TriggerGesture { Modifiers = ModifierKeys.Ctrl }] });
        GestureEventArgs? started = null;
        service.DragStarted += (_, e) => started = e;
        service.Start();
        Assert.True(SpinWait.SpinUntil(() => provider.Runs == 1, 2000));
        return (provider, service, () => started);
    }

    private static GestureEventArgs WaitForStart(Func<GestureEventArgs?> started)
    {
        Assert.True(SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return started() is not null; }, 2000));
        return started()!;
    }

    internal static TriggerService Create(DelayedProvider provider, Action key, bool wayland = false,
        NullPlatformServicesForHooks? platform = null) =>
        new(platform ?? new NullPlatformServicesForHooks { PressCarriesPosition = !wayland }, NullLogger<TriggerService>.Instance, () =>
        {
            var hook = new QueuedGlobalHook(provider);
            hook.KeyPressed += (_, _) => key();
            return hook;
        });

    // Models libuiohook's process-wide callback and asynchronous native shutdown. No OS input is hooked.
    internal sealed class DelayedProvider : IGlobalHookProvider
    {
        private readonly object _gate = new();
        private DispatchProc? _callback;
        private nint _data;
        private int _runs;
        public readonly ManualResetEventSlim StopRequested = new();
        public readonly ManualResetEventSlim AllowExit = new();
        public bool FailStop;
        public bool KeyTypedEnabled { get; set; }
        public int Runs => Volatile.Read(ref _runs);
        public bool HasCallback { get { lock (_gate) return _callback is not null; } }

        public void SetDispatchProc(DispatchProc? callback, nint data)
        {
            lock (_gate) { _callback = callback; _data = data; }
        }
        public UioHookResult Run()
        {
            StopRequested.Reset();
            Interlocked.Increment(ref _runs);
            StopRequested.Wait();
            AllowExit.Wait();
            return UioHookResult.Success;
        }
        public UioHookResult RunKeyboard() => Run();
        public UioHookResult RunMouse() => Run();
        public UioHookResult Stop()
        {
            if (FailStop) return UioHookResult.Failure;
            StopRequested.Set();
            return UioHookResult.Success;
        }
        public void PostMouse(EventType type, short x, short y, EventMask mask)
        {
            lock (_gate)
            {
                var e = new UioHookEvent
                {
                    Type = type,
                    Mask = mask,
                    Mouse = new MouseEventData { Button = MouseButton.Button1, X = x, Y = y },
                };
                _callback?.Invoke(ref e, _data);
            }
        }

        /// <summary>Returns whether the hook asked to keep the key from the other apps.</summary>
        public bool PostKey(EventType type, KeyCode code, EventMask mask = EventMask.None)
        {
            lock (_gate)
            {
                var e = new UioHookEvent { Type = type, Mask = mask, Keyboard = new KeyboardEventData { KeyCode = code } };
                _callback?.Invoke(ref e, _data);
                return e.Mask.HasFlag(EventMask.SuppressEvent);
            }
        }

        public void PostWheel(short rotation, MouseWheelScrollDirection direction = MouseWheelScrollDirection.Vertical)
        {
            lock (_gate)
            {
                var e = new UioHookEvent
                {
                    Type = EventType.MouseWheel,
                    Wheel = new MouseWheelEventData { Rotation = rotation, Delta = 1, Direction = direction },
                };
                _callback?.Invoke(ref e, _data);
            }
        }

        public void PressKey()
        {
            lock (_gate)
            {
                var e = new UioHookEvent { Type = EventType.KeyPressed, Keyboard = new KeyboardEventData { KeyCode = KeyCode.VcA } };
                _callback?.Invoke(ref e, _data);
            }
        }
    }

    internal sealed class NullPlatformServicesForHooks : IPlatformServices
    {
        public bool PressCarriesPosition { get; init; } = true;
        public bool FileManager { get; set; } = true;
        public string? Process { get; set; } = "explorer";

        /// <summary>What <see cref="CurrentModifiers"/> reports (null: the hook's mask decides, as on Windows and Linux).</summary>
        public ModifierKeys? Modifiers { get; set; }

        public ModifierKeys? CurrentModifiers() => Modifiers;
        public bool IsFileManagerAt(int x, int y) => FileManager;
        public string? ProcessNameAt(int x, int y) => Process;
        public IReadOnlyList<string> GetFileManagerSelection() => [];
        public int SystemDragThreshold => 4;
        public bool PrefersReducedMotion => false;
        public void SetStartWithSystem(bool enabled, string executablePath) { }
        public void SetContextMenu(bool enabled, string executablePath, string label) { }
        public ModernContextMenuState GetModernContextMenuState(string executablePath) => ModernContextMenuState.Unsupported;
        public Task<ModernContextMenuResult> SetModernContextMenuAsync(bool enabled, string executablePath) => Task.FromResult(new ModernContextMenuResult(false));
        public void RevealInFileManager(string path) { }
        public void OpenFile(string path) { }
        public void RaiseTopmost(nint windowHandle) { }
        public int Remembered { get; private set; }
        public int Returned { get; private set; }
        public void RememberFrontApp() => Remembered++;
        public void ReturnFocus() => Returned++;
    }
}
