// Renders PDF pages to raster images with PDFium (via PDFtoImage, MIT / PDFium BSD-3): one image per page, one
// multi-page TIFF or GIF, or (PdfOptions.CombinePages) the pages stacked into one tall image. PDFium renders RGB: a
// document drawn in CMYK (a print file, issue #1027) is rendered by Ghostscript instead when the target holds CMYK.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Magick;
using Filee.Engines.Vector;
using ImageMagick;
using PDFtoImage;
using SkiaSharp;

// PDFtoImage marks its API for the platforms PDFium ships for (Windows, macOS, Linux, mobile).
// Filee only targets desktop platforms that are all covered.
#pragma warning disable CA1416

namespace Filee.Engines.Pdf;

/// <summary>PDF → every raster format ImageMagick writes (PNG, JPG, WEBP, TIFF, …, PSD, TGA, PPM).</summary>
public sealed class PdfiumConverter : IConverter, IImageTransformer
{
    private static readonly HashSet<string> MultiPageTargets = ["tiff", "gif", "apng", "mng"];

    /// <summary>
    /// Targets that store CMYK pictures, the ones a print shop takes. Pages drawn in CMYK (<see cref="PdfCmykContent"/>)
    /// are rendered in CMYK for them when Ghostscript is installed; a grayscale preset keeps PDFium's rendering.
    /// </summary>
    private static readonly HashSet<string> CmykTargets = ["jpg", "tiff"];

    /// <summary>Where Ghostscript is, or null; a test sets it to see a PC without it.</summary>
    internal static Func<string?> FindGhostscript { get; set; } = GhostscriptConverter.Locate;

    /// <summary>A tall image beyond this many pixels is scaled down (a 300-page PDF at 300 dpi would need gigabytes).</summary>
    internal const long MaxStackedPixels = 200_000_000;

    public string Id => "pdfium";
    public string DisplayName => "PDFium";

    /// <summary>PDFium is not thread-safe.</summary>
    public int MaxParallelism => 1;

    /// <summary>Renders pages to images, then applies the image options to them.</summary>
    public bool Transforms(string from, string to) => true;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
        ImageEncoder.Writable.Select(target => new ConversionEdge("pdf", target)).ToList();

    public EngineStatus GetStatus() => EngineStatus.Available(version: EngineVersions.Library("PDFtoImage", typeof(Conversion)));

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(async () =>
        {
            var pdf = PdfPreflight.Checked(await File.ReadAllBytesAsync(step.InputPath, cancellationToken), cancellationToken);
            var pageCount = Conversion.GetPageCount(pdf, null);
            var pages = PageRange.Parse(step.Preset.Pdf.PageRange, pageCount);
            var dpi = Math.Clamp(step.Preset.Pdf.RenderDpi, 36, 1200);

            if (CmykTargets.Contains(step.To) && !step.Preset.Image.Grayscale
                && PdfCmykContent.Inspect(step.InputPath, pages) is { UsesCmyk: true } cmyk)
            {
                // A print file that comes out in RGB says so, with the reason: print work shouldn't change colour unseen.
                if (FindGhostscript() is not { } gs)
                {
                    step.Notice?.Invoke("notice.cmyk_needs_ghostscript");
                }
                else
                {
                    var renderProfile = cmyk.OutputProfile ?? cmyk.EmbeddedProfile;
                    IReadOnlyList<string> files = [];
                    try
                    {
                        files = await GhostscriptConverter.RenderCmykAsync(gs, step.InputPath, pages.Count < pageCount ? pages : null, dpi,
                            renderProfile, step.WorkDirectory, cancellationToken, progress is null ? null : new SubProgress(progress, 0, 0.6));
                    }
                    catch (InvalidOperationException)
                    {
                        // Ghostscript fails on some files PDFium renders: those come out in RGB, as before.
                    }
                    if (files.Count == pages.Count)
                    {
                        // Only an output intent profile is written into the picture; an embedded colour-space profile is not.
                        var frames = files.Select(file => ReadCmyk(file, dpi, cmyk.OutputProfile));
                        return Encode(step, pages, dpi, frames, progress is null ? null : new SubProgress(progress, 0.6, 0.4), cancellationToken);
                    }
                    step.Notice?.Invoke("notice.cmyk_render_failed");
                }
            }

            var options = new RenderOptions(Dpi: dpi, WithAnnotations: true, WithFormFill: true, BackgroundColor: SKColors.White);
            var rendered = Conversion.ToImages(pdf, pages, null, options).Select(bitmap => ToMagick(bitmap, dpi));
            return Encode(step, pages, dpi, rendered, progress, cancellationToken);
        }, cancellationToken);

