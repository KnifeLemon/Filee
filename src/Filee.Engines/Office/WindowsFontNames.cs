// The font names Windows programs such as Word use. A family with more than four styles has two names: the
// typographic one ("Arial", style "Narrow"), which Skia finds, and one per group of four styles ("Arial Narrow"), which
// Word writes into its files. GDI knows the second kind, also localized (issue #2607).

using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Filee.Engines.Office;

internal static class WindowsFontNames
{
    private const byte DefaultCharset = 1;

    /// <summary>True when Windows lists an installed font under this name; false on other systems.</summary>
    internal static bool Has(string face) => OperatingSystem.IsWindows() && Enumerates(face);

    [SupportedOSPlatform("windows")]
    private static bool Enumerates(string face)
    {
        // LOGFONTW has room for 31 characters. An empty name would list every font.
        if (face.Length is 0 or > 31)
            return false;
        var dc = GetDC(0);
        if (dc == 0)
            return false;
        try
        {
            var found = false;
            var font = new LogFont { Charset = DefaultCharset, FaceName = face };
            EnumFontProc proc = (_, _, _, _) =>
            {
                found = true;
                return 0; // one is enough
            };
            _ = EnumFontFamiliesEx(dc, ref font, proc, 0, 0);
            GC.KeepAlive(proc);
            return found;
        }
        finally
        {
            _ = ReleaseDC(0, dc);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LogFont
    {
        public int Height, Width, Escapement, Orientation, Weight;
        public byte Italic, Underline, StrikeOut, Charset, OutPrecision, ClipPrecision, Quality, PitchAndFamily;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string FaceName;
    }

    private delegate int EnumFontProc(nint logFont, nint textMetric, uint fontType, nint parameter);

    [DllImport("gdi32.dll", EntryPoint = "EnumFontFamiliesExW", CharSet = CharSet.Unicode)]
    private static extern int EnumFontFamiliesEx(nint dc, ref LogFont font, EnumFontProc proc, nint parameter, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint window, nint dc);
}
