// "Clean" for PDFs in the Clean window: each page is a picture there (PdfCleanPreview draws them), read for the
// detectors from the PDF's own text layer (no text recognition needed) or, for a scan, by text recognition. The boxes
// reviewed on a PDF's pages are gathered page by page, and once every page has been saved or skipped, the PDF gets one
// conversion with all of them (CleanTool.ConversionOf → PdfRedactor). A PDF whose pages weren't all gone through when
// the window closes isn't cleaned: nothing is taken out that wasn't reviewed.

using Filee.Core.Presets;
using Filee.Core.Redaction;
using Filee.Engines.Pdf;

namespace Filee.App.Services;

/// <summary>The pages of the PDFs in one Clean window, and what was reviewed on them.</summary>
public sealed class CleanPdfPages
{
    private readonly Dictionary<string, (string Pdf, int Index, RecognizedPage? Words)> _pages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Review> _reviews = new(StringComparer.OrdinalIgnoreCase);

    private sealed class Review(int pages)
    {
        public int Pages { get; } = pages;
        public HashSet<int> Handled { get; } = [];
        public List<PdfPageArea> Areas { get; } = [];
        public bool Started { get; set; }
    }

    /// <summary>The pictures of the pages, in order, to open in the window.</summary>
    public List<string> Pictures { get; } = [];

    /// <summary>Adds the drawn pages of <paramref name="pdf"/>.</summary>
    public void Add(string pdf, IReadOnlyList<PdfCleanPreview.Page> pages)
    {
        _reviews[pdf] = new Review(pages.Count);
        for (var i = 0; i < pages.Count; i++)
        {
            _pages[pages[i].Picture] = (pdf, i, pages[i].Words);
            Pictures.Add(pages[i].Picture);
        }
    }

    /// <summary>Whether <paramref name="path"/> is the picture of a PDF's page.</summary>
    public bool IsPage(string path) => _pages.ContainsKey(path);

    /// <summary>
    /// Keeps the boxes of a page (parts of the page as drawn). Returns the PDF and all its boxes once every page of it
    /// has been saved or skipped, once; else null.
    /// </summary>
    public (string Pdf, List<PdfPageArea> Areas)? Saved(string page, IEnumerable<HiddenArea> areas)
    {
        if (!_pages.TryGetValue(page, out var at))
            return null;
        var review = _reviews[at.Pdf];
        if (review.Handled.Add(at.Index))
            review.Areas.AddRange(areas.Select(a => new PdfPageArea { Page = at.Index, Area = a.Clone() }));
        return Finished(at.Pdf, review);
    }

    /// <summary>A page left as it is (nothing taken out of it); see <see cref="Saved"/>.</summary>
    public (string Pdf, List<PdfPageArea> Areas)? Skipped(string page) => Saved(page, []);

    private static (string, List<PdfPageArea>)? Finished(string pdf, Review review)
    {
        if (review.Started || review.Handled.Count < review.Pages)
            return null;
        review.Started = true;
        return (pdf, review.Areas);
    }

    /// <summary>
    /// Reads a PDF page from its text layer, and anything else (a scanned page, a picture) with
    /// <paramref name="ocr"/>; null when there is neither.
    /// </summary>
    public IOcrProvider? Reader(IOcrProvider? ocr) => _pages.Count == 0 ? ocr : new PageReader(this, ocr);

    private sealed class PageReader(CleanPdfPages pages, IOcrProvider? ocr) : IOcrProvider
    {
        public string Id => "pdf-text";
        public bool IsAvailable => true;

        public Task<RecognizedPage> RecognizeAsync(string imagePath, CancellationToken ct)
        {
            if (pages._pages.TryGetValue(imagePath, out var page) && page.Words is { } words)
                return Task.FromResult(words);
            if (ocr is null)
                throw new NotSupportedException("No text recognizer for a page without text.");
            return ocr.RecognizeAsync(imagePath, ct);
        }
    }
}
