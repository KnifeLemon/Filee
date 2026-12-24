// A workbook printed the way Excel prints the entire workbook to PDF: every visible sheet with something on it, each
// with its own page setup (SheetPagination), a chart sheet as one page with its chart filling the margins, its pages drawn by SheetPageRenderer, numbered on from the sheet before
// unless a sheet sets its first page number, &N counting every page; a sheet whose notes print at the end is followed
// by their list (SheetCommentList). The pages are written by PdfPageWriter (fonts
// subset by Filee); a workbook with several sheets gets a bookmark per sheet.

using Filee.Engines.Documents;
using Filee.Engines.Rendering;
using Filee.Engines.Typesetting;
using SkiaSharp;

namespace Filee.Engines.Office.Sheets;

/// <summary>Where the workbook came from, for the &amp;F and &amp;Z header fields.</summary>
internal sealed record SheetPrintSource(string FileName, string Folder)
{
    public static SheetPrintSource Of(string path) =>
        new(Path.GetFileName(path), (Path.GetDirectoryName(Path.GetFullPath(path)) ?? "") + Path.DirectorySeparatorChar);
}

internal static class SheetPrinter
{
    /// <summary>Bytes of one picture read at most (a sheet's or a header's).</summary>
    private const int MaxPictureBytes = 64 * 1024 * 1024;

    /// <summary>The workbook as a PDF.</summary>
    /// <param name="progress">Pages drawn and written, as a fraction.</param>
    /// <param name="fonts">The fonts to draw with; the installed ones when null.</param>
    /// <param name="pdfA">Write it as PDF/A-2b.</param>
    /// <param name="leftOut">Told what of the printed cells wasn't drawn, when there is something.</param>
    public static byte[] ToPdf(Workbook book, SheetPrintSource source, CancellationToken cancellationToken = default,
        IProgress<double>? progress = null, DocumentLimits? limits = null, DateTime? now = null, FontResolver? fonts = null, bool pdfA = false,
        Action<SheetLeftOut>? leftOut = null)
    {
        using var printed = Print(book, source, limits ?? DocumentLimits.Default, now ?? DateTime.Now,
            progress is null ? null : new Progress<double>(p => progress.Report(p * 0.5)), cancellationToken, fonts);
        if (printed.LeftOut.Any)
            leftOut?.Invoke(printed.LeftOut);
        using var output = new MemoryStream();
        PdfPageWriter.Write(output, printed.Pages, new PdfDocumentInfo { Outline = printed.Outline, PdfA = pdfA },
            progress is null ? null : new Progress<double>(p => progress.Report(0.5 + p * 0.5)), cancellationToken);
        return output.ToArray();
    }

    /// <summary>The printed pages, and the pictures they draw (disposed with the result).</summary>
    internal sealed class Printed : IDisposable
    {
        public List<PageContent> Pages { get; } = [];
        public List<OutlineEntry> Outline { get; } = [];
        public List<SKImage> Images { get; } = [];
        public SheetFonts? Fonts { get; set; }

        /// <summary>The pictures that fill shapes.</summary>
        public Engines.Slides.SlideImages Fills { get; } = new();

        /// <summary>The conditional formats not applied to printed cells and the sparklines not drawn in them.</summary>
        public SheetLeftOut LeftOut { get; set; }

        public void Dispose()
        {
            foreach (var image in Images)
                image.Dispose();
            Fills.Dispose();
            Fonts?.Dispose();
        }
    }

