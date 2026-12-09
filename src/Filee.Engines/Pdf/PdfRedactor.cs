// "Clean" for PDFs: the parts of pages reviewed in the Clean window (PdfOptions.Redact) are taken out for good, never
// only drawn over.
//
// Every page with a part to take out is drawn by PDFium as it looks (without comments and form fields, as the window
// showed it), the parts covered in the picture (AreaHider, as Pixelate / blur covers them), and the page is written
// again as that picture with an invisible text layer of only the words of its text layer that no part touches
// (OcrPdfWriter), so the page can still be searched but nothing covered can be selected, copied or extracted. A turned
// page gets no text layer (its words aren't where they are drawn). Pages with nothing on them are copied as they are,
// their text still vector text.
//
// What isn't drawn on a page could still name what was covered, so none of it comes along, on any page: comments and
// other annotations (sticky notes, links with their addresses, stamps), form fields and their values, attachments,
// scripts and actions, the outline, the document information and XMP; PDFsharp's own producer is blanked once it is
// saved. The job says so when the PDF had any of them.
//
// The result is read back before it is handed over: the words that were under a part (drawn ones too) must not be in
// the text of their page any more, and no page may have an annotation, nor the document a form, attachments, scripts or
// an outline. Otherwise the file is refused (error.redaction_leak). What this can't see: text inside the pictures of a
// page with a text layer (a screenshot pasted into a document) unless a part was drawn over it, and text PdfPig can't
// extract (a font without a ToUnicode map), which also means the check can't find it.

using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Redaction;
using Filee.Engines.Magick;
using Filee.Engines.Ocr;
using ImageMagick;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PDFtoImage;
using SkiaSharp;
using PigDocument = UglyToad.PdfPig.PdfDocument;

// PDFtoImage marks its API for the platforms PDFium ships for; Filee only targets desktop platforms, all covered.
#pragma warning disable CA1416

namespace Filee.Engines.Pdf;

internal static partial class PdfRedactor
{
    /// <summary>Resolution a page with something to take out is drawn at.</summary>
    internal const int Dpi = 200;

    /// <summary>JPEG quality of such a page's picture.</summary>
    internal const int PageQuality = 90;

    /// <summary>The document entries that hold what isn't drawn on the pages (forms, attachments, scripts, actions, the outline).</summary>
    private static readonly string[] CatalogExtras = ["/AcroForm", "/Names", "/OpenAction", "/AA", "/Outlines", "/JavaScript", "/Collection"];

    /// <summary>What was done, for the job's notices and the tests.</summary>
    /// <param name="ExtrasRemoved">The PDF had comments, form fields, links, attachments, scripts or an outline.</param>
    /// <param name="TurnedPagesUnsearchable">A turned page was redacted and has no text layer now.</param>
    internal sealed record Report(int PagesRedacted, bool ExtrasRemoved, bool TurnedPagesUnsearchable);

