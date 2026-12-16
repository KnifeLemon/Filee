// PDF → PPTX: one slide per page. Pages are rendered with PDFium (via PDFtoImage) at the preset's resolution and
// written by PictureDeckWriter.
//
// - Editable slides (PdfOptions.EditableSlides, the default, #1150): the page's text becomes text boxes and its
//   pictures pictures of their own (PdfDocumentReader.ReadSlides), over the page rendered without them
//   (PdfSlideEraser), which keeps lines, shapes and backgrounds as they are. Text a text box can't show (a watermark)
//   and pictures that can't lie over the rest (a photo with a logo painted over it) stay in that background
//   (PdfSlidePainting); the rest of the page stays editable. A page whose text PdfPig can't read, or a PDF PDFsharp
//   can't take apart, becomes a picture slide as below, rendered from the PDF as it is: a form it shares with an
//   editable page (a running header) has lost its text in the erased PDF.
// - Picture slides: the page as one picture, so the slides look exactly like the PDF (they are not editable); the
//   text of each page (PdfPig, reading order, like PDF → TXT) goes into the slide's speaker notes, so it can still be
//   searched and copied.
//
// - Slide size: the first page's own size, so A4 portrait gives portrait slides and a 16:9 PDF 16:9 slides. Every
//   page, also one of another size or orientation, is fitted onto the slide without cropping and centred on white.
// - Resolution: the preset's render DPI, at least 150 (sharp on a projector) and at most 600; a page over 25
//   megapixels at that resolution (a poster) is rendered smaller, so memory and file size stay reasonable.
// - Pictures are JPEG at the preset's quality (90 by default). Pages are rendered on white as every PDF viewer shows
//   them, so they have no transparency that would need PNG, and JPEG keeps a 100-page deck a manageable size.
// - The edge is DirectOnly: only a PDF becomes picture slides, and a picture deck is never a step towards another
//   format (ODP, PPSX, ...).

using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;
using PDFtoImage;
using PDFtoImage.Exceptions;
using SkiaSharp;

// PDFtoImage marks its API for the platforms PDFium ships for; Filee only targets desktop platforms, all covered.
#pragma warning disable CA1416

namespace Filee.Engines.Pdf;

/// <summary>PDF → PPTX with each page on its own slide: editable, or a picture of the page.</summary>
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
        Task.Run<IReadOnlyList<string>>(() =>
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

            var (slides, background) = step.Preset.Pdf.EditableSlides
                ? Editable(step, pdf, pages, cancellationToken)
                : (null, pdf);
            // Speaker notes for the picture slides only: an editable slide has its text on it.
            var notes = slides is null || slides.Contains(null) ? PageTexts(step.InputPath, pages, cancellationToken) : null;
            progress?.Report(0.1);
            var dpi = Math.Clamp(step.Preset.Pdf.RenderDpi, MinDpi, MaxDpi);
            var quality = Math.Clamp(step.Preset.Image.Quality, 1, 100);

            PictureDeckWriter? deck = null;
            try
            {
                var done = 0;
                // Pages that render at the same resolution from the same PDF go through PDFium together (one document load).
                foreach (var run in Runs(pages.Count, i => (PageDpi(sizes[pages[i]].Width, sizes[pages[i]].Height, dpi), slides?[i] is not null)))
                {
                    var options = new RenderOptions(Dpi: run.Dpi, WithAnnotations: true, WithFormFill: true, BackgroundColor: SKColors.White);
                    var runPages = run.Slides.Select(i => pages[i]).ToList();
                    var index = 0;
                    foreach (var bitmap in Conversion.ToImages(run.Editable ? background : pdf, runPages, null, options))
                    {
                        using (bitmap)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var page = runPages[index++];
                            var (width, height) = Shown(sizes[page], bitmap);
                            if (deck is null)
                            {
                                var (slideWidth, slideHeight) = PictureDeckWriter.SlideSize(width, height);
                                deck = new PictureDeckWriter(output, slideWidth, slideHeight);
                            }
                            using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, quality);
                            if (slides?[done] is { } slide)
                                deck.AddEditableSlide(jpeg.AsSpan(), width, height, $"Page {page + 1}", slide);
                            else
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
        }, cancellationToken);

    /// <summary>
    /// The pages as editable slides (null for a page to show as a picture) and the PDF to render the editable slides'
    /// backgrounds from: their text erased where the slide has it, and their pictures too. Null slides and the PDF
    /// itself when PdfPig or PDFsharp can't take the file apart: every page is then a picture slide, as without the option.
    /// </summary>
    private static (IReadOnlyList<PdfDocumentReader.SlidePage?>? Slides, byte[] Background) Editable(ConversionStep step, byte[] pdf,
        IReadOnlyList<int> pages, CancellationToken cancellationToken)
    {
        try
        {
            byte[]? textless = null;
            var media = Path.Combine(step.WorkDirectory, "slide-pictures");
            var paintings = PdfSlidePainting.Read(pdf, pages, cancellationToken);
            var slides = PdfDocumentReader.ReadSlides(step.InputPath, media, pages, paintings,
                () => textless ??= PdfSlideEraser.Erase(pdf, pages, (_, _) => false, (_, _) => true), cancellationToken);
            var editable = Enumerable.Range(0, pages.Count).Where(i => slides[i] is not null).ToList();
            if (editable.Count == 0)
                return (null, pdf);

            // What stays in the backgrounds, by the content stream it is in: a form's, wherever one page keeps it.
            var texts = new HashSet<(PdfSlidePainting.Part, int)>();
            var pictures = new HashSet<(PdfSlidePainting.Part, int)>();
            foreach (var i in editable)
            {
                var painting = paintings[pages[i]];
                foreach (var n in slides[i]!.KeptTexts)
                    texts.Add((painting.Texts[n - 1].Part, painting.Texts[n - 1].Local));
                foreach (var k in slides[i]!.KeptPictures)
                    pictures.Add((painting.Pictures[k].Part, painting.Pictures[k].Local));
            }
            return (slides, PdfSlideEraser.Erase(pdf, editable.Select(i => pages[i]),
                (part, n) => texts.Contains((part, n)), (part, n) => pictures.Contains((part, n))));
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            return (null, pdf);
        }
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

    /// <summary>Consecutive slides (0 to <paramref name="count"/> - 1) rendered at the same resolution from the same PDF.</summary>
    private static List<(int Dpi, bool Editable, List<int> Slides)> Runs(int count, Func<int, (int Dpi, bool Editable)> renderingOf)
    {
        var runs = new List<(int Dpi, bool Editable, List<int> Slides)>();
        for (var i = 0; i < count; i++)
        {
            var (dpi, editable) = renderingOf(i);
            if (runs.Count == 0 || runs[^1].Dpi != dpi || runs[^1].Editable != editable)
                runs.Add((dpi, editable, []));
            runs[^1].Slides.Add(i);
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