    /// <summary>Applies the image options to the rendered pages and writes them: one file per page, one multi-page file or one tall image.</summary>
    private static List<string> Encode(ConversionStep step, IReadOnlyList<int> pages, int dpi, IEnumerable<IMagickImage<byte>> rendered,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var written = new List<string>();
        var collected = new List<IMagickImage<byte>>();
        var (format, extension) = ImageEncoder.OutputFormat(step.To, step.Preset.Image);
        var stack = step.Preset.Pdf.CombinePages && pages.Count > 1 && !MultiPageTargets.Contains(step.To);
        // A multi-page TIFF is assembled from single-page files on disk, so every rendered page can be let go before the next.
        var streamTiff = step.To == "tiff" && pages.Count > 1;
        List<(string Path, uint Width, uint Height, Density? Density)>? stackPages = stack ? [] : null;
        var tiffPages = new List<string>();
        string? scratch = null;
        var tempIndex = 0;

        string TempPage()
        {
            scratch ??= Path.Combine(step.WorkDirectory, "pdf-pages-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            return Path.Combine(scratch, $"{tempIndex++}.tif");
        }

        // The watermark's logo (#2093), read once for all pages.
        using var logo = step.Preset.Image.Watermark is { } watermark ? Watermarker.Logo.Open(watermark) : null;
        try
        {
            var index = 0;
            foreach (var frame in rendered)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var pageNumber = pages[index] + 1;
                index++;

                if (stack)
                {
                    // Each page turns, then they stack: a turned long image would lie on its side instead.
                    ImageEncoder.Turn(frame, step.Preset.Image);
                    if (step.Preset.Pdf.TrimPageMargins)
                        TrimVertically(frame, dpi);
                    var path = TempPage();
                    var (width, height, density) = (frame.Width, frame.Height, frame.Density);
                    using (frame)
                    {
                        frame.Settings.Compression = CompressionMethod.LZW;
                        frame.Write(path, MagickFormat.Tiff);
                    }
                    stackPages!.Add((path, width, height, density));
                    progress?.Report((double)index / pages.Count * 0.8);
                    continue;
                }
                ImageEncoder.ApplyOptions(frame, step.Preset.Image, step.To, logo);

                if (streamTiff)
                {
                    var path = TempPage();
                    using (frame)
                    {
                        if (frame.Depth > 8)
                            frame.Depth = 8;
                        frame.Write(path, format);
                    }
                    tiffPages.Add(path);
                }
                else if (MultiPageTargets.Contains(step.To))
                {
                    collected.Add(frame); // one multi-page file, written after the loop
                }
                else
                {
                    using (frame)
                    {
                        var path = step.Output.Allocate(extension, pages.Count > 1 ? $"_p{pageNumber}" : null);
                        if (path is not null)
                        {
                            frame.Write(path, format);
                            written.Add(path);
                        }
                    }
                }
                progress?.Report((double)index / pages.Count);
            }

            if (stack)
            {
                var unturned = step.Preset.Image.Clone(); // the pages are turned already
                unturned.Rotation = ImageRotation.None;
                unturned.Flip = ImageFlip.None;
                var pagesOnDisk = stackPages!;
                List<List<int>> parts;
                if (step.Preset.Pdf.SplitTallImage)
                    parts = SplitRuns([.. pagesOnDisk.Select(p => (p.Width, p.Height))], step.To, unturned);
                else
                    parts = [Enumerable.Range(0, pagesOnDisk.Count).ToList()];
                for (var part = 0; part < parts.Count; part++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var run = parts[part];
                    var paths = run.Select(i => pagesOnDisk[i].Path).ToList();
                    var sizes = run.Select(i => (pagesOnDisk[i].Width, pagesOnDisk[i].Height)).ToList();
                    using var tall = StackFiles(sizes, paths, pagesOnDisk[run[0]].Density);
                    ImageEncoder.ApplyOptions(tall, unturned, step.To, logo); // also scales it to fit the format
                    if (step.Output.Allocate(extension, parts.Count > 1 ? $"_{part + 1}" : null) is { } path)
                    {
                        tall.Write(path, format);
                        written.Add(path);
                    }
                }
            }
            else if (streamTiff)
            {
                if (step.Output.Allocate(extension) is { } path)
                {
                    JoinTiff(tiffPages, path, cancellationToken);
                    written.Add(path);
                }
            }
            else if (collected.Count > 0)
            {
                written.AddRange(ImageEncoder.Write(collected, step.To, step.Output, step.Preset.Image));
            }
        }
        finally
        {
            foreach (var frame in collected)
                frame.Dispose();
            if (scratch is not null)
            {
                try { Directory.Delete(scratch, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return written;
    }

    /// <summary>Writes the single-page TIFFs into one file, falling back to ImageMagick for a page TiffJoiner cannot move.</summary>
    private static void JoinTiff(IReadOnlyList<string> pages, string path, CancellationToken cancellationToken)
    {
        try
        {
            TiffJoiner.Join(pages, path, cancellationToken);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidDataException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var collection = new MagickImageCollection();
            foreach (var page in pages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                collection.Add(new MagickImage(page));
            }
            collection.Write(path, MagickFormat.Tiff);
        }
    }

    /// <summary>
    /// The pages one under another, centred on a white strip as wide as the widest page. Scaled down when larger than
    /// <see cref="MaxStackedPixels"/>; <see cref="ImageEncoder.ApplyOptions"/> then fits it to what the format stores
    /// (JPEG 65,500 px, WebP 16,383 px).
    /// </summary>
    internal static IMagickImage<byte> Stack(IReadOnlyList<IMagickImage<byte>> pages)
    {
        var sizes = pages.Select(p => (p.Width, p.Height)).ToList();
        return StackImages(sizes, i => pages[i].Clone(), pages[0].Density);
    }

    /// <summary>The same stack as <see cref="Stack"/>, reading each page from its file as it is composited.</summary>
    private static IMagickImage<byte> StackFiles(IReadOnlyList<(uint Width, uint Height)> sizes, IReadOnlyList<string> paths, Density? density) =>
        StackImages(sizes, i => new MagickImage(paths[i]), density);

    /// <summary>Builds the tall image by compositing one page at a time, so only the finished picture is held in memory.</summary>
    private static IMagickImage<byte> StackImages(IReadOnlyList<(uint Width, uint Height)> sizes, Func<int, IMagickImage<byte>> load, Density? density)
    {
        double width = sizes.Max(s => (double)s.Width);
        double height = sizes.Sum(s => (double)s.Height);
        var scale = Math.Min(1, Math.Sqrt(MaxStackedPixels / (width * height)));
        var stripWidth = (uint)Math.Max(1, Math.Floor(width * scale));
        var stripHeight = (uint)sizes.Sum(s => (long)(scale < 1 ? Math.Max(1, Math.Floor(s.Height * scale)) : s.Height));
        var tall = load(0);
        try
        {
            if (scale < 1)
                tall.Resize((uint)Math.Max(1, Math.Floor(tall.Width * scale)), (uint)Math.Max(1, Math.Floor(tall.Height * scale)));
            tall.BackgroundColor = MagickColors.White;
            tall.Extent(stripWidth, tall.Height, Gravity.North);
            var y = (int)tall.Height;
            if (tall.Height < stripHeight)
                tall.Extent(stripWidth, stripHeight, Gravity.North);
            for (var i = 1; i < sizes.Count; i++)
            {
                using var page = load(i);
                if (scale < 1)
                    page.Resize((uint)Math.Max(1, Math.Floor(page.Width * scale)), (uint)Math.Max(1, Math.Floor(page.Height * scale)));
                page.BackgroundColor = MagickColors.White;
                page.Extent(stripWidth, page.Height, Gravity.North);
                tall.Composite(page, 0, y, CompositeOperator.Over);
                y += (int)page.Height;
            }
            if ((uint)y != tall.Height)
            {
                tall.Crop(new MagickGeometry(0, 0, stripWidth, (uint)y));
                tall.ResetPage();
            }
            if (density is not null)
                tall.Density = density;
            return tall;
        }
        catch
        {
            tall.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Pages in runs short enough for one image of the format after the preset's resize (issue #50: a 44-page
    /// certificate at 1200 px wide is 74,673 px tall, more than a JPG holds). Runs break between pages; a single page
    /// taller than the format is a run of its own and is scaled down.
    /// </summary>
    internal static List<IReadOnlyList<IMagickImage<byte>>> Split(IReadOnlyList<IMagickImage<byte>> pages, string target, ImageOptions options)
    {
        var runs = SplitRuns([.. pages.Select(p => (p.Width, p.Height))], target, options);
        return runs.Select(run => (IReadOnlyList<IMagickImage<byte>>)run.Select(i => pages[i]).ToList()).ToList();
    }

    private static List<List<int>> SplitRuns(IReadOnlyList<(uint Width, uint Height)> sizes, string target, ImageOptions options)
    {
        double width = sizes.Max(s => (double)s.Width);
        double height = sizes.Sum(s => (double)s.Height);
        var scale = ImageEncoder.ResizeScale(width, height, options) * Math.Min(1, Math.Sqrt(MaxStackedPixels / (width * height)));
        var limit = ImageEncoder.MaxSide(target) / scale;
        var parts = new List<List<int>>();
        var run = new List<int>();
        double runHeight = 0;
        for (var i = 0; i < sizes.Count; i++)
        {
            if (run.Count > 0 && runHeight + sizes[i].Height > limit)
            {
                parts.Add(run);
                run = [];
                runHeight = 0;
            }
            run.Add(i);
            runHeight += sizes[i].Height;
        }
        parts.Add(run);
        return parts;
    }

    /// <summary>
    /// Cuts the blank rows above and below a page's content, keeping about 4 mm so text does not touch the next page.
    /// A blank page shrinks to that margin.
    /// </summary>
    internal static void TrimVertically(IMagickImage<byte> page, int dpi)
    {
        var margin = Math.Max(4, dpi / 6);
        uint top, bottom;
        using (var probe = page.Clone())
        {
            probe.ColorFuzz = new Percentage(8); // scanned pages are not pure white
            var box = probe.BoundingBox;
            if (box is null || box.Width == 0 || box.Height == 0 || box.Height >= page.Height)
            {
                if (box is not null && box.Height >= page.Height)
                    return;
                top = 0;
                bottom = (uint)Math.Min(page.Height, margin * 2);
            }
            else
            {
                top = (uint)Math.Max(0, box.Y - margin);
                bottom = (uint)Math.Min(page.Height, box.Y + box.Height + margin);
            }
        }
        page.Crop(new MagickGeometry(0, (int)top, page.Width, bottom - top));
        page.ResetPage();
    }

    /// <summary>
    /// One page Ghostscript rendered. Its TIFF carries Ghostscript's default CMYK profile, which isn't the document's:
    /// the picture carries the output intent's profile or none (untagged CMYK keeps its numbers, and the print shop
    /// applies its own).
    /// </summary>
    private static MagickImage ReadCmyk(string file, int dpi, byte[]? profile)
    {
        var image = new MagickImage(file);
        image.RemoveProfile("icc");
        if (profile is not null)
            image.SetProfile(new ColorProfile(profile));
        image.Density = new Density(dpi, dpi, DensityUnit.PixelsPerInch);
        return image;
    }

    private static MagickImage ToMagick(SKBitmap bitmap, int dpi)
    {
        using (bitmap)
        using (var data = bitmap.Encode(SKEncodedImageFormat.Png, 100))
        {
            var image = new MagickImage(data.ToArray());
            image.Density = new Density(dpi, dpi, DensityUnit.PixelsPerInch);
            return image;
        }
    }

    private sealed class SubProgress(IProgress<double> parent, double start, double length) : IProgress<double>
    {
        public void Report(double value) => parent.Report(start + length * value);
    }
}
