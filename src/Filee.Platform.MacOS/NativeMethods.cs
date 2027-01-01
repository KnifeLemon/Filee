using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Filee.Core.Settings;

namespace Filee.Platform.MacOS;

[SupportedOSPlatform("macos")]
internal static class NativeMethods
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string ApplicationServices = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string ServiceManagement = "/System/Library/Frameworks/ServiceManagement.framework/ServiceManagement";
    private static readonly nint AppKit = NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
    private static readonly nint BoundsKey = CFStringCreateWithCString(0, "kCGWindowBounds", 0x08000100);
    private static readonly nint PidKey = CFStringCreateWithCString(0, "kCGWindowOwnerPID", 0x08000100);
    private static readonly nint AlphaKey = CFStringCreateWithCString(0, "kCGWindowAlpha", 0x08000100);
    private static readonly nint LayerKey = CFStringCreateWithCString(0, "kCGWindowLayer", 0x08000100);
    private static readonly nint IsAliasFileKey = CoreFoundationConstant("kCFURLIsAliasFileKey");
    private static readonly nint BooleanTrue = CoreFoundationConstant("kCFBooleanTrue");

    private static nint CoreFoundationConstant(string name) =>
        Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(CoreFoundation), name));

    /// <summary>
    /// The pointer in global display coordinates (points from the top left of the main display), as the hook's events
    /// have it. A new event carries the current location, and asking for it needs no Accessibility permission.
    /// </summary>
    internal static (int X, int Y)? CursorPosition()
    {
        var @event = CGEventCreate(0);
        if (@event == 0)
            return null;
        try
        {
            var point = CGEventGetLocation(@event);
            return ((int)Math.Floor(point.X), (int)Math.Floor(point.Y));
        }
        finally
        {
            CFRelease(@event);
        }
    }

    /// <summary>The modifier keys held now (kCGEventSourceStateCombinedSessionState: every keyboard, including posted keys).</summary>
    internal static ModifierKeys CurrentModifiers()
    {
        var flags = CGEventSourceFlagsState(0);
        var keys = ModifierKeys.None;
        if ((flags & 0x20000) != 0) keys |= ModifierKeys.Shift;   // kCGEventFlagMaskShift
        if ((flags & 0x40000) != 0) keys |= ModifierKeys.Ctrl;    // kCGEventFlagMaskControl
        if ((flags & 0x80000) != 0) keys |= ModifierKeys.Alt;     // kCGEventFlagMaskAlternate (Option)
        if ((flags & 0x100000) != 0) keys |= ModifierKeys.Meta;   // kCGEventFlagMaskCommand
        return keys;
    }

    /// <summary>Process names of the app windows on screen (layer 0), front to back.</summary>
    internal static IEnumerable<string> WindowOwnerNames()
    {
        var windows = CGWindowListCopyWindowInfo(1, 0);
        if (windows == 0)
            yield break;
        try
        {
            for (nint index = 0; index < CFArrayGetCount(windows); index++)
            {
                var window = CFArrayGetValueAtIndex(windows, index);
                var layerValue = CFDictionaryGetValue(window, LayerKey);
                if (layerValue == 0 || !CFNumberGetInt(layerValue, 3, out var layer) || layer != 0)
                    continue;
                var pidValue = CFDictionaryGetValue(window, PidKey);
                if (pidValue == 0 || !CFNumberGetInt(pidValue, 3, out var pid))
                    continue;
                string? name = null;
                try
                {
                    using var process = Process.GetProcessById(pid);
                    name = process.ProcessName;
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                if (name is not null)
                    yield return name;
            }
        }
        finally
        {
            CFRelease(windows);
        }
    }

    internal static string? ProcessNameAt(int x, int y)
    {
        var windows = CGWindowListCopyWindowInfo(1, 0);
        if (windows == 0)
            return null;
        try
        {
            for (nint index = 0; index < CFArrayGetCount(windows); index++)
            {
                var window = CFArrayGetValueAtIndex(windows, index);
                var boundsValue = CFDictionaryGetValue(window, BoundsKey);
                if (boundsValue == 0 || !CGRectMakeWithDictionaryRepresentation(boundsValue, out var bounds))
                    continue;
                // Quartz and Avalonia's macOS desktop coordinates use top-left points, including on Retina displays.
                if (x < bounds.X || y < bounds.Y || x >= bounds.X + bounds.Width || y >= bounds.Y + bounds.Height)
                    continue;
                // Only app windows (layer 0) and the desktop (below 0): the Dock, the menu bar and other system
                // overlays sit above (the Dock keeps a transparent window over the whole screen).
                var layerValue = CFDictionaryGetValue(window, LayerKey);
                if (layerValue != 0 && CFNumberGetInt(layerValue, 3, out var layer) && layer > 0)
                    continue;
                var alphaValue = CFDictionaryGetValue(window, AlphaKey);
                if (alphaValue != 0 && CFNumberGetDouble(alphaValue, 6, out var alpha) && alpha <= 0)
                    continue;
                var pidValue = CFDictionaryGetValue(window, PidKey);
                if (pidValue == 0 || !CFNumberGetInt(pidValue, 3, out var pid))
                    continue;
                try
                {
                    using var process = Process.GetProcessById(pid);
                    var name = process.ProcessName;
                    if (!string.Equals(name, "WindowServer", StringComparison.OrdinalIgnoreCase))
                        return name;
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
            return null;
        }
        finally
        {
            CFRelease(windows);
        }
    }

    internal static bool IsFinderFrontmost()
    {
        using var pool = new AutoreleasePool();
        var workspace = Send(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
        var application = Send(workspace, sel_registerName("frontmostApplication"));
        var bundle = Send(application, sel_registerName("bundleIdentifier"));
        return Marshal.PtrToStringUTF8(Send(bundle, sel_registerName("UTF8String"))) == "com.apple.finder";
    }

    /// <summary>The process id of the app in front (NSWorkspace.frontmostApplication), 0 if none.</summary>
    internal static int FrontmostProcessId()
    {
        using var pool = new AutoreleasePool();
        var workspace = Send(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
        var application = Send(workspace, sel_registerName("frontmostApplication"));
        return application == 0 ? 0 : (int)Send(application, sel_registerName("processIdentifier"));
    }

    /// <summary>Brings the app with process id <paramref name="pid"/> to the front, if it still runs.</summary>
    internal static void ActivateProcess(int pid)
    {
        using var pool = new AutoreleasePool();
        var application = Send(objc_getClass("NSRunningApplication"), sel_registerName("runningApplicationWithProcessIdentifier:"), pid);
        if (application != 0)
            SendBool(application, sel_registerName("activateWithOptions:"), 0);
    }

    internal static bool PrefersReducedMotion()
    {
        using var pool = new AutoreleasePool();
        var workspace = Send(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
        return SendBool(workspace, sel_registerName("accessibilityDisplayShouldReduceMotion"));
    }

    internal static void RaiseTopmost(nint window)
    {
        const nint canJoinAllSpaces = 1, moveToActiveSpace = 1 << 1, stationary = 1 << 4;
        const nint fullScreenPrimary = 1 << 7, fullScreenAuxiliary = 1 << 8, fullScreenNone = 1 << 9;
        var behavior = Send(window, sel_registerName("collectionBehavior"));
        behavior = (behavior & ~(moveToActiveSpace | fullScreenPrimary | fullScreenNone)) | canJoinAllSpaces | stationary | fullScreenAuxiliary;
        // macOS 13's primary, auxiliary and canJoinAllApplications: with canJoinAllApplications set the donut still
        // stays off a full-screen Finder Space, even as a panel (#251).
        behavior &= ~((1 << 16) | (1 << 17) | (1 << 18));
        // Finder can occupy a full-screen Space that would otherwise hide another app's toolbar.
        SendInteger(window, sel_registerName("setCollectionBehavior:"), behavior);
        // A non-activating panel can join another app's full-screen Space while Filee remains in the Dock (#251).
        // Restore AvnWindow when hidden and before close so AppKit's KVO cleanup sees the initialized class (#805).
        var panel = objc_getClass("AvnPanel");
        if (panel != 0 && object_getClass(window) == objc_getClass("AvnWindow"))
        {
            object_setClass(window, panel);
            const nint nonactivatingPanel = 1 << 7;
            SendInteger(window, sel_registerName("setStyleMask:"), Send(window, sel_registerName("styleMask")) | nonactivatingPanel);
            SendInteger(window, sel_registerName("setHidesOnDeactivate:"), 0);
        }
        SendInteger(window, sel_registerName("setLevel:"), 3);
        SendVoid(window, sel_registerName("orderFrontRegardless"));
    }

    internal static void MoveToActiveSpace(nint window)
    {
        if (window == 0)
            return;

        var getBehaviorSelector = sel_registerName("collectionBehavior");
        var setBehaviorSelector = sel_registerName("setCollectionBehavior:");
        if (!SendBool(window, sel_registerName("respondsToSelector:"), getBehaviorSelector)
            || !SendBool(window, sel_registerName("respondsToSelector:"), setBehaviorSelector))
            return;

        const nint canJoinAllSpaces = 1, moveToActiveSpace = 1 << 1, stationary = 1 << 4;
        const nint fullScreenPrimary = 1 << 7, fullScreenAuxiliary = 1 << 8, fullScreenNone = 1 << 9;
        var behavior = Send(window, getBehaviorSelector);
        behavior = (behavior & ~(canJoinAllSpaces | stationary | fullScreenPrimary | fullScreenNone)) | moveToActiveSpace | fullScreenAuxiliary;
        // Clear macOS 13+ Stage Manager grouping bits (Primary, Auxiliary, CanJoinAllApplications; #251) so the window can float freely on the active Space.
        behavior &= ~((1 << 16) | (1 << 17) | (1 << 18));
        SendInteger(window, setBehaviorSelector, behavior);
    }

    internal static void RestoreWindow(nint window)
    {
        if (window == 0)
            return;

        var panel = objc_getClass("AvnPanel");
        var avnWindow = objc_getClass("AvnWindow");
        if (panel == 0 || avnWindow == 0 || object_getClass(window) != panel)
            return;

        const nint nonactivatingPanel = 1 << 7;
        SendInteger(window, sel_registerName("setStyleMask:"), Send(window, sel_registerName("styleMask")) & ~nonactivatingPanel);
        object_setClass(window, avnWindow);
    }

    /// <summary>
    /// Adds <paramref name="types"/> to the drag types of every view in <paramref name="window"/> that already takes
    /// drags (Avalonia's view, registered for public.data only). AppKit sends a drag to a view only when it offers one
    /// of the view's types, and some apps' file drags may not conform to public.data.
    /// </summary>
    internal static void AddDraggedTypes(nint window, IReadOnlyList<string> types)
    {
        using var pool = new AutoreleasePool();
        AddDraggedTypesTo(Send(window, sel_registerName("contentView")), types);
    }

    private static void AddDraggedTypesTo(nint view, IReadOnlyList<string> types)
    {
        if (view == 0)
            return;
        var registered = Send(view, sel_registerName("registeredDraggedTypes"));
        if (registered != 0 && Send(registered, sel_registerName("count")) > 0)
        {
            // The whole list: AppKit doesn't document whether registering adds to the view's types or replaces them.
            var all = Send(objc_getClass("NSMutableArray"), sel_registerName("arrayWithArray:"), registered);
            foreach (var type in types)
            {
                var name = CFStringCreateWithCString(0, type, 0x08000100);
                if (!SendBool(all, sel_registerName("containsObject:"), name))
                    SendVoid(all, sel_registerName("addObject:"), name);
                CFRelease(name);
            }
            SendVoid(view, sel_registerName("registerForDraggedTypes:"), all);
        }
        var subviews = Send(view, sel_registerName("subviews"));
        var count = subviews == 0 ? 0 : Send(subviews, sel_registerName("count"));
        for (nint index = 0; index < count; index++)
            AddDraggedTypesTo(Send(subviews, sel_registerName("objectAtIndex:"), index), types);
    }

    /// <summary>
    /// Sets whether Filee appears in the Dock by changing the application activation policy. Changing the policy
    /// deactivates the app, so activate it again when the change succeeds.
    /// </summary>
    internal static bool SetShowInDock(bool show)
    {
        using var pool = new AutoreleasePool();
        var application = Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
        var succeeded = SendBoolWithInteger(application, sel_registerName("setActivationPolicy:"), show ? 0 : 1);
        if (succeeded)
            SendInteger(application, sel_registerName("activateIgnoringOtherApps:"), 1);
        return succeeded;
    }

    /// <summary>
    /// <c>+[SMAppService statusForLegacyURL:]</c> (macOS 13+) for the legacy LaunchAgent plist at
    /// <paramref name="plistPath"/>: an <c>SMAppServiceStatus</c>, which follows the Allow in the Background switch in
    /// System Settings. Null where ServiceManagement has no SMAppService (macOS 12) or doesn't answer the selector.
    /// </summary>
    public static nint? LegacyAgentStatus(string plistPath)
    {
        if (!NativeLibrary.TryLoad(ServiceManagement, out _))
            return null;
        var service = objc_getClass("SMAppService");
        var selector = sel_registerName("statusForLegacyURL:");
        if (service == 0 || !SendBool(service, sel_registerName("respondsToSelector:"), selector))
            return null;
        using var pool = new AutoreleasePool();
        var text = CFStringCreateWithCString(0, Path.GetFullPath(plistPath), 0x08000100);
        try
        {
            var url = Send(objc_getClass("NSURL"), sel_registerName("fileURLWithPath:"), text);
            return Send(service, selector, url);
        }
        finally
        {
            CFRelease(text);
        }
    }

    /// <summary>
    /// NSFileManager trashItemAtURL: the file goes to the Trash of its volume, where Finder can put it back. Null when
    /// it worked, else the reason macOS gives.
    /// </summary>
    public static Filee.Core.Platform.TrashRefusal? MoveToTrash(string path)
    {
        using var pool = new AutoreleasePool();
        var text = CFStringCreateWithCString(0, Path.GetFullPath(path), 0x08000100);
        try
        {
            var url = Send(objc_getClass("NSURL"), sel_registerName("fileURLWithPath:"), text);
            var manager = Send(objc_getClass("NSFileManager"), sel_registerName("defaultManager"));
            if (SendTrash(manager, sel_registerName("trashItemAtURL:resultingItemURL:error:"), url, 0, out var error))
                return null;
            var description = error == 0 ? 0 : Send(error, sel_registerName("localizedDescription"));
            return new Filee.Core.Platform.TrashRefusal("trash.failed",
                description == 0 ? null : Marshal.PtrToStringUTF8(Send(description, sel_registerName("UTF8String"))));
        }
        finally
        {
            CFRelease(text);
        }
    }

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendTrash(nint receiver, nint selector, nint url, nint resultingUrl, out nint error);

    /// <summary>
    /// The existing file or folder the Finder alias at <paramref name="path"/> points to; null for anything that
    /// isn't an alias, a broken alias, one whose target is in a Trash, or one whose target is on a volume that isn't
    /// mounted: resolving never shows UI or mounts a server, since a drag waits on it.
    /// </summary>
    internal static string? AliasTarget(string path)
    {
        const nuint withoutUi = 1 << 8, withoutMounting = 1 << 9;
        var url = FileUrl(path);
        if (url == 0)
            return null;
        nint data = 0, target = 0;
        try
        {
            // Every dropped path comes through here, on the UI thread: only an alias (metadata, no read) is opened.
            if (!IsAliasFile(url))
                return null;
            data = CFURLCreateBookmarkDataFromFile(0, url, out var error);
            if (data == 0)
            {
                Release(error);
                return null;
            }
            target = CFURLCreateByResolvingBookmarkData(0, data, withoutUi | withoutMounting, 0, 0, out _, out error);
            Release(error);
            if (target == 0)
                return null;
            var buffer = new byte[4096];
            if (!CFURLGetFileSystemRepresentation(target, true, buffer, buffer.Length))
                return null;
            // The file system representation is decomposed (NFD); dropped paths and the names Filee writes are
            // composed, and APFS and HFS+ find the file either way, so a "보고서" alias and its target match.
            var resolved = System.Text.Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0))
                .Normalize(System.Text.NormalizationForm.FormC);
            // A bookmark follows its file into the Trash, where a converted copy would be lost: that alias is broken.
            return !InTrash(resolved) && (File.Exists(resolved) || Directory.Exists(resolved)) ? resolved : null;
        }
        finally
        {
            Release(target);
            Release(data);
            CFRelease(url);
        }
    }

    /// <summary>Writes a Finder alias at <paramref name="path"/> to <paramref name="target"/> (for the tests).</summary>
    internal static void CreateAlias(string path, string target)
    {
        const nuint suitableForBookmarkFile = 1 << 10;
        var targetUrl = FileUrl(target);
        var aliasUrl = FileUrl(path);
        nint data = 0;
        try
        {
            data = CFURLCreateBookmarkData(0, targetUrl, suitableForBookmarkFile, 0, 0, out var error);
            if (data == 0 || !CFURLWriteBookmarkDataToFile(data, aliasUrl, 0, out error))
            {
                Release(error);
                throw new IOException($"Could not write an alias at {path}.");
            }
        }
        finally
        {
            Release(data);
            Release(aliasUrl);
            Release(targetUrl);
        }
    }

    /// <summary>Creates a CoreFoundation bookmark for the Shelf (#874): follows a move or rename, unlike a plain path.</summary>
    internal static string? CreateShelfBookmark(string path)
    {
        var url = FileUrl(path);
        if (url == 0)
            return null;
        nint data = 0;
        try
        {
            data = CFURLCreateBookmarkData(0, url, 0, 0, 0, out var error);
            if (data == 0)
            {
                Release(error);
                return null;
            }
            var length = CFDataGetLength(data);
            if (length <= 0 || length > 64 * 1024)
                return null;
            var bytes = new byte[(int)length];
            Marshal.Copy(CFDataGetBytePtr(data), bytes, 0, bytes.Length);
            return Convert.ToBase64String(bytes);
        }
        finally
        {
            Release(data);
            CFRelease(url);
        }
    }

    /// <summary>Resolves a Shelf bookmark without UI or mounting; a file in the Trash counts as gone, as for aliases.</summary>
    internal static string? ResolveShelfBookmark(string bookmark)
    {
        byte[] bytes;
        try { bytes = Convert.FromBase64String(bookmark); }
        catch (FormatException) { return null; }
        if (bytes.Length == 0 || bytes.Length > 64 * 1024)
            return null;
        var data = CFDataCreate(0, bytes, bytes.Length);
        if (data == 0)
            return null;
        nint target = 0;
        try
        {
            const nuint withoutUi = 1 << 8, withoutMounting = 1 << 9;
            target = CFURLCreateByResolvingBookmarkData(0, data, withoutUi | withoutMounting, 0, 0, out _, out var error);
            Release(error);
            if (target == 0)
                return null;
            var buffer = new byte[4096];
            if (!CFURLGetFileSystemRepresentation(target, true, buffer, buffer.Length))
                return null;
            var resolved = System.Text.Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0))
                .Normalize(System.Text.NormalizationForm.FormC);
            return !InTrash(resolved) && (File.Exists(resolved) || Directory.Exists(resolved)) ? resolved : null;
        }
        finally
        {
            Release(target);
            Release(data);
        }
    }

    private static bool IsAliasFile(nint url)
    {
        if (!CFURLCopyResourcePropertyForKey(url, IsAliasFileKey, out var value, out var error))
        {
            Release(error);
            return false;
        }
        var isAlias = value == BooleanTrue;
        Release(value);
        return isAlias;
    }

    private static bool InTrash(string path)
    {
        var trash = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Trash") + "/";
        return (path + "/").StartsWith(trash, StringComparison.Ordinal) || path.Contains("/.Trashes/", StringComparison.Ordinal);
    }

    private static nint FileUrl(string path)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path));
        return CFURLCreateFromFileSystemRepresentation(0, bytes, bytes.Length, Directory.Exists(path));
    }

    private static void Release(nint value)
    {
        if (value != 0)
            CFRelease(value);
    }

    [DllImport(CoreFoundation)]
    private static extern nint CFURLCreateFromFileSystemRepresentation(nint allocator, byte[] buffer, nint length, [MarshalAs(UnmanagedType.I1)] bool isDirectory);

    [DllImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CFURLGetFileSystemRepresentation(nint url, [MarshalAs(UnmanagedType.I1)] bool resolveAgainstBase, byte[] buffer, nint maxLength);

    [DllImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CFURLCopyResourcePropertyForKey(nint url, nint key, out nint value, out nint error);

    [DllImport(CoreFoundation)]
    private static extern nint CFURLCreateBookmarkDataFromFile(nint allocator, nint fileUrl, out nint error);

    [DllImport(CoreFoundation)]
    private static extern nint CFURLCreateByResolvingBookmarkData(nint allocator, nint bookmark, nuint options, nint relativeToUrl, nint resourcePropertiesToInclude, [MarshalAs(UnmanagedType.I1)] out bool isStale, out nint error);

    [DllImport(CoreFoundation)]
    private static extern nint CFURLCreateBookmarkData(nint allocator, nint url, nuint options, nint resourcePropertiesToInclude, nint relativeToUrl, out nint error);

    [DllImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CFURLWriteBookmarkDataToFile(nint bookmark, nint fileUrl, nuint options, out nint error);

    [DllImport(CoreFoundation)]
    private static extern nint CFDataCreate(nint allocator, byte[] buffer, nint length);

    [DllImport(CoreFoundation)]
    private static extern nint CFDataGetBytePtr(nint data);

    [DllImport(CoreFoundation)]
    private static extern nint CFDataGetLength(nint data);

    private readonly struct AutoreleasePool : IDisposable
    {
        private readonly nint _pool = Send(Send(objc_getClass("NSAutoreleasePool"), sel_registerName("alloc")), sel_registerName("init"));
        public AutoreleasePool() { }
        public void Dispose() => SendVoid(_pool, sel_registerName("drain"));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGRect
    {
        public double X, Y, Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGPoint
    {
        public double X, Y;
    }


    [DllImport(ApplicationServices)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool AXIsProcessTrusted();

    /// <summary>
    /// Whether Filee may watch input; when not, macOS shows its own alert (Open System Settings / Deny) and lists
    /// Filee under Accessibility, switched off, so the user only has to switch it on.
    /// </summary>
    internal static bool RequestAccessibility()
    {
        var coreFoundation = NativeLibrary.Load(CoreFoundation);
        var trueValue = Marshal.ReadIntPtr(NativeLibrary.GetExport(coreFoundation, "kCFBooleanTrue"));
        var key = CFStringCreateWithCString(0, "AXTrustedCheckOptionPrompt", 0x08000100);
        var options = CFDictionaryCreate(0, [key], [trueValue], 1,
            NativeLibrary.GetExport(coreFoundation, "kCFTypeDictionaryKeyCallBacks"),
            NativeLibrary.GetExport(coreFoundation, "kCFTypeDictionaryValueCallBacks"));
        try
        {
            return AXIsProcessTrustedWithOptions(options);
        }
        finally
        {
            CFRelease(options);
            CFRelease(key);
        }
    }

    [DllImport(ApplicationServices)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool AXIsProcessTrustedWithOptions(nint options);

    [DllImport(CoreFoundation)]
    private static extern nint CFDictionaryCreate(nint allocator, nint[] keys, nint[] values, nint count, nint keyCallBacks, nint valueCallBacks);

    [DllImport(CoreGraphics)]
    private static extern nint CGWindowListCopyWindowInfo(uint option, uint relativeToWindow);

    [DllImport(CoreGraphics)]
    private static extern ulong CGEventSourceFlagsState(int stateId);

    [DllImport(CoreGraphics)]
    private static extern nint CGEventCreate(nint source);

    [DllImport(CoreGraphics)]
    private static extern CGPoint CGEventGetLocation(nint @event);

    [DllImport(CoreGraphics)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CGRectMakeWithDictionaryRepresentation(nint dictionary, out CGRect rect);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(nint value);

    [DllImport(CoreFoundation)]
    private static extern nint CFArrayGetCount(nint array);

    [DllImport(CoreFoundation)]
    private static extern nint CFArrayGetValueAtIndex(nint array, nint index);

    [DllImport(CoreFoundation)]
    private static extern nint CFDictionaryGetValue(nint dictionary, nint key);

    [DllImport(CoreFoundation)]
    private static extern nint CFStringCreateWithCString(nint allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);

    [DllImport(CoreFoundation, EntryPoint = "CFNumberGetValue")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CFNumberGetInt(nint number, nint type, out int value);

    [DllImport(CoreFoundation, EntryPoint = "CFNumberGetValue")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CFNumberGetDouble(nint number, nint type, out double value);

    [DllImport(ObjC)]
    private static extern nint objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC)]
    private static extern nint object_getClass(nint instance);

    [DllImport(ObjC)]
    private static extern nint object_setClass(nint instance, nint cls);

    [DllImport(ObjC)]
    private static extern nint sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, nint argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendBool(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendBool(nint receiver, nint selector, nint argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(nint receiver, nint selector, nint argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendInteger(nint receiver, nint selector, nint value);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendBoolWithInteger(nint receiver, nint selector, nint value);

    internal static void TakeKeyWindow(nint window)
    {
        var selector = sel_registerName("makeKeyAndOrderFront:");
        if (SendBool(window, sel_registerName("respondsToSelector:"), selector))
            SendVoid(window, selector, 0);
    }

    internal static void ReleaseKeyWindow(nint window)
    {
        if (!IsKeyWindow(window))
            return;

        var isVisibleSelector = sel_registerName("isVisible");
        var wasVisible = SendBool(window, sel_registerName("respondsToSelector:"), isVisibleSelector)
            && SendBool(window, isVisibleSelector);

        var orderOutSelector = sel_registerName("orderOut:");
        if (SendBool(window, sel_registerName("respondsToSelector:"), orderOutSelector))
            SendVoid(window, orderOutSelector, 0);

        if (wasVisible)
        {
            var orderFrontSelector = sel_registerName("orderFrontRegardless");
            if (SendBool(window, sel_registerName("respondsToSelector:"), orderFrontSelector))
                SendVoid(window, orderFrontSelector);
        }
    }

    internal static bool IsKeyWindow(nint window)
    {
        var selector = sel_registerName("isKeyWindow");
        return SendBool(window, sel_registerName("respondsToSelector:"), selector) && SendBool(window, selector);
    }

    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const int HostVmInfo64 = 4;
    private const uint HostVmInfo64Count = 38; // 152 bytes / sizeof(int)

    // Cached once: mach_host_self() allocates a send right, and page size and installed RAM do not change at runtime.
    private static readonly Lazy<(uint Host, ulong PageSize, ulong TotalBytes)?> HostMemoryInfo = new(() =>
    {
        try
        {
            var host = mach_host_self();
            if (host == 0 || host_page_size(host, out var pageSize) != 0 || pageSize == 0)
                return null;
            var size = (nuint)sizeof(ulong);
            if (sysctlbyname("hw.memsize", out var total, ref size, 0, 0) != 0 || total == 0)
                return null;
            return (host, (ulong)pageSize, total);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    });

    /// <summary>
    /// Free + inactive physical memory and total RAM on macOS via <c>host_statistics64</c>; null on failure.
    /// <c>free_count</c> already includes speculative pages in XNU; inactive pages are reclaimable file/cache pages.
    /// </summary>
    internal static Filee.Core.Platform.PhysicalMemory? ReadPhysicalMemory()
    {
        if (HostMemoryInfo.Value is not { } info)
            return null;
        try
        {
            var count = HostVmInfo64Count;
            if (host_statistics64(info.Host, HostVmInfo64, out var stats, ref count) != 0)
                return null;
            var pages = (ulong)stats.FreeCount + stats.InactiveCount;
            var available = pages > ulong.MaxValue / info.PageSize ? info.TotalBytes : Math.Min(pages * info.PageSize, info.TotalBytes);
            return new Filee.Core.Platform.PhysicalMemory(
                (long)Math.Min(available, (ulong)long.MaxValue),
                (long)Math.Min(info.TotalBytes, (ulong)long.MaxValue));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    // Matches XNU <mach/vm_statistics.h> struct vm_statistics64 (152 bytes, naturally aligned with no padding).
    [StructLayout(LayoutKind.Sequential)]
    private struct VmStatistics64
    {
        public uint FreeCount;
        public uint ActiveCount;
        public uint InactiveCount;
        public uint WireCount;
        public ulong ZeroFillCount;
        public ulong Reactivations;
        public ulong Pageins;
        public ulong Pageouts;
        public ulong Faults;
        public ulong CowFaults;
        public ulong Lookups;
        public ulong Hits;
        public ulong Purges;
        public uint PurgeableCount;
        public uint SpeculativeCount;
        public ulong Decompressions;
        public ulong Compressions;
        public ulong Swapins;
        public ulong Swapouts;
        public uint CompressorPageCount;
        public uint ThrottledCount;
        public uint ExternalPageCount;
        public uint InternalPageCount;
        public ulong TotalUncompressedPagesInCompressor;
    }

    [DllImport(LibSystem)]
    private static extern uint mach_host_self();

    [DllImport(LibSystem)]
    private static extern int host_page_size(uint host, out nuint pageSize);

    [DllImport(LibSystem)]
    private static extern int host_statistics64(uint host, int flavor, out VmStatistics64 info, ref uint count);

    [DllImport(LibSystem)]
    private static extern int sysctlbyname([MarshalAs(UnmanagedType.LPUTF8Str)] string name, out ulong oldp, ref nuint oldlenp, nint newp, nuint newlen);
}
