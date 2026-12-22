// EMF → WMF and WMF → EMF without LibreOffice: the records of one metafile are played by its player (EmfPlayer,
// WmfPlayer) into GdiPlayer, which hands every drawing to this class instead of a canvas, and it goes into the other
// format's writer (EmfWriter, WmfWriter) as what it is.
//
// - Fills in a solid colour, lines (as pens where the transform keeps their form, else as the outline they cover),
//   gradient rectangles and clip regions stay vector drawing; text stays text in the font the record names, each
//   character where the record puts it (MetafileWriter.Text says what goes as outlines); bitmaps keep their pixels. A
//   one-pixel bitmap stretched over an area, which is how GDI fills translucently, is a fill.
// - A mask ANDed in and the picture ORed (or XORed) over it, the way GDI draws a picture with transparent parts, is one
//   picture with alpha.
// - Hatched and pattern brushes, gradient triangles and blits through a brush go as pictures of what they draw, at
//   288 dpi.
// - Raster operations that depend on what is under them (XOR pens, inverting, other ANDs and ORs) have no form of their
//   own in a drawing made of layers: the page is drawn beside the file as a bitmap, and such an operation is written as
//   a picture of the page after it, over the area it touches. The page is only drawn for files that need it (the records
//   are played a second time then).
//
// Coordinates: the players draw in device units; the writers take points from the picture frame's corner.
//
// Hostile input: the reader's limits (MetafileLimits) hold for the records played, the same limits for the records and
// bytes written (every picture made here counts its bytes). WMF has no clip paths, so its writer cuts shapes with path
// operations: rectangles are cut in linear time; past ClipPoints points of a clip and a shape together, or
// MaxClipWork in all, a drawing goes as a picture instead.

using Filee.Engines.Rendering;
using SkiaSharp;

namespace Filee.Engines.Metafiles;

/// <summary>Writes what a <see cref="GdiPlayer"/> draws as another metafile.</summary>
internal sealed class MetafileReplay : IDisposable
{
    /// <summary>Pixels per point of the pictures made here (288 dpi).</summary>
    private const float PixelsPerPoint = 4;

    /// <summary>Pixels of one of those pictures at most: a page of patterns at 200 dpi.</summary>
    private const long MaxPicturePixels = 4_000_000;

    /// <summary>Pixels of the page drawn beside the file at most.</summary>
    private const long MaxPagePixels = 16_000_000;

    /// <summary>Points of a clip region and what it cuts, together, that the WMF writer's path operations take.</summary>
    private const int ClipPoints = 100;

    /// <summary>The squares of those points, added up over the file.</summary>
    private const long MaxClipWork = 1_000_000;

    private readonly MetafileWriter _writer;
    private readonly bool _wmf;

    /// <summary>Device units → points of the page.</summary>
    private readonly SKMatrix _toPage;

    /// <summary>Points per device unit.</summary>
    private readonly float _unit;

    private readonly SKRect _pageBox;

    /// <summary>The page and a twentieth of its size around it.</summary>
    private readonly SKRect _reach;

    /// <summary>The page as it is drawn so far; null unless the file needs it.</summary>
    private readonly SKBitmap? _page;
    private readonly SKCanvas? _canvas;
    private readonly float _scale;

    private long _clipWork;

    /// <summary>The clip the writer has now (as GdiPlayer gave it, device units) and in points.</summary>
    private SKPath? _clip, _clipPage;

    /// <summary>A mask ANDed in whose picture may be the next drawing.</summary>
    private (SKBitmap Mask, SKMatrix Place, SKRect Area, SKPath? Clip)? _mask;

    private MetafileReplay(MetafileWriter writer, SKRect frame, float pointsPerUnit, bool withPage)
    {
        _writer = writer;
        _wmf = writer is WmfWriter;
        _unit = pointsPerUnit;
        _toPage = SKMatrix.CreateScale(pointsPerUnit, pointsPerUnit).PreConcat(SKMatrix.CreateTranslation(-frame.Left, -frame.Top));
        _pageBox = new SKRect(0, 0, writer.Width, writer.Height);
        _reach = SKRect.Inflate(_pageBox, writer.Width / 20, writer.Height / 20);
        if (!withPage)
            return;
        _scale = (float)Math.Min(PixelsPerPoint, Math.Sqrt(MaxPagePixels / Math.Max(1e-6, (double)writer.Width * writer.Height)));
        _page = new SKBitmap(new SKImageInfo(Math.Max(1, (int)Math.Ceiling(writer.Width * _scale)), Math.Max(1, (int)Math.Ceiling(writer.Height * _scale)),
            SKColorType.Rgba8888, SKAlphaType.Premul));
        _canvas = new SKCanvas(_page);
        _canvas.Clear(SKColors.Transparent);
    }

