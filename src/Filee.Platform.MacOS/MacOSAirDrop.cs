// AirDrop sharing through AppKit's NSSharingService (#857), called on the macOS UI thread.

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Filee.Core.Platform;

namespace Filee.Platform.MacOS;

/// <summary>
/// <c>NSSharingService.sharingServiceNamed:NSSharingServiceNameSendViaAirDrop</c> with file URLs. Before the picker
/// opens, <c>canPerformWithItems:</c> says whether AirDrop is on and can take these files, so the donut slice can be
/// greyed out with a reason instead of failing after the drop.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacOSAirDrop : IAirDropService
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const uint Utf8Encoding = 0x08000100; // kCFStringEncodingUTF8
    private const string AirDropServiceName = "com.apple.share.AirDrop.send"; // NSSharingServiceNameSendViaAirDrop

    public string? UnavailableReason(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return Service() == 0 ? "action.airdrop_unavailable" : null;
        var existing = paths.Where(path => File.Exists(path) || Directory.Exists(path)).ToList();
        if (existing.Count == 0)
            return "action.no_files";
        using var pool = new Pool();
        var service = Service();
        if (service == 0)
            return "action.airdrop_unavailable";
        var items = Items(existing);
        return items != 0 && SendBool(service, Sel("canPerformWithItems:"), items)
            ? null : "action.airdrop_unavailable";
    }

    public bool TryShare(IReadOnlyList<string> paths, out string? error)
    {
        error = null;
        var existing = paths.Where(path => File.Exists(path) || Directory.Exists(path)).ToList();
        if (existing.Count == 0)
        {
            error = "None of the files exist.";
            return false;
        }
        using var pool = new Pool();
        var service = Service();
        if (service == 0)
        {
            error = "NSSharingService is unavailable.";
            return false;
        }
        var items = Items(existing);
        var selector = Sel("performWithItems:");
        if (items == 0 || !SendBool(service, selector, items))
        {
            error = "AirDrop cannot share these files.";
            return false;
        }
        return true;
    }

    private static nint Service()
    {
        var sharing = objc_getClass("NSSharingService");
        if (sharing == 0)
            return 0;
        var name = CFStringCreateWithCString(0, AirDropServiceName, Utf8Encoding);
        try
        {
            return Send(sharing, Sel("sharingServiceNamed:"), name);
        }
        finally
        {
            if (name != 0)
                CFRelease(name);
        }
    }

    private static nint Items(IReadOnlyList<string> paths)
    {
        var arrayClass = objc_getClass("NSMutableArray");
        var urlClass = objc_getClass("NSURL");
        var arraySelector = Sel("array");
        var urlSelector = Sel("fileURLWithPath:");
        var addSelector = Sel("addObject:");
        if (arrayClass == 0 || urlClass == 0)
            return 0;
        var array = Send(arrayClass, arraySelector);
        if (array == 0)
            return 0;
        foreach (var path in paths)
        {
            var text = CFStringCreateWithCString(0, Path.GetFullPath(path), Utf8Encoding);
            if (text == 0)
                return 0;
            try
            {
                var url = Send(urlClass, urlSelector, text);
                if (url == 0)
                    return 0;
                SendVoid(array, addSelector, url);
            }
            finally
            {
                CFRelease(text);
            }
        }
        return array;
    }

    private static nint Sel(string name) => sel_registerName(name);

    private readonly struct Pool : IDisposable
    {
        private readonly nint _pool;
        public Pool() => _pool = Send(Send(objc_getClass("NSAutoreleasePool"), Sel("alloc")), Sel("init"));
        public void Dispose() => SendVoid(_pool, Sel("drain"));
    }

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern nint CFStringCreateWithCString(nint allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(nint value);

    [DllImport(ObjC)]
    private static extern nint objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC)]
    private static extern nint sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, nint argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendBool(nint receiver, nint selector, nint argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(nint receiver, nint selector, nint argument);
}
