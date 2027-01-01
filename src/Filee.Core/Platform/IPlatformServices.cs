using Filee.Core.Settings;

namespace Filee.Core.Platform;

/// <summary>Operating-system specific services.</summary>
public interface IPlatformServices
{
    bool SupportsGlobalPointerGestures => true;
    bool SupportsSelectionShortcut => true;

    /// <summary>
    /// False where mouse presses arrive without a position (Wayland reports them at (0, 0)), so the gesture has to
    /// start from the last known cursor estimate instead.
    /// </summary>
    bool PressCarriesPosition => true;

    /// <summary>Whether this platform can show or hide Filee in the Dock.</summary>
    bool SupportsDockVisibility => false;

    /// <summary>Sets whether Filee appears in the Dock, returning whether the platform accepted the change.</summary>
    bool TrySetShowInDock(bool show) => false;

    /// <summary>True if the window at the screen point belongs to the file manager or desktop. Coordinates are pixels on Windows/Linux and desktop points on macOS.</summary>
    bool IsFileManagerAt(int x, int y);

    /// <summary>
    /// Moves a file to the Recycle Bin / Trash, where the user can restore it (<see cref="Presets.OutputRule.ReplaceOriginal"/>),
    /// and never deletes it for good. Null when it worked; otherwise why not, and the file is left where it is.
    /// </summary>
    TrashRefusal? MoveToTrash(string path) => new TrashRefusal("trash.no_recycle_bin");

    /// <summary>Process name (without extension) owning the window under the point, or <c>null</c>.</summary>
    string? ProcessNameAt(int x, int y);

    /// <summary>
    /// The window in front, the one keys go to: a keyboard shortcut's scope goes by it, not by what the pointer is over.
    /// Null where the platform can't tell, and the pointer decides.
    /// </summary>
    ForegroundWindowInfo? GetForegroundWindow() => null;

    /// <summary>
    /// The modifier keys held now, as the system reports them, for matching mouse gestures; null where the global hook's
    /// own event mask is right (it isn't on macOS while another app holds Secure Input, see the macOS implementation).
    /// </summary>
    ModifierKeys? CurrentModifiers() => null;

    /// <summary>
    /// Where the pointer is now, in the global hook's coordinates, when the system tells it without the hook. Null where
    /// only the hook knows. On macOS the hook needs a permission, and the Finder menu entry works without it (#2554).
    /// </summary>
    (int X, int Y)? CursorPosition() => null;

    /// <summary>
    /// Names of the apps that have a window open now, as <see cref="ProcessNameAt"/> reports them, sorted, without
    /// Filee. Windows reports a main window per process; macOS and Linux list the windows on screen.
    /// </summary>
    IReadOnlyList<string> RunningAppNames() => AppNames(System.Diagnostics.Process.GetProcesses()
        .Where(p => { try { return p.MainWindowHandle != 0; } catch (InvalidOperationException) { return false; } })
        .Select(p => { using (p) return p.ProcessName; }));

