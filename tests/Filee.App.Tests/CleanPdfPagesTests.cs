// "Clean" for PDFs in the window: a PDF is cleaned once every one of its pages has been saved or skipped, with all the
// boxes of its pages, once; its pages are read from their own text, a scan with text recognition.

using Filee.App.Services;
using Filee.Core.Presets;
using Filee.Core.Redaction;
using Filee.Engines.Pdf;

namespace Filee.App.Tests;

public class CleanPdfPagesTests
{
    private static HiddenArea Area(double x) => new() { X = x, Y = 0.1, Width = 0.1, Height = 0.05 };

    private static readonly RecognizedPage Words = new(100, 100, [new TextLine([new TextWord("a@b.io", new TextBox(1, 1, 10, 5))])]);

    private static CleanPdfPages TwoPdfs()
    {
        var pages = new CleanPdfPages();
        pages.Add("a.pdf", [new PdfCleanPreview.Page("a1.png", Words), new PdfCleanPreview.Page("a2.png", null)]);
        pages.Add("b.pdf", [new PdfCleanPreview.Page("b1.png", Words)]);
        return pages;
    }

    [Fact]
    public void A_pdf_is_cleaned_once_all_its_pages_are_gone_through_with_all_their_boxes()
    {
        var pages = TwoPdfs();
        Assert.Equal(["a1.png", "a2.png", "b1.png"], pages.Pictures);
        Assert.True(pages.IsPage("a2.png"));
        Assert.False(pages.IsPage("photo.jpg"));

        Assert.Null(pages.Saved("a1.png", [Area(0.1), Area(0.5)]));
        var done = pages.Saved("a2.png", [Area(0.3)]);
        Assert.NotNull(done);
        Assert.Equal("a.pdf", done.Value.Pdf);
        Assert.Equal([0, 0, 1], done.Value.Areas.Select(a => a.Page));

        // Never twice, and another PDF goes on its own.
        Assert.Null(pages.Saved("a2.png", [Area(0.3)]));
        var b = pages.Skipped("b1.png");
        Assert.Equal("b.pdf", b!.Value.Pdf);
        Assert.Empty(b.Value.Areas);
    }

    [Fact]
    public void A_skipped_page_counts_as_gone_through_with_nothing_taken_out()
    {
        var pages = TwoPdfs();
        Assert.Null(pages.Skipped("a1.png"));
        var done = pages.Saved("a2.png", [Area(0.2)]);
        Assert.Equal(1, Assert.Single(done!.Value.Areas).Page);
    }

    private sealed class CountingOcr : IOcrProvider
    {
        public int Reads;
        public string Id => "count";
        public bool IsAvailable => true;
        public Task<RecognizedPage> RecognizeAsync(string imagePath, CancellationToken ct)
        {
            Reads++;
            return Task.FromResult(RecognizedPage.Empty(10, 10));
        }
    }

    [Fact]
    public async Task Pages_are_read_from_their_text_and_scans_and_pictures_by_recognition()
    {
        var pages = TwoPdfs();
        var ocr = new CountingOcr();
        var reader = pages.Reader(ocr)!;
        Assert.Same(Words, await reader.RecognizeAsync("a1.png", TestContext.Current.CancellationToken));
        Assert.Equal(0, ocr.Reads);
        await reader.RecognizeAsync("a2.png", TestContext.Current.CancellationToken); // a scan
        await reader.RecognizeAsync("photo.jpg", TestContext.Current.CancellationToken);
        Assert.Equal(2, ocr.Reads);

        // Without a recognizer, a text page is still read; a scan can't be.
        var textOnly = pages.Reader(null)!;
        Assert.Same(Words, await textOnly.RecognizeAsync("b1.png", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<NotSupportedException>(() => textOnly.RecognizeAsync("a2.png", TestContext.Current.CancellationToken));
        Assert.Null(new CleanPdfPages().Reader(null));
    }
}