    /// <summary>
    /// Writes a copy of <paramref name="input"/> to <paramref name="output"/> with what is under
    /// <paramref name="redaction"/>'s parts taken out, and without its metadata and the rest above.
    /// </summary>
    public static Report Redact(string input, string output, PdfRedaction redaction, string workDirectory,
        IProgress<double>? progress, CancellationToken ct)
    {
        var bytes = File.ReadAllBytes(input);
        var pages = PdfWords.Read(bytes);
        var byPage = redaction.Areas.Where(a => a.Page >= 0 && a.Page < pages.Count && HideTool.Clamp(a.Area) is not null)
            .GroupBy(a => a.Page).ToDictionary(g => g.Key, g => g.Select(a => HideTool.Clamp(a.Area)!).ToList());
        var scratch = Path.Combine(workDirectory, "clean-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(scratch);
        var options = PdfWords.RenderOptions(Dpi);
        try
        {
            using var source = PdfSharpConverter.Open(input, PdfDocumentOpenMode.Import, ct);
            var extras = CatalogExtras.Any(source.Internals.Catalog.Elements.ContainsKey)
                || source.Pages.Cast<PdfPage>().Any(p => p.Elements.ContainsKey("/Annots") || p.Elements.ContainsKey("/AA"));
            using var writer = new OcrPdfWriter();
            var covered = new Dictionary<int, (HashSet<string> Covered, HashSet<string> Kept)>();
            var turned = false;
            for (var i = 0; i < source.PageCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (!byPage.TryGetValue(i, out var areas))
                {
                    // Before the import: PDFsharp copies what a page refers to, and annotations copied and then cut off
                    // would still be written, their text with them.
                    source.Pages[i].Elements.Remove("/Annots");
                    source.Pages[i].Elements.Remove("/AA");
                    writer.AddImported(source.Pages[i]);
                    continue;
                }
                var picture = Path.Combine(scratch, $"p{i}.png");
                using (var bitmap = Conversion.ToImage(bytes, i, null, options))
                using (var file = File.Create(picture))
                    bitmap.Encode(file, SKEncodedImageFormat.Png, 100);
                var jpeg = Path.Combine(scratch, $"r{i}.jpg");
                double width, height;
                using (var image = new MagickImage(picture))
                {
                    AreaHider.Apply(image, new ImageOptions { HiddenAreas = areas, HideStyle = redaction.Style, HideStrength = HideTool.DefaultStrength });
                    image.Strip();
                    image.Quality = PageQuality;
                    image.Write(jpeg, MagickFormat.Jpeg);
                    width = image.Width * 72.0 / Dpi;
                    height = image.Height * 72.0 / Dpi;
                }
                var words = pages[i];
                var upright = words.Rotation % 360 == 0;
                turned |= !upright && words.HasText;
                var kept = upright ? KeptLines(words.Words, areas) : [];
                writer.AddPage(jpeg, width, height, kept);
                var keptWords = kept.SelectMany(l => l.Words).Select(w => Squeeze(w.Text)).ToHashSet(StringComparer.Ordinal);
                var gone = words.Words.Lines.SelectMany(l => l.Words)
                    .Where(w => !upright || Touches(w.Box, words.Words, areas))
                    .Select(w => Squeeze(w.Text))
                    .Where(t => t.Length >= 3 && !keptWords.Contains(t))
                    .ToHashSet(StringComparer.Ordinal);
                covered[i] = (gone, keptWords);
                progress?.Report(0.9 * (i + 1) / source.PageCount);
            }

            var document = writer.Document;
            PdfSharpConverter.StripMetadata(document);
            foreach (var key in CatalogExtras)
                document.Internals.Catalog.Elements.Remove(key);
            writer.Save(output);
            PdfScrub.BlankProducer(output);
            Verify(output, source.PageCount, covered);
            progress?.Report(1);
            return new Report(byPage.Count, extras, turned);
        }
        finally
        {
            try { Directory.Delete(scratch, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Whether a word's box (in the page's units) touches one of the parts (parts of the page).</summary>
    private static bool Touches(TextBox b, RecognizedPage page, IReadOnlyList<HiddenArea> areas)
    {
        double w = page.Width, h = page.Height;
        return areas.Any(a => b.X < (a.X + a.Width) * w && a.X * w < b.Right && b.Y < (a.Y + a.Height) * h && a.Y * h < b.Bottom);
    }

    /// <summary>The lines with every word that touches a covered part left out, as the invisible text layer takes them.</summary>
    internal static List<OcrLine> KeptLines(RecognizedPage page, IReadOnlyList<HiddenArea> covered)
    {
        var lines = new List<OcrLine>();
        foreach (var line in page.Lines)
        {
            var words = line.Words.Where(w => !Touches(w.Box, page, covered)).ToList();
            if (words.Count == 0)
                continue;
            var box = words.Select(w => w.Box).Aggregate((a, b) => a.Union(b));
            lines.Add(new OcrLine(box.X / page.Width, 1 - box.Bottom / page.Height, box.Width / page.Width, box.Height / page.Height,
                [.. words.Select(w => new OcrWord(w.Text, w.Box.X / page.Width, w.Box.Width / page.Width))]));
        }
        return lines;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    private static string Squeeze(string text) => Space().Replace(text, "");

    /// <summary>
    /// Refuses the file when a word that was under a part can still be extracted from its page, when the page count
    /// changed, or when an annotation, a form, attachments, scripts or an outline are left.
    /// </summary>
    internal static void Verify(string output, int pageCount, IReadOnlyDictionary<int, (HashSet<string> Covered, HashSet<string> Kept)> pages)
    {
        using (var pdf = PigDocument.Open(output))
        {
            if (pdf.NumberOfPages != pageCount)
                throw new ConversionRefusedException("error.redaction_leak", "pages");
            foreach (var (index, (gone, _)) in pages)
            {
                // Whole words, as the page's text layer has them now (a covered "jane" is not "janet", which stayed).
                var page = pdf.GetPage(index + 1);
                var words = page.GetWords().Select(w => Squeeze(w.Text)).ToHashSet(StringComparer.Ordinal);
                var text = Squeeze(page.Text);
                if (gone.FirstOrDefault(word => words.Contains(word) || (word.Length >= 6 && text.Contains(word, StringComparison.Ordinal))) is { } leak)
                    throw new ConversionRefusedException("error.redaction_leak", Masked(leak));
            }
        }
        using var check = PdfSharpConverter.Open(output, PdfDocumentOpenMode.Import);
        if (check.Pages.Cast<PdfPage>().Any(p => p.Elements.ContainsKey("/Annots"))
            || CatalogExtras.Any(check.Internals.Catalog.Elements.ContainsKey))
            throw new ConversionRefusedException("error.redaction_leak", "annotations");
    }

    /// <summary>"ja********": what leaked, without repeating it in a message.</summary>
    private static string Masked(string text) => text.Length > 2 ? text[..2] + new string('*', text.Length - 2) : "**";
}
