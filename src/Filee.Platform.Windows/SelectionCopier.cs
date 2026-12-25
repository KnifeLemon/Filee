// The selection shortcut in a file manager whose selection can't be read (TriggerGesture.CopySelection): send it
// Ctrl + C, take the copied files and put the clipboard back. This is the order of things and what happens when one
// fails; Windows itself is behind ISelectionCopySystem (SelectionCopySystem), so it is tested without the real
// clipboard or keyboard.

using Filee.Core.Platform;

namespace Filee.Platform.Windows;

/// <summary>What to do with a clipboard format when saving the clipboard.</summary>
public enum ClipboardCopy
{
    /// <summary>Copy its global memory.</summary>
    Bytes,

    /// <summary>Copy the enhanced metafile it is.</summary>
    EnhancedMetaFile,

    /// <summary>Leave it out: Windows or OLE makes it again.</summary>
    Skip,

    /// <summary>It can't be copied, so the clipboard can't be saved.</summary>
    Refuse,
}

/// <summary>The parts of Windows <see cref="SelectionCopier"/> uses.</summary>
internal interface ISelectionCopySystem
{
    /// <summary>The top-level window in front and its process.</summary>
    (nint Window, string? Process) Foreground();

    /// <summary>The process of a window; 0 when unknown.</summary>
    int ProcessIdOf(nint window);

    bool IsKeyDown(int virtualKey);

    Task Delay(int milliseconds);

    /// <summary>Everything on the clipboard; null, with the reason, when not all of it can be copied.</summary>
    IDisposable? Snapshot(out string reason);

    uint SequenceNumber();

    /// <summary>Ctrl down, C down, C up, Ctrl up; false when the system took none of it.</summary>
    bool SendCopy();

    /// <summary>
    /// The names in CF_HDROP (null without one), the sequence number once they were read (reading data rendered on
    /// demand moves it; 0 when the clipboard couldn't be opened) and the clipboard owner's process (0 when unknown).
    /// </summary>
    (IReadOnlyList<string>? Names, uint Sequence, int Owner) ReadFiles();

    /// <summary>
    /// Puts <paramref name="snapshot"/> back, when <see cref="SelectionCopier.MayRestore"/> says so of the clipboard as
    /// it is then.
    /// </summary>
    bool Restore(IDisposable snapshot, uint sequence, int target);

    bool Exists(string path);
}

/// <summary>Copies a file manager's selection through the clipboard, one at a time.</summary>
internal sealed class SelectionCopier(ISelectionCopySystem system)
{
    /// <summary>How often the keys and the sequence number are looked at, and how often that is (about 1 s).</summary>
    private const int PollMilliseconds = 15, Polls = 66;

    /// <summary>How often CF_HDROP is looked for after the clipboard changed (about 0.3 s).</summary>
    private const int Reads = 20;

    /// <summary>Shift, Ctrl, Alt and the two Windows keys: Ctrl + C with one of them held is another command.</summary>
    private static readonly int[] ModifierKeys = [0x10, 0x11, 0x12, 0x5B, 0x5C];

    private int _running;

