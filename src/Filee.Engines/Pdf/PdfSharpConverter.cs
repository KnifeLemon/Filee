// Builds PDFs from images, splits / extracts PDF pages, merges PDFs, makes PDFs smaller (PDFsharp, MIT; the
// compression itself is in PdfCompressor, with Ghostscript as an optional second try) and removes their metadata.
// It also finishes every PDF a job writes with a watermark, page numbers or a password (PdfFinishing).

using System.Globalization;
using System.Runtime.ExceptionServices;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Magick;
using Filee.Engines.Vector;
using ImageMagick;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Pdf;

/// <summary>Image → PDF, PDF → PDF (split / page range / compression) and PDF merging.</summary>
public sealed class PdfSharpConverter : IConverter, IPdfMerger, IPdfFinisher, IImageTransformer
{
    private const double PointsPerInch = 72.0;
    private const double MaxPdfSidePoints = 14400;
    private const int MaxRasterSide = 65_535;

    /// <summary>JPEG quality of a rasterized page that holds photos or a scan.</summary>
    private const int RasterJpegQuality = 90;

    /// <summary>Encoded page pictures "Rasterize PDF" holds at most: PDFsharp keeps them all in memory until it saves.</summary>
    private const long MaxRasterBytes = 1L << 30;
    private const double MillimetresPerInch = 25.4;

    public string Id => "pdfsharp";
    public string DisplayName => "PDFsharp";
    public int MaxParallelism => 0;

    /// <summary>Images into a PDF are turned first; a PDF to a PDF (split, extract) is copied page by page, as is.</summary>
    public bool Transforms(string from, string to) => from != "pdf";

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        .. ImageEncoder.Sources.Select(source => new ConversionEdge(source, "pdf")),
        new("pdf", "pdf"),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available(version: EngineVersions.Library("PDFsharp", typeof(PdfDocument)));

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        step.From == "pdf" && step.Preset.Pdf.Rasterize ? RasterizeThenConvertAsync(step, progress, cancellationToken)
        : step.From == "pdf" && step.Preset.Pdf.Flatten ? FlattenThenConvertAsync(step, progress, cancellationToken)
        : GrayOrConvert(step, progress, cancellationToken);

    /// <summary>The size a page shows: its crop box (the media box when it has none), turned by /Rotate.</summary>
    private static (double Width, double Height) VisibleSize(PdfPage page)
    {
        var box = page.Elements.ContainsKey("/CropBox") ? page.CropBox : page.MediaBox;
        return page.Rotate is 90 or 270 ? (box.Height, box.Width) : (box.Width, box.Height);
    }

    /// <summary>
    /// "Rasterize PDF" (#2417): PDFium draws each page, with the annotations and form fields as the page shows them,
    /// into one picture; the pictures become the pages of a new PDF at the page's own size. The text layer, the
    /// annotations and the form fields aren't carried over, so the output is image-only. Not protection: OCR reads the
    /// pictures again. The preset's other options (page range, splitting, sheets, grayscale, compression) then run on
    /// that PDF as on any other; "Flatten" has nothing left to do.
    /// </summary>
    // PDFtoImage annotates its calls for mobile platforms only; PDFium renders on the desktop platforms Filee runs on,
    // as PdfiumConverter does.
#pragma warning disable CA1416
    private static async Task<IReadOnlyList<string>> RasterizeThenConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken ct)
    {
        // A PDF locked with a password keeps its clear message: PDFium would only give an error number.
        using (Open(step.InputPath, PdfDocumentOpenMode.Import, ct))
        {
        }
        var pdf = PdfPreflight.Checked(await File.ReadAllBytesAsync(step.InputPath, ct), ct);
        var dpi = Math.Clamp(step.Preset.Pdf.RenderDpi, 36, 1200);
        using var source = Open(step.InputPath, PdfDocumentOpenMode.Import, ct);
        // Only the pages asked for are drawn. Split files are numbered by page, so there the range is left to the splitting.
        var preset = step.Preset.Clone();
        preset.Pdf.Rasterize = preset.Pdf.Flatten = false;
        var pages = PageRange.Parse(preset.Pdf.SplitPages ? "" : preset.Pdf.PageRange, source.PageCount);
        if (!preset.Pdf.SplitPages)
            preset.Pdf.PageRange = "";
        using var document = new PdfDocument();
        DrawPages(document, source, pdf, pages, dpi, EncodeRasterPage, progress is null ? null : new Part(progress, 0, 0.9), ct);
        var raster = Path.Combine(step.WorkDirectory, "raster-" + Guid.NewGuid().ToString("N")[..8] + ".pdf");
        SaveDated(document, raster);
        return await GrayOrConvert(step with { InputPath = raster, Preset = preset }, progress is null ? null : new Part(progress, 0.9, 0.1), ct);
    }

    /// <summary>
    /// Draws <paramref name="pages"/> of <paramref name="source"/> (<paramref name="pdf"/> is the same file) into
    /// <paramref name="document"/>, each as one picture at the page's own size: "Rasterize PDF", and the
    /// <see cref="PdfCompression.Pages"/> level of "Compress PDF" (#2405).
    /// </summary>
    private static void DrawPages(PdfDocument document, PdfDocument source, byte[] pdf, IReadOnlyList<int> pages, int dpi,
        Func<SkiaSharp.SKBitmap, MemoryStream> encode, IProgress<double>? progress, CancellationToken ct)
    {
        // Every page's size is checked before a single picture is rendered. Pages are drawn one at a time, so their
        // number isn't limited here; what their pictures take together is, below.
        foreach (var index in pages)
        {
            var (width, height) = VisibleSize(source.Pages[index]);
            if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0
                || width > MaxPdfSidePoints || height > MaxPdfSidePoints)
                throw new InvalidDataException($"A page of this PDF is too large to rasterize ({width:0.##} x {height:0.##} points).");
            var pixelsWide = width * dpi / PointsPerInch;
            var pixelsHigh = height * dpi / PointsPerInch;
            if (pixelsWide > MaxRasterSide || pixelsHigh > MaxRasterSide)
                throw new InvalidDataException($"A page of this PDF is too large to rasterize at {dpi} DPI ({pixelsWide:0} x {pixelsHigh:0} pixels).");
            if ((long)Math.Ceiling(pixelsWide) * (long)Math.Ceiling(pixelsHigh) > PaintNet.MaxPixels)
                throw new InvalidDataException($"A page of this PDF has too many pixels to rasterize at {dpi} DPI ({pixelsWide:0} x {pixelsHigh:0}).");
        }

        var options = new PDFtoImage.RenderOptions(Dpi: dpi, WithAnnotations: true, WithFormFill: true, BackgroundColor: SkiaSharp.SKColors.White);
        var number = 0;
        var held = 0L;
        ct.ThrowIfCancellationRequested();
        foreach (var bitmap in PDFtoImage.Conversion.ToImages(pdf, pages, null, options))
        {
            // The page's picture is disposed even when the cancellation below throws: it is owned before it is used.
            using (bitmap)
            {
                ct.ThrowIfCancellationRequested();
                if (number >= pages.Count)
                    throw new InvalidDataException("The PDF renderer returned more pages than were asked for.");
                var target = document.AddPage();
                var (width, height) = VisibleSize(source.Pages[pages[number]]);
                target.Width = XUnit.FromPoint(width);
                target.Height = XUnit.FromPoint(height);
                using var stream = encode(bitmap);
                held += stream.Length;
                if (held > MaxRasterBytes)
                    throw new InvalidDataException($"The pages of this PDF are too large to rasterize together at {dpi} DPI. Choose a lower DPI or a page range.");
                using var ximage = XImage.FromStream(stream);
                using var gfx = XGraphics.FromPdfPage(target);
                gfx.DrawImage(ximage, new XRect(0, 0, width, height));
            }
            number++;
            progress?.Report((double)number / pages.Count);
        }
        // A short run of pages is a failure, not a smaller document: nothing is saved unless every page was drawn.
        if (number != pages.Count)
            throw new InvalidDataException($"The PDF renderer returned {number} of the {pages.Count} pages to rasterize.");
        ct.ThrowIfCancellationRequested();
    }
