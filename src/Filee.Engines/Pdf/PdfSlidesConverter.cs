// PDF → PPTX, one slide per page, the slide the size of the first page.
//
// Editable slides (the default, #1150): each page is rebuilt from the PDF's drawing (PdfDocumentReader.ReadSlides) as
// text boxes with the PDF's fonts, sizes, colours and bold / italic, picture shapes, rectangles and lines, ruled
// tables as tables, and one picture of the graphics that are no simple shapes; PictureDeckWriter writes them
// (PdfSlideXml). What the PDF hides stays hidden (text outside its clip, under an opaque picture or fill painted over it,
// or on a layer that is off), and text a text box can't show (a faint watermark, text filled with a pattern or seen
// through, glyphs without characters) is drawn into the slide's picture of the graphics where the PDF has it. A page
// whose text PdfPig can't read (a font it can't load) or can't take apart is a picture slide as below, and so is every
// page of a PDF PdfPig can't open, as PDFium shows it.
//
// Picture slides (PdfOptions.EditableSlides off): each slide shows its page as a picture, so the slides look exactly like
// the PDF (they are not editable). Pages are rendered with PDFium (via PDFtoImage) at the preset's resolution and
// written by PictureDeckWriter; the text of each page (PdfPig, reading order, like PDF → TXT) goes into the slide's
// speaker notes, so it can still be searched and copied.
//
// - Slide size: the first page's own size, so A4 portrait gives portrait slides and a 16:9 PDF 16:9 slides. Every
//   page, also one of another size or orientation, is fitted onto the slide without cropping and centred.
// - Resolution: the preset's render DPI, at least 150 (sharp on a projector) and at most 600, for the page pictures
//   and for the drawn graphics of editable slides; a page over 25 megapixels at that resolution (a poster) is
//   rendered smaller, so memory and file size stay reasonable.
// - Pictures are JPEG at the preset's quality (90 by default). Pages are rendered on white as every PDF viewer shows
//   them, so they have no transparency that would need PNG, and JPEG keeps a 100-page deck a manageable size.
// - The edge is DirectOnly: only a PDF becomes these slides, and they are never a step towards another format (ODP,
//   PPSX, ...).

using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;
using PDFtoImage;
using PDFtoImage.Exceptions;
using SkiaSharp;

// PDFtoImage marks its API for the platforms PDFium ships for; Filee only targets desktop platforms, all covered.
#pragma warning disable CA1416

namespace Filee.Engines.Pdf;

/// <summary>PDF → PPTX with each page on its own slide, rebuilt to be edited or as a picture.</summary>
public sealed class PdfSlidesConverter : IConverter
{
    internal const int MinDpi = 150;
    internal const int MaxDpi = 600;

    /// <summary>A page larger than this many pixels at the preset's resolution is rendered at a lower one.</summary>
    internal const double MaxPagePixels = 25_000_000;

    public string Id => "pdf-slides";
    public string DisplayName => "PDF slides (built-in)";

    /// <summary>PDFium renders one page at a time anyway; one deck at a time keeps memory predictable.</summary>
    public int MaxParallelism => 1;

    public IReadOnlyList<ConversionEdge> Edges { get; } = [new("pdf", "pptx", DirectOnly: true)];