    /// <summary>
    /// The files selected in the window in front, or why there are none; null, having done nothing, when that window
    /// isn't a file manager Ctrl + C may be sent to.
    /// </summary>
    public async Task<SelectionCopy?> CopyAsync(int shortcutKey, Action sending)
    {
        var (window, process) = system.Foreground();
        var target = window == 0 ? 0 : system.ProcessIdOf(window);
#pragma warning disable CA1416 // a lookup of the name in a list: nothing of Windows is called
        if (window == 0 || process is null || !WindowsPlatformServices.IsCopyTarget(process))
            return null;
#pragma warning restore CA1416

        SelectionCopy End(SelectionCopyOutcome outcome, string detail = "") => new([], outcome, process, detail);

        if (Interlocked.Exchange(ref _running, 1) != 0)
            return End(SelectionCopyOutcome.Busy);
        try
        {
            if (!await WaitFor(() => !Held(shortcutKey)))
                return End(SelectionCopyOutcome.KeysHeld);
            if (system.Foreground().Window != window)
                return End(SelectionCopyOutcome.WindowChanged);
            using var snapshot = system.Snapshot(out var reason);
            if (snapshot is null)
                return End(SelectionCopyOutcome.ClipboardNotSaved, reason);
            // Saving a large clipboard takes a moment: look again right before the keys go out.
            if (system.Foreground().Window != window)
                return End(SelectionCopyOutcome.WindowChanged);
            if (Held(shortcutKey))
                return End(SelectionCopyOutcome.KeysHeld);

            var before = system.SequenceNumber();
            sending();
            if (!system.SendCopy())
                return End(SelectionCopyOutcome.NotSent);
            if (!await WaitFor(() => system.SequenceNumber() != before))
                return End(SelectionCopyOutcome.NothingCopied);

            var copied = system.SequenceNumber();
            var restored = false;
            var foreign = false;
            List<string> files = [];
            try
            {
                for (var read = 0; read < Reads; read++)
                {
                    var (names, sequence, owner) = system.ReadFiles();
                    // Another program's copy: none of it is ours to read or to replace.
                    if (owner != 0 && target != 0 && owner != target)
                    {
                        foreign = true;
                        break;
                    }
                    if (sequence != 0)
                        copied = sequence;
                    if (names is { Count: > 0 })
                    {
                        files = [.. names.Where(p => Path.IsPathFullyQualified(p) && system.Exists(p))
                            .Distinct(FileSystemPaths.Comparer)];
                        break;
                    }
                    await system.Delay(PollMilliseconds);
                }
            }
            finally
            {
                restored = !foreign && system.Restore(snapshot, copied, target);
            }
            return new SelectionCopy(files, files.Count > 0 ? SelectionCopyOutcome.Copied : SelectionCopyOutcome.NoFiles,
                process, foreign ? "another program copied meanwhile" : "", restored);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private bool Held(int shortcutKey) =>
        ModifierKeys.Any(system.IsKeyDown) || shortcutKey != 0 && system.IsKeyDown(shortcutKey);

    private async Task<bool> WaitFor(Func<bool> done)
    {
        for (var poll = 0; poll < Polls; poll++)
        {
            if (done())
                return true;
            await system.Delay(PollMilliseconds);
        }
        return done();
    }

    /// <summary>
    /// Whether the clipboard may be replaced with what was saved. Its owner's process says whose content it holds: the
    /// file manager's own copy may be replaced however far the sequence number moved (a program may fill it in several
    /// steps), another program's never. Without a known owner or target, the number must still be that of the copy.
    /// </summary>
    internal static bool MayRestore(int owner, int target, uint now, uint expected) =>
        owner != 0 && target != 0 ? owner == target : now == expected;

    /// <summary>
    /// How <paramref name="format"/> is saved; <paramref name="name"/> is a registered format's name and
    /// <paramref name="present"/> all the formats on the clipboard.
    /// </summary>
    internal static ClipboardCopy HowToCopy(uint format, string? name, IReadOnlyCollection<uint> present)
    {
        const uint bitmap = 2, metaFilePict = 3, dib = 8, palette = 9, enhancedMetaFile = 14, dibV5 = 17;
        const uint files = 15;
        const uint ownerDisplay = 0x80, dspBitmap = 0x82, dspMetaFilePict = 0x83, dspEnhancedMetaFile = 0x8E;
        if (name is "DataObject" or "Ole Private Data")
            return ClipboardCopy.Skip;
        // The shell offers copied files a second time as virtual files, the way attachments are copied:
        // FileContents gives one file at a time by index (no data for GetClipboardData, so it can't be saved), and
        // FileGroupDescriptor(W) only lists what FileContents holds, so restored without it, it would point a paste
        // at nothing. Beside CF_HDROP the files are reachable by path and both are left out; without it they are the
        // only copy.
        if (name is "FileContents" or "FileGroupDescriptorW" or "FileGroupDescriptor")
            return present.Contains(files) ? ClipboardCopy.Skip : ClipboardCopy.Refuse;
        return format switch
        {
            // Not global memory, but made again from another format Windows keeps.
            bitmap or palette => present.Contains(dib) || present.Contains(dibV5) ? ClipboardCopy.Skip : ClipboardCopy.Refuse,
            metaFilePict => present.Contains(enhancedMetaFile) ? ClipboardCopy.Skip : ClipboardCopy.Refuse,
            enhancedMetaFile => ClipboardCopy.EnhancedMetaFile,
            ownerDisplay or dspBitmap or dspMetaFilePict or dspEnhancedMetaFile => ClipboardCopy.Refuse,
            // CF_PRIVATEFIRST..CF_GDIOBJLAST: handles only their owner understands.
            >= 0x200 and <= 0x3FF => ClipboardCopy.Refuse,
            _ => ClipboardCopy.Bytes,
        };
    }
}
