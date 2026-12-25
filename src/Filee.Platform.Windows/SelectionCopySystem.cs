// Win32 behind SelectionCopier: the window in front, the keys held, sending Ctrl + C, and saving and restoring the
// whole clipboard.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Filee.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed class SelectionCopySystem : ISelectionCopySystem
{
    /// <summary>Restoring is what was promised: wait longer for a clipboard another program holds.</summary>
    private const int RestoreAttempts = 40;

    private const string ExcludeFromMonitors = "ExcludeClipboardContentFromMonitorProcessing";
    private const string CanIncludeInHistory = "CanIncludeInClipboardHistory";

    /// <summary>A saved format: its bytes, or our own copy of an enhanced metafile.</summary>
    private sealed record Saved(uint Format, byte[]? Bytes, nint MetaFile);

    private sealed class Snapshot(List<Saved> formats) : IDisposable
    {
        public List<Saved> Formats { get; } = formats;

        public void Dispose()
        {
            foreach (var saved in Formats.Where(f => f.MetaFile != 0))
                NativeMethods.DeleteEnhMetaFile(saved.MetaFile);
            Formats.Clear();
        }
    }

    public (nint Window, string? Process) Foreground()
    {
        var root = WindowsPlatformServices.ForegroundRoot();
        return root == 0 ? (0, null) : (root, WindowsPlatformServices.ProcessNameOf(root));
    }

    public int ProcessIdOf(nint window)
    {
        // 0 for no window or one that is gone.
        NativeMethods.GetWindowThreadProcessId(window, out var id);
        return (int)id;
    }

    private int ClipboardOwner() => NativeMethods.GetClipboardOwner() is var owner && owner != 0 ? ProcessIdOf(owner) : 0;

    public bool IsKeyDown(int virtualKey) => (NativeMethods.GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    public Task Delay(int milliseconds) => Task.Delay(milliseconds);

    public uint SequenceNumber() => NativeMethods.GetClipboardSequenceNumber();

    public bool Exists(string path) => File.Exists(path);

    public unsafe bool SendCopy()
    {
        const ushort leftControl = 0xA2, c = 0x43;
        Span<NativeMethods.INPUT> inputs =
        [
            Key(leftControl, up: false), Key(c, up: false), Key(c, up: true), Key(leftControl, up: true),
        ];
        fixed (NativeMethods.INPUT* first = inputs)
        {
            var sent = NativeMethods.SendInput((uint)inputs.Length, first, sizeof(NativeMethods.INPUT));
            if (sent == inputs.Length)
                return true;
            Trace.TraceWarning($"Only {sent} of {inputs.Length} keys were sent (error {Marshal.GetLastPInvokeError()})");
            // Some went in: let go of them.
            if (sent > 0)
                NativeMethods.SendInput(2, first + 2, sizeof(NativeMethods.INPUT));
            return sent > 0;
        }
    }

    private static NativeMethods.INPUT Key(ushort virtualKey, bool up) => new()
    {
        Type = NativeMethods.INPUT_KEYBOARD,
        Data = new NativeMethods.InputData
        {
            Keyboard = new NativeMethods.KEYBDINPUT
            {
                VirtualKey = virtualKey,
                ScanCode = (ushort)NativeMethods.MapVirtualKey(virtualKey, 0),
                Flags = up ? NativeMethods.KEYEVENTF_KEYUP : 0,
            },
        },
    };

    IDisposable? ISelectionCopySystem.Snapshot(out string reason) => Save(out reason);

    private static Snapshot? Save(out string reason)
    {
        reason = "";
        if (!WindowsClipboard.Open(0))
        {
            reason = "another program holds it";
            return null;
        }
        var snapshot = new Snapshot([]);
        var complete = false;
        try
        {
            var formats = new List<uint>();
            uint format = 0;
            while ((format = NativeMethods.EnumClipboardFormats(format)) != 0)
                formats.Add(format);
            if (Marshal.GetLastPInvokeError() != 0)
            {
                reason = "its formats can't be listed";
                return null;
            }

            long total = 0;
            foreach (var id in formats)
            {
                var name = NameOf(id);
                var how = SelectionCopier.HowToCopy(id, name, formats);
                if (how == ClipboardCopy.Skip)
                    continue;
                if (how == ClipboardCopy.Refuse)
                {
                    reason = $"format {name ?? id.ToString()} can't be copied";
                    return null;
                }
                var handle = NativeMethods.GetClipboardData(id);
                if (how == ClipboardCopy.EnhancedMetaFile)
                {
                    var copy = handle == 0 ? 0 : NativeMethods.CopyEnhMetaFile(handle, null);
                    if (copy == 0)
                    {
                        reason = "its metafile can't be copied";
                        return null;
                    }
                    snapshot.Formats.Add(new Saved(id, null, copy));
                    continue;
                }
                var size = handle == 0 ? 0 : (long)NativeMethods.GlobalSize(handle);
                total += size;
                if (total > WindowsClipboard.ReadLimit)
                {
                    reason = $"it holds more than {WindowsClipboard.ReadLimit} bytes";
                    return null;
                }
                var bytes = size == 0 ? [] : WindowsClipboard.FromGlobal(handle, WindowsClipboard.ReadLimit);
                if (bytes.Length == 0)
                {
                    // The history marker says what it says by being there.
                    if (name == ExcludeFromMonitors)
                        bytes = new byte[4];
                    else
                    {
                        reason = $"format {name ?? id.ToString()} gives no data";
                        return null;
                    }
                }
                snapshot.Formats.Add(new Saved(id, bytes, 0));
            }
            complete = true;
            return snapshot;
        }
        finally
        {
            NativeMethods.CloseClipboard();
            if (!complete)
                snapshot.Dispose();
        }
    }

    /// <summary>A registered format's name; null for the system's own.</summary>
    private static string? NameOf(uint format)
    {
        if (format < 0xC000)
            return null;
        var buffer = new char[256];
        var length = NativeMethods.GetClipboardFormatName(format, buffer, buffer.Length);
        return length > 0 ? new string(buffer, 0, length) : null;
    }

    public (IReadOnlyList<string>? Names, uint Sequence, int Owner) ReadFiles()
    {
        if (!WindowsClipboard.Open(0))
            return (null, 0, 0);
        try
        {
            IReadOnlyList<string>? names = null;
            if (NativeMethods.IsClipboardFormatAvailable(NativeMethods.CF_HDROP)
                && NativeMethods.GetClipboardData(NativeMethods.CF_HDROP) is var memory && memory != 0)
                names = ClipboardData.ParseDropFiles(WindowsClipboard.FromGlobal(memory, WindowsClipboard.ReadLimit));
            return (names, NativeMethods.GetClipboardSequenceNumber(), ClipboardOwner());
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    public bool Restore(IDisposable snapshot, uint? sequence, int target)
    {
        var formats = ((Snapshot)snapshot).Formats;
        var items = new List<(uint Format, nint Handle, bool MetaFile)>();
        nint owner = 0;
        try
        {
            foreach (var saved in formats)
            {
                var metaFile = saved.Bytes is null;
                var handle = metaFile ? NativeMethods.CopyEnhMetaFile(saved.MetaFile, null) : WindowsClipboard.ToGlobal(saved.Bytes!);
                if (handle == 0)
                    Trace.TraceWarning($"Could not copy clipboard format {saved.Format} to put it back");
                else
                    items.Add((saved.Format, handle, metaFile));
            }
            // Clipboard history has this content already: don't list it again. Not for an empty clipboard.
            if (formats.Count > 0)
            {
                Mark(ExcludeFromMonitors);
                Mark(CanIncludeInHistory);
            }

            // SetClipboardData fails after EmptyClipboard without an owner window (see WindowsClipboard.Write).
            owner = NativeMethods.CreateWindowEx(0, "STATIC", null, 0, 0, 0, 0, 0, NativeMethods.HWND_MESSAGE, 0, 0, 0);
            if (owner == 0 || !WindowsClipboard.Open(owner, RestoreAttempts))
                return false;
            try
            {
                // Asked with the clipboard held, so nobody copies between the answer and the emptying.
                if (!SelectionCopier.MayRestore(ClipboardOwner(), target, NativeMethods.GetClipboardSequenceNumber(), sequence)
                    || !NativeMethods.EmptyClipboard())
                    return false;
                var all = true;
                while (items.Count > 0)
                {
                    var (format, handle, metaFile) = items[0];
                    if (NativeMethods.SetClipboardData(format, handle) == 0)
                    {
                        Trace.TraceWarning($"Could not put clipboard format {format} back (error {Marshal.GetLastPInvokeError()})");
                        Free(handle, metaFile);
                        all = false;
                    }
                    items.RemoveAt(0); // the system owns what it took
                }
                return all;
            }
            finally
            {
                NativeMethods.CloseClipboard();
            }
        }
        finally
        {
            foreach (var (_, handle, metaFile) in items)
                Free(handle, metaFile);
            if (owner != 0)
                NativeMethods.DestroyWindow(owner);
        }

        void Mark(string name)
        {
            var format = NativeMethods.RegisterClipboardFormat(name);
            if (format == 0 || formats.Any(f => f.Format == format))
                return;
            var memory = WindowsClipboard.ToGlobal(new byte[4]); // DWORD 0
            if (memory != 0)
                items.Add((format, memory, false));
        }
    }

    private static void Free(nint handle, bool metaFile)
    {
        if (metaFile)
            NativeMethods.DeleteEnhMetaFile(handle);
        else
            NativeMethods.GlobalFree(handle);
    }
}
