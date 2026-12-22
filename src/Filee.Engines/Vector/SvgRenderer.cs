// Loads SVG/SVGZ with Svg.Skia (MIT) and draws it with SkiaSharp: onto PDF pages as real vector graphics, or onto
// a bitmap for raster targets.

using System.IO.Compression;
using Filee.Core.Presets;
using ImageMagick;
using SkiaSharp;
using Svg;
using Svg.Model;
using Svg.Skia;

namespace Filee.Engines.Vector;

/// <summary>SVG → PDF and SVG → bitmap.</summary>
internal static class SvgRenderer
{
    /// <summary>CSS pixels per inch: SVG user units are CSS pixels.</summary>
    public const float CssDpi = 96f;

    /// <summary>Small drawings (icons) are rendered at least this large on the long edge.</summary>
    public const int MinimumLongEdge = 1024;

    /// <summary>Upper bounds for rendered bitmaps, so a huge drawing doesn't exhaust memory.</summary>
    private const int MaximumLongEdge = 16384;
    private const long MaximumPixels = 100_000_000;

    private static readonly SvgParameters SafeParameters = new(
        null, null, null,
        new SvgDocumentLoadOptions { ExternalResources = SvgExternalResourcePolicy.SameOrigin });

    static SvgRenderer()
    {
        // An SVG may reference images, other SVGs, fonts and XML entities by URL. SafeParameters (Svg.Skia's SameOrigin
        // policy) keeps them inside the drawing's folder and its subfolders: ../, absolute and UNC paths and web URLs
        // are rejected, also for <use>, nested SVG images and @font-face, which ExternalType.Local alone didn't stop.
        // Converting a file must not read unrelated local files or fetch anything (tracking pixels, slow servers).
        SvgDocument.ResolveExternalImages = ExternalType.Local;
        SvgDocument.ResolveExternalElements = ExternalType.Local;
        SvgDocument.ResolveExternalXmlEntites = ExternalType.None;
    }

    /// <summary>A loaded drawing. Dispose it after drawing.</summary>
    public sealed class Drawing(SKSvg svg, SKPicture picture, SKRect bounds) : IDisposable
    {
        /// <summary>The loaded document (its model is replayed for PDF output).</summary>
        public SKSvg Svg { get; } = svg;

        /// <summary>The drawing as a Skia picture, in CSS pixels.</summary>
        public SKPicture Picture { get; } = picture;

        /// <summary>The SVG viewport (width/height or viewBox) in CSS pixels.</summary>
        public SKRect Bounds { get; } = bounds;

        public void Dispose() => Svg.Dispose();
    }

    /// <summary>Loads an SVG or SVGZ (gzip) file.</summary>
    /// <exception cref="InvalidDataException">The file is not a drawable SVG.</exception>
    public static Drawing Load(string path) => LoadBytes(ReadSvgBytes(path), path);

    /// <summary>Loads an SVG from raw UTF-8 bytes, resolving any same-origin references against <paramref name="virtualPath"/>.</summary>
    /// <exception cref="InvalidDataException">The data is not a drawable SVG.</exception>
    public static Drawing LoadBytes(byte[] bytes, string virtualPath)
    {
        var svg = new SKSvg();
        svg.Settings.EnableJavaScript = false;
        svg.Settings.EnableExternalJavaScript = false;
        SKPicture? picture;
        var uri = new Uri(Path.GetFullPath(virtualPath));
        try
        {
            picture = Parse(svg, bytes, uri);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && SvgXmlRepair.FixAmpersands(bytes) is { } repaired)
        {
            // "A & B" or &nbsp; in the text (common in generated SVGs): read it again with those escaped.
            try
            {
                picture = Parse(svg, repaired, uri);
            }
            catch (Exception retry) when (retry is not OutOfMemoryException)
            {
                svg.Dispose();
                throw new InvalidDataException("The SVG file could not be read: " + ex.Message, ex);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            svg.Dispose();
            throw new InvalidDataException("The SVG file could not be read: " + ex.Message, ex);
        }
        var bounds = picture?.CullRect ?? SKRect.Empty;
        if (picture is null || bounds.Width <= 0 || bounds.Height <= 0 || float.IsInfinity(bounds.Width) || float.IsInfinity(bounds.Height))
        {
            svg.Dispose();
            throw new InvalidDataException("The SVG file has no drawable content or no size.");
        }
        return new Drawing(svg, picture, bounds);
    }

    private static SKPicture? Parse(SKSvg svg, byte[] bytes, Uri baseUri)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        return svg.Load(stream, SafeParameters, baseUri);
    }

