// The Windows clipboard for the clipboard shortcut (TriggerGesture.Clipboard): files copied in a file manager, or a
// picture (a screenshot), come in; the converted files go back, ready to paste. Win32 around ClipboardData's bytes.

using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Filee.Core.Platform;

namespace Filee.Platform.Windows;

[SupportedOSPlatform("windows")]
internal static class WindowsClipboard
{
    /// <summary>
    /// The largest data read from the clipboard. A DIB is uncompressed, 4 bytes a pixel: four times the 64 MB of
    /// <see cref="PictureLimit"/> holds an 8K screenshot.
    /// </summary>
    internal const int ReadLimit = 256 << 20;

    /// <summary>
    /// The largest picture also put on the clipboard as itself, beside the file (as on macOS); a larger one goes as the
    /// file only, so the clipboard doesn't hold a copy of a huge file in memory.
    /// </summary>
    private const long PictureLimit = 64L << 20;

    /// <summary>How often, and how long apart, to try while another program holds the clipboard (the UI thread waits).</summary>
    private const int Attempts = 5, RetryMilliseconds = 15;

    /// <summary>DROPEFFECT_COPY: pasting the files copies them, never moves them.</summary>
    private const uint DropEffectCopy = 1;

    private const string PngFormat = "PNG";

    /// <summary>The existing files copied to the clipboard, else its picture; null for neither (see <see cref="ClipboardData.Read"/>).</summary>
    internal static ClipboardContent? Read()
    {
        if (!Open(0))
            return null;
        try
        {
            return ClipboardData.Read(Data, path => File.Exists(path) || Directory.Exists(path));
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    /// <summary>
    /// Replaces the clipboard with <paramref name="paths"/> as copied files; a single picture also carries itself
    /// ("PNG" for a .png, CF_DIB for a .bmp), for programs that paste pictures but not files. Everything is made before
    /// the clipboard is emptied, so a failure leaves it as it was.
    /// </summary>
    internal static bool Write(IReadOnlyList<string> paths) =>
        paths.Count > 0 && WriteFormats(Formats([.. paths.Select(Path.GetFullPath)]), "set the files");

    /// <summary>
    /// Replaces the clipboard with a picture itself (the "Copy image" action, #1597): "PNG" for lossless pixels and
    /// the colour profile, CF_DIBV5 with its alpha mask, and CF_DIB (from which Windows synthesizes CF_BITMAP).
    /// </summary>
    internal static bool WritePicture(ClipboardPicture picture) =>
        WriteFormats(PictureFormats(picture), "set the picture");

    internal static IEnumerable<(uint Format, byte[] Data)> PictureFormats(ClipboardPicture picture)
    {
        if (picture.Png.Length > 0)
            yield return (NativeMethods.RegisterClipboardFormat(PngFormat), picture.Png);
        if (picture.DibV5 is { Length: > 0 })
            yield return (NativeMethods.CF_DIBV5, picture.DibV5);
        if (picture.Dib is { Length: > 0 })
            yield return (NativeMethods.CF_DIB, picture.Dib);
    }

    private static bool WriteFormats(IEnumerable<(uint Format, byte[] Data)> formats, string firstWhat)
    {
        var items = new List<(uint Format, nint Memory)>();
        nint owner = 0;
        try
        {
            foreach (var (format, data) in formats)
            {
                var memory = ToGlobal(data);
                if (memory == 0)
                    return Failed("allocate memory");
                items.Add((format, memory));
            }
            // SetClipboardData fails after EmptyClipboard without an owner window: a message-only one, for this call.
            owner = NativeMethods.CreateWindowEx(0, "STATIC", null, 0, 0, 0, 0, 0, NativeMethods.HWND_MESSAGE, 0, 0, 0);
            if (owner == 0)
                return Failed("create a window");
            if (!Open(owner))
                return false;
            try
            {
                if (!NativeMethods.EmptyClipboard())
                    return Failed("empty the clipboard");
                // The first format carries the copy: without it the copy has failed, while a missing extra format
                // only narrows it.
                for (var i = 0; items.Count > 0; i++)
                {
                    var (format, memory) = items[0];
                    if (NativeMethods.SetClipboardData(format, memory) == 0)
                    {
                        if (i == 0)
                            return Failed(firstWhat);
                        Failed($"set clipboard format {format}");
                        NativeMethods.GlobalFree(memory);
                    }
                    items.RemoveAt(0); // the system owns what it took
                }
                return true;
            }
            finally
            {
                NativeMethods.CloseClipboard();
            }
        }
        finally
        {
            foreach (var (_, memory) in items)
                NativeMethods.GlobalFree(memory);
            if (owner != 0)
                NativeMethods.DestroyWindow(owner);
        }
    }

    /// <summary>What goes on the clipboard for <paramref name="paths"/>, the file list first.</summary>
    internal static IEnumerable<(uint Format, byte[] Data)> Formats(IReadOnlyList<string> paths)
    {
        yield return (NativeMethods.CF_HDROP, ClipboardData.BuildDropFiles(paths));

        var effect = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(effect, DropEffectCopy);
        yield return (NativeMethods.RegisterClipboardFormat("Preferred DropEffect"), effect);

        if (paths.Count != 1)
            yield break;
        var extension = Path.GetExtension(paths[0]).ToLowerInvariant();
        if (extension is not (".png" or ".bmp") || ReadPicture(paths[0]) is not { } bytes)
            yield break;
        if (extension == ".png")
            yield return (NativeMethods.RegisterClipboardFormat(PngFormat), bytes);
        else if (ClipboardData.FromBmp(bytes) is { } dib)
            yield return (NativeMethods.CF_DIB, dib);
    }

    private static byte[]? ReadPicture(string path)
    {
        try
        {
            return new FileInfo(path) is { Exists: true, Length: <= PictureLimit } ? File.ReadAllBytes(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Reading {path} for the clipboard failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>The bytes of <paramref name="format"/> on the open clipboard; null when it doesn't have it.</summary>
    private static byte[]? Data(ClipboardFormat format)
    {
        var id = format switch
        {
            ClipboardFormat.Files => NativeMethods.CF_HDROP,
            ClipboardFormat.Png => NativeMethods.RegisterClipboardFormat(PngFormat),
            ClipboardFormat.DibV5 => NativeMethods.CF_DIBV5,
            _ => NativeMethods.CF_DIB,
        };
        if (!NativeMethods.IsClipboardFormatAvailable(id))
            return null;
        var memory = NativeMethods.GetClipboardData(id);
        // Offered but not given: empty, so that files which can't be read don't turn into the picture beside them.
        return memory == 0 ? [] : FromGlobal(memory, ReadLimit);
    }

    /// <summary>A copy of a global memory block; empty when it is larger than <paramref name="limit"/> or can't be locked.</summary>
    internal static byte[] FromGlobal(nint memory, int limit)
    {
        var size = NativeMethods.GlobalSize(memory);
        if (size > (nuint)limit)
        {
            Trace.TraceWarning($"Left {size} bytes on the clipboard alone: more than {limit}");
            return [];
        }
        var pointer = NativeMethods.GlobalLock(memory);
        if (pointer == 0)
            return [];
        try
        {
            var bytes = new byte[(int)size];
            Marshal.Copy(pointer, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            NativeMethods.GlobalUnlock(memory);
        }
    }

    /// <summary>A movable global memory block holding <paramref name="data"/>, as the clipboard takes it; 0 when it can't be made.</summary>
    internal static nint ToGlobal(byte[] data)
    {
        var memory = NativeMethods.GlobalAlloc(NativeMethods.GMEM_MOVEABLE, (nuint)data.Length);
        if (memory == 0)
            return 0;
        var pointer = NativeMethods.GlobalLock(memory);
        if (pointer == 0)
        {
            NativeMethods.GlobalFree(memory);
            return 0;
        }
        Marshal.Copy(data, 0, pointer, data.Length);
        NativeMethods.GlobalUnlock(memory);
        return memory;
    }

    internal static bool Open(nint owner, int attempts = Attempts)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (NativeMethods.OpenClipboard(owner))
                return true;
            if (attempt == attempts)
                return Failed("open the clipboard");
            Thread.Sleep(RetryMilliseconds);
        }
    }

    private static bool Failed(string what)
    {
        Trace.TraceWarning($"Could not {what} (error {Marshal.GetLastPInvokeError()})");
        return false;
    }
}