    /// <param name="resolver">The fonts to draw with; the installed ones when null.</param>
    internal static Printed Print(Workbook book, SheetPrintSource source, DocumentLimits limits, DateTime now,
        IProgress<double>? progress, CancellationToken cancellationToken, FontResolver? resolver = null)
    {
        var printed = new Printed();
        try
        {
            var fonts = printed.Fonts = new SheetFonts(resolver);
            var guard = new LayoutGuard(limits, cancellationToken);
            var sheets = new List<(Worksheet Sheet, SheetIndex Index, SheetPrintPlan Plan, List<List<SheetCommentList.Line>> Notes)>();
            var count = 0;
            foreach (var sheet in book.Printed())
            {
                guard.Paragraph();
                var index = new SheetIndex(sheet);
                var plan = SheetPagination.Plan(book, sheet, index, fonts, limits, count, cancellationToken);
                if (plan.Pages.Count == 0)
                    continue;
                var notes = sheet.Chart is null ? SheetCommentList.Layout(book, sheet, fonts, Bounds(plan.Pages), guard) : [];
                count += plan.Pages.Count + notes.Count;
                sheets.Add((sheet, index, plan, notes));
            }

            var cellImages = new Dictionary<byte[], SKImage?>(ReferenceEqualityComparer.Instance);
            SKImage? CellImage(CellPicture picture)
            {
                if (!cellImages.TryGetValue(picture.Data, out var image))
                {
                    cellImages[picture.Data] = image = Decode(picture.Data);
                    if (image is not null)
                        printed.Images.Add(image);
                }
                return image;
            }

            var number = 1;
            foreach (var (sheet, index, plan, notes) in sheets)
            {
                var conditional = new ConditionalLook();
                var sparklines = new SparklineLook();
                if (plan.Pages.Count > 0 && sheet.Chart is null)
                {
                    var bounds = Bounds(plan.Pages);
                    conditional = new ConditionalFormatting(sheet, book, now, index, cancellationToken).Evaluate(bounds);
                    sparklines = SparklineLook.Of(sheet, book, bounds, cancellationToken);
                    printed.LeftOut += new SheetLeftOut(conditional.LeftOut, sparklines.LeftOut);
                }
                var drawings = Drawings(sheet, printed.Images);
                var headerPictures = HeaderPictures(sheet, printed.Images);
                var renderer = new SheetPageRenderer(book, plan, index, fonts, conditional, sparklines, drawings, CellImage, printed.Fills);
                if (sheet.PageSetup.FirstPageNumber is { } first)
                    number = first;
                renderer.FirstPageNumber = number;
                if (sheets.Count > 1)
                    printed.Outline.Add(new OutlineEntry(sheet.Name, printed.Pages.Count, 0, 0));
                foreach (var page in plan.Pages)
                {
                    guard.Paragraph();
                    printed.Pages.Add(renderer.Draw(page, new PageFields(number, count, sheet.Name, source.FileName, source.Folder, now, headerPictures)));
                    guard.PageFinished(empty: false);
                    number++;
                    progress?.Report((double)printed.Pages.Count / count);
                }
                foreach (var lines in notes)
                {
                    guard.Paragraph();
                    printed.Pages.Add(renderer.DrawCommentPage(lines, new PageFields(number, count, sheet.Name, source.FileName, source.Folder, now, headerPictures)));
                    guard.PageFinished(empty: false);
                    number++;
                    progress?.Report((double)printed.Pages.Count / count);
                }
            }
            if (printed.Pages.Count == 0)
            {
                // Nothing to print (Excel refuses): one empty page of the first sheet's paper.
                var (width, height) = (book.Sheets.FirstOrDefault()?.PageSetup ?? new SheetPageSetup()).PageSize;
                printed.Pages.Add(new PageContent((float)width, (float)height));
            }
            return printed;
        }
        catch
        {
            printed.Dispose();
            throw;
        }
    }

    private static CellRange Bounds(IReadOnlyList<SheetPage> pages)
    {
        int top = int.MaxValue, left = int.MaxValue, bottom = -1, right = -1;
        foreach (var page in pages)
        {
            top = Math.Min(top, page.Top);
            left = Math.Min(left, page.Left);
            bottom = Math.Max(bottom, page.Bottom);
            right = Math.Max(right, page.Right);
        }
        return new CellRange(top, left, bottom, right);
    }

    /// <summary>The sheet's drawings in drawing order, pictures with their decoded image (those Skia can't decode left out).</summary>
    private static List<(SheetDrawing, SKImage?)> Drawings(Worksheet sheet, List<SKImage> images)
    {
        var result = new List<(SheetDrawing, SKImage?)>();
        foreach (var drawing in sheet.Drawings)
        {
            if (drawing is not SheetPicture picture)
                result.Add((drawing, null));
            else if (Decode(picture.Data) is { } image)
            {
                images.Add(image);
                result.Add((picture, image));
            }
        }
        return result;
    }

    private static Dictionary<string, (SKImage, double, double)> HeaderPictures(Worksheet sheet, List<SKImage> images)
    {
        var result = new Dictionary<string, (SKImage, double, double)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, (data, width, height)) in sheet.PageSetup.HeaderFooter.Pictures)
        {
            if (Decode(data) is { } image)
            {
                images.Add(image);
                result[key] = (image, width > 0 ? width : image.Width * 0.75, height > 0 ? height : image.Height * 0.75);
            }
        }
        return result;
    }

    /// <summary>A picture Skia can decode whose header claims no more pixels than the limit; null otherwise.</summary>
    internal static SKImage? Decode(byte[] data)
    {
        if (data.Length == 0 || data.Length > MaxPictureBytes)
            return null;
        using (var stream = new MemoryStream(data, writable: false))
        {
            if (PictureSize.Read(stream) is not { } size || (long)size.Width * size.Height > DocumentLimits.Default.MaxPicturePixels)
                return null;
        }
        return SKImage.FromEncodedData(data);
    }
}
