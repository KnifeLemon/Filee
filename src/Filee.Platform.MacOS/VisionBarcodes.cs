// Reads the four 2D barcode symbologies with Apple's Vision framework (VNDetectBarcodesRequest), part of macOS:
// nothing is downloaded and nothing leaves the computer. Called through the Objective-C runtime, as in Filee.Engines'
// text recognition, so the macOS project needs no bridging library.

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Filee.Core.Platform;

namespace Filee.Platform.MacOS;

/// <summary>Vision's barcode detector, limited to QR, Aztec, Data Matrix and PDF417.</summary>
[SupportedOSPlatform("macos")]
internal static class VisionBarcodes
{
    private const string Vision = "/System/Library/Frameworks/Vision.framework/Vision";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const uint Utf8 = 0x08000100; // kCFStringEncodingUTF8
    private const int MaxPayloadBytes = 4 * 1024 * 1024;

    // Vision's own symbology constants are these NSString values (VNBarcodeSymbology...).
    private static readonly (string Name, CodeSymbology Code)[] Symbologies =
    [
        ("VNBarcodeSymbologyQR", CodeSymbology.Qr),
        ("VNBarcodeSymbologyAztec", CodeSymbology.Aztec),
        ("VNBarcodeSymbologyDataMatrix", CodeSymbology.DataMatrix),
        ("VNBarcodeSymbologyPDF417", CodeSymbology.Pdf417),
    ];

    private static readonly Lazy<bool> Loaded = new(() =>
        NativeLibrary.TryLoad(Vision, out _) && objc_getClass("VNDetectBarcodesRequest") != 0);

    /// <summary>True when Vision's barcode detector is present on this Mac.</summary>
    internal static bool IsAvailable => Loaded.Value;

    /// <summary>
    /// Reads the codes in <paramref name="path"/>, or null when Vision isn't available or couldn't open the picture
    /// (the caller then falls back to ZXing.Net).
    /// </summary>
    internal static IReadOnlyList<DecodedCode>? Read(string? path)
    {
        if (!IsAvailable || string.IsNullOrEmpty(path) || !File.Exists(path))
            return null;
        var pool = New("NSAutoreleasePool");
        nint request = 0;
        nint handler = 0;
        var cfPath = CFStringCreateWithCString(0, path, Utf8);
        try
        {
            request = Send(Send(objc_getClass("VNDetectBarcodesRequest"), Sel("alloc")), Sel("init"));
            if (request == 0)
                return null;
            var revisions = Send(objc_getClass("VNDetectBarcodesRequest"), Sel("supportedRevisions"));
            if (revisions != 0)
            {
                var newest = Send(revisions, Sel("lastIndex"));
                if (newest != nint.MaxValue) // NSNotFound
                    Send(request, Sel("setRevision:"), newest);
            }
            var wanted = Send(objc_getClass("NSMutableArray"), Sel("array"));
            foreach (var (name, _) in Symbologies)
            {
                var symbol = CFStringCreateWithCString(0, name, Utf8);
                Send(wanted, Sel("addObject:"), symbol);
                CFRelease(symbol);
            }
            Send(request, Sel("setSymbologies:"), wanted);

            var url = Send(objc_getClass("NSURL"), Sel("fileURLWithPath:"), cfPath);
            var options = Send(objc_getClass("NSDictionary"), Sel("dictionary"));
            handler = Send(Send(objc_getClass("VNImageRequestHandler"), Sel("alloc")), Sel("initWithURL:options:"), url, options);
            if (handler == 0)
                return null;
            var requests = Send(objc_getClass("NSArray"), Sel("arrayWithObject:"), request);
            if (!Perform(handler, Sel("performRequests:error:"), requests, out _))
                return null;
            return Observations(Send(request, Sel("results")));
        }
        catch (Exception ex) when (ex is OutOfMemoryException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
        finally
        {
            if (handler != 0)
                Send(handler, Sel("release"));
            if (request != 0)
                Send(request, Sel("release"));
            if (cfPath != 0)
                CFRelease(cfPath);
            Send(pool, Sel("drain"));
        }
    }

    private static List<DecodedCode> Observations(nint results)
    {
        var found = new Dictionary<string, DecodedCode>(StringComparer.Ordinal);
        var count = results == 0 ? 0 : (long)Send(results, Sel("count"));
        for (long i = 0; i < count; i++)
        {
            var observation = Send(results, Sel("objectAtIndex:"), (nint)i);
            var symbology = ToText(Send(observation, Sel("symbology")));
            var match = Symbologies.FirstOrDefault(s => s.Name == symbology);
            if (match.Name is null)
                continue;
            var text = ToText(Send(observation, Sel("payloadStringValue")));
            var raw = Data(Send(observation, Sel("payloadData")));
            var (display, isBinary) = CodePayload.Decode(text, raw);
            if (display.Length > 0 && !found.ContainsKey(display))
                found.Add(display, new DecodedCode(display, match.Code, isBinary));
        }
        return [.. found.Values];
    }

    private static byte[]? Data(nint nsData)
    {
        if (nsData == 0)
            return null;
        var length = (long)Send(nsData, Sel("length"));
        if (length <= 0 || length > MaxPayloadBytes)
            return null;
        var bytes = Send(nsData, Sel("bytes"));
        if (bytes == 0)
            return null;
        var result = new byte[(int)length];
        Marshal.Copy(bytes, result, 0, result.Length);
        return result;
    }

    private static nint New(string type) => Send(Send(objc_getClass(type), Sel("alloc")), Sel("init"));
    private static nint Sel(string name) => sel_registerName(name);
    private static string? ToText(nint nsString) =>
        nsString == 0 ? null : Marshal.PtrToStringUTF8(Send(nsString, Sel("UTF8String")));

    [DllImport(CoreFoundation)]
    private static extern nint CFStringCreateWithCString(nint allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);

    [DllImport(CoreFoundation)]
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
    private static extern nint Send(nint receiver, nint selector, nint first, nint second);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool Perform(nint receiver, nint selector, nint requests, out nint error);
}
