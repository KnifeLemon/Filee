// ⌘W closes the window in front on macOS (#2434), as in other Mac apps. The main window does what its close button does
// (tray, quit or ask); any other window closes as by its close button, so one that asks before closing still asks. A
// dialog takes the keys while it is open, so ⌘W closes the dialog, not the window behind it. The donut, its preview,
// the crop overlay and toasts are left alone.

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Filee.App.Views;

public static class CommandWClose
{
    private static bool _registered;

    /// <summary>Installs the key handler once for every window; macOS only (Ctrl+W elsewhere is not asked for).</summary>
    public static void Register()
    {
        if (_registered || !OperatingSystem.IsMacOS())
            return;
        _registered = true;
        // Tunnel: before the focused control (a text box) or the window's own keys can take it.
        InputElement.KeyDownEvent.AddClassHandler<Window>(OnKeyDown, RoutingStrategies.Tunnel);
    }

    internal static void OnKeyDown(Window window, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.W || e.KeyModifiers != KeyModifiers.Meta
            || window is RadialWindow or DonutPreviewWindow or CropOverlayWindow or ToastWindow)
            return;
        e.Handled = true;
        if (window is MainWindow main)
            main.CloseAsTheUserChose();
        else
            window.Close();
    }
}
