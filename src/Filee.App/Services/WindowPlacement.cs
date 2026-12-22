// Where a window was (position, size, maximized) and how to fit it back onto a screen that may have changed since.

using Avalonia;
using Avalonia.Controls;
using Filee.Core.Settings;

namespace Filee.App.Services;

/// <summary>
/// A window's place and size, saved to settings.json (<see cref="WindowBounds"/>) when it closes and fitted back onto
/// the screen when it opens again.
/// </summary>
internal sealed record WindowPlacement(PixelPoint? Position, Size? Size, bool Maximized)
{
    /// <summary>No saved place or size: the window opens at its designed size, centred.</summary>
    public static readonly WindowPlacement Empty = new(null, null, false);

    /// <summary>Room left between the window and the edges of its screen's working area.</summary>
    internal const double Margin = 8;

    /// <summary>The title bar and borders around the content, which the size (the content's) doesn't count.</summary>
    internal const double Frame = 40;

    /// <summary>The window's placement. Maximized or minimized, it keeps the position and size it had before.</summary>
    public static WindowPlacement Of(Window window, WindowPlacement? last) =>
        Of(window.WindowState, window.Position, window.ClientSize, last);

    /// <summary>
    /// A window's placement when its normal position or size differs from Avalonia's (such as the main window slid
    /// aside for the donut preview). Maximized or minimized, it keeps the position and size it had before.
    /// </summary>
    public static WindowPlacement Of(WindowState state, PixelPoint position, Size size, WindowPlacement? last) =>
        state switch
        {
            WindowState.Normal => new(position, ValidSize(size.Width, size.Height) ?? last?.Size, false),
            WindowState.Maximized => (last ?? Empty) with { Maximized = true },
            _ => last ?? Empty,
        };

    /// <summary>The placement settings.json kept; <see cref="Empty"/> (the designed size) when it kept none.</summary>
    public static WindowPlacement From(WindowBounds? bounds)
    {
        if (bounds is null)
            return Empty;
        PixelPoint? position = bounds is { X: { } x, Y: { } y } ? new PixelPoint(x, y) : null;
        // A size settings.json can't have come from (hand-edited, damaged) is left out.
        Size? size = bounds is { Width: { } w, Height: { } h } ? ValidSize(w, h) : null;
        return new(position, size, bounds.Maximized);
    }

    /// <summary>Serialisable form written to settings.json.</summary>
    public WindowBounds ToBounds() => new()
    {
        X = Position?.X,
        Y = Position?.Y,
        Width = Size?.Width,
        Height = Size?.Height,
        Maximized = Maximized,
    };

    /// <summary>
    /// Places and sizes <paramref name="window"/> before it is shown: on its saved screen when still attached, else
    /// centred on the primary screen, always fitting the working area.
    /// </summary>
    public void ApplyTo(Window window)
    {
        var screen = Position is { } at ? window.Screens.ScreenFromPoint(at) : null;
        var primary = window.Screens.Primary;
        ApplyTo(window,
            screen is { Scaling: > 0 } ? (screen.WorkingArea, screen.Scaling) : null,
            primary is { Scaling: > 0 } ? (primary.WorkingArea, primary.Scaling) : null);
    }

    internal void ApplyTo(Window window, (PixelRect Area, double Scaling)? savedScreen, (PixelRect Area, double Scaling)? primaryScreen)
    {
        // On a screen that is still there (a monitor may have been unplugged since), else the primary one, where the
        // window then opens centred.
        var place = savedScreen is null ? null : Position;
        var target = savedScreen ?? primaryScreen;
        var size = Size ?? new Size(window.Width, window.Height);
        if (target is { Scaling: > 0 } screen)
        {
            var fitted = Fit(screen.Area, screen.Scaling, place, size, new Size(window.MinWidth, window.MinHeight));
            window.MinWidth = fitted.Min.Width;
            window.MinHeight = fitted.Min.Height;
            size = fitted.Size;
            place = fitted.Position;
        }
        else
        {
            size = new Size(Math.Max(size.Width, window.MinWidth), Math.Max(size.Height, window.MinHeight));
        }
        if (place is { } position)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = position;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        window.Width = size.Width;
        window.Height = size.Height;
        if (Maximized)
            window.WindowState = WindowState.Maximized;
    }

    /// <summary>
    /// A window on a screen whose working area is <paramref name="area"/> (pixels, at <paramref name="scaling"/>):
    /// <paramref name="size"/> clamped between the window's <paramref name="min"/>imum and the area less
    /// <see cref="Margin"/> and <see cref="Frame"/>, the minimum lowered where the area is smaller than it, and
    /// <paramref name="position"/> moved back inside the area where the window would stick out (null stays null: the
    /// window opens centred).
    /// </summary>
    internal static (Size Size, Size Min, PixelPoint? Position) Fit(PixelRect area, double scaling, PixelPoint? position, Size size, Size min)
    {
        var room = new Size(Math.Max(1, area.Width / scaling - 2 * Margin), Math.Max(1, area.Height / scaling - 2 * Margin - Frame));
        var fittedMin = new Size(Math.Min(min.Width, room.Width), Math.Min(min.Height, room.Height));
        var fitted = new Size(Math.Clamp(size.Width, fittedMin.Width, room.Width), Math.Clamp(size.Height, fittedMin.Height, room.Height));
        if (position is not { } at)
            return (fitted, fittedMin, null);
        // The whole window in pixels, frame included, and the corner that keeps it inside the area.
        var width = (int)Math.Ceiling(fitted.Width * scaling);
        var height = (int)Math.Ceiling((fitted.Height + Frame) * scaling);
        var x = Math.Clamp(at.X, area.X, Math.Max(area.X, area.Right - width));
        var y = Math.Clamp(at.Y, area.Y, Math.Max(area.Y, area.Bottom - height));
        return (fitted, fittedMin, new PixelPoint(x, y));
    }

    private static Size? ValidSize(double width, double height) =>
        double.IsFinite(width) && double.IsFinite(height) && width >= 100 && height >= 100
            ? new Size(width, height)
            : null;
}
