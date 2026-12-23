// ⌘W closes the window in front on macOS (#2434): a plain window closes, a dialog closes before the window behind it,
// and other shortcuts with W are left alone.

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Filee.App.Views;

namespace Filee.App.Tests;

public class CommandWCloseTests
{
    /// <summary>A window with the handler on it, as <see cref="CommandWClose.Register"/> puts it on every window on a Mac.</summary>
    private static Window Shown(Window? owner = null)
    {
        var window = new Window { Width = 300, Height = 200 };
        window.AddHandler(InputElement.KeyDownEvent, (_, e) => CommandWClose.OnKeyDown(window, e), RoutingStrategies.Tunnel);
        if (owner is null)
            window.Show();
        else
            _ = window.ShowDialog(owner);
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    [AvaloniaFact]
    public void Command_w_closes_the_window()
    {
        TestServices.EnsureInitialized("en");
        var window = Shown();
        var closed = false;
        window.Closed += (_, _) => closed = true;

        window.KeyPress(Key.W, RawInputModifiers.Meta, PhysicalKey.None, null);

        Assert.True(closed);
    }

    [AvaloniaFact]
    public void Other_keys_with_w_leave_it_open()
    {
        TestServices.EnsureInitialized("en");
        var window = Shown();
        var closed = false;
        window.Closed += (_, _) => closed = true;

        window.KeyPress(Key.W, RawInputModifiers.Control, PhysicalKey.None, null);
        window.KeyPress(Key.W, RawInputModifiers.Meta | RawInputModifiers.Shift, PhysicalKey.None, null);
        window.KeyPress(Key.W, RawInputModifiers.None, PhysicalKey.None, null);

        Assert.False(closed);
        window.Close();
    }

    [AvaloniaFact]
    public void A_dialog_closes_before_the_window_behind_it()
    {
        TestServices.EnsureInitialized("en");
        var owner = Shown();
        var dialog = Shown(owner);
        bool ownerClosed = false, dialogClosed = false;
        owner.Closed += (_, _) => ownerClosed = true;
        dialog.Closed += (_, _) => dialogClosed = true;

        dialog.KeyPress(Key.W, RawInputModifiers.Meta, PhysicalKey.None, null);

        Assert.True(dialogClosed);
        Assert.False(ownerClosed);
        owner.Close();
    }

    [AvaloniaFact]
    public void A_window_that_cancels_its_close_stays_open()
    {
        TestServices.EnsureInitialized("en");
        var window = Shown();
        window.Closing += (_, e) => e.Cancel = true; // as a window that asks about unsaved work does
        var closed = false;
        window.Closed += (_, _) => closed = true;

        window.KeyPress(Key.W, RawInputModifiers.Meta, PhysicalKey.None, null);

        Assert.False(closed);
    }
}
