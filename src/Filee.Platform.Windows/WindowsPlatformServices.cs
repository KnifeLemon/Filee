// Windows implementation of IPlatformServices.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Filee.Core.Platform;
using Microsoft.Win32;

namespace Filee.Platform.Windows;

/// <summary>Explorer integration, auto-start and system settings on Windows.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPlatformServices : IPlatformServices
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ContextMenuKey = @"Software\Classes\*\shell\Filee";
    private const string CleanMenuKey = PortableIntegration.CleanVerbKey;
    private const string AppName = "Filee";

    /// <summary>Window classes that belong to Explorer windows and the desktop.</summary>
    private static readonly HashSet<string> FileManagerClasses = new(StringComparer.Ordinal)
    {
        "CabinetWClass", // File Explorer window
        "ExploreWClass", // legacy Explorer
        "Progman",       // desktop
        "WorkerW",       // desktop (when wallpaper slideshow / Win+Tab created a WorkerW)
    };

    /// <summary>
    /// File managers people use instead of Explorer, by process name (issue #124): their windows count as "over the
    /// file manager" for gestures too. Dragging files out of them reaches the donut like a drag from Explorer.
    /// </summary>
    private static readonly HashSet<string> FileManagerProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer",
        "Files",          // Files (files.community)
        "dopus",          // Directory Opus
        "TOTALCMD64",     // Total Commander
        "TOTALCMD",
        "XYplorer",
        "OneCommander",
        "Q-Dir",
        "FreeCommander",
        "FPilot",         // File Pilot (#633)
        "xplorer2_64",    // xplorer² (#1424)
        "rustyfiles",     // rustyfiles (#1714)
        "arke",           // Arke (#1790)
    };

    public void RaiseTopmost(nint windowHandle)
    {
        if (windowHandle != 0)
            NativeMethods.SetWindowPos(windowHandle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
    }

    public TrashRefusal? MoveToTrash(string path) => RecycleBin.Move(path);

    public bool SupportsClipboard => true;

    public ClipboardContent? ReadClipboard() => WindowsClipboard.Read();

    public bool CopyToClipboard(IReadOnlyList<string> paths) => WindowsClipboard.Write(paths);

    public bool CopyPictureToClipboard(ClipboardPicture picture) => WindowsClipboard.WritePicture(picture);

    public bool SupportsCopySelection => true;

    private readonly SelectionCopier _copier = new(new SelectionCopySystem());

    public Task<SelectionCopy?> CopyFileManagerSelectionAsync(int shortcutKey, Action sending) =>
        Task.Run(() => _copier.CopyAsync(shortcutKey, sending));

    /// <summary>
    /// True for a file manager the selection is copied from with Ctrl + C: one of the known ones by process, not
    /// Explorer, whose selection is read. Never another program (Ctrl + C stops what runs in a terminal).
    /// </summary>
    internal static bool IsCopyTarget(string processName) =>
        !processName.Equals("explorer", StringComparison.OrdinalIgnoreCase) && IsFileManager("", processName);

    public bool IsFileManagerAt(int x, int y)
    {
        // Over a window the desktop owns (a desktop icon layer), a gesture is in the desktop's scope. Only here: the
        // process name (ProcessNameAt, the excluded apps list) stays the layer's own, so the layer can be excluded.
        var root = DesktopOrSelf(RootWindowAt(x, y));
        if (root == 0)
            return false;
        return IsFileManager(NativeMethods.ClassNameOf(root), ProcessNameOf(root));
    }

    /// <summary>True for a top-level window of Explorer, the desktop or another file manager.</summary>
    public static bool IsFileManager(string? windowClass, string? processName) =>
        windowClass is not null && FileManagerClasses.Contains(windowClass)
        || processName is not null
            && (FileManagerProcesses.Contains(processName) || FileManagerProcesses.Contains(WithoutVersion(processName)));

    /// <summary>
    /// "arke-0.13.2" as "arke": a program run from the file it was downloaded as has its version in its name (#2394).
    /// </summary>
    private static string WithoutVersion(string processName)
    {
        var name = processName.TrimEnd("0123456789.".ToCharArray());
        if (name.Length == processName.Length)
            return processName;
        if (name.EndsWith('v') || name.EndsWith('V'))
            name = name[..^1];
        return name.Length > 1 && name[^1] is '-' or '_' or ' ' ? name[..^1] : processName;
    }

    public string? ProcessNameAt(int x, int y)
    {
        var root = RootWindowAt(x, y);
        return root == 0 ? null : ProcessNameOf(root);
    }

    public ForegroundWindowInfo? GetForegroundWindow()
    {
        var root = ForegroundRoot();
        if (root == 0)
            return null;
        var process = ProcessNameOf(root);
        return new ForegroundWindowInfo(process, IsFileManager(NativeMethods.ClassNameOf(root), process));
    }

    /// <summary>True for the desktop's window classes: its icons are not among Shell.Application's windows.</summary>
    internal static bool IsDesktop(string? windowClass) => windowClass is "Progman" or "WorkerW";

    /// <summary>
    /// True when the end of a window's owner chain (<paramref name="rootOwner"/>) is another window and the desktop.
    /// Desktop icon layers (apps that hide Explorer's icon view and draw the icons themselves) cover the screen with a
    /// window owned by the shell's desktop window, so a mouse gesture over them acts as on the desktop: the files
    /// arrive through the OLE drag the layer starts. The selection shortcut is left out on purpose: it would read
    /// Explorer's hidden desktop view, and nothing shows that a given layer keeps that view's selection in step.
    /// </summary>
    internal static bool StandsForDesktop(nint window, nint rootOwner, string? rootOwnerClass) =>
        rootOwner != 0 && rootOwner != window && IsDesktop(rootOwnerClass);

    /// <summary>The desktop for a top-level window it owns (see <see cref="StandsForDesktop"/>), else the window.</summary>
    private static nint DesktopOrSelf(nint window)
    {
        if (window == 0)
            return 0;
        var owner = NativeMethods.GetAncestor(window, NativeMethods.GA_ROOTOWNER);
        return StandsForDesktop(window, owner, NativeMethods.ClassNameOf(owner)) ? owner : window;
    }

    public string? ShortcutTarget(string path) => ShellLinks.TargetOf(path);

    public string DownloadsFolder => KnownFolders.Downloads
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// <summary>
    /// Reads the selection of the foreground Explorer window, or of the desktop, through the Shell automation objects.
    /// Must be called on an STA thread (the Avalonia UI thread is STA).
    /// </summary>
    public IReadOnlyList<string> GetFileManagerSelection()
    {
        _lastSelection = "";
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == 0)
            return [];
        var read = IsDesktop(NativeMethods.ClassNameOf(ForegroundRoot())) ? DesktopSelection() : SelectionOf(foreground);
        _lastSelection = read.Describe();
        return read.Paths;
    }

    private string _lastSelection = "";

    public string DescribeLastSelection() => _lastSelection;

    /// <summary>What a selection read found, for the log (#2432): the files, how many items Explorer reported, and where.</summary>
    internal sealed record SelectionRead(IReadOnlyList<string> Paths, int Reported, string Where)
    {
        public static readonly SelectionRead None = new([], 0, "nothing read");

        public string Describe() => $"{Paths.Count} of {Reported} selected item(s) are files, read from {Where}";
    }

    /// <summary>The files selected on the desktop (#450).</summary>
    internal static SelectionRead DesktopSelection()
    {
        try
        {
            return DesktopShellView.Use(view =>
            {
                dynamic folderView = view;
                dynamic items = folderView.SelectedItems();
                try
                {
                    var (paths, reported) = ExistingFiles((object)items);
                    return new SelectionRead(paths, reported, "the desktop");
                }
                finally
                {
                    Marshal.FinalReleaseComObject((object)items);
                }
            });
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or InvalidCastException
                                       or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or MissingMemberException)
        {
            // No Explorer desktop (another shell, Explorer restarting): nothing selected to read.
            return SelectionRead.None;
        }
    }

    /// <summary>The paths of a shell item collection that are files on disk, and how many items it held.</summary>
    internal static (List<string> Paths, int Reported) ExistingFiles(object items)
    {
        var paths = new List<string>();
        var reported = 0;
        foreach (dynamic item in (dynamic)items)
        {
            reported++;
            string path = item.Path;
            if (File.Exists(path))
                paths.Add(path);
        }
        return (paths, reported);
    }

    /// <summary>The selected files of an Explorer window; with tabs, of its active tab (see <see cref="ExplorerTabs"/>).</summary>
    internal static SelectionRead SelectionOf(nint foreground)
    {
        var type = Type.GetTypeFromProgID("Shell.Application");
        if (type is null)
            return SelectionRead.None;

        var last = SelectionRead.None;
        dynamic? shell = null;
        try
        {
            shell = Activator.CreateInstance(type)!;
            dynamic windows = shell.Windows();
            int count = windows.Count;

            // With Explorer tabs (Windows 11) every tab is an entry with the window's HWND: find the active one.
            var activeTab = ExplorerTabs.ActiveTabOf(foreground);
            var found = new List<object?>(count);
            var entries = new List<ShellWindowEntry>(count);
            for (var i = 0; i < count; i++)
            {
                object? window = null;
                nint topLevel = 0, tab = 0;
                try
                {
                    window = windows.Item(i);
                    if (window is not null)
                    {
                        topLevel = (nint)(long)((dynamic)window).HWND;
                        if (topLevel == foreground && activeTab != 0)
                            tab = ExplorerTabs.TabOf(window);
                    }
                }
                catch (COMException) { }
                catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { } // e.g. Internet Explorer windows
                // "Could not get dispatch ID for HWND (error: 0x8000FFFF)": a shell window that answers no names (#606).
                catch (MissingMemberException) { }
                found.Add(window);
                entries.Add(new ShellWindowEntry(topLevel, tab));
            }

            var candidates = ExplorerTabs.Candidates(entries, foreground, activeTab);
            var where = candidates.Count == 1
                ? activeTab != 0 && entries[candidates[0]].Tab == activeTab ? "the active tab" : "the window"
                : $"the first of {candidates.Count} tabs with a selection (active tab not matched)";
            foreach (var i in candidates)
            {
                dynamic? window = found[i];
                if (window is null)
                    continue;
                try
                {
                    dynamic items = window.Document.SelectedItems();
                    var (paths, reported) = ExistingFiles((object)items);
                    last = new SelectionRead(paths, reported, where);
                    if (paths.Count > 0)
                        return last;
                }
                catch (COMException) { }
                catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { } // e.g. Internet Explorer windows
                // The same for Document (#606).
                catch (MissingMemberException) { }
            }
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or MissingMemberException)
        {
        }
        finally
        {
            if (shell is not null)
                Marshal.FinalReleaseComObject(shell);
        }
        return last;
    }

    public string DescribeForegroundWindow()
    {
        var root = ForegroundRoot();
        return root == 0 ? "no foreground window" : $"{NativeMethods.ClassNameOf(root)} / {ProcessNameOf(root) ?? "?"}";
    }

    /// <summary>The top-level window of the foreground window, or 0 when there is none.</summary>
    internal static nint ForegroundRoot()
    {
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == 0)
            return 0;
        var root = NativeMethods.GetAncestor(foreground, NativeMethods.GA_ROOT);
        return root == 0 ? foreground : root;
    }

    public bool IsUserBusy() =>
        NativeMethods.SHQueryUserNotificationState(out var state) >= 0 && IsBusyState(state);

    public PhysicalMemory? ReadPhysicalMemory() => ProcessMemory.ReadPhysicalMemory();

    /// <summary>
    /// The shell's notification states that mean a full-screen game or video, or presentation mode. Left out:
    /// QUNS_APP is documented as "a Windows Store app is running", not as full screen: on Windows 10 and 11 those apps
    /// run in windows, so it could hold the notice while the user works in any of them. QUNS_QUIET_TIME is the first
    /// hour after a new account's first sign-in, not someone occupied. QUNS_NOT_PRESENT (locked, screen saver, another
    /// user's session) leaves the card waiting on screen for when they come back.
    /// </summary>
    internal static bool IsBusyState(int state) =>
        state is NativeMethods.QUNS_BUSY or NativeMethods.QUNS_RUNNING_D3D_FULL_SCREEN or NativeMethods.QUNS_PRESENTATION_MODE;

    public int SystemDragThreshold => Math.Max(2, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXDRAG));

    public bool PrefersReducedMotion =>
        NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETCLIENTAREAANIMATION, 0, out var enabled, 0) && !enabled;

    public void SetStartWithSystem(bool enabled, string executablePath)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (!enabled)
        {
            key.DeleteValue(AppName, throwOnMissingValue: false);
            return;
        }
        var command = $"\"{executablePath}\" --background";
        key.SetValue(AppName, command);
        // Security software can take the entry away as soon as it is written (#450): read it back, so the switch
        // says so instead of looking on while Filee doesn't start.
        CheckStartupEntry(command, key.GetValue(AppName));
    }

    /// <summary>Throws <see cref="StartupEntryNotKeptException"/> unless <paramref name="readBack"/> is the command written.</summary>
    internal static void CheckStartupEntry(string written, object? readBack)
    {
        if (readBack is string value && string.Equals(value, written, StringComparison.Ordinal))
            return;
        throw new StartupEntryNotKeptException(readBack is null
            ? $"The startup entry HKCU\\{RunKey}\\{AppName} was gone right after it was written."
            : $"The startup entry HKCU\\{RunKey}\\{AppName} reads \"{readBack}\" instead of \"{written}\".");
    }

    /// <summary>
    /// Registers a per-user "Convert with Filee" verb for all files (no admin rights needed) and a Send To shortcut.
    /// On Windows 11 the classic verb appears under "Show more options"; the top-level entry is the packaged
    /// IExplorerCommand (<see cref="ExplorerMenuRegistration"/>), which this switches on and off through its title file.
    /// When that package is registered the classic verb is removed, because Windows also lists the packaged command
    /// under "Show more options" and the entry would appear twice there.
    /// </summary>
    public void SetContextMenu(bool enabled, string executablePath, string label)
    {
        if (ExplorerMenuRegistration.IsSupportedOs)
            ExplorerMenuRegistration.SetTitle(enabled ? label : null);

        if (!enabled)
        {
            RemoveClassicVerb();
            TryDelete(SendToShortcutPath);
            return;
        }

        if (GetModernContextMenuState(executablePath) == ModernContextMenuState.On)
            RemoveClassicVerb();
        else
            WriteClassicVerb(executablePath, label);

        CreateShortcut(SendToShortcutPath, executablePath, "--convert", label);
    }

    public ModernContextMenuState GetModernContextMenuState(string executablePath)
    {
        try
        {
            return Path.GetDirectoryName(executablePath) is { Length: > 0 } folder
                ? ExplorerMenuRegistration.GetState(folder)
                : ModernContextMenuState.Unsupported;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Asking Windows about packages must never take the app or the settings page down.
            Trace.TraceWarning($"Reading the Explorer menu state failed: {ex}");
            return ModernContextMenuState.Unsupported;
        }
    }

    public Task<ModernContextMenuResult> SetModernContextMenuAsync(bool enabled, string executablePath) => Task.Run(async () =>
    {
        var folder = Path.GetDirectoryName(executablePath);
        if (string.IsNullOrEmpty(folder))
            return new ModernContextMenuResult(false, Error: "Unknown install folder.");

        ModernContextMenuResult result;
        try
        {
            result = enabled
                ? await ExplorerMenuRegistration.AddAsync(folder)
                : await ExplorerMenuRegistration.RemoveAsync(allowElevation: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            result = new ModernContextMenuResult(false, Error: ex.Message);
        }

        // Keep exactly one entry: the title file exists while the Explorer menu setting is on.
        if (ExplorerMenuRegistration.ReadTitle() is { Length: > 0 } title)
        {
            if (GetModernContextMenuState(executablePath) == ModernContextMenuState.On)
                RemoveClassicVerb();
            else
                WriteClassicVerb(executablePath, title);
        }
        return result;
    });

    private static void WriteClassicVerb(string executablePath, string label)
    {
        using var verb = Registry.CurrentUser.CreateSubKey(ContextMenuKey);
        verb.SetValue("MUIVerb", label);
        verb.SetValue("Icon", $"\"{executablePath}\",0");
        // "Player": Explorer invokes the verb once per selected file, and offers it for up to 100 files instead of 15;
        // the running instance makes one request of the calls (see SelectionLaunches).
        verb.SetValue("MultiSelectModel", "Player");
        using var command = verb.CreateSubKey("command");
        command.SetValue(null, $"\"{executablePath}\" --convert \"%1\"");
    }

    /// <summary>
    /// "Clean with Filee": a classic per-user verb for every file (no admin rights), next to "Convert with Filee"; on
    /// Windows 11 it is under "Show more options". Filee opens Clean for the pictures and PDFs among the files.
    /// </summary>
    public void SetCleanContextMenu(bool enabled, string executablePath, string label)
    {
        if (!enabled)
        {
            Registry.CurrentUser.DeleteSubKeyTree(CleanMenuKey, throwOnMissingSubKey: false);
            return;
        }
        using var verb = Registry.CurrentUser.CreateSubKey(CleanMenuKey);
        verb.SetValue("MUIVerb", label);
        verb.SetValue("Icon", $"\"{executablePath}\",0");
        verb.SetValue("MultiSelectModel", "Player");
        // Only for the kinds of files Clean opens: every picture format Filee knows (also those Windows has no codec for:
        // HEIC, AVIF, PSD, camera RAW), and PDFs.
        verb.SetValue("AppliesTo", CleanAppliesTo());
        using var command = verb.CreateSubKey("command");
        command.SetValue(null, $"\"{executablePath}\" --clean \"%1\"");
    }

    /// <summary>
    /// The Advanced Query Syntax for the files "Clean with Filee" is offered on: each extension of every picture format
    /// in the format registry, and .pdf.
    /// </summary>
    internal static string CleanAppliesTo() => string.Join(" OR ",
        Filee.Core.Formats.FormatRegistry.Known
            .Where(f => f.Category == Filee.Core.Formats.FormatCategory.Image)
            .SelectMany(f => f.Extensions)
            .Append("pdf")
            .Select(e => e.TrimStart('.').ToLowerInvariant())
            .Where(e => e.Length > 0 && e.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            .Distinct()
            .Select(e => $"System.FileExtension:=.{e}"));

    private static void RemoveClassicVerb() =>
        Registry.CurrentUser.DeleteSubKeyTree(ContextMenuKey, throwOnMissingSubKey: false);

    public void RevealInFileManager(string path)
    {
        var args = File.Exists(path) ? $"/select,\"{path}\"" : $"\"{path}\"";
        Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
    }

    public void OpenFile(string path) =>
        Process.Start(new ProcessStartInfo(Path.GetFullPath(path)) { UseShellExecute = true })?.Dispose();

    public bool SupportsOpenWith => true;

    /// <summary>
    /// The dialog Explorer shows for "Open with → Choose another app". It blocks until it closes, so it runs on a
    /// thread of its own (an STA one, as the shell expects), never on the UI thread.
    /// </summary>
    public void OpenWith(string path)
    {
        var file = Path.GetFullPath(path);
        var thread = new Thread(() =>
        {
            var text = Marshal.StringToHGlobalUni(file);
            try
            {
                var info = new NativeMethods.OPENASINFO
                {
                    File = text,
                    Flags = NativeMethods.OAIF_ALLOW_REGISTRATION | NativeMethods.OAIF_REGISTER_EXT | NativeMethods.OAIF_EXEC,
                };
                // Cancelling returns an error HRESULT: nothing to report.
                NativeMethods.SHOpenWithDialog(0, in info);
            }
            finally
            {
                Marshal.FreeHGlobal(text);
            }
        })
        { IsBackground = true, Name = "Open with" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static string SendToShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), "Filee.lnk");

    private static nint RootWindowAt(int x, int y)
    {
        var hwnd = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = x, Y = y });
        return hwnd == 0 ? 0 : NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
    }

    internal static string? ProcessNameOf(nint hwnd)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
            return null;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Creates a .lnk file through the WScript.Shell automation object.</summary>
    private static void CreateShortcut(string shortcutPath, string target, string arguments, string description)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type is null)
            return;
        dynamic? shell = null;
        try
        {
            shell = Activator.CreateInstance(type)!;
            dynamic link = shell.CreateShortcut(shortcutPath);
            link.TargetPath = target;
            link.Arguments = arguments;
            link.Description = description;
            link.IconLocation = target + ",0";
            link.Save();
        }
        catch (COMException)
        {
        }
        finally
        {
            if (shell is not null)
                Marshal.FinalReleaseComObject(shell);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
