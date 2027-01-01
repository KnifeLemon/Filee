// Keeps the floating Shelf on a visible monitor at a sensible size, across DPI and multi-monitor changes.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Filee.Core.Settings;

namespace Filee.App.Services;

internal static class ShelfPlacement
{
    internal const double DefaultWidth = 360;
    internal const double DefaultHeight = 330;
    private const double MinWidth = 280;
    private const double MinHeight = 150;
    private const double Margin = 8;

    public static WindowBounds Capture(Window window) => new()
    {
        X = window.Position.X,
        Y = window.Position.Y,
        Width = window.Width,
        Height = window.Height,
        Maximized = false,
    };

    /// <summary>Places and sizes a frameless Shelf window from settings, fitted onto an attached screen.</summary>
    public static void Apply(Window window, WindowBounds? saved)
    {
        var position = saved is { X: { } x, Y: { } y } ? new PixelPoint(x, y) : (PixelPoint?)null;
        var screen = position is { } at ? window.Screens.ScreenFromPoint(at) : null;
        var target = screen ?? window.Screens.Primary;
        var scaling = target is { Scaling: > 0 } ? target.Scaling : 1;
        var size = new Size(saved?.Width is > 0 ? saved.Width.Value : DefaultWidth,
            saved?.Height is > 0 ? saved.Height.Value : DefaultHeight);
        if (target is { } display)
            Fit(window, display, position, size, scaling);
        else if (position is { } at2)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = at2;
            window.Width = size.Width;
            window.Height = size.Height;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.Width = size.Width;
            window.Height = size.Height;
        }
    }

    /// <summary>Where "Add to Shelf" puts the panel: beside the pointer, clear of the screen's edges.</summary>
    public static PixelPoint Beside(PixelPoint pointer, Window window)
    {
        var screen = window.Screens.ScreenFromPoint(pointer) ?? window.Screens.Primary;
        if (screen is not { Scaling: > 0 } display)
            return pointer;
        var scaling = display.Scaling;
        var width = window.Width * scaling;
        var height = window.Height * scaling;
        var gap = 16 * scaling;
        var area = display.WorkingArea;
        var x = pointer.X + gap + width <= area.Right ? pointer.X + gap : Math.Max(area.X + Margin, pointer.X - gap - width);
        var y = pointer.Y - 24 * scaling;
        y = Math.Clamp(y, area.Y + Margin, Math.Max(area.Y + Margin, area.Bottom - height - Margin));
        x = Math.Clamp(x, area.X + Margin, Math.Max(area.X + Margin, area.Right - width - Margin));
        return new PixelPoint((int)Math.Round(x), (int)Math.Round(y));
    }

    /// <summary>Called when the screens or scaling change: pulls the Shelf back onto a visible working area.</summary>
    public static void FitOnScreens(Window window)
    {
        if (!window.IsVisible)
            return;
        var screen = window.Screens.ScreenFromPoint(window.Position) ?? window.Screens.Primary;
        if (screen is not { Scaling: > 0 })
            return;
        Fit(window, screen, window.Position, new Size(window.Width, window.Height), screen.Scaling);
    }

    private static void Fit(Window window, Screen screen, PixelPoint? position, Size size, double scaling)
    {
        var area = screen.WorkingArea;
        var room = new Size(Math.Max(1, area.Width / scaling - 2 * Margin), Math.Max(1, area.Height / scaling - 2 * Margin));
        var fitted = new Size(Math.Clamp(size.Width, Math.Min(MinWidth, room.Width), room.Width),
            Math.Clamp(size.Height, Math.Min(MinHeight, room.Height), room.Height));
        window.Width = fitted.Width;
        window.Height = fitted.Height;
        if (position is not { } at)
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }
        var width = fitted.Width * scaling;
        var height = fitted.Height * scaling;
        var x = Math.Clamp(at.X, area.X, Math.Max(area.X, area.Right - width));
        var y = Math.Clamp(at.Y, area.Y, Math.Max(area.Y, area.Bottom - height));
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = new PixelPoint((int)Math.Round(x), (int)Math.Round(y));
    }
}