    /// <summary>Distinct, sorted, Filee itself left out.</summary>
    static IReadOnlyList<string> AppNames(IEnumerable<string?> names)
    {
        var own = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
        return [.. names.OfType<string>().Where(n => n.Length > 0 && !n.Equals(own, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    /// The existing file or folder the shortcut at <paramref name="path"/> points to (a .lnk on Windows, a Finder
    /// alias on macOS); null for anything else, a broken shortcut, or a platform whose shortcuts Filee doesn't follow
    /// (Linux .desktop links aren't followed yet).
    /// </summary>
    string? ShortcutTarget(string path) => null;

    /// <summary>
    /// <paramref name="paths"/> with every shortcut replaced by what it points to, for files that come into Filee
    /// (drops, the file manager's menu and selection). A broken shortcut stays, so it is reported as unsupported.
    /// Where each shortcut was goes into <see cref="ShortcutFolders.Shared"/>, so its results are saved next to it.
    /// </summary>
    IReadOnlyList<string> ResolveShortcuts(IReadOnlyList<string> paths) =>
        ResolveShortcuts(paths, ShortcutTarget, ShortcutFolders.Shared);

    /// <summary>
    /// Replaces each path by <paramref name="target"/>'s answer, if any, keeping the order. A shortcut and its target
    /// brought in together, or two shortcuts to one file, give that file once. <paramref name="folders"/> learns the
    /// folder of each shortcut; a file brought in as itself (also next to a shortcut to it) is saved next to itself.
    /// </summary>
    static IReadOnlyList<string> ResolveShortcuts(IReadOnlyList<string> paths, Func<string, string?> target,
        ShortcutFolders? folders = null)
    {
        var resolved = paths.Select(p => target(p) ?? p).ToList();
        if (folders is not null)
        {
            for (var i = 0; i < paths.Count; i++)
            {
                if (!ReferenceEquals(resolved[i], paths[i]))
                    folders.Note(paths[i], resolved[i]);
            }
            foreach (var path in paths.Where((p, i) => ReferenceEquals(resolved[i], p)))
                folders.Forget(path);
        }
        return resolved.SequenceEqual(paths) ? paths : [.. resolved.Distinct(FileSystemPaths.Comparer)];
    }

    /// <summary>Files currently selected in the foreground file manager window (empty if none).</summary>
    IReadOnlyList<string> GetFileManagerSelection();

    /// <summary>
    /// Whether a keyboard shortcut can read the clipboard and put results back on it (<see cref="Settings.TriggerGesture.Clipboard"/>).
    /// </summary>
    bool SupportsClipboard => false;

    /// <summary>
    /// What is on the clipboard for a conversion: the existing files copied there, else a picture (a screenshot);
    /// null for anything else (text, nothing). Call it on the UI thread.
    /// </summary>
    ClipboardContent? ReadClipboard() => null;

    /// <summary>
    /// Puts <paramref name="paths"/> on the clipboard as files, a single picture also as itself, so it pastes into
    /// a file manager, a chat or a document. Call it on the UI thread. False when it couldn't.
    /// </summary>
    bool CopyToClipboard(IReadOnlyList<string> paths) => false;

    /// <summary>
    /// Whether a keyboard shortcut can get a file manager's selection by copying it (<see cref="Settings.TriggerGesture.CopySelection"/>).
    /// </summary>
    bool SupportsCopySelection => false;

    /// <summary>
    /// The files selected in the foreground window, got by sending it Ctrl + C and restoring the clipboard; null when
    /// that window isn't a file manager this is done for (then read the selection with <see cref="GetFileManagerSelection"/>).
    /// </summary>
    /// <param name="shortcutKey">The system's code of the shortcut's key: nothing is sent while it is held.</param>
    /// <param name="sending">Called just before the keys are sent.</param>
    Task<SelectionCopy?> CopyFileManagerSelectionAsync(int shortcutKey, Action sending) => Task.FromResult<SelectionCopy?>(null);

    /// <summary>
    /// For the log when a shortcut found no selected files: the foreground window's class and process
    /// ("CabinetWClass / explorer"). Empty where the platform can't tell.
    /// </summary>
    string DescribeForegroundWindow() => "";

    /// <summary>
    /// For the log after a shortcut read the selection (#2432): how many items the file manager reported, how many
    /// were kept as files, and where they were read. No paths. Empty where the platform doesn't tell.
    /// </summary>
    string DescribeLastSelection() => "";

    /// <summary>
    /// The user's Downloads folder, where files dragged from a browser are saved unless Settings says otherwise.
    /// Windows asks the shell (the folder can be moved); elsewhere ~/Downloads.
    /// </summary>
    string DownloadsFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// <summary>
    /// A full-screen game or video, or presentation mode, is in front: not a time for notices the user didn't ask for
    /// (a new version, say). False where the platform can't tell, and when asking failed.
    /// </summary>
    bool IsUserBusy() => false;

    /// <summary>
    /// Free and total physical memory right now, for throttling memory-heavy image conversions; null where the
    /// platform can't read it (the queue then runs without waiting for memory).
    /// </summary>
    PhysicalMemory? ReadPhysicalMemory() => null;

    /// <summary>System drag threshold in the same units as screen coordinates.</summary>
    int SystemDragThreshold { get; }

    /// <summary>True if the user asked the OS to reduce animations.</summary>
    bool PrefersReducedMotion { get; }

    /// <summary>
    /// Whether the system will start Filee at sign-in, read from the system (macOS: Allow in the Background), or null
    /// where Filee can't tell or hasn't registered anything yet (then the setting stands).
    /// </summary>
    bool? StartsWithSystem() => null;

    /// <summary>
    /// Adds or removes "start with the system". Throws <see cref="StartupEntryNotKeptException"/> where the platform can
    /// tell that the entry it added didn't stay.
    /// </summary>
    void SetStartWithSystem(bool enabled, string executablePath);

    /// <summary>Adds or removes the file manager context-menu entry ("Convert with Filee") and Send To shortcut.</summary>
    void SetContextMenu(bool enabled, string executablePath, string label);

    /// <summary>
    /// A second file manager entry, "Clean with Filee" (<c>--clean</c>), next to the one of <see cref="SetContextMenu"/>.
    /// Nothing where the platform has none.
    /// </summary>
    void SetCleanContextMenu(bool enabled, string executablePath, string label) { }

    /// <summary>State of the Windows 11 top-level File Explorer menu entry for the app at <paramref name="executablePath"/>.</summary>
    ModernContextMenuState GetModernContextMenuState(string executablePath);

    /// <summary>
    /// Adds (the OS asks for administrator permission once) or removes the Windows 11 top-level menu entry.
    /// Runs in the background and never blocks the calling thread.
    /// </summary>
    Task<ModernContextMenuResult> SetModernContextMenuAsync(bool enabled, string executablePath);

    /// <summary>Opens a folder in the file manager and selects the file, if given.</summary>
    void RevealInFileManager(string path);

    /// <summary>Opens a file with the app the system uses for its type (a folder opens in the file manager).</summary>
    void OpenFile(string path);

    /// <summary>Whether the system has a dialog that lets the user pick the app to open a file with.</summary>
    bool SupportsOpenWith => false;

    /// <summary>
    /// Shows the system's "Open with" dialog for <paramref name="path"/> (only where <see cref="SupportsOpenWith"/>).
    /// Returns at once: the dialog runs on its own.
    /// </summary>
    void OpenWith(string path) { }

    /// <summary>
    /// Puts an always-on-top window back at the top of the z-order without activating it. Windows can push such a
    /// window below normal ones (seen after the Photos app opened) while it still reports itself as topmost.
    /// </summary>
    void RaiseTopmost(nint windowHandle);

    /// <summary>Restores temporary native window configuration after a raised window hides or before it closes.</summary>
    void RestoreWindow(nint windowHandle) { }

    /// <summary>
    /// Remembers the app in front now, so <see cref="ReturnFocus"/> can give it the keyboard back: on macOS the donut
    /// takes the keyboard during a drag. Elsewhere, and when this app is the one in front, nothing is remembered.
    /// </summary>
    void RememberFrontApp() { }

    /// <summary>
    /// Gives the keyboard back to the app <see cref="RememberFrontApp"/> remembered, if this app still has it (the user
    /// didn't click elsewhere meanwhile) and that app still runs; forgets it either way.
    /// </summary>
    void ReturnFocus() { }

    /// <summary>
    /// Makes the window key without activating the entire application, so the window can receive key presses
    /// (such as the flip key during a drag) while leaving macOS Desktop Reveal / Exposé mode uninterrupted.
    /// </summary>
    void TakeKeyWindow(nint windowHandle) { }

    /// <summary>
    /// Resigns key window status on a window previously made key, returning key events to the frontmost application.
    /// </summary>
    void ReleaseKeyWindow(nint windowHandle) { }

    /// <summary>
    /// Configures a dialog host window on macOS with full-screen auxiliary collection behavior and moves it to the
    /// active space so that file and folder pickers open on the active full-screen Space without switching Spaces.
    /// </summary>
    void MoveToActiveSpace(nint windowHandle) { }

    /// <summary>
    /// Creates a persistent reference to a file or folder for the Shelf (base64 CoreFoundation bookmark on macOS),
    /// so a move or rename can be followed. Null where the platform has none; the Shelf then uses the path as it is.
    /// </summary>
    string? CreateBookmark(string path) => null;

    /// <summary>
    /// Resolves a bookmark created by <see cref="CreateBookmark"/> without showing UI or mounting volumes, returning
    /// the current path, or null when the item is gone (including in the Trash). Default none.
    /// </summary>
    string? ResolveBookmark(string bookmark) => null;
}

/// <summary>
/// The "start with the system" entry did not take effect: it was removed or changed right after writing it, or the
/// system has background launch disabled for Filee. The message is English, for the log; <see cref="MessageKey"/>
/// names the text shown in the UI.
/// </summary>
public sealed class StartupEntryNotKeptException(string message, string messageKey = "general.startup_entry_missing")
    : IOException(message)
{
    /// <summary>Localization key for the message shown under the switch.</summary>
    public string MessageKey { get; } = messageKey;
}

/// <summary>How <see cref="IPlatformServices.CopyFileManagerSelectionAsync"/> ended.</summary>
public enum SelectionCopyOutcome
{
    /// <summary>Files were copied.</summary>
    Copied,

    /// <summary>The copy held no existing file (text in a rename box, folders).</summary>
    NoFiles,

    /// <summary>The shortcut's keys stayed held.</summary>
    KeysHeld,

    /// <summary>Another window came to the front.</summary>
    WindowChanged,

    /// <summary>The clipboard couldn't be saved whole, so nothing was sent.</summary>
    ClipboardNotSaved,

    /// <summary>The system didn't take the keys.</summary>
    NotSent,

    /// <summary>The clipboard didn't change: nothing selected, or the window runs as administrator.</summary>
    NothingCopied,

    /// <summary>A copy was still running.</summary>
    Busy,
}

/// <summary>What became of a copy that came after <see cref="SelectionCopyOutcome.NothingCopied"/> was reported.</summary>
public enum LateCopy
{
    /// <summary>Nothing came while it was watched for, or a new copy ended the watch.</summary>
    None,

    /// <summary>The file manager's copy came and the clipboard was put back.</summary>
    PutBack,

    /// <summary>The clipboard changed and isn't known to hold the file manager's copy: left as it is.</summary>
    Left,

    /// <summary>The file manager's copy came and the clipboard couldn't be put back.</summary>
    Failed,
}

/// <summary>What <see cref="IPlatformServices.CopyFileManagerSelectionAsync"/> did in <see cref="Process"/>.</summary>
/// <param name="Detail">Why the clipboard couldn't be saved, for the log; never its contents.</param>
/// <param name="Restored">
/// False when the clipboard was changed and couldn't or shouldn't be put back; null when the keys were sent and
/// nothing has come yet, so <see cref="Late"/> tells.
/// </param>
/// <param name="Late">With <see cref="SelectionCopyOutcome.NothingCopied"/>: the watch for a late copy. It never faults.</param>
public sealed record SelectionCopy(IReadOnlyList<string> Files, SelectionCopyOutcome Outcome, string Process,
    string Detail = "", bool? Restored = true, Task<LateCopy>? Late = null);

/// <summary>
/// What <see cref="IPlatformServices.ReadClipboard"/> found: <see cref="Files"/>, or else the bytes of a picture in
/// <see cref="PictureExtension"/>'s format ("png").
/// </summary>
public sealed record ClipboardContent(IReadOnlyList<string> Files, byte[]? Picture = null, string? PictureExtension = null)
{
    public static ClipboardContent OfFiles(IReadOnlyList<string> files) => new(files);

    public static ClipboardContent OfPicture(byte[] bytes, string extension) => new([], bytes, extension);
}

/// <summary>The window in front: its process name as <see cref="IPlatformServices.ProcessNameAt"/> reports it, and whether it belongs to the file manager or desktop.</summary>
public sealed record ForegroundWindowInfo(string? ProcessName, bool IsFileManager);

/// <summary>Whether "Convert with Filee" is in the top-level Windows 11 File Explorer menu (not just "Show more options").</summary>
public enum ModernContextMenuState
{
    /// <summary>Not possible here: another OS, Windows 10, ARM64, or a build without the Explorer extension files.</summary>
    Unsupported,

    /// <summary>Possible but not registered.</summary>
    Off,

    /// <summary>Registered for this installation.</summary>
    On,

    /// <summary>Registered, but for an older package version or another install folder: registering again fixes it.</summary>
    Outdated,
}

/// <summary>Outcome of <see cref="IPlatformServices.SetModernContextMenuAsync"/>.</summary>
/// <param name="Succeeded">True when the entry is now in the requested state.</param>
/// <param name="Cancelled">True when the user declined the administrator prompt.</param>
/// <param name="Error">Why it failed (English, from the OS), when it failed for another reason.</param>
public sealed record ModernContextMenuResult(bool Succeeded, bool Cancelled = false, string? Error = null);

/// <summary>Fallback used on platforms without an implementation yet. Everything is a no-op.</summary>
public sealed class NullPlatformServices : IPlatformServices
{
    public bool SupportsGlobalPointerGestures => false;
    public bool SupportsSelectionShortcut => false;
    public bool IsFileManagerAt(int x, int y) => false;
    public string? ProcessNameAt(int x, int y) => null;
    public IReadOnlyList<string> GetFileManagerSelection() => [];
    public int SystemDragThreshold => 4;
    public bool PrefersReducedMotion => false;
    public void SetStartWithSystem(bool enabled, string executablePath) { }
    public void SetContextMenu(bool enabled, string executablePath, string label) { }
    public ModernContextMenuState GetModernContextMenuState(string executablePath) => ModernContextMenuState.Unsupported;

    public Task<ModernContextMenuResult> SetModernContextMenuAsync(bool enabled, string executablePath) =>
        Task.FromResult(new ModernContextMenuResult(false, Error: "Not supported on this platform."));

    public void RaiseTopmost(nint windowHandle) { }

    public void RevealInFileManager(string path)
    {
        var target = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (target is null)
            return;
        Open(target);
    }

    public void OpenFile(string path) => Open(path);

    private static void Open(string path)
    {
        var opener = OperatingSystem.IsMacOS() ? "open" : "xdg-open";
        var start = new System.Diagnostics.ProcessStartInfo(opener) { UseShellExecute = false };
        start.ArgumentList.Add(path);
        System.Diagnostics.Process.Start(start)?.Dispose();
    }
}

/// <summary>
/// Why a file wasn't moved to the Recycle Bin / Trash: a localization key (<c>trash.*</c>) and, when the system said
/// more, its own words.
/// </summary>
public sealed record TrashRefusal(string ReasonKey, string? Detail = null);