#pragma warning restore CA1416

    /// <summary>
    /// A rasterized page as a picture for the PDF: lossless, or a high-quality JPEG when that is less than half the size,
    /// as it is for photos and scans (text and drawings are smaller lossless, and stay sharp).
    /// </summary>
    private static MemoryStream EncodeRasterPage(SkiaSharp.SKBitmap bitmap)
    {
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        using var jpeg = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, RasterJpegQuality);
        var stream = new MemoryStream();
        (jpeg.Size < png.Size / 2 ? jpeg : png).SaveTo(stream);
        stream.Position = 0;
        return stream;
    }

    /// <summary>
    /// The PDF at <paramref name="path"/> with each page as one JPEG, not saved yet: the <see cref="PdfCompression.Pages"/>
    /// level, also for its estimate.
    /// </summary>
    /// <param name="keepMetadata">Its title, author, subject and keywords come along.</param>
    internal static PdfDocument PagesAsPictures(string path, bool keepMetadata, CancellationToken ct)
    {
        var (dpi, quality) = PdfCompressor.Settings(PdfCompression.Pages);
        var pdf = PdfPreflight.Checked(File.ReadAllBytes(path), ct);
        using var source = Open(path, PdfDocumentOpenMode.Import, ct);
        var document = new PdfDocument();
        try
        {
            DrawPages(document, source, pdf, [.. Enumerable.Range(0, source.PageCount)], dpi, bitmap => EncodeJpegPage(bitmap, quality), null, ct);
            if (keepMetadata)
            {
                var (from, to) = (source.Info, document.Info);
                (to.Title, to.Author, to.Subject, to.Keywords) = (from.Title, from.Author, from.Subject, from.Keywords);
            }
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    /// <summary>A page as a JPEG, for the <see cref="PdfCompression.Pages"/> level.</summary>
    private static MemoryStream EncodeJpegPage(SkiaSharp.SKBitmap bitmap, int quality)
    {
        using var jpeg = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, quality);
        var stream = new MemoryStream();
        jpeg.SaveTo(stream);
        stream.Position = 0;
        return stream;
    }

    private static Task<IReadOnlyList<string>> GrayOrConvert(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        step.From == "pdf" && step.Preset.Image.Grayscale ? GrayThenConvertAsync(step, progress, cancellationToken)
        : Convert(step, progress, cancellationToken);

    /// <summary>
    /// "Flatten" (#2140): PDFium draws the annotations and form fields into the pages first, and every other PDF option
    /// (gray, pages, compression) then works on that flat file.
    /// </summary>
    private static async Task<IReadOnlyList<string>> FlattenThenConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken ct)
    {
        // A PDF locked with a password keeps its clear message: PDFium would only give an error number.
        using (Open(step.InputPath, PdfDocumentOpenMode.Import, ct))
        {
        }
        var flat = Path.Combine(step.WorkDirectory, "flat-" + Guid.NewGuid().ToString("N")[..8] + ".pdf");
        await Task.Run(() =>
        {
            PdfFlattener.Flatten(step.InputPath, flat, ct);
            DropFormFields(flat, ct);
        }, ct);
        return await GrayOrConvert(step with { InputPath = flat }, progress, ct);
    }

    /// <summary>PDFium leaves the form's list of fields behind, with nothing left on the pages to fill in.</summary>
    private static void DropFormFields(string path, CancellationToken ct)
    {
        using (var look = Open(path, PdfDocumentOpenMode.Import, ct))
        {
            if (!look.Internals.Catalog.Elements.ContainsKey("/AcroForm"))
                return;
        }
        using var document = OpenForChanges(path, ct);
        document.Internals.Catalog.Elements.Remove("/AcroForm");
        SaveDated(document, path);
    }

    /// <summary>
    /// "Grayscale" on a PDF (#1930): Ghostscript rewrites the whole file in gray first, text, vectors and annotations kept
    /// as they are, and every PDF option (sheets, metadata, pages, compression) then works on that gray file. Without
    /// Ghostscript the file fails instead of being copied in colour.
    /// </summary>
    private static async Task<IReadOnlyList<string>> GrayThenConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken ct)
    {
        // A PDF locked with a password keeps its clear message: Ghostscript would only say it failed (exit 1).
        using (Open(step.InputPath, PdfDocumentOpenMode.Import, ct))
        {
        }
        var gs = GhostscriptConverter.Locate() ?? throw new ConversionRefusedException("error.grayscale_needs_ghostscript");
        var gray = Path.Combine(step.WorkDirectory, "gray-" + Guid.NewGuid().ToString("N")[..8] + ".pdf");
        // The gray pass is most of the work: it reports the first 80 %, the PDF options the rest.
        await GhostscriptConverter.GrayPdfAsync(gs, step.InputPath, gray, step.WorkDirectory, ct,
            progress is null ? null : new Part(progress, 0, 0.8));
        GrayNoteColours(gray, ct);
        return await Convert(step with { InputPath = gray }, progress is null ? null : new Part(progress, 0.8, 0.2), ct);
    }

    /// <summary>
    /// pdfwrite grays what annotations draw, but may keep their /C and /IC colours in RGB, which a viewer uses for the
    /// note's icon and its list: they become the same gray.
    /// </summary>
    private static void GrayNoteColours(string path, CancellationToken ct)
    {
        using var document = Open(path, PdfDocumentOpenMode.Modify, ct);
        var changed = false;
        foreach (var page in document.Pages)
        {
            for (var i = 0; i < page.Annotations.Count; i++)
            {
                var note = page.Annotations[i];
                foreach (var key in new[] { "/C", "/IC" })
                {
                    if (note.Elements.GetArray(key) is not { Elements.Count: 3 } rgb)
                        continue;
                    var gray = 0.299 * rgb.Elements.GetReal(0) + 0.587 * rgb.Elements.GetReal(1) + 0.114 * rgb.Elements.GetReal(2);
                    note.Elements[key] = new PdfArray(document, new PdfReal(Math.Round(gray, 4)));
                    changed = true;
                }
            }
        }
        if (changed)
            SaveDated(document, path);
    }

    /// <summary>Reports a step's progress as the part <paramref name="start"/> … start + share of the whole.</summary>
    private sealed class Part(IProgress<double> whole, double start, double share) : IProgress<double>
    {
        public void Report(double value) => whole.Report(start + Math.Clamp(value, 0, 1) * share);
    }

    private static Task<IReadOnlyList<string>> Convert(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        step.From != "pdf" ? Task.Run(() => ImageToPdf(step, progress, cancellationToken), cancellationToken)
        : step.Preset.Pdf.MakesSheets ? Task.Run(() => Sheets(step, progress, cancellationToken), cancellationToken)
        // "Clean up PDF" too (#2091): the whole document, so its form fields and bookmarks are still there to be cleaned
        // in the finishing, not left behind as when pages are copied.
        : step.Preset.Pdf is { Compression: PdfCompression.None, SplitPages: false, PageRange: "" } and ({ RemoveMetadata: true } or { CleanUp: true })
            ? Task.Run(() => WithoutMetadata(step, progress, cancellationToken), cancellationToken)
        : step.Preset.Pdf.Compression == PdfCompression.None ? Task.Run(() => SplitOrExtract(step, progress, cancellationToken), cancellationToken)
        : Task.Run(() => CompressAsync(step, progress, cancellationToken), cancellationToken);

    /// <summary>Watermark, page numbers and password (PdfFinishing).</summary>
    public int CountPages(string path, PdfOptions options)
    {
        using var source = Open(path, PdfDocumentOpenMode.Import);
        if (options.MakesSheets)
            return PdfSheets.Count(PageRange.Ordered(options.PageRange, source.PageCount).Count, options);
        return options.SplitPages
            ? PageGroups.Of(options.PageRange, source.PageCount, options).Sum(group => group.Count)
            : PageRange.Ordered(options.PageRange, source.PageCount).Count;
    }

    public Task FinishAsync(string path, PdfOptions options, string fileName, CancellationToken cancellationToken) =>
        Task.Run(() => PdfFinishing.Finish(path, options, fileName, cancellationToken), cancellationToken);

    /// <summary>Imports PDFs and their supported structure, optionally fitting every page to one paper.</summary>
    public Task MergeAsync(IReadOnlyList<PdfMergeInput> inputs, string outputPath, bool sourceBookmarks,
        Core.Conversion.PdfMergePaper? paper, CancellationToken cancellationToken) =>
        Task.Run(() => Merge(inputs, outputPath, sourceBookmarks, paper, cancellationToken), cancellationToken);

    internal static void Merge(IReadOnlyList<PdfMergeInput> inputs, string outputPath, bool sourceBookmarks,
        Core.Conversion.PdfMergePaper? paper, CancellationToken ct, PdfMergeStructure.Limits? limits = null)
    {
        using var output = new PdfDocument();
        var structure = new PdfMergeStructure(output, limits ?? new());
        (double Width, double Height)? target = null;
        var pageNumber = 0;
        // The page labels of two passes of a scanner ("1, 2, 3" twice) mean nothing once their pages take turns.
        var interleave = inputs.Any(input => input.Backs);
        foreach (var input in inputs)
        {
            ct.ThrowIfCancellationRequested();
            using var source = Open(input.PdfPath, PdfDocumentOpenMode.Import, ct);
            var fronts = output.PageCount;
            if (input.Backs && source.PageCount != fronts)
                throw new Core.Conversion.ConversionRefusedException("error.interleave_page_counts", $"{fronts} / {source.PageCount}");
            var pages = new Dictionary<PdfObjectID, PdfPage>();
            var normalizer = paper is null ? null : new PdfMergePaperFitter(output, limits?.Paper ?? new(), limits?.AppearanceLength ?? 4096);
            normalizer?.CollectAnnotations(source);
            var transforms = normalizer is null ? null : new Dictionary<PdfObjectID, PdfMergePaperFitter.Transform>();
            var occurrences = normalizer is null ? null : new List<(PdfPage Source, PdfPage Imported, PdfMergePaperFitter.Transform Transform)>();
            PdfPage? firstPage = null;
            PdfPage? lastPage = null;
            var index = 0;
            foreach (var page in source.Pages)
            {
                PdfMergePaperFitter.Transform? transform = null;
                if (normalizer is not null)
                {
                    var geometry = normalizer.Snapshot(page);
                    target ??= PdfMergePaperFitter.Target(geometry, paper!.Value);
                    transform = PdfMergePaperFitter.Fit(geometry, target.Value);
                    transforms![page.Reference!.ObjectID] = transform;
                }
                var imported = output.AddPage(page);
                if (!interleave)
                    structure.Label(source, index++, ct);
                firstPage ??= imported;
                lastPage = imported;
                pages[page.Reference!.ObjectID] = imported;
                if (transform is not null)
                    occurrences!.Add((page, imported, transform));
            }
            structure.Carry(source, pages, ct, sourceBookmarks ? input.SourceName : null, firstPage, transforms);
            structure.Attachments(source, ct);
            if (normalizer is not null)
            {
                foreach (var (original, imported, transform) in occurrences!)
                {
                    limits?.Paper?.BeforePage?.Invoke(++pageNumber);
                    ct.ThrowIfCancellationRequested();
                    normalizer.Normalize(original, imported, transform);
                    normalizer.Annotations(original, imported, transform);
                }
            }
            if (input.BlankPageAfter && lastPage is not null)
            {
                ct.ThrowIfCancellationRequested();
                var blank = output.AddPage();
                blank.MediaBox = lastPage.EffectiveCropBoxReadOnly;
                blank.Rotate = lastPage.Rotate;
                structure.BlankPageLabel();
            }
            // The last page scanned is the back of the first sheet.
            for (var sheet = 0; input.Backs && sheet < fronts; sheet++)
                output.Pages.MovePage(output.PageCount - 1, 2 * sheet + 1);
        }
        structure.Write(ct);
        SaveDated(output, outputPath);
    }

    /// <summary>Places every frame of an image (TIFF pages, ...) on its own PDF page.</summary>
    private static IReadOnlyList<string> ImageToPdf(ConversionStep step, IProgress<double>? progress, CancellationToken ct)
    {
        var options = step.Preset.Image;
        // CALS raster → PDF embeds the raw CCITT Group 4 stream directly unless the preset edits the picture.
        if (step.From == "cal" && Cals.KeptAsItIs(options))
            return CalsPictures.WritePdf(step, progress, ct);
        var pdfOptions = step.Preset.Pdf;
        using var images = ImageReader.Read(step.InputPath, step.From, step.Preset, ct);
        var frames = ImageEncoder.SelectFrames(images, AvifSequence.SourceFormat(step.From, step.InputPath), "pdf");

        using var document = new PdfDocument();
        // The watermark's logo (#2093), read once for all pages.
        using var logo = options.Watermark is { } watermark ? Watermarker.Logo.Open(watermark) : null;
        for (var i = 0; i < frames.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var frame = frames[i];
            var dpi = frame.Density.Units == DensityUnit.PixelsPerInch && frame.Density.X > 0 ? frame.Density.X
                : frame.Density.Units == DensityUnit.PixelsPerCentimeter && frame.Density.X > 0 ? frame.Density.X * 2.54
                : 96.0;

            // A marked video frame's time and note, drawn under it as outlines (#1205); read before its text is
            // dropped.
            var facts = options.FrameCaption is { } && pdfOptions.PageSize != PdfPageSize.FitImage
                ? FrameTags.FromText(frame.GetAttribute(FrameTags.Key)) : null;

            // "pdf" as target: resize / grayscale / metadata apply, no format-specific encoding settings.
            ImageEncoder.ApplyOptions(frame, options, "pdf", logo);

            var imageWidthPt = frame.Width / dpi * PointsPerInch;
            var imageHeightPt = frame.Height / dpi * PointsPerInch;
            var page = document.AddPage();
            var (pageWidth, pageHeight) = PageSize(pdfOptions.PageSize, imageWidthPt > imageHeightPt);
            if (pdfOptions.PageSize == PdfPageSize.FitImage)
                (pageWidth, pageHeight) = (imageWidthPt, imageHeightPt);
            page.Width = XUnit.FromPoint(pageWidth);
            page.Height = XUnit.FromPoint(pageHeight);

            // Fit the image inside the page margins, keeping its aspect ratio, centred.
            var margin = pdfOptions.PageSize == PdfPageSize.FitImage ? 0 : pdfOptions.MarginMm / MillimetresPerInch * PointsPerInch;
            var boxWidth = pageWidth - 2 * margin;
            var boxHeight = pageHeight - 2 * margin;
            var scale = Math.Min(boxWidth / imageWidthPt, boxHeight / imageHeightPt);
            var drawWidth = imageWidthPt * scale;
            var drawHeight = imageHeightPt * scale;

            var box = new XRect(margin + (boxWidth - drawWidth) / 2, margin + (boxHeight - drawHeight) / 2, drawWidth, drawHeight);
            FramePage.Layout? caption = null;
            if (facts is not null)
            {
                caption = FramePage.Place(new XRect(margin, margin, boxWidth, boxHeight - FramePage.FooterRoom), imageWidthPt, imageHeightPt,
                    facts, options.FrameCaption!);
                box = caption.Picture;
            }
            if (CmykPictures.Keeps(frame))
            {
                // Print work keeps its colours: CMYK (and its profile) in the PDF too (#1027).
                CmykPictures.Place(document, page, frame, asJpeg: IsLossyPhoto(step.From), JpegQuality(options), box);
            }
            else
            {
                using var stream = EncodeForPdf(frame, step.From, options, pdfOptions);
                using var ximage = XImage.FromStream(stream);
                using var gfx = XGraphics.FromPdfPage(page);
                gfx.DrawImage(ximage, box);
            }
            if (caption is not null)
            {
                using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
                FramePage.Draw(gfx, caption, options.FrameVideo ?? facts!.VideoName, pageWidth, pageHeight, margin);
            }

            progress?.Report((i + 1.0) / frames.Count);
        }

        var path = step.Output.Allocate("pdf");
        if (path is null)
            return [];
        SaveDated(document, path);
        return [path];
    }

    /// <summary>
    /// Saves <paramref name="document"/> with its dates in the Gregorian calendar, as the PDF format wants them.
    /// PDFsharp writes them in the thread's calendar: under a regional format with another calendar (Umm al-Qura, Thai
    /// Buddhist, Persian) the file got that calendar's year as a Gregorian one (1448 in Saudi Arabia in 2026), and a
    /// save threw where a date is outside that calendar: such a year from an earlier save, or the year 1 PDFsharp
    /// writes for a PDF without a creation date, under Saudi Arabia's and Iran's calendars.
    /// </summary>
    internal static void SaveDated(PdfDocument document, string path) => InvariantDates(() => document.Save(path));

    /// <inheritdoc cref="SaveDated(PdfDocument, string)"/>
    internal static void SaveDated(PdfDocument document, Stream stream, bool closeStream) =>
        InvariantDates(() => document.Save(stream, closeStream));

    private static void InvariantDates(Action save)
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            save();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    /// <summary>"Pages per sheet" (PdfSheets): the pages of the range, several to a sheet, in one new PDF.</summary>
    private static IReadOnlyList<string> Sheets(ConversionStep step, IProgress<double>? progress, CancellationToken ct)
    {
        var output = step.Output.Allocate("pdf");
        if (output is null)
            return [];
        PdfSheets.Write(step.InputPath, output, step.Preset.Pdf, progress, ct);
        return [output];
    }

    /// <summary>
    /// "Remove metadata": the whole PDF, opened for changes so links, bookmarks and form fields stay, without its
    /// document information (title, author, subject, keywords, creator, dates) and XMP packets.
    /// </summary>
    private static IReadOnlyList<string> WithoutMetadata(ConversionStep step, IProgress<double>? progress, CancellationToken ct)
    {
        using var document = OpenForChanges(step.InputPath, ct, out var unlocked);
        // A PDF locked against changes can only be copied page by page, without its lock (#2091): said, not silent.
        if (unlocked && step.Preset.Pdf.CleanUp)
            step.Notice?.Invoke("notice.pdf_clean_unlocked");
        ct.ThrowIfCancellationRequested();
        StripMetadata(document);
        progress?.Report(0.5);
        var output = step.Output.Allocate("pdf");
        if (output is null)
            return [];
        SaveDated(document, output);
        // PDFsharp names itself as producer (and creator) on every save: the copy shouldn't say what made it either.
        PdfScrub.BlankProducer(output);
        return [output];
    }

    /// <summary>
    /// Drops the document information and every XMP packet (document, pages, pictures, forms) and the private data of
    /// the apps that made the file. PDFsharp writes a new XMP packet with only its own name and, as there is no
    /// creation date left, the year 1 for its dates.
    /// </summary>
    internal static void StripMetadata(PdfDocument document)
    {
        foreach (var key in document.Info.Elements.Keys.ToList())
            document.Info.Elements.Remove(key);
        document.Internals.Catalog.Elements.Remove("/Metadata");
        document.Internals.Catalog.Elements.Remove("/PieceInfo");
        foreach (var page in document.Pages)
            page.Elements.Remove("/PieceInfo");
        foreach (var item in document.Internals.GetAllObjects())
        {
            if (item is PdfDictionary dictionary && dictionary.Elements.ContainsKey("/Metadata"))
                dictionary.Elements.Remove("/Metadata");
        }
    }

    /// <summary>
    /// PDF → PDF: split into single pages or groups of pages (PageGroups), extract a range, or rotate the complete
    /// document in place.
    /// </summary>
    private static IReadOnlyList<string> SplitOrExtract(ConversionStep step, IProgress<double>? progress, CancellationToken ct)
    {
        using var source = Open(step.InputPath, PdfDocumentOpenMode.Import, ct);
        var written = new List<string>();

        if (step.Preset.Pdf.SplitPages)
        {
            var groups = PageGroups.Of(step.Preset.Pdf.PageRange, source.PageCount, step.Preset.Pdf);
            var suffixes = PageGroups.Suffixes(groups);
            for (var i = 0; i < groups.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                using var part = new PdfDocument();
                foreach (var index in groups[i])
                    Rotate(part.AddPage(source.Pages[index]), step.Preset.Pdf.Rotation);
                var path = step.Output.Allocate("pdf", suffixes[i]);
                if (path is null)
                    continue;
                SaveDated(part, path);
                written.Add(path);
                progress?.Report((i + 1.0) / groups.Count);
            }
            return written;
        }

        var pages = PageRange.Ordered(step.Preset.Pdf.PageRange, source.PageCount); // one document: "reverse" counts
        if (pages.SequenceEqual(Enumerable.Range(0, source.PageCount)))
        {
            var complete = step.Output.Allocate("pdf");
            if (complete is null)
                return [];
            ct.ThrowIfCancellationRequested();
            var degrees = RotationDegrees(step.Preset.Pdf.Rotation);
            if (degrees == 0)
                CopyWritable(step.InputPath, complete);
            else
                PdfPageTools.RotateAll(step.InputPath, complete, degrees, ct);
            progress?.Report(1);
            return [complete];
        }

        using var extract = new PdfDocument();
        foreach (var index in pages)
            Rotate(extract.AddPage(source.Pages[index]), step.Preset.Pdf.Rotation);
        var output = step.Output.Allocate("pdf");
        if (output is null)
            return [];
        SaveDated(extract, output);
        return [output];
    }

    private static void Rotate(PdfPage page, PdfRotation rotation)
    {
        var degrees = RotationDegrees(rotation);
        if (degrees != 0)
            page.Rotate = ((page.Rotate + degrees) % 360 + 360) % 360;
    }

    private static int RotationDegrees(PdfRotation rotation) =>
        rotation switch
        {
            PdfRotation.Left90 => -90,
            PdfRotation.Right90 => 90,
            PdfRotation.Rotate180 => 180,
            _ => 0,
        };

    /// <summary>
    /// PDF → a smaller PDF (<see cref="PdfOptions.Compression"/>), also with a page range or split into files: the whole
    /// file keeps everything (bookmarks, form fields, links, metadata) and is compressed as it is; selected pages are
    /// copied into new PDFs first, as without compression. Each result is the smallest of the built-in compression and,
    /// when the preset asks for it and it is installed, Ghostscript's; when neither is smaller than the pages as they
    /// were, those are written unchanged and the file gets a notice.
    /// </summary>
    private static async Task<IReadOnlyList<string>> CompressAsync(ConversionStep step, IProgress<double>? progress, CancellationToken ct)
    {
        var options = step.Preset.Pdf;
        var scratch = Path.Combine(step.WorkDirectory, "compress-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(scratch);

        // The PDFs to compress: the file itself, or its selected pages copied into new PDFs.
        var parts = new List<(string Plain, string? Suffix)>();
        using (var source = Open(step.InputPath, PdfDocumentOpenMode.Import, ct))
        {
            // A split reads the range itself (PageGroups.Of); the pages decide whether the file itself can be compressed.
            var pages = options.SplitPages ? [] : PageRange.Ordered(options.PageRange, source.PageCount);
            if (options.SplitPages)
            {
                var groups = PageGroups.Of(options.PageRange, source.PageCount, options);
                var suffixes = PageGroups.Suffixes(groups);
                for (var i = 0; i < groups.Count; i++)
                {
                    using var part = new PdfDocument();
                    foreach (var index in groups[i])
                        Rotate(part.AddPage(source.Pages[index]), options.Rotation);
                    var path = Path.Combine(scratch, $"part-{i + 1}.pdf");
                    SaveDated(part, path);
                    parts.Add((path, suffixes[i]));
                }
            }
            else if (pages.SequenceEqual(Enumerable.Range(0, source.PageCount)))
            {
                if (options.Rotation == PdfRotation.None)
                {
                    parts.Add((step.InputPath, null));
                }
                else
                {
                    var path = Path.Combine(scratch, "rotated.pdf");
                    PdfPageTools.RotateAll(step.InputPath, path, RotationDegrees(options.Rotation), ct);
                    parts.Add((path, null));
                }
            }
            else
            {
                using var extract = new PdfDocument();
                foreach (var index in pages)
                    Rotate(extract.AddPage(source.Pages[index]), options.Rotation);
                var path = Path.Combine(scratch, "pages.pdf");
                SaveDated(extract, path);
                parts.Add((path, null));
            }
        }

        var gs = options.CompressWithGhostscript ? GhostscriptConverter.Locate() : null;
        var written = new List<string>();
        var anySmaller = false;
        for (var i = 0; i < parts.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var output = step.Output.Allocate("pdf", parts[i].Suffix);
            if (output is null)
                continue;
            anySmaller |= await CompressFileAsync(parts[i].Plain, output, step.Preset, gs, scratch, ct);
            written.Add(output);
            progress?.Report((i + 1.0) / parts.Count);
        }
        if (written.Count > 0 && !anySmaller)
            step.Notice?.Invoke("notice.pdf_not_smaller");
        return written;
    }

    /// <summary>Writes the smallest of <paramref name="plain"/> and its compressed versions to <paramref name="output"/>.</summary>
    /// <returns>True when a compressed version was smaller.</returns>
    private static async Task<bool> CompressFileAsync(string plain, string output, Preset preset, string? gs, string scratch, CancellationToken ct)
    {
        var level = preset.Pdf.Compression;
        var candidates = new List<string>();
        Exception? failure = null;
        var builtIn = Path.Combine(scratch, Guid.NewGuid().ToString("N")[..8] + "-filee.pdf");
        try
        {
            using var document = level == PdfCompression.Pages ? PagesAsPictures(plain, preset.Image.KeepMetadata, ct) : OpenForChanges(plain, ct);
            if (level != PdfCompression.Pages)
                PdfCompressor.Compress(document, level, preset.Image.KeepMetadata, ct);
            SaveDated(document, builtIn);
            candidates.Add(builtIn);
        }
        catch (Exception ex) when (gs is not null && ex is not OperationCanceledException)
        {
            failure = ex; // Ghostscript may still manage
        }

        if (gs is not null)
        {
            var rewritten = Path.Combine(scratch, Guid.NewGuid().ToString("N")[..8] + "-gs.pdf");
            try
            {
                await GhostscriptConverter.CompressPdfAsync(gs, plain, rewritten, level, scratch, ct);
                candidates.Add(rewritten);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && candidates.Count > 0)
            {
                // The built-in result stands.
            }
            catch (Exception) when (failure is not null)
            {
                throw failure;
            }
        }

        var original = new FileInfo(plain).Length;
        var best = candidates.Select(path => new FileInfo(path)).MinBy(file => file.Length);
        if (best is not null && best.Length < original)
        {
            CopyWritable(best.FullName, output);
            return true;
        }
        CopyWritable(plain, output);
        return false;
    }

    /// <summary>
    /// Opens a PDF to change it. One locked only against changes (it opens without a password) has its pages copied
    /// into a new PDF instead, as when pages are split or extracted: bookmarks and form fields stay behind then.
    /// </summary>
    internal static PdfDocument OpenForChanges(string path, CancellationToken cancellationToken = default) =>
        OpenForChanges(path, cancellationToken, out _);

    /// <inheritdoc cref="OpenForChanges(string, CancellationToken)"/>
    /// <param name="unlocked">The PDF was locked against changes, so its pages were copied into a new one without the lock.</param>
    internal static PdfDocument OpenForChanges(string path, CancellationToken cancellationToken, out bool unlocked)
    {
        unlocked = false;
        try
        {
            return OpenTolerant(path, PdfDocumentOpenMode.Modify, cancellationToken, out _);
        }
        catch (PdfReaderException ex) when (ex.Message.Contains("owner password", StringComparison.OrdinalIgnoreCase))
        {
            unlocked = true;
            using var source = Open(path, PdfDocumentOpenMode.Import, cancellationToken);
            var copy = new PdfDocument();
            foreach (var page in source.Pages)
                copy.AddPage(page);
            return copy;
        }
        catch (PdfReaderException ex) when (ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            throw PdfDocumentReader.PasswordProtected();
        }
    }

    /// <summary>Copies a PDF without passing a source's read-only attribute to the generated output.</summary>
    internal static void CopyWritable(string source, string destination)
    {
        File.Copy(source, destination, overwrite: true);
        File.SetAttributes(destination, File.GetAttributes(destination) & ~FileAttributes.ReadOnly);
    }

    /// <summary>
    /// Opens a PDF. A file PDFsharp reads is opened as it is; one it refuses gets one mended try (<see cref="PdfRepair"/>,
    /// issue #1175), and when that does not help either the original error is thrown. The file on disk is never changed.
    /// <paramref name="mended"/> is the mended file when that was needed (else null), for code that reads the file a
    /// second time (PDFsharp's XPdfForm) and must read the mended bytes, not the file.
    /// </summary>
    private static PdfDocument OpenTolerant(string path, PdfDocumentOpenMode mode, CancellationToken cancellationToken, out byte[]? mended)
    {
        mended = null;
        PdfPreflight.Check(path, cancellationToken);
        try
        {
            return Settle(PdfReader.Open(path, mode), mode, () => File.OpenRead(path), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException
            && !ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            if (PdfRepair.RepairFile(path, cancellationToken) is not { } repaired)
                throw;
            // The mend blanks surplus ">>", which can leave what follows nested deeper: checked again.
            PdfPreflight.Check(repaired, cancellationToken);
            try
            {
                var document = Settle(PdfReader.Open(new MemoryStream(repaired), mode), mode, () => new MemoryStream(repaired), cancellationToken);
                mended = repaired;
                return document;
            }
            catch (Exception)
            {
                ExceptionDispatchInfo.Capture(ex).Throw(); // the original message is the useful one
                throw;
            }
        }
    }

    /// <summary>What an opened PDF needs before it is used: its palettes as in the file, and no references to nothing.</summary>
    private static PdfDocument Settle(PdfDocument document, PdfDocumentOpenMode mode, Func<Stream> file, CancellationToken cancellationToken)
    {
        using (var pdf = file())
            PdfPaletteMarks.Restore(document, PdfPaletteMarks.Find(pdf, cancellationToken));
        return DropDanglingReferences(document, mode);
    }

    /// <summary>
    /// Takes annotation and form-field references to objects the file does not have (or to its own xref stream, as e-invoice
    /// generators write them, #2406) out of a PDF opened to import from: PDFsharp throws KeyNotFoundException on them.
    /// </summary>
    private static PdfDocument DropDanglingReferences(PdfDocument document, PdfDocumentOpenMode mode)
    {
        if (mode != PdfDocumentOpenMode.Import)
            return document;
        static bool Dangling(PdfItem item) => item is PdfReference reference
            && (reference.Value is null || (reference.Value as PdfDictionary)?.Elements.GetName("/Type") == "/XRef");
        static PdfItem? Resolve(PdfItem? item) => item is PdfReference reference ? reference.Value : item;
        static void Prune(PdfItem? holder)
        {
            if (Resolve(holder) is PdfArray array)
                for (var i = array.Elements.Count - 1; i >= 0; i--)
                    if (Dangling(array.Elements[i]))
                        array.Elements.RemoveAt(i);
        }
        foreach (var page in document.Pages)
            Prune(page.Elements["/Annots"]);
        if (Resolve(document.Internals.Catalog.Elements["/AcroForm"]) is PdfDictionary acroForm)
            Prune(acroForm.Elements["/Fields"]);
        return document;
    }

    /// <summary>Opens a PDF; a password-protected one fails with the message the other PDF conversions give.</summary>
    internal static PdfDocument Open(string path, PdfDocumentOpenMode mode, CancellationToken cancellationToken = default) =>
        Open(path, mode, out _, cancellationToken);

    /// <summary>As above; <paramref name="mended"/> is the mended bytes of a file PDFsharp refused as it was, else null.</summary>
    internal static PdfDocument Open(string path, PdfDocumentOpenMode mode, out byte[]? mended, CancellationToken cancellationToken = default)
    {
        try
        {
            return OpenTolerant(path, mode, cancellationToken, out mended);
        }
        catch (PdfReaderException ex) when (ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            throw PdfDocumentReader.PasswordProtected();
        }
    }

    /// <summary>
    /// Encodes a frame for embedding. Lossy photos (<see cref="IsLossyPhoto"/>) go in as JPEG (no generational loss
    /// beyond one re-encode at high quality); everything else, and any frame with transparency, losslessly as PNG.
    /// </summary>
    private static MemoryStream EncodeForPdf(IMagickImage<byte> frame, string sourceFormat, ImageOptions options, PdfOptions pdf)
    {
        // PDFsharp takes grey and RGB pictures; CMYK ones are placed by CmykPictures, this is only a safety net (#1055).
        PdfPictures.ToRgb(frame);
        var stream = new MemoryStream();
        if (options.CleanScan == CleanScanMode.BlackAndWhite)
        {
            // "Clean scan" (#1512): a 1-bit BMP, which PDFsharp keeps at 1 bit (its PNG reader takes 8 bits only).
            frame.ColorType = ColorType.Bilevel;
            frame.Write(stream, MagickFormat.Bmp3);
        }
        else if (options.CleanScan != CleanScanMode.Off)
        {
            // Colour and grey pages as JPEG at the preset's quality, whatever the photo was saved as.
            frame.Quality = (uint)Math.Clamp(options.Quality, 1, 100);
            frame.Write(stream, MagickFormat.Jpeg);
        }
        else if (IsLossyPhoto(sourceFormat) && !frame.HasAlpha)
        {
            frame.Quality = JpegQuality(options);
            frame.Write(stream, MagickFormat.Jpeg);
        }
        else if (pdf.JpegAboveWidth is { } above && frame.Width > above && !frame.HasAlpha)
        {
            // Asked for (the export of marked video frames, #1205): wide pictures as a high-quality JPEG, four to five
            // times smaller than lossless.
            frame.Quality = JpegAboveQuality;
            frame.Write(stream, MagickFormat.Jpeg);
        }
        else
        {
            PdfPictures.WritePng(frame, stream);
        }
        stream.Position = 0;
        return stream;
    }

    /// <summary>The quality of a picture put in a PDF as JPEG for <see cref="PdfOptions.JpegAboveWidth"/>.</summary>
    private const uint JpegAboveQuality = 92;

    /// <summary>
    /// A source already stored lossily as a photo: JPEG, and HEIC (the format id "heic" also covers .heif and .hif).
    /// Its frames go into the PDF as JPEG when they have no transparency; stored losslessly they would look no better
    /// and make the PDF many times larger (#1873). AVIF and WebP can be lossless, so they stay PNG.
    /// </summary>
    internal static bool IsLossyPhoto(string sourceFormat) => sourceFormat is "jpg" or "heic";

    /// <summary>A lossy photo goes into the PDF as JPEG again, at the preset's quality but never below 85.</summary>
    private static uint JpegQuality(ImageOptions options) => (uint)Math.Clamp(Math.Max(options.Quality, 85), 1, 100);

    private static (double Width, double Height) PageSize(PdfPageSize size, bool landscape)
    {
        var (w, h) = size switch
        {
            PdfPageSize.Letter => (612.0, 792.0),
            _ => (595.28, 841.89), // A4
        };
        return landscape ? (h, w) : (w, h);
    }
}