    /// <summary>An operation needed the page drawn beside the file; what was written is of no use.</summary>
    private bool NeedsPage { get; set; }

    /// <summary>The metafile <paramref name="data"/> as the other format, or as it is when it is one of <paramref name="format"/>.</summary>
    /// <exception cref="InvalidDataException">The file is not a metafile or is damaged.</exception>
    /// <exception cref="NotSupportedException">The file is EMF+ only (no EMF records to play).</exception>
    /// <exception cref="Core.Conversion.ConversionRefusedException">The file passes one of <paramref name="limits"/>.</exception>
    public static byte[] Convert(byte[] data, MetafileFormat format, MetafileLimits? limits = null, CancellationToken cancellationToken = default)
    {
        limits ??= MetafileLimits.Default;
        if (Metafile.Detect(data) == format)
            return data;
        return Write(data, format, withPage: false, limits, cancellationToken) ?? Write(data, format, withPage: true, limits, cancellationToken)!;
    }

    private static byte[]? Write(byte[] data, MetafileFormat format, bool withPage, MetafileLimits limits, CancellationToken cancellationToken)
    {
        byte[]? written = null;
        Metafile.Play(data, limits, cancellationToken, (frame, pointsPerUnit, play) =>
        {
            var (width, height) = (frame.Width * pointsPerUnit, frame.Height * pointsPerUnit);
            MetafileWriter writer = format == MetafileFormat.Wmf ? new WmfWriter(width, height, limits) : new EmfWriter(width, height, limits);
            using var replay = new MetafileReplay(writer, frame, pointsPerUnit, withPage);
            // Nothing is drawn on this canvas; the player only asks for one.
            using var recorder = new SKPictureRecorder();
            play(recorder.BeginRecording(new SKRect(0, 0, 1, 1)), replay);
            replay.Flush();
            replay.Clip(null);
            if (!replay.NeedsPage)
                written = writer.ToArray();
        });
        return written;
    }

    public void Dispose()
    {
        _mask?.Mask.Dispose();
        _clipPage?.Dispose();
        _canvas?.Dispose();
        _page?.Dispose();
    }

    // ───────────────────────── Drawing ─────────────────────────

    /// <summary>One drawing of the player.</summary>
    /// <param name="draw">Draws it on a canvas, in the coordinates <paramref name="matrix"/> maps to device units.</param>
    /// <param name="bounds">What it covers, in those coordinates.</param>
    /// <param name="clip">The clip region in device units; null for none.</param>
    /// <param name="blends">It depends on what is under it.</param>
    /// <param name="write">Writes it as vector drawing, given its coordinates → points; null when only a picture of it can be written.</param>
    /// <param name="points">Points of its outlines.</param>
    public void Draw(Action<SKCanvas> draw, SKMatrix matrix, SKRect bounds, SKPath? clip, bool blends, Action<SKMatrix>? write, int points)
    {
        if (NeedsPage)
            return;
        Flush();
        var page = _toPage.PreConcat(matrix);
        if (Visible(page.MapRect(bounds), clip) is not { } area)
            return;
        OnPage(draw, page, clip);
        if (blends)
            Blended(area, clip);
        else if (write is not null && Clip(clip, page.MapRect(bounds), points))
            write(page);
        else
            Pictured(draw, page, area, clip);
    }

    /// <summary>The part of <paramref name="area"/> (points) that shows; null for nothing.</summary>
    private SKRect? Visible(SKRect area, SKPath? clip)
    {
        if (!(float.IsFinite(area.Left) && float.IsFinite(area.Top) && float.IsFinite(area.Right) && float.IsFinite(area.Bottom)))
            area = _pageBox;
        // A line across or down covers something too.
        area.Inflate(_unit, _unit);
        area = SKRect.Intersect(area, _pageBox);
        if (clip is not null)
            area = SKRect.Intersect(area, _toPage.MapRect(clip.Bounds));
        return area.Width > 0 && area.Height > 0 ? area : null;
    }

    private void OnPage(Action<SKCanvas> draw, SKMatrix page, SKPath? clip)
    {
        if (_canvas is null)
            return;
        _canvas.Save();
        _canvas.Scale(_scale);
        On(_canvas, draw, page, clip);
        _canvas.Restore();
    }

