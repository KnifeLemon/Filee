// "Clean" for PDFs, before anything is taken out: each page drawn as a picture for the Clean window (as PdfRedactor
// will draw it: without comments and form fields, which the cleaned copy won't have), and the words of its text layer
// in that picture's pixels, so the detectors box them as they box a screenshot's, without text recognition. A page
// without a text layer (a scan) or a turned page (whose text layer isn't where PDFium draws it) has no words here: the
// window reads its picture with text recognition instead.

using Filee.Core.Redaction;
using PDFtoImage;
using SkiaSharp;
using UglyToad.PdfPig.Content;
using PigDocument = UglyToad.PdfPig.PdfDocument;

// PDFtoImage marks its API for the platforms PDFium ships for; Filee only targets desktop platforms, all covered.
#pragma warning disable CA1416

namespace Filee.Engines.Pdf;

public static class PdfCleanPreview
{
    /// <summary>Resolution the pages are drawn at for the window.</summary>
    public const int Dpi = 110;

    /// <summary>The most pages the window reviews; a longer PDF is refused rather than drawn for minutes.</summary>
    public const int MaxPages = 300;

    /// <summary>One page drawn for review.</summary>
    /// <param name="Picture">The PNG of the page.</param>
    /// <param name="Words">Its text layer's words in the picture's pixels; null for a scan or a turned page.</param>
    public sealed record Page(string Picture, RecognizedPage? Words);

    /// <summary>The number of pages of <paramref name="pdf"/>.</summary>
    public static int PageCount(string pdf)
    {
        using var document = PigDocument.Open(pdf);
        return document.NumberOfPages;
    }

    /// <summary>Draws every page of <paramref name="pdf"/> into <paramref name="folder"/> as <c>{name} – p{n}.png</c>.</summary>
    public static List<Page> Render(string pdf, string folder, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var bytes = File.ReadAllBytes(pdf);
        var words = PdfWords.Read(bytes);
        if (words.Count > MaxPages)
            throw new InvalidOperationException($"The PDF has {words.Count} pages; Clean reviews at most {MaxPages}.");
        var name = Path.GetFileNameWithoutExtension(pdf);
        var options = PdfWords.RenderOptions(Dpi);
        var pages = new List<Page>(words.Count);
        for (var i = 0; i < words.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var path = Path.Combine(folder, $"{name} – p{i + 1}.png");
            int width, height;
            using (var bitmap = Conversion.ToImage(bytes, i, null, options))
            {
                (width, height) = (bitmap.Width, bitmap.Height);
                using var file = File.Create(path);
                bitmap.Encode(file, SKEncodedImageFormat.Png, 100);
            }
            var page = words[i];
            pages.Add(new Page(path, page.HasText && page.Rotation % 360 == 0 ? PdfWords.Scale(page.Words, width, height) : null));
        }
        return pages;
    }
}

/// <summary>The words of a PDF's pages, as Clean reads them.</summary>
internal static class PdfWords
{
    /// <summary>One page's words in points from its crop box's top-left corner, its size, its text and its turn.</summary>
    internal sealed record PageWords(RecognizedPage Words, bool HasText, int Rotation);

    /// <summary>How Clean draws a page: as it looks without comments and form fields, on white.</summary>
    internal static RenderOptions RenderOptions(int dpi) =>
        new(Dpi: dpi, WithAnnotations: false, WithFormFill: false, BackgroundColor: SKColors.White);

    /// <summary>Every page's words, lines put together from PdfPig's words by their baseline.</summary>
    internal static List<PageWords> Read(byte[] bytes)
    {
        using var pdf = PigDocument.Open(bytes);
        var list = new List<PageWords>();
        foreach (var page in pdf.GetPages())
        {
            var crop = page.CropBox.Bounds;
            double w = Math.Max(1, crop.Width), h = Math.Max(1, crop.Height);
            var words = page.GetWords().Where(x => !string.IsNullOrWhiteSpace(x.Text)).ToList();
            var lines = new List<List<Word>>();
            foreach (var word in words.OrderByDescending(x => x.BoundingBox.Bottom).ThenBy(x => x.BoundingBox.Left))
            {
                var height = Math.Max(1, word.BoundingBox.Height);
                var line = lines.FirstOrDefault(l => Math.Abs(l[0].BoundingBox.Bottom - word.BoundingBox.Bottom) < height * 0.5);
                if (line is null)
                    lines.Add([word]);
                else
                    line.Add(word);
            }
            var textLines = lines.Select(l => new TextLine([.. l.OrderBy(x => x.BoundingBox.Left).Select(x => new TextWord(x.Text,
                new TextBox(x.BoundingBox.Left - crop.Left, crop.Top - x.BoundingBox.Top, x.BoundingBox.Width, x.BoundingBox.Height)))]))
                .ToList();
            list.Add(new PageWords(new RecognizedPage(w, h, textLines), words.Count > 0, page.Rotation.Value));
        }
        return list;
    }

    /// <summary><paramref name="page"/> (in points) in the pixels of a <paramref name="width"/> × <paramref name="height"/> picture of it.</summary>
    internal static RecognizedPage Scale(RecognizedPage page, double width, double height)
    {
        double sx = width / page.Width, sy = height / page.Height;
        return new RecognizedPage(width, height, [.. page.Lines.Select(l => new TextLine([.. l.Words.Select(word => word with
        {
            Box = new TextBox(word.Box.X * sx, word.Box.Y * sy, word.Box.Width * sx, word.Box.Height * sy),
        })]))]);
    }
}