    public EngineStatus GetStatus() =>
        EngineStatus.Available("PDF → PPTX", $"{EngineVersions.BuiltIn} · {EngineVersions.Library("PDFtoImage", typeof(Conversion))}");

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            if (!step.Preset.Pdf.EditableSlides)
                return Pictures(step, progress, cancellationToken);
            try
            {
                return Editable(step, progress, cancellationToken);
            }
            catch (PdfUnreadableException)
            {
                // PdfPig can't take the file apart: its pages as pictures, as PDFium shows them.
                return Pictures(step, progress, cancellationToken);
            }
        }, cancellationToken);

    /// <summary>Each page rebuilt as text boxes, pictures, shapes and tables.</summary>
    private static IReadOnlyList<string> Editable(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var media = Path.Combine(step.WorkDirectory, $"slides-{Guid.NewGuid():N}");
        var dpi = Math.Clamp(step.Preset.Pdf.RenderDpi, MinDpi, MaxDpi);
        IReadOnlyList<int> pages = [];
        string? output = null;
        PictureDeckWriter? deck = null;
        byte[]? pdf = null;
        IList<System.Drawing.SizeF>? sizes = null;

        // A page that can't be rebuilt (PdfSlidePage.AsPicture): a picture of it as PDFium renders it, its text in the notes.
        void AddPicture(int index)
        {
            pdf ??= PdfPreflight.Checked(File.ReadAllBytes(step.InputPath), cancellationToken);
            sizes ??= Conversion.GetPageSizes(pdf, null);
            var options = new RenderOptions(Dpi: PageDpi(sizes[index].Width, sizes[index].Height, dpi), WithAnnotations: true, WithFormFill: true,
                BackgroundColor: SKColors.White);
            using var bitmap = Conversion.ToImage(pdf, index, null, options);
            var (width, height) = Shown(sizes[index], bitmap);
            if (deck is null)
            {
                var (slideWidth, slideHeight) = PictureDeckWriter.SlideSize(width, height);
                deck = new PictureDeckWriter(output!, slideWidth, slideHeight);
            }
            using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, Math.Clamp(step.Preset.Image.Quality, 1, 100));
            deck.AddSlide(jpeg.AsSpan(), width, height, $"Page {index + 1}", PageTexts(step.InputPath, [index], cancellationToken)?[0]);
        }

        try
        {
            var done = 0;
            PdfDocumentReader.ReadSlides(step.InputPath, count =>
            {
                pages = PageRange.Parse(step.Preset.Pdf.PageRange, count);
                if (pages.Count == 0)
                    throw new InvalidOperationException("The PDF has no pages.");
                output = step.Output.Allocate("pptx");
                return output is null ? [] : pages;
            }, media, dpi, page =>
            {
                if (page.AsPicture)
                {
                    AddPicture(pages[done]);
                    done++;
                    progress?.Report(0.05 + 0.9 * done / pages.Count);
                    return;
                }
                if (deck is null)
                {
                    var (slideWidth, slideHeight) = PictureDeckWriter.SlideSize(page.Width, page.Height);
                    deck = new PictureDeckWriter(output!, slideWidth, slideHeight);
                }
                deck.AddSlide(page, $"Page {pages[done] + 1}");
                done++;
                progress?.Report(0.05 + 0.9 * done / pages.Count);
            }, cancellationToken);
            if (output is null)
                return [];
            (deck ?? throw new InvalidOperationException("The PDF has no pages.")).Save();
        }
        finally
        {
            deck?.Dispose();
            try
            {
                if (Directory.Exists(media))
                    Directory.Delete(media, recursive: true);
            }
            catch (IOException)
            {
                // The work folder goes with the job anyway.
            }
        }
        progress?.Report(1);
        return [output];
    }

    /// <summary>Each page as a picture, its text in the speaker notes.</summary>
    private static IReadOnlyList<string> Pictures(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var pdf = PdfPreflight.Checked(File.ReadAllBytes(step.InputPath), cancellationToken);
        int pageCount;
        IList<System.Drawing.SizeF> sizes;
        try
        {
            pageCount = Conversion.GetPageCount(pdf, null);
            sizes = Conversion.GetPageSizes(pdf, null);
        }
        catch (PdfPasswordProtectedException)
        {
            throw PdfDocumentReader.PasswordProtected();
        }
        var pages = PageRange.Parse(step.Preset.Pdf.PageRange, pageCount);
        if (pages.Count == 0)
            throw new InvalidOperationException("The PDF has no pages.");

        var output = step.Output.Allocate("pptx");
        if (output is null)
            return [];

        var notes = PageTexts(step.InputPath, pages, cancellationToken);
        progress?.Report(0.1);
        var dpi = Math.Clamp(step.Preset.Pdf.RenderDpi, MinDpi, MaxDpi);
        var quality = Math.Clamp(step.Preset.Image.Quality, 1, 100);

        PictureDeckWriter? deck = null;
        try
        {
            var done = 0;
            // Pages that render at the same resolution go through PDFium together (one document load).
            foreach (var run in Runs(pages, page => PageDpi(sizes[page].Width, sizes[page].Height, dpi)))
            {
                var options = new RenderOptions(Dpi: run.Dpi, WithAnnotations: true, WithFormFill: true, BackgroundColor: SKColors.White);
                var index = 0;
                foreach (var bitmap in Conversion.ToImages(pdf, run.Pages, null, options))
                {
                    using (bitmap)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var page = run.Pages[index++];
                        var (width, height) = Shown(sizes[page], bitmap);
                        if (deck is null)
                        {
                            var (slideWidth, slideHeight) = PictureDeckWriter.SlideSize(width, height);
                            deck = new PictureDeckWriter(output, slideWidth, slideHeight);
                        }
                        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, quality);
                        deck.AddSlide(jpeg.AsSpan(), width, height, $"Page {page + 1}", notes?[done]);
                    }
                    done++;
                    progress?.Report(0.1 + 0.85 * done / pages.Count);
                }
            }
            (deck ?? throw new InvalidOperationException("PDFium rendered no page of the PDF.")).Save();
        }
        finally
        {
            deck?.Dispose();
        }
        progress?.Report(1);
        return [output];
    }

    /// <summary>
    /// Resolution for a page of <paramref name="width"/> × <paramref name="height"/> points: <paramref name="dpi"/>, or
    /// less when the page would exceed <see cref="MaxPagePixels"/>.
    /// </summary>
    internal static int PageDpi(double width, double height, int dpi)
    {
        var pixels = width / 72 * dpi * (height / 72 * dpi);
        if (pixels <= MaxPagePixels || pixels <= 0)
            return dpi;
        return Math.Max(1, (int)Math.Floor(dpi * Math.Sqrt(MaxPagePixels / pixels)));
    }

    /// <summary>Consecutive pages with the same resolution.</summary>
    private static List<(int Dpi, List<int> Pages)> Runs(IReadOnlyList<int> pages, Func<int, int> dpiOf)
    {
        var runs = new List<(int Dpi, List<int> Pages)>();
        foreach (var page in pages)
        {
            var dpi = dpiOf(page);
            if (runs.Count == 0 || runs[^1].Dpi != dpi)
                runs.Add((dpi, []));
            runs[^1].Pages.Add(page);
        }
        return runs;
    }

    /// <summary>
    /// The page's size in points as it is shown: PDFium turns pages that are stored rotated, so the rendering tells
    /// whether width and height swap.
    /// </summary>
    private static (double Width, double Height) Shown(System.Drawing.SizeF size, SKBitmap bitmap)
    {
        double width = size.Width, height = size.Height;
        var landscapePage = width > height;
        var landscapePicture = bitmap.Width > bitmap.Height;
        return width != height && bitmap.Width != bitmap.Height && landscapePage != landscapePicture ? (height, width) : (width, height);
    }

    /// <summary>
    /// Text of every page for the speaker notes, or null when PdfPig can't read the file: the pictures (PDFium) are the
    /// conversion, the notes an extra that must not make it fail.
    /// </summary>
    private static IReadOnlyList<string>? PageTexts(string path, IReadOnlyList<int> pages, CancellationToken cancellationToken)
    {
        try
        {
            return PdfDocumentReader.PageTexts(path, pages, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }
}