    /// <summary>Draws on a canvas in points.</summary>
    private void On(SKCanvas canvas, Action<SKCanvas> draw, SKMatrix page, SKPath? clip)
    {
        if (clip is not null)
        {
            using var region = InPoints(clip);
            canvas.ClipPath(region, SKClipOperation.Intersect, antialias: true);
        }
        canvas.Concat(in page);
        draw(canvas);
    }

    private SKPath InPoints(SKPath device)
    {
        var path = new SKPath(device);
        path.Transform(_toPage);
        return path;
    }

    /// <summary>What <paramref name="draw"/> draws over <paramref name="area"/> as a picture with alpha.</summary>
    private void Pictured(Action<SKCanvas> draw, SKMatrix page, SKRect area, SKPath? clip)
    {
        Clip(null);
        var density = Math.Min(PixelsPerPoint, MathF.Sqrt(MaxPicturePixels / Math.Max(1e-3f, area.Width * area.Height)));
        _writer.Rasterize(area, density, canvas => On(canvas, draw, page, clip));
    }

    /// <summary>The page over <paramref name="area"/> after an operation on what was there, drawn on it just before.</summary>
    private void Blended(SKRect area, SKPath? clip)
    {
        if (_page is null)
        {
            NeedsPage = true;
            return;
        }
        var box = SKRectI.Intersect(new SKRectI(0, 0, _page.Width, _page.Height),
            new SKRectI((int)Math.Floor(area.Left * _scale), (int)Math.Floor(area.Top * _scale), (int)Math.Ceiling(area.Right * _scale), (int)Math.Ceiling(area.Bottom * _scale)));
        if (box.Width <= 0 || box.Height <= 0)
            return;
        // Outside a clip the writer can't take, the picture shows the page as it is.
        if (!Clip(clip, area))
            Clip(null);
        using var part = new SKBitmap();
        if (_page.ExtractSubset(part, box))
            _writer.Image(part, SKMatrix.CreateScale(1 / _scale, 1 / _scale).PreConcat(SKMatrix.CreateTranslation(box.Left, box.Top)));
    }

    // ───────────────────────── Clips ─────────────────────────

    /// <summary>
    /// Has the writer draw inside <paramref name="clip"/> only (null = everywhere); false when it can't cut
    /// <paramref name="area"/> (points) so, or not in reasonable time.
    /// </summary>
    /// <param name="points">Points of what is drawn.</param>
    private bool Clip(SKPath? clip, SKRect area, int points = 4)
    {
        if (clip is { IsRect: true } && _toPage.MapRect(clip.Bounds).Contains(area))
            clip = null;
        // WMF's 16-bit coordinates don't reach far outside the page: what does is cut off just past it.
        if (_wmf && !_reach.Contains(area) && clip is null or { IsRect: true })
        {
            var box = clip is null ? _reach : SKRect.Intersect(_reach, _toPage.MapRect(clip.Bounds));
            if (!_toPage.TryInvert(out var toDevice))
                return false;
            clip = new SKPath();
            clip.AddRect(toDevice.MapRect(box));
        }
        if (_wmf && clip is { IsRect: false })
        {
            var together = (long)clip.PointCount + points;
            if (together > ClipPoints || (_clipWork += together * together) > MaxClipWork)
                return false;
        }
        Clip(clip);
        return true;
    }

    private void Clip(SKPath? clip)
    {
        if (ReferenceEquals(clip, _clip))
            return;
        if (_clip is not null)
            _writer.Restore();
        _clipPage?.Dispose();
        (_clip, _clipPage) = (clip, null);
        if (clip is null)
            return;
        _clipPage = InPoints(clip);
        _writer.Save();
        _writer.Clip(_clipPage);
    }

    // ───────────────────────── Shapes and lines ─────────────────────────

    /// <summary>Fills <paramref name="path"/>, whose coordinates <paramref name="page"/> maps to points.</summary>
    public void Fill(SKPath path, SKMatrix page, SKColor color)
    {
        using var shape = new SKPath(path);
        shape.Transform(page);
        _writer.Fill(shape, color);
    }

    /// <summary>A line along <paramref name="path"/> as <paramref name="paint"/> draws it, without its dashes, which are <paramref name="dash"/>.</summary>
    public void Stroke(SKPath path, SKMatrix page, SKPaint paint, float[]? dash)
    {
        // The thinnest line there is; dashes in it need some width to be seen in a format that has them as shapes only.
        var thin = dash is null ? 0 : Math.Clamp(_unit, 0.25f, 0.75f);
        if (MetafileWriter.Similarity(page) is { } scale)
        {
            using var line = new SKPath(path);
            line.Transform(page);
            _writer.Stroke(line, new MetafilePen(paint.Color, paint.StrokeWidth > 0 ? paint.StrokeWidth * scale : thin, dash?.Select(d => d * scale).ToArray(),
                paint.StrokeCap, paint.StrokeJoin, paint.StrokeMiter));
            return;
        }
        var area = MathF.Sqrt(MathF.Abs(page.ScaleX * page.ScaleY - page.SkewX * page.SkewY));
        var width = paint.StrokeWidth > 0 ? paint.StrokeWidth : Math.Max(thin, 0.25f) / Math.Max(area, 1e-6f);
        using var outline = new MetafilePen(paint.Color, width, dash, paint.StrokeCap, paint.StrokeJoin, paint.StrokeMiter).Outline(path);
        Fill(outline, page, paint.Color);
    }

