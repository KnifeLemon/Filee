// Windows' own text recognition (Windows.Media.Ocr, Windows 10 and 11): no download, the languages of the user's
// profile, words with their boxes. Reached through WinRT's ABI from plain net10.0 (as Wic/ reaches WIC through COM), so
// Filee.Engines needs no Windows-only target: the activation factories come from combase.dll, every call goes through
// the interface's v-table slot (the order of methods in Windows.Media.winmd after IInspectable's six), and the
// asynchronous RecognizeAsync is waited for by polling IAsyncInfo.Status rather than by a completion handler. The
// picture goes in as BGRA pixels in an IBuffer made by CryptographicBuffer.CreateFromByteArray. Nothing here reaches
// the network.

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Filee.Core.Redaction;
using Filee.Engines.Magick;
using ImageMagick;

namespace Filee.Engines.Ocr;

/// <summary>Windows.Media.Ocr behind <see cref="IOcrProvider"/>.</summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed class WindowsOcr : IOcrProvider
{
    private static readonly Lazy<bool> Available = new(Probe);

    public string Id => "windows";

    public bool IsAvailable => Available.Value;

    /// <summary>
    /// Pictures with a longer side up to this many pixels are read at twice their size: Windows' recognizer misses text
    /// under about 10 px tall, the size of a code editor's or a dark theme's small print on a 1080p screenshot.
    /// </summary>
    internal const int EnlargeBelow = 2200;

    public Task<RecognizedPage> RecognizeAsync(string imagePath, CancellationToken ct) => Task.Run(() =>
    {
        using var image = new MagickImage(imagePath, TiffPages.First(imagePath));
        image.AutoOrient();
        double width = image.Width, height = image.Height;
        var scale = Math.Max(image.Width, image.Height) <= EnlargeBelow ? 2.0 : 1.0;
        var max = MaxImageDimension();
        if (Math.Max(width, height) * scale > max)
            scale = max / Math.Max(width, height);
        if (scale != 1)
            image.Resize((uint)Math.Max(1, Math.Round(width * scale)), (uint)Math.Max(1, Math.Round(height * scale)));
        image.Alpha(AlphaAction.Remove);
        image.ColorSpace = ColorSpace.sRGB;
        image.Alpha(AlphaAction.Opaque);
        // The pixels themselves, not the BGRA coder (which MagickSecurity's policy turns off).
        using var cache = image.GetPixels();
        var pixels = cache.ToByteArray(PixelMapping.BGRA) ?? throw new InvalidOperationException("The picture has no pixels.");
        var lines = Recognize(pixels, (int)image.Width, (int)image.Height, ct);
        // Back to the picture's own pixels.
        var scaled = lines.Select(l => new TextLine([.. l.Words.Select(w =>
            w with { Box = new TextBox(w.Box.X / scale, w.Box.Y / scale, w.Box.Width / scale, w.Box.Height / scale) })])).ToList();
        return new RecognizedPage(width, height, scaled);
    }, ct);

    private static bool Probe()
    {
        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240))
                return false;
            Initialize();
            using var statics = Factory("Windows.Media.Ocr.OcrEngine", IidOcrEngineStatics);
            Check(Abi.Call<OutPtr>(statics.Pointer, 10)(statics.Pointer, out var engine));
            if (engine == 0)
                return false; // no recognizer for any language of the profile
            Marshal.Release(engine);
            return true;
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException or TypeLoadException
            or InvalidCastException or InvalidOperationException)
        {
            // E_NOINTERFACE comes as InvalidCastException, a factory Windows didn't give as InvalidOperationException.
            return false;
        }
    }

    private static uint MaxImageDimension()
    {
        Initialize();
        using var statics = Factory("Windows.Media.Ocr.OcrEngine", IidOcrEngineStatics);
        Check(Abi.Call<OutUInt>(statics.Pointer, 6)(statics.Pointer, out var max));
        return max == 0 ? 10_000u : max;
    }

    /// <summary>The lines of a <paramref name="width"/> × <paramref name="height"/> BGRA picture.</summary>
    internal static List<TextLine> Recognize(byte[] bgra, int width, int height, CancellationToken ct)
    {
        Initialize();
        using var statics = Factory("Windows.Media.Ocr.OcrEngine", IidOcrEngineStatics);
        Check(Abi.Call<OutPtr>(statics.Pointer, 10)(statics.Pointer, out var enginePtr));
        if (enginePtr == 0)
            throw new InvalidOperationException("Windows has no text recognizer for the languages of this user.");
        using var engine = new Com(enginePtr);

        using var cryptoBuffer = Factory("Windows.Security.Cryptography.CryptographicBuffer", IidCryptographicBufferStatics);
        nint bufferPtr;
        var pinned = GCHandle.Alloc(bgra, GCHandleType.Pinned);
        try
        {
            Check(Abi.Call<CreateFromByteArray>(cryptoBuffer.Pointer, 9)(cryptoBuffer.Pointer, (uint)bgra.Length, pinned.AddrOfPinnedObject(), out bufferPtr));
        }
        finally
        {
            pinned.Free();
        }
        using var buffer = new Com(bufferPtr);

        using var bitmaps = Factory("Windows.Graphics.Imaging.SoftwareBitmap", IidSoftwareBitmapStatics);
        Check(Abi.Call<CreateCopyFromBuffer>(bitmaps.Pointer, 9)(bitmaps.Pointer, buffer.Pointer, Bgra8, width, height, out var bitmapPtr));
        using var bitmap = new Com(bitmapPtr);

        Check(Abi.Call<InPtrOutPtr>(engine.Pointer, 6)(engine.Pointer, bitmap.Pointer, out var operationPtr));
        using var operation = new Com(operationPtr);
        Wait(operation.Pointer, ct);
        Check(Abi.Call<OutPtr>(operation.Pointer, 8)(operation.Pointer, out var resultPtr)); // IAsyncOperation<T>.GetResults
        using var result = new Com(resultPtr);

        Check(Abi.Call<OutPtr>(result.Pointer, 6)(result.Pointer, out var linesPtr)); // IOcrResult.get_Lines
        using var lines = new Com(linesPtr);
        var list = new List<TextLine>();
        foreach (var linePtr in Items(lines.Pointer))
        {
            using var line = new Com(linePtr);
            Check(Abi.Call<OutPtr>(line.Pointer, 6)(line.Pointer, out var wordsPtr)); // IOcrLine.get_Words
            using var words = new Com(wordsPtr);
            var row = new List<TextWord>();
            foreach (var wordPtr in Items(words.Pointer))
            {
                using var word = new Com(wordPtr);
                Check(Abi.Call<OutRect>(word.Pointer, 6)(word.Pointer, out var rect)); // IOcrWord.get_BoundingRect
                Check(Abi.Call<OutPtr>(word.Pointer, 7)(word.Pointer, out var text)); // IOcrWord.get_Text
                row.Add(new TextWord(TakeString(text), new TextBox(rect.X, rect.Y, rect.Width, rect.Height)));
            }
            if (row.Count > 0)
                list.Add(new TextLine(row));
        }
        return list;
    }

    /// <summary>The items of an <c>IVectorView&lt;T&gt;</c> (GetAt is slot 6, get_Size slot 7), each one the caller's to release.</summary>
    private static IEnumerable<nint> Items(nint vector)
    {
        Check(Abi.Call<OutUInt>(vector, 7)(vector, out var count));
        for (uint i = 0; i < count; i++)
        {
            Check(Abi.Call<GetAt>(vector, 6)(vector, i, out var item));
            yield return item;
        }
    }

    /// <summary>Waits for an IAsyncOperation by its IAsyncInfo, cancelling it with <paramref name="ct"/>.</summary>
    private static void Wait(nint operation, CancellationToken ct)
    {
        var iid = IidAsyncInfo;
        Check(Marshal.QueryInterface(operation, in iid, out var infoPtr));
        using var info = new Com(infoPtr);
        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(2);
        while (true)
        {
            Check(Abi.Call<OutInt>(info.Pointer, 7)(info.Pointer, out var status)); // get_Status
            if (status == 1) // Completed
                return;
            if (status == 2)
                throw new OperationCanceledException(ct);
            if (status == 3)
            {
                Abi.Call<OutInt>(info.Pointer, 8)(info.Pointer, out var error);
                Marshal.ThrowExceptionForHR(error == 0 ? unchecked((int)0x80004005) : error);
            }
            if (ct.IsCancellationRequested || DateTime.UtcNow > deadline)
            {
                Abi.Call<NoArgs>(info.Pointer, 9)(info.Pointer); // Cancel
                ct.ThrowIfCancellationRequested();
                throw new TimeoutException("Windows text recognition took too long.");
            }
            Thread.Sleep(10);
        }
    }

    // ───────────────────────── WinRT plumbing ─────────────────────────

    private static readonly Guid IidOcrEngineStatics = new("5bffa85a-3384-3540-9940-699120d428a8");
    private static readonly Guid IidSoftwareBitmapStatics = new("df0385db-672f-4a9d-806e-c2442f343e86");
    private static readonly Guid IidCryptographicBufferStatics = new("320b7e22-3cb0-4cdf-8663-1d28910065eb");
    private static readonly Guid IidAsyncInfo = new("00000036-0000-0000-c000-000000000046");

    /// <summary>BitmapPixelFormat.Bgra8.</summary>
    private const int Bgra8 = 87;

    /// <summary>This thread has called RoInitialize: once per thread, so no thread piles up initializations.</summary>
    [ThreadStatic]
    private static bool _initialized;

    private static void Initialize()
    {
        if (_initialized)
            return;
        // S_OK, S_FALSE (already) and RPC_E_CHANGED_MODE (an STA thread, where WinRT works too) are all fine. Never
        // paired with RoUninitialize: the thread-pool thread keeps its one initialization, as .NET's own COM does.
        _ = RoInitialize(1);
        _initialized = true;
    }

    private static Com Factory(string className, Guid iid)
    {
        Check(WindowsCreateString(className, (uint)className.Length, out var name));
        try
        {
            Check(RoGetActivationFactory(name, in iid, out var factory));
            return new Com(factory);
        }
        finally
        {
            WindowsDeleteString(name);
        }
    }

    private static string TakeString(nint hstring)
    {
        try
        {
            var raw = WindowsGetStringRawBuffer(hstring, out var length);
            return raw == 0 ? "" : Marshal.PtrToStringUni(raw, (int)length);
        }
        finally
        {
            WindowsDeleteString(hstring);
        }
    }

    private static void Check(int hr)
    {
        if (hr < 0)
            Marshal.ThrowExceptionForHR(hr);
    }

    /// <summary>A reference to a WinRT object, released once.</summary>
    private sealed class Com(nint pointer) : IDisposable
    {
        public nint Pointer { get; private set; } = pointer;

        public void Dispose()
        {
            if (Pointer != 0)
                Marshal.Release(Pointer);
            Pointer = 0;
        }
    }

    private static class Abi
    {
        /// <summary>The function in <paramref name="slot"/> of <paramref name="instance"/>'s v-table.</summary>
        public static T Call<T>(nint instance, int slot) where T : Delegate
        {
            if (instance == 0)
                throw new InvalidOperationException("Windows returned no object.");
            var vtable = Marshal.ReadIntPtr(instance);
            return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(vtable, slot * IntPtr.Size));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public float X, Y, Width, Height;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int NoArgs(nint self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OutPtr(nint self, out nint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OutUInt(nint self, out uint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OutInt(nint self, out int value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OutRect(nint self, out Rect value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int InPtrOutPtr(nint self, nint argument, out nint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetAt(nint self, uint index, out nint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateFromByteArray(nint self, uint length, nint bytes, out nint buffer);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateCopyFromBuffer(nint self, nint buffer, int format, int width, int height, out nint bitmap);

    [DllImport("combase.dll")]
    private static extern int RoInitialize(int initType);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(nint activatableClassId, in Guid iid, out nint factory);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, uint length, out nint hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(nint hstring);

    [DllImport("combase.dll")]
    private static extern nint WindowsGetStringRawBuffer(nint hstring, out uint length);
}
