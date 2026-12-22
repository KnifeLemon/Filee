// The slice under a dragged file lights up even after a frame of the donut's animation loop got lost.

using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Filee.App.Controls;

namespace Filee.App.Tests;

[Collection("Motion")]
public class DonutHighlightTests
{
    [AvaloniaFact]
    public void A_lost_animation_frame_does_not_keep_the_slice_dark()
    {
        TestServices.EnsureInitialized("ko");
        var donut = new DonutMenu
        {
            Items = new[] { "PNG", "JPG", "WEBP", "PDF" }.Select(l => new DonutItem { Id = l, Label = l }).ToList(),
        };
        var window = new Window { Content = donut, SizeToContent = SizeToContent.WidthAndHeight };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        // As after a frame request that never came back: the loop still counts as running, its last frame long ago.
        Set(donut, "_animating", true);
        Set(donut, "_lastTick", Environment.TickCount64 - DonutMenu.StalledLoopMs * 4);

        donut.SetExternalHighlight(2);
        // Frames carry real time, so wait by the clock: a fixed number of fast frames can end before the fade does.
        var until = Environment.TickCount64 + 5000;
        while (donut.LitAmount(2) < 0.9 && Environment.TickCount64 < until)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.True(donut.LitAmount(2) > 0.9, $"lit {donut.LitAmount(2):0.00}");
        window.Close();
    }

