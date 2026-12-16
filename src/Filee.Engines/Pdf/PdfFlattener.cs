// "Flatten" (#2140): the annotations and form fields a PDF shows are drawn into its pages, so they can't be moved,
// edited or filled in any more and look the same in every viewer. PDFium (bundled with PDFtoImage) does it page by
// page with FPDFPage_Flatten as the PDF is shown on screen. The page keeps no annotations: hidden ones, popups and
// links go too.

using System.Runtime.InteropServices;

namespace Filee.Engines.Pdf;

internal static class PdfFlattener
{
    private const string Pdfium = "pdfium";
    private const int FlatNormalDisplay = 0;
    private const int FlattenFail = 0;
    private const int RenderAnnotations = 1; // FPDF_ANNOT
    private const uint NoIncremental = 2;

    /// <summary>
    /// The lock PDFtoImage takes around every PDFium call (its NativeMethods.LockString, an interned string): PDFium
    /// isn't thread-safe, and a page may be rendered while a PDF is flattened.
    /// </summary>
    internal static readonly object PdfiumLock = string.Intern("e362349b-001d-4cb2-bf55-a71606a3e36f");

    /// <summary>Writes <paramref name="input"/> to <paramref name="output"/> with every page flattened.</summary>
    public static void Flatten(string input, string output, CancellationToken ct)
    {
        var bytes = PdfPreflight.Checked(File.ReadAllBytes(input), ct);
        var data = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            lock (PdfiumLock)
            {
                FPDF_InitLibrary(); // does nothing once PDFtoImage has
                var document = FPDF_LoadMemDocument64(data.AddrOfPinnedObject(), (nuint)bytes.Length, null);
                if (document == IntPtr.Zero)
                    throw new InvalidOperationException($"PDFium couldn't open the PDF (error {FPDF_GetLastError()}).");
                try
                {
                    var count = FPDF_GetPageCount(document);
                    for (var i = 0; i < count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var page = FPDF_LoadPage(document, i);
                        if (page == IntPtr.Zero)
                            throw new InvalidOperationException($"PDFium couldn't read page {i + 1}.");
                        try
                        {
                            DrawMissingAppearances(page);
                            if (FPDFPage_Flatten(page, FlatNormalDisplay) == FlattenFail)
                                throw new InvalidOperationException($"PDFium couldn't flatten page {i + 1}.");
                        }
                        finally
                        {
                            FPDF_ClosePage(page);
                        }
                    }
                    Save(document, output);
                }
                finally
                {
                    FPDF_CloseDocument(document);
                }
            }
        }
        finally
        {
            data.Free();
        }
    }

    /// <summary>
    /// What has no drawn appearance yet (a field filled in by a script, with /NeedAppearances) would be dropped by
    /// FPDFPage_Flatten, its text with it. PDFium draws it when it renders the page with its annotations, and keeps that
    /// drawing in the document: one pixel is enough.
    /// </summary>
    private static void DrawMissingAppearances(IntPtr page)
    {
        var dot = FPDFBitmap_Create(1, 1, 0);
        if (dot == IntPtr.Zero)
            throw new InvalidOperationException("PDFium couldn't make a picture to draw the form fields on.");
        FPDF_RenderPageBitmap(dot, page, 0, 0, 1, 1, 0, RenderAnnotations);
        FPDFBitmap_Destroy(dot);
    }

    private static void Save(IntPtr document, string output)
    {
        using var file = File.Create(output);
        var buffer = Array.Empty<byte>();
        WriteBlock write = (_, block, size) =>
        {
            var length = checked((int)size.Value);
            if (buffer.Length < length)
                buffer = new byte[length];
            Marshal.Copy(block, buffer, 0, length);
            file.Write(buffer, 0, length);
            return 1;
        };
        var writer = new FileWrite { Version = 1, WriteBlock = Marshal.GetFunctionPointerForDelegate(write) };
        var saved = FPDF_SaveAsCopy(document, ref writer, NoIncremental);
        GC.KeepAlive(write);
        if (saved == 0)
            throw new InvalidOperationException("PDFium couldn't save the flattened PDF.");
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int WriteBlock(IntPtr self, IntPtr data, CULong size);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileWrite
    {
        public int Version;
        public IntPtr WriteBlock;
    }

    [DllImport(Pdfium)] private static extern void FPDF_InitLibrary();
    [DllImport(Pdfium)] private static extern uint FPDF_GetLastError();
    [DllImport(Pdfium, CharSet = CharSet.Ansi)] private static extern IntPtr FPDF_LoadMemDocument64(IntPtr data, nuint size, string? password);
    [DllImport(Pdfium)] private static extern void FPDF_CloseDocument(IntPtr document);
    [DllImport(Pdfium)] private static extern int FPDF_GetPageCount(IntPtr document);
    [DllImport(Pdfium)] private static extern IntPtr FPDF_LoadPage(IntPtr document, int index);
    [DllImport(Pdfium)] private static extern void FPDF_ClosePage(IntPtr page);
    [DllImport(Pdfium)] private static extern int FPDFPage_Flatten(IntPtr page, int flag);
    [DllImport(Pdfium)] private static extern IntPtr FPDFBitmap_Create(int width, int height, int alpha);
    [DllImport(Pdfium)] private static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int x, int y, int width, int height, int rotate, int flags);
    [DllImport(Pdfium)] private static extern void FPDFBitmap_Destroy(IntPtr bitmap);
    [DllImport(Pdfium)] private static extern int FPDF_SaveAsCopy(IntPtr document, ref FileWrite writer, uint flags);
}