    /// <summary>The file's SVG text as bytes: SVGZ (or a gzipped .svg) is decompressed.</summary>
    public static byte[] ReadSvgBytes(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (!IsGzip(bytes))
            return bytes;
        using var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
        using var plain = new MemoryStream();
        gzip.CopyTo(plain);
        return plain.ToArray();
    }

    /// <summary>True when the data starts with the gzip magic number.</summary>
    public static bool IsGzip(ReadOnlySpan<byte> data) => data.Length >= 2 && data[0] == 0x1F && data[1] == 0x8B;

    /// <summary>
    /// Writes a one-page PDF the size of the drawing. Paths, gradients and text stay vector (text as glyph outlines,
    /// see <see cref="OutlinedTextPlayback"/>); only effects PDF can't express (filters such as blur) are rasterized at
    /// 300 dpi.
    /// </summary>
    public static void WritePdf(Drawing drawing, string output, string title, bool pdfA) =>
        WritePdf([drawing], output, title, pdfA);

    /// <summary>
    /// Writes a multi-page vector PDF with one page per drawing in <paramref name="drawings"/>, written via a sibling
    /// temp file so a failure never overwrites an existing file.
    /// </summary>
    public static void WritePdf(IReadOnlyList<Drawing> drawings, string output, string title, bool pdfA)
    {
        if (drawings.Count == 0)
            throw new InvalidOperationException("No pages to write to PDF.");

        const float pointsPerPixel = 72f / CssDpi;
        var metadata = SKDocumentPdfMetadata.Default;
        metadata.Title = title;
        metadata.Creator = "Filee";
        metadata.Producer = "Filee (Skia PDF)";
        metadata.Creation = DateTime.Now;
        metadata.Modified = DateTime.Now;
        metadata.RasterDpi = 300;
        metadata.EncodingQuality = 95;
        metadata.PdfA = pdfA;

        var directory = Path.GetDirectoryName(Path.GetFullPath(output))!;
        var temp = Path.Combine(directory, $".{Path.GetFileName(output)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var document = SKDocument.CreatePdf(stream, metadata))
            {
                foreach (var drawing in drawings)
                {
                    var canvas = document.BeginPage(drawing.Bounds.Width * pointsPerPixel, drawing.Bounds.Height * pointsPerPixel);
                    canvas.Scale(pointsPerPixel);
                    canvas.Translate(-drawing.Bounds.Left, -drawing.Bounds.Top);
                    if (drawing.Svg.Model is { } model)
                    {
                        using var playback = new OutlinedTextPlayback(drawing.Svg.SkiaModel);
                        playback.Draw(model, canvas);
                    }
                    else
                    {
                        canvas.DrawPicture(drawing.Picture);
                    }
                    document.EndPage();
                }
                document.Close();
            }
            if (new FileInfo(temp).Length == 0)
                throw new InvalidOperationException("Skia could not write the PDF.");
            File.Move(temp, output, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>
    /// Scale from CSS pixels to output pixels. Vector drawings are rendered at the size they end up at: at the preset's
    /// render DPI, at least <see cref="MinimumLongEdge"/> on the long edge, or exactly at the preset's resize target.
    /// </summary>
    public static float RasterScale(SKRect bounds, ImageOptions image, PdfOptions pdf)
    {
        var longEdge = Math.Max(bounds.Width, bounds.Height);
        var dpi = Math.Clamp(pdf.RenderDpi, 36, 1200);
        var scale = Math.Max(dpi / CssDpi, MinimumLongEdge / longEdge);
        // Same guard as ImageEncoder.ApplyOptions: a size of 0 or below from a hand-edited file is not a size.
        if (image.CustomSize is { Width: > 0, Height: > 0 } custom)
        {
            // Render at the size the custom resize asks for, so the box is not reached by stretching a default-size
            // bitmap, which comes out soft. With the lock, at the fit-inside scale; without, at the larger side's
            // scale, so the stretch that follows only ever shrinks the other side. A box that is a maximum (#1270) keeps
            // the usual render size and only brings a larger one down into the box: a drawing has no size of its own
            // in pixels, the usual one stands in for it.
            var fit = Math.Min(custom.ClampedWidth / bounds.Width, custom.ClampedHeight / bounds.Height);
            scale = custom.LockAspect
                ? custom.ShrinkOnly ? Math.Min(scale, fit) : fit
                : Math.Max(custom.ClampedWidth / bounds.Width, custom.ClampedHeight / bounds.Height);
        }
        else if (image.ClampedMinShortEdge is { } minShortEdge)
        {
            // The usual render size, or larger where that leaves the shorter edge under the minimum: drawn at that
            // size instead of enlarging a default-size bitmap afterwards, which comes out soft (issue #652).
            scale = Math.Max(scale, minShortEdge / Math.Min(bounds.Width, bounds.Height));
        }
        else switch (image.Resize)
            {
                case ResizeMode.LongEdge when image.LongEdge > 0:
                    scale = image.LongEdge / longEdge;
                    break;
                case ResizeMode.Percent when image.ResizePercent is > 0 and not 100:
                    scale *= image.ResizePercent / 100f;
                    break;
            }
        var limit = Math.Min(MaximumLongEdge / longEdge, MathF.Sqrt(MaximumPixels / (bounds.Width * bounds.Height)));
        return Math.Max(Math.Min(scale, limit), 1e-3f);
    }

    /// <summary>Renders the drawing on a transparent bitmap and hands it to ImageMagick for encoding.</summary>
    public static MagickImage Rasterize(Drawing drawing, float scale) => Rasterize(drawing.Picture, drawing.Bounds, scale);

    /// <summary>Renders a picture recorded in CSS pixels (the part in <paramref name="bounds"/>), as <see cref="Rasterize(Drawing, float)"/>.</summary>
    public static MagickImage Rasterize(SKPicture picture, SKRect bounds, float scale)
    {
        var width = Math.Max(1, (int)Math.Ceiling(bounds.Width * scale));
        var height = Math.Max(1, (int)Math.Ceiling(bounds.Height * scale));
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(scale);
            canvas.Translate(-bounds.Left, -bounds.Top);
            canvas.DrawPicture(picture);
        }
        return ToMagick(bitmap, CssDpi * scale);
    }

    /// <summary>A bitmap Skia drew (premultiplied RGBA) as an ImageMagick image of <paramref name="dpi"/>.</summary>
    public static MagickImage ToMagick(SKBitmap bitmap, float dpi)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        // Skia draws premultiplied; ImageMagick expects straight alpha.
        using var straight = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        using (var source = bitmap.PeekPixels())
        using (var target = straight.PeekPixels())
        {
            if (!source.ReadPixels(target))
                throw new InvalidOperationException("Could not read the rendered drawing.");
        }
        var pixels = straight.GetPixelSpan().ToArray();

        var image = new MagickImage();
        image.ReadPixels(pixels, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.RGBA));
        image.Density = new Density(dpi, dpi, DensityUnit.PixelsPerInch);
        return image;
    }
}
