// Putting a picture on the Linux clipboard (the "Copy image" action, #1597): wl-copy on Wayland, xclip on X11,
// each owning the selection in a background process so the picture stays pasteable after Filee exits.

using System.ComponentModel;
using System.Diagnostics;
using Filee.Core.Platform;

namespace Filee.Platform.Linux;

internal static class LinuxClipboard
{
    /// <summary>The first clipboard owner that took the PNG bytes, or false when none is installed.</summary>
    internal static bool WritePicture(ClipboardPicture picture) => WritePicture(picture, Start);

    internal static bool WritePicture(ClipboardPicture picture, Func<string, IReadOnlyList<string>, byte[], bool> start)
    {
        if (picture.Png.Length == 0)
            return false;
        foreach (var (program, args) in Commands())
            if (start(program, args, picture.Png))
                return true;
        return false;
    }

    /// <summary>Programs to try, in desktop order; Wayland compositors use wl-copy, X11 uses xclip.</summary>
    internal static IEnumerable<(string Program, string[] Args)> Commands()
    {
        // Mirrors LinuxPlatformServices.IsWaylandSession without its platform guard, so command selection can be
        // checked on every platform (the real platform entry point is guarded instead).
        var isWayland = string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland",
            StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        if (isWayland)
        {
            yield return ("wl-copy", ["--type", "image/png"]);
            yield return ("xclip", ["-selection", "clipboard", "-t", "image/png", "-i"]);
        }
        else
        {
            yield return ("xclip", ["-selection", "clipboard", "-t", "image/png", "-i"]);
            yield return ("wl-copy", ["--type", "image/png"]);
        }
    }

    private static bool Start(string program, IReadOnlyList<string> args, byte[] png)
    {
        try
        {
            var info = new ProcessStartInfo(program)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                CreateNoWindow = true,
            };
            foreach (var arg in args)
                info.ArgumentList.Add(arg);
            using var process = Process.Start(info);
            if (process is null)
                return false;
            try
            {
                process.StandardInput.BaseStream.Write(png, 0, png.Length);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // xclip can close stdin before all bytes are written when it cannot own the selection.
            }
            return process.WaitForExit(3000) && process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Trace.TraceInformation($"Optional Linux clipboard command {program} failed: {ex.Message}");
            return false;
        }
    }
}