    public void Gradient(SKRect box, SKMatrix page, SKColor from, SKColor to, bool vertical)
    {
        using var path = new SKPath();
        path.AddRect(box);
        path.Transform(page);
        var axis = vertical
            ? new SKMatrix(0, 1, box.Left, box.Height, 0, box.Top, 0, 0, 1)
            : new SKMatrix(box.Width, 0, box.Left, 0, 1, box.Top, 0, 0, 1);
        _writer.Gradient(path, new MetafileGradient(MetafileGradientKind.Linear, page.PreConcat(axis), [new(0, from), new(1, to)]));
    }

    // ───────────────────────── Text ─────────────────────────

    /// <summary>A line of text whose text space <paramref name="page"/> maps to points: its glyphs by font, then its lines.</summary>
    /// <param name="face">The font's name in the record, which the file keeps whatever font is installed here.</param>
    public void Text(TextLine line, SKMatrix page, SKColor color, SKColor? background, string face)
    {
        if (background is { } paper)
            Rectangle(new SKRect(0, -line.Ascent, line.Width, line.Descent), page, paper);
        for (var start = 0; start < line.Glyphs.Count;)
        {
            var font = line.Glyphs[start].Font;
            var end = start + 1;
            while (end < line.Glyphs.Count && ReferenceEquals(line.Glyphs[end].Font, font))
                end++;
            var glyphs = line.Glyphs.Skip(start).Take(end - start).ToList();
            // The run's own characters: up to where the next run's start.
            var first = glyphs.Min(g => g.Cluster);
            var next = end < line.Glyphs.Count ? line.Glyphs[end].Cluster : line.Text.Length;
            var text = next > first ? line.Text[first..next] : "";
            _writer.Text(new GlyphRun(font, line.Em, [.. glyphs.Select(g => g.Glyph)], [.. glyphs.Select(g => new SKPoint(g.X, g.Y))], text,
                [.. glyphs.Select(g => Math.Min(g.Cluster - first, text.Length))])
            {
                Color = color,
                ScaleX = line.ScaleX,
                SkewX = line.Skew,
                Embolden = line.Bold,
                Transform = page,
            }, ReferenceEquals(font, line.Font) ? face : "");
            start = end;
        }
        if (line.Underline is { } underline)
            Rectangle(underline, page, color);
        if (line.StrikeOut is { } strike)
            Rectangle(strike, page, color);
    }

    private void Rectangle(SKRect box, SKMatrix page, SKColor color)
    {
        using var path = new SKPath();
        path.AddRect(box);
        Fill(path, page, color);
    }

    // ───────────────────────── Bitmaps ─────────────────────────

    /// <summary>
    /// A bitmap's <paramref name="source"/> pixels, which <paramref name="matrix"/> maps to device units, combined with
    /// what is there by <paramref name="blend"/>.
    /// </summary>
    /// <param name="draw">Draws it on a canvas (in the bitmap's pixels).</param>
    /// <param name="filter">Changes the bitmap's colours first; null for none.</param>
    public void Image(SKImage image, SKRect source, SKMatrix matrix, SKPath? clip, byte alpha, SKBlendMode blend, SKColorFilter? filter, Action<SKCanvas> draw)
    {
        if (NeedsPage)
            return;
        var page = _toPage.PreConcat(matrix);
        var whole = page.MapRect(source);
        if (_mask is { } mask && blend is SKBlendMode.Screen or SKBlendMode.Difference && filter is null
            && Near(mask.Area, whole) && ReferenceEquals(mask.Clip, clip) && Cut(mask.Mask, image, source) is { } cut)
        {
            // The mask before it cut the hole this picture fills.
            using (cut)
            {
                _mask = null;
                mask.Mask.Dispose();
                OnPage(draw, page, clip);
                Put(cut, mask.Place, whole, clip);
            }
            return;
        }
        Flush();
        if (Visible(whole, clip) is not { } area)
            return;
        if (blend == SKBlendMode.Multiply)
        {
            OnPage(draw, page, clip);
            var pixels = Pixels(image, source, filter, 255);
            _mask = (pixels, Place(page, source, pixels), whole, clip);
            return;
        }
        OnPage(draw, page, clip);
        if (blend != SKBlendMode.SrcOver)
        {
            Blended(area, clip);
            return;
        }
        using var picture = Pixels(image, source, filter, alpha);
        if (picture is { Width: 1, Height: 1 })
        {
            using var path = new SKPath();
            path.AddRect(source);
            if (Clip(clip, whole))
                Fill(path, page, picture.GetPixel(0, 0));
            else
                Pictured(draw, page, area, clip);
            return;
        }
        Put(picture, Place(page, source, picture), whole, clip);
    }

