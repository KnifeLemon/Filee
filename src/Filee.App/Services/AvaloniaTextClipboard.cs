// Text clipboard for the "Copy path" donut action (#857), using Avalonia's platform clipboard backend.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Filee.Core.Platform;

namespace Filee.App.Services;

/// <summary>Puts plain text on the system clipboard from the UI thread, on Windows, macOS and Linux alike.</summary>
public sealed class AvaloniaTextClipboard : ITextClipboard
{
    public bool IsAvailable => Clipboard() is not null;

    public bool SetText(string text)
    {
        var clipboard = Clipboard();
        if (clipboard is null)
            return false;
        try
        {
            // Avalonia's backends complete this synchronously on the UI thread; no shell or second thread is involved.
            clipboard.SetTextAsync(text).GetAwaiter().GetResult();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            System.Diagnostics.Trace.TraceWarning($"Copying paths to the clipboard failed: {ex.Message}");
            return false;
        }
    }

    private static IClipboard? Clipboard()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return null;
        return desktop.Windows.FirstOrDefault()?.Clipboard ?? desktop.MainWindow?.Clipboard;
    }
}
