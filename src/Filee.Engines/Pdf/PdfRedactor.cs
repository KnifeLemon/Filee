// "Clean" for PDFs: personal and secret information taken out of the pages for good, never only drawn over.
//
// Each page's words come from its text layer (PdfPig); a page without one (a scan) is read with text recognition
// (IOcrProvider). The detectors (and the parts the user drew) say what goes. Every page with something to take out is
// drawn by PDFium as it looks, the places covered in the picture (AreaHider, as Pixelate / blur covers them), and the
// page is written again as that picture with an invisible text layer of only the words that stay (OcrPdfWriter), so
// the page can still be searched but nothing that was covered can be selected, copied or extracted. Pages with nothing
// on them are copied as they are, their text still vector text. The document's information, XMP and outline (whose
// titles could name what was covered) don't come along, and PDFsharp's own producer is blanked once it is saved.
//
// The result is read back before it is handed over: if any text that was covered can still be extracted, the file is
// refused (error.redaction_leak) rather than shipped.

using System.Text;
using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Redaction;
using Filee.Core.Shrink;
using Filee.Engines.Magick;
using Filee.Engines.Ocr;
using ImageMagick;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PDFtoImage;
using SkiaSharp;
using UglyToad.PdfPig.Content;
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

    /// <summary>What was found and done, for the job's notices and the tests.</summary>
    internal sealed record Report(int PagesRedacted, int Hits, int ScansSkipped, IReadOnlyList<string> CoveredTexts);

    /// <summary>One page's words, in points from its crop box's top-left, and whether it had a text layer.</summary>
    private sealed record PageWords(RecognizedPage Page, bool HasText, int Rotation);

    /// <summary>
    /// Writes a copy of <paramref name="input"/> to <paramref name="output"/> with what <paramref name="redaction"/>
    /// asks for taken out and no metadata. <paramref name="ocr"/> reads scans (null: scans are left, and counted).
    /// </summary>
    public static async Task<Report> RedactAsync(string input, string output, PdfRedaction redaction, IOcrProvider? ocr,
        string workDirectory, IProgress<double>? progress, CancellationToken ct)
    {
        var detectors = CleanTool.Detectors(redaction);
        var bytes = await File.ReadAllBytesAsync(input, ct);
        var pages = ReadWords(bytes);
        var plans = new Dictionary<int, List<(HiddenArea Area, string? Text)>>();
        var scansSkipped = 0;
        var scratch = Path.Combine(workDirectory, "clean-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(scratch);
        var rendered = new Dictionary<int, string>();
        var ocrWords = new Dictionary<int, RecognizedPage>();
        var options = new RenderOptions(Dpi: Dpi, WithAnnotations: true, WithFormFill: true, BackgroundColor: SKColors.White);

        try
        {
            for (var i = 0; i < pages.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var words = pages[i];
                var areas = new List<(HiddenArea, string?)>();
                if (!words.HasText || words.Rotation % 360 != 0)
                {
                    // A scan, or a turned page whose text layer isn't where PDFium draws it: read what is drawn.
                    if (redaction.RecognizeScans && ocr is { IsAvailable: true })
                    {
                        var picture = Render(bytes, i, scratch, options);
                        rendered[i] = picture;
                        var read = await ocr.RecognizeAsync(picture, ct);
                        ocrWords[i] = read;
                        areas.AddRange(CleanTool.Suggest(read, detectors, redaction.Style).Select(s => (s.Area, (string?)s.Hit.Text)));
                    }
                    else if (words.HasText)
                    {
                        // Turned, and nothing to read it with: any hit takes the whole page, rather than a box in the wrong place.
                        foreach (var hit in BoxMapper.Map(words.Page, detectors))
                            areas.Add((new HiddenArea { X = 0, Y = 0, Width = 1, Height = 1, Style = HideStyle.Box }, hit.Text));
                    }
                    else
                        scansSkipped++;
                }
                else
                {
                    areas.AddRange(CleanTool.Suggest(words.Page, detectors, redaction.Style).Select(s => (s.Area, (string?)s.Hit.Text)));
                }
                foreach (var drawn in redaction.Areas.Where(a => a.Page == i))
                    if (HideTool.Clamp(drawn.Area) is { } area)
                        areas.Add((area, null));
                if (areas.Count > 0)
                    plans[i] = areas;
                progress?.Report(0.5 * (i + 1) / pages.Count);
            }

            using var source = PdfSharpConverter.Open(input, PdfDocumentOpenMode.Import, ct);
            using var writer = new OcrPdfWriter();
            var covered = new List<string>();
            for (var i = 0; i < source.PageCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (!plans.TryGetValue(i, out var areas))
                {
                    writer.AddImported(source.Pages[i]);
                    continue;
                }
                var picture = rendered.TryGetValue(i, out var made) ? made : Render(bytes, i, scratch, options);
                var hidden = areas.Select(a => a.Area).ToList();
                var jpeg = Path.Combine(scratch, $"r{i}.jpg");
                double width, height;
                using (var image = new MagickImage(picture))
                {
                    AreaHider.Apply(image, new ImageOptions { HiddenAreas = hidden, HideStyle = redaction.Style, HideStrength = HideTool.DefaultStrength });
                    image.Strip();
                    image.Quality = PageQuality;
                    image.Write(jpeg, MagickFormat.Jpeg);
                    width = image.Width * 72.0 / Dpi;
                    height = image.Height * 72.0 / Dpi;
                }
                var kept = ocrWords.TryGetValue(i, out var read) ? read : pages[i].Page;
                writer.AddPage(jpeg, width, height, KeptLines(kept, hidden));
                covered.AddRange(areas.Select(a => a.Text).OfType<string>());
                progress?.Report(0.5 + 0.4 * (i + 1) / source.PageCount);
            }

            PdfSharpConverter.StripMetadata(writer.Document);
            writer.Document.Internals.Catalog.Elements.Remove("/Outlines");
            writer.Save(output);
            PdfScrub.BlankProducer(output);
            Verify(output, covered);
            progress?.Report(1);
            return new Report(plans.Count, plans.Values.Sum(p => p.Count), scansSkipped, covered);
        }
        finally
        {
            try { Directory.Delete(scratch, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string Render(byte[] pdf, int page, string scratch, RenderOptions options)
    {
        var path = Path.Combine(scratch, $"p{page}.png");
        using var bitmap = Conversion.ToImage(pdf, page, null, options);
        using var file = File.Create(path);
        bitmap.Encode(file, SKEncodedImageFormat.Png, 100);
        return path;
    }

    /// <summary>
    /// The words of every page in points from its crop box's top-left corner, lines put together from PdfPig's words by
    /// their baseline.
    /// </summary>
    private static List<PageWords> ReadWords(byte[] bytes)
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

    /// <summary>The lines with every word that touches a covered part left out, as the invisible text layer takes them.</summary>
    internal static List<OcrLine> KeptLines(RecognizedPage page, IReadOnlyList<HiddenArea> covered)
    {
        // Covered parts are parts of the page; the words are in its own units.
        double w = page.Width, h = page.Height;
        bool Touches(TextBox b) => covered.Any(a => b.X < (a.X + a.Width) * w && a.X * w < b.Right && b.Y < (a.Y + a.Height) * h && a.Y * h < b.Bottom);
        var lines = new List<OcrLine>();
        foreach (var line in page.Lines)
        {
            var words = line.Words.Where(w => !Touches(w.Box)).ToList();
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

    /// <summary>Refuses the file when any covered text can still be extracted from it.</summary>
    internal static void Verify(string output, IEnumerable<string> covered)
    {
        var needles = covered.Select(t => Space().Replace(t, "")).Where(t => t.Length >= 4).Distinct().ToList();
        if (needles.Count == 0)
            return;
        using var pdf = PigDocument.Open(output);
        var all = new StringBuilder();
        foreach (var page in pdf.GetPages())
            all.Append(Space().Replace(page.Text, ""));
        var text = all.ToString();
        if (needles.FirstOrDefault(n => text.Contains(n, StringComparison.Ordinal)) is { } leak)
            throw new ConversionRefusedException("error.redaction_leak", leak.Length > 4 ? leak[..2] + new string('*', leak.Length - 2) : "****");
    }

    /// <summary>
    /// "Clean" → shrink for a PDF: searches the resolution (scale of 300 dpi, down to 72) and JPEG quality its pictures
    /// are saved at, and writes the best to <paramref name="output"/>.
    /// </summary>
    internal static SizeSearchResult FitToSize(string input, string output, long target, CancellationToken ct)
    {
        var best = (Bytes: (byte[]?)null, Size: long.MaxValue);
        var smallest = (Bytes: (byte[]?)null, Size: long.MaxValue);
        var options = new SizeSearchOptions { Target = target, MinScale = 72.0 / 300, MaxQuality = 85, ResizeQuality = 60 };
        var result = SizeSearch.Run((quality, scale) =>
        {
            using var document = PdfSharpConverter.OpenForChanges(input, ct);
            PdfCompressor.Compress(document, (int)Math.Round(300 * scale), quality, keepMetadata: false, ct);
            using var stream = new MemoryStream();
            PdfSharpConverter.SaveDated(document, stream, closeStream: false);
            var bytes = stream.ToArray();
            if (bytes.Length <= target && (best.Bytes is null || bytes.Length > best.Size))
                best = (bytes, bytes.Length);
            if (bytes.Length < smallest.Size)
                smallest = (bytes, bytes.Length);
            return bytes.Length;
        }, options, ct);
        File.WriteAllBytes(output, (result.Fits ? best.Bytes : smallest.Bytes)!);
        PdfScrub.BlankProducer(output);
        return result;
    }
}

/// <summary>Takes out what PDFsharp writes about itself on every save.</summary>
internal static class PdfScrub
{
    /// <summary>
    /// Blanks the producer and creator PDFsharp writes on every save (the document information's <c>/Producer</c> and
    /// <c>/Creator</c>, which it fills in when the document has none, and the XMP's <c>pdf:Producer</c> and
    /// <c>xmp:CreatorTool</c>; call it only on a file whose own were dropped) with spaces of the same length, so every offset in the file stays
    /// right. PDFsharp writes neither in a compressed stream.
    /// </summary>
    public static void BlankProducer(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var text = Encoding.Latin1.GetString(bytes);
        var changed = false;
        foreach (var pattern in new[] { @"/Producer\s*\((?<v>(?:\\.|[^\\)])*)\)", @"/Creator\s*\((?<v>(?:\\.|[^\\)])*)\)", @"%(?<v> ?Created with PDFsharp[^\r\n]*)", @"<pdf:Producer>(?<v>[^<]*)</pdf:Producer>", @"<xmp:CreatorTool>(?<v>[^<]*)</xmp:CreatorTool>" })
        {
            foreach (Match m in Regex.Matches(text, pattern))
            {
                var v = m.Groups["v"];
                for (var i = v.Index; i < v.Index + v.Length; i++)
                    bytes[i] = (byte)' ';
                changed |= v.Length > 0;
            }
        }
        if (changed)
            File.WriteAllBytes(path, bytes);
    }
}