    /// <summary>A picture that <paramref name="place"/> maps to points.</summary>
    private void Put(SKBitmap picture, SKMatrix place, SKRect whole, SKPath? clip)
    {
        // Of a picture that reaches further than WMF's coordinates do, only the part on the page is written.
        if ((!_wmf || _reach.Contains(whole)) && Clip(clip, whole))
        {
            _writer.Image(picture, place);
            return;
        }
        if (Visible(whole, clip) is not { } area)
            return;
        using var image = SKImage.FromBitmap(picture);
        Pictured(canvas => canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)), place, area, clip);
    }

    /// <summary>The <paramref name="source"/> pixels of a bitmap as one of their own.</summary>
    private static SKBitmap Pixels(SKImage image, SKRect source, SKColorFilter? filter, byte alpha)
    {
        var bitmap = new SKBitmap(new SKImageInfo(Math.Max(1, (int)Math.Round(source.Width)), Math.Max(1, (int)Math.Round(source.Height)), SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint { Color = SKColors.Black.WithAlpha(alpha), ColorFilter = filter };
        canvas.DrawImage(image, source, new SKRect(0, 0, bitmap.Width, bitmap.Height), new SKSamplingOptions(SKFilterMode.Nearest), paint);
        return bitmap;
    }

    /// <summary>The pixels of <see cref="Pixels"/> → points.</summary>
    private static SKMatrix Place(SKMatrix page, SKRect source, SKBitmap pixels) =>
        page.PreConcat(SKMatrix.CreateTranslation(source.Left, source.Top)).PreConcat(SKMatrix.CreateScale(source.Width / pixels.Width, source.Height / pixels.Height));

    private static bool Near(SKRect a, SKRect b) =>
        Math.Abs(a.Left - b.Left) < 0.01f && Math.Abs(a.Top - b.Top) < 0.01f && Math.Abs(a.Right - b.Right) < 0.01f && Math.Abs(a.Bottom - b.Bottom) < 0.01f;

    /// <summary>
    /// The picture a mask (white where the page stays) and the bitmap drawn over it make, of the mask's size; null when
    /// the bitmap also draws where the mask leaves the page as it is.
    /// </summary>
    private static SKBitmap? Cut(SKBitmap mask, SKImage image, SKRect source)
    {
        using var picture = Pixels(image, source, null, 255);
        if (picture.Width != mask.Width || picture.Height != mask.Height)
            return null;
        var result = new SKBitmap(new SKImageInfo(mask.Width, mask.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var from = picture.GetPixelSpan();
        var hole = mask.GetPixelSpan();
        unsafe
        {
            var to = new Span<byte>((void*)result.GetPixels(), result.RowBytes * result.Height);
            for (var y = 0; y < result.Height; y++)
            {
                for (var x = 0; x < result.Width; x++)
                {
                    var (at, over, out0) = (y * mask.RowBytes + x * 4, y * picture.RowBytes + x * 4, y * result.RowBytes + x * 4);
                    var alpha = 255 - (hole[at] + hole[at + 1] + hole[at + 2]) / 3;
                    for (var c = 0; c < 3; c++)
                    {
                        // Scanned masks aren't quite black and white.
                        if (from[over + c] > alpha + 32)
                        {
                            result.Dispose();
                            return null;
                        }
                        to[out0 + c] = (byte)Math.Min(from[over + c], alpha);
                    }
                    to[out0 + 3] = (byte)alpha;
                }
            }
        }
        return result;
    }

    /// <summary>A mask that no picture came for: an operation on what is under it.</summary>
    private void Flush()
    {
        if (_mask is not { } mask)
            return;
        _mask = null;
        mask.Mask.Dispose();
        if (!NeedsPage && Visible(mask.Area, mask.Clip) is { } area)
            Blended(area, mask.Clip);
    }
}