    [AvaloniaFact]
    public void An_opening_donut_appears_even_when_no_frame_ever_comes()
    {
        TestServices.EnsureInitialized("ko");
        var donut = new DonutMenu
        {
            Items = new[] { "PNG", "JPG", "WEBP", "PDF" }.Select(l => new DonutItem { Id = l, Label = l }).ToList(),
        };
        var window = new Window { Content = donut, SizeToContent = SizeToContent.WidthAndHeight };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        // Animations on, whatever the machine reports (build servers report Windows animations off).
        Filee.App.Services.Motion.Configure(false, () => false);
        donut.PlayOpenAnimation(); // the render timer never ticks in this test: every frame request is lost
        Assert.Equal(0, Open(donut).Max());
        // The watchdog's checks, each after the loop got no frame for a while: two retries, then the donut is drawn open.
        for (var check = 0; check <= DonutMenu.FrameRetries; check++)
        {
            Set(donut, "_lastTick", Environment.TickCount64 - DonutMenu.StalledLoopMs * 2);
            donut.CheckLoop();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.All(Open(donut), open => Assert.Equal(1, open, 3));
        window.Close();
    }

    [AvaloniaFact]
    public void A_highlight_settles_without_dipping_below_zero()
    {
        TestServices.EnsureInitialized("ko");
        var donut = new DonutMenu
        {
            Items = new[] { "PNG", "JPG", "WEBP" }.Select(l => new DonutItem { Id = l, Label = l }).ToList(),
        };
        donut.SetExternalHighlight(1);
        for (var i = 0; i < 120; i++)
            donut.Advance(1 / 60.0);
        Assert.True(donut.LitAmount(1) > 0.99);

        donut.SetExternalHighlight(2); // the pointer moves on: slice 1 lets go
        var lowest = double.MaxValue;
        for (var i = 0; i < 120; i++)
        {
            donut.Advance(1 / 60.0);
            lowest = Math.Min(lowest, donut.LitAmount(1));
        }
        Assert.True(lowest >= 0, $"dipped to {lowest:0.000}");
        Assert.Equal(0, donut.LitAmount(1), 3);
    }

    [AvaloniaFact]
    public void Highlights_settle_when_frames_come_late()
    {
        TestServices.EnsureInitialized("ko");
        Filee.App.Services.Motion.Configure(false, () => false);
        var donut = new DonutMenu
        {
            Items = new[] { "PNG", "JPG", "WEBP", "PDF" }.Select(l => new DonutItem { Id = l, Label = l }).ToList(),
        };
        // Every frame as late as the loop allows (a busy GPU, a screen recorder): the pointer crosses the slices.
        const double late = 0.05;
        for (var slice = 0; slice < 4; slice++)
        {
            donut.SetExternalHighlight(slice);
            for (var i = 0; i < 6; i++)
                donut.Advance(late);
        }
        for (var i = 0; i < 60; i++)
        {
            donut.Advance(late);
            for (var slice = 0; slice < 3; slice++)
                Assert.InRange(donut.LitAmount(slice), 0, 1);
        }

        Assert.All(Enumerable.Range(0, 3), slice => Assert.Equal(0, donut.LitAmount(slice), 3));
        Assert.Equal(1, donut.LitAmount(3), 3);
    }

    [AvaloniaFact] // switching the setting restyles the open windows, which belong to the UI thread
    public void Following_the_system_reads_it_again_when_a_window_opens()
    {
        var reduced = true;
        try
        {
            Filee.App.Services.Motion.Configure(null, () => reduced);
            Assert.False(Filee.App.Services.Motion.Enabled); // the system reported animations off for a moment

            reduced = false;
            Filee.App.Services.Motion.Refresh();
            Assert.True(Filee.App.Services.Motion.Enabled);

            Filee.App.Services.Motion.Configure(true, () => false); // the user's own choice wins over the system
            Filee.App.Services.Motion.Refresh();
            Assert.False(Filee.App.Services.Motion.Enabled);
        }
        finally
        {
            Filee.App.Services.Motion.Configure(false, () => false);
        }
    }

    private static double[] Open(DonutMenu donut) =>
        (double[])typeof(DonutMenu).GetField("_open", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(donut)!;

    private static void Set(DonutMenu donut, string field, object value) =>
        typeof(DonutMenu).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(donut, value);

    /// <summary>#1446: the centre fades into its cancel look while a file is over it and back out after.</summary>
    [AvaloniaFact]
    public void The_centre_fades_into_its_cancel_look_and_back()
    {
        TestServices.EnsureInitialized("en");
        Filee.App.Services.Motion.Configure(false, () => false);
        var donut = new DonutMenu { Items = new[] { "PNG", "JPG" }.Select(l => new DonutItem { Id = l, Label = l }).ToList() };

        donut.SetExternalHighlight(-1, centerHot: true);
        donut.Advance(1 / 60.0);
        Assert.InRange(donut.CancelAmount, 0.01, 0.99); // fading, not jumping
        for (var i = 0; i < 60; i++)
            donut.Advance(1 / 60.0);
        Assert.Equal(1, donut.CancelAmount, 2);

        donut.SetExternalHighlight(-1);
        for (var i = 0; i < 60; i++)
            donut.Advance(1 / 60.0);
        Assert.Equal(0, donut.CancelAmount, 2);

        // Frames stop mid-fade (the window hides): the stalled-loop fallback snaps it, so no tint is left for next time.
        donut.SetExternalHighlight(-1, centerHot: true);
        donut.Advance(1 / 60.0);
        donut.SetExternalHighlight(-1);
        donut.FinishAnimations();
        Assert.Equal(0, donut.CancelAmount);

        // Reduced motion: no fade.
        Filee.App.Services.Motion.Configure(true, () => false);
        donut.SetExternalHighlight(-1, centerHot: true);
        Assert.Equal(1, donut.CancelAmount);
        Filee.App.Services.Motion.Configure(false, () => false);
    }

    /// <summary>#1446: drawn, the centre takes DangerBrush's colour while a file over it would cancel.</summary>
    [AvaloniaFact]
    public void The_cancel_centre_is_drawn_in_the_danger_colour()
    {
        TestServices.EnsureInitialized("en");
        Filee.App.Services.Motion.Configure(true, () => false);
        var donut = new DonutMenu
        {
            Items = new[] { "PNG", "JPG", "PDF" }.Select(l => new DonutItem { Id = l, Label = l }).ToList(),
            OuterRadius = 150,
            HoleRatio = 0.42,
            CenterBrush = Avalonia.Media.Brushes.White,
            DangerBrush = Avalonia.Media.Brushes.Red,
            CenterSubtitle = "Drop here to cancel",
        };
        var window = new Window { Content = donut, SizeToContent = SizeToContent.WidthAndHeight };
        try
        {
            window.Show();
            RenderTests.Pump();
            var before = Below(window);
            donut.SetExternalHighlight(-1, centerHot: true);
            RenderTests.Pump();
            var after = Below(window);

            Assert.True(before.R == before.G && before.G == before.B, $"before: {before}");
            Assert.True(after.R > after.G + 30 && after.R > after.B + 30, $"after: {after}");
        }
        finally
        {
            window.Close();
            Filee.App.Services.Motion.Configure(false, () => false);
        }

        // A pixel inside the centre, below its text.
        Avalonia.Media.Color Below(Window w)
        {
            using var frame = w.CaptureRenderedFrame()!;
            var (cx, cy) = (frame.PixelSize.Width / 2, frame.PixelSize.Height / 2);
            var y = cy + (int)(150 * 0.42 * 0.75);
            var pixel = new byte[4];
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixel, System.Runtime.InteropServices.GCHandleType.Pinned);
            try { frame.CopyPixels(new Avalonia.PixelRect(cx, y, 1, 1), handle.AddrOfPinnedObject(), 4, 4); }
            finally { handle.Free(); }
            return frame.Format == Avalonia.Platform.PixelFormat.Bgra8888
                ? Avalonia.Media.Color.FromRgb(pixel[2], pixel[1], pixel[0])
                : Avalonia.Media.Color.FromRgb(pixel[0], pixel[1], pixel[2]);
        }
    }
}

/// <summary>
/// Tests that switch the global animation setting (<see cref="Filee.App.Services.Motion"/>) run on their own: run next
/// to others, the app's start-up in those would switch it back halfway through.
/// </summary>
[CollectionDefinition("Motion", DisableParallelization = true)]
public sealed class MotionCollection;
