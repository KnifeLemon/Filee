// Draws SVGA frames with SkiaSharp: bitmap sprites scaled to their layout box and transformed, vector shapes
// (SVG path data, rounded rectangles, ellipses) with fill, stroke and dash, frame clip paths, alpha and matte groups.
// Frames are rendered in order so a sprite's "keep" shape carries the previous frame's shapes, as players do.

using SkiaSharp;

namespace Filee.Engines.Magick;

internal sealed class SvgaRenderer : IDisposable
{
    private readonly SvgaMovie _movie;
    private readonly int _width;
    private readonly int _height;
    private readonly CancellationToken _cancellationToken;
    private readonly float _scaleX;
    private readonly float _scaleY;
    private readonly List<DrawGroup> _groups = [];
    private readonly Dictionary<string, SKImage?> _images = new(StringComparer.Ordinal);
    private readonly HashSet<string> _audioKeys;
    private readonly Dictionary<SvgaShape, SKPath?> _shapePaths = new();
    private readonly Dictionary<string, SKPath?> _clipPaths = new(StringComparer.Ordinal);
    private readonly List<SvgaShape>?[] _previousShapes;
    private long _assetPixels;
    private bool _disposed;

    /// <summary>Prepared renderer for one SVG movie. Frames are rendered sequentially through <see cref="RenderFrame"/>.</summary>
    public SvgaRenderer(SvgaMovie movie, int width, int height, CancellationToken cancellationToken)
    {
        _movie = movie;
        _width = width;
        _height = height;
        _cancellationToken = cancellationToken;
        _scaleX = width / movie.ViewWidth;
        _scaleY = height / movie.ViewHeight;
        _previousShapes = new List<SvgaShape>?[movie.Sprites.Count];
        _audioKeys = new HashSet<string>(movie.Audios.Select(audio => audio.AudioKey), StringComparer.Ordinal);
        var mattes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var matteAssets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < movie.Sprites.Count; i++)
        {
            var sprite = movie.Sprites[i];
            if (!SvgaMovie.IsMatte(sprite.ImageKey))
                continue;
            mattes.TryAdd(sprite.ImageKey, i);
            matteAssets.TryAdd(SvgaMovie.AssetKey(sprite.ImageKey), i);
        }
        for (var i = 0; i < movie.Sprites.Count; i++)
        {
            if (SvgaMovie.IsMatte(movie.Sprites[i].ImageKey))
                continue;
            var matteKey = movie.Sprites[i].MatteKey;
            if (matteKey.Length == 0)
            {
                _groups.Add(new DrawGroup([i], -1));
                continue;
            }
            if (!mattes.TryGetValue(matteKey, out var matte) && !matteAssets.TryGetValue(SvgaMovie.AssetKey(matteKey), out matte))
                throw Svga.Refuse($"An SVGA sprite refers to matte '{matteKey}', which the animation doesn't have.");
            var sprites = new List<int>();
            while (i < movie.Sprites.Count
                && !SvgaMovie.IsMatte(movie.Sprites[i].ImageKey)
                && string.Equals(movie.Sprites[i].MatteKey, matteKey, StringComparison.OrdinalIgnoreCase))
            {
                sprites.Add(i);
                i++;
            }
            i--;
            _groups.Add(new DrawGroup([.. sprites], matte));
        }
    }

    private sealed record DrawGroup(int[] Sprites, int MatteIndex);

    /// <summary>Renders one frame into straight RGBA pixels, top row first.</summary>
    public byte[] RenderFrame(int frameIndex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var effective = new List<SvgaShape>?[_movie.Sprites.Count];
        for (var i = 0; i < _movie.Sprites.Count; i++)
            effective[i] = EffectiveShapes(i, frameIndex);

        using var bitmap = new SKBitmap(new SKImageInfo(_width, _height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(_scaleX, _scaleY);
            foreach (var group in _groups)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (group.MatteIndex < 0)
                {
                    DrawSprite(canvas, group.Sprites[0], frameIndex, effective[group.Sprites[0]] ?? []);
                    continue;
                }
                DrawMatteGroup(canvas, group, frameIndex, effective);
            }
        }

        using var straight = new SKBitmap(new SKImageInfo(_width, _height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        using (var source = bitmap.PeekPixels())
        using (var target = straight.PeekPixels())
        {
            if (!source.ReadPixels(target))
                throw new InvalidOperationException("Could not read the rendered SVGA frame.");
        }
        return straight.GetPixelSpan().ToArray();
    }

    private List<SvgaShape> EffectiveShapes(int spriteIndex, int frameIndex)
    {
        var frame = _movie.Sprites[spriteIndex].Frames[frameIndex];
        var shapes = frame.Shapes.Count > 0 && frame.Shapes[0].Type == SvgaShapeType.Keep
            ? _previousShapes[spriteIndex] ?? []
            : frame.Shapes;
        _previousShapes[spriteIndex] = shapes;
        return shapes;
    }

    private void DrawMatteGroup(SKCanvas canvas, DrawGroup group, int frameIndex, List<SvgaShape>?[] shapes)
    {
        using var layerBitmap = new SKBitmap(new SKImageInfo(_width, _height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var layer = new SKCanvas(layerBitmap))
        {
            layer.Clear(SKColors.Transparent);
            layer.Scale(_scaleX, _scaleY);
            foreach (var spriteIndex in group.Sprites)
                DrawSprite(layer, spriteIndex, frameIndex, shapes[spriteIndex] ?? []);
            layer.Save();
            layer.SetMatrix(SKMatrix.Identity);
            using var maskBitmap = new SKBitmap(new SKImageInfo(_width, _height, SKColorType.Rgba8888, SKAlphaType.Premul));
            using (var mask = new SKCanvas(maskBitmap))
            {
                mask.Clear(SKColors.Transparent);
                mask.Scale(_scaleX, _scaleY);
                DrawSprite(mask, group.MatteIndex, frameIndex, shapes[group.MatteIndex] ?? []);
            }
            using var maskPaint = new SKPaint { BlendMode = SKBlendMode.DstIn };
            using (var maskImage = SKImage.FromBitmap(maskBitmap))
                layer.DrawImage(maskImage, new SKRect(0, 0, _width, _height), Nearest, maskPaint);
            layer.Restore();
        }
        canvas.Save();
        canvas.SetMatrix(SKMatrix.Identity);
        using (var layerImage = SKImage.FromBitmap(layerBitmap))
        using (var paint = new SKPaint())
            canvas.DrawImage(layerImage, new SKRect(0, 0, _width, _height), Nearest, paint);
        canvas.Restore();
    }

    private static readonly SKSamplingOptions Nearest = new(SKFilterMode.Nearest, SKMipmapMode.None);
    private static readonly SKSamplingOptions Smooth = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    private void DrawSprite(SKCanvas canvas, int spriteIndex, int frameIndex, List<SvgaShape> shapes)
    {
        var sprite = _movie.Sprites[spriteIndex];
        var frame = sprite.Frames[frameIndex];
        var alpha = Math.Clamp(frame.Alpha, 0f, 1f);
        if (alpha <= 0)
            return;

        var frameMatrix = ToMatrix(frame.Transform);
        canvas.Save();
        canvas.Concat(in frameMatrix);
        if (!string.IsNullOrWhiteSpace(frame.ClipPath) && ClipPath(frame.ClipPath) is { } clip)
            canvas.ClipPath(clip, SKClipOperation.Intersect, antialias: true);
        if (sprite.ImageKey.Length > 0 && Bitmap(SvgaMovie.AssetKey(sprite.ImageKey)) is { } image)
        {
            var layoutWidth = frame.Layout.Width > 0 ? frame.Layout.Width : image.Width;
            var layoutHeight = frame.Layout.Height > 0 ? frame.Layout.Height : image.Height;
            if (layoutWidth > 0 && layoutHeight > 0)
            {
                using var paint = new SKPaint
                {
                    IsAntialias = true,
                    Color = SKColors.White.WithAlpha(ToByte(alpha * 255)),
                };
                canvas.DrawImage(image, new SKRect(0, 0, layoutWidth, layoutHeight), Smooth, paint);
            }
        }
        foreach (var shape in shapes)
        {
            if (shape.Type == SvgaShapeType.Keep)
                continue;
            if (ShapePath(shape) is not { } path || shape.Style is not { } style)
                continue;
            var shapeMatrix = ToMatrix(shape.Transform);
            canvas.Save();
            canvas.Concat(in shapeMatrix);
            if (style.Fill is { } fill)
            {
                var (fillPaint, fillDash) = Paint(fill, alpha, SKPaintStyle.Fill, style);
                using (fillPaint)
                using (fillDash)
                {
                    if (fillPaint is not null)
                        canvas.DrawPath(path, fillPaint);
                }
            }
            if (style.Stroke is { } stroke && style.StrokeWidth > 0)
            {
                var (strokePaint, strokeDash) = Paint(stroke, alpha, SKPaintStyle.Stroke, style);
                using (strokePaint)
                using (strokeDash)
                {
                    if (strokePaint is not null)
                        canvas.DrawPath(path, strokePaint);
                }
            }
            canvas.Restore();
        }
        canvas.Restore();
    }

    private static (SKPaint? Paint, SKPathEffect? Dash) Paint(SvgaColor color, float frameAlpha, SKPaintStyle style, SvgaStyle shapeStyle)
    {
        var normalizedRgb = color.R <= 1 && color.G <= 1 && color.B <= 1;
        var rgbScale = normalizedRgb ? 255f : 1f;
        var normalizedAlpha = color.A <= 1;
        var alphaScale = normalizedAlpha ? 255f : 1f;
        var a = ToByte(Math.Clamp(color.A * alphaScale, 0, 255) * frameAlpha);
        if (a == 0)
            return (null, null);
        var paint = new SKPaint
        {
            Color = new SKColor(
                ToByte(Math.Clamp(color.R * rgbScale, 0, 255)),
                ToByte(Math.Clamp(color.G * rgbScale, 0, 255)),
                ToByte(Math.Clamp(color.B * rgbScale, 0, 255)),
                a),
            IsAntialias = true,
            Style = style,
        };
        if (style != SKPaintStyle.Stroke)
            return (paint, null);
        paint.StrokeWidth = Math.Max(0, shapeStyle.StrokeWidth);
        paint.StrokeCap = shapeStyle.LineCap switch
        {
            1 => SKStrokeCap.Round,
            2 => SKStrokeCap.Square,
            _ => SKStrokeCap.Butt,
        };
        paint.StrokeJoin = shapeStyle.LineJoin switch
        {
            1 => SKStrokeJoin.Round,
            2 => SKStrokeJoin.Bevel,
            _ => SKStrokeJoin.Miter,
        };
        if (shapeStyle.MiterLimit > 0)
            paint.StrokeMiter = Math.Max(1, shapeStyle.MiterLimit);
        if (shapeStyle.LineDashI > 0 || shapeStyle.LineDashII > 0)
        {
            var dash = Math.Max(0.1f, shapeStyle.LineDashI > 0 ? shapeStyle.LineDashI : shapeStyle.LineDashII);
            var gap = Math.Max(0.1f, shapeStyle.LineDashII > 0 ? shapeStyle.LineDashII : dash);
            var phase = Math.Max(0, shapeStyle.LineDashIII);
            var effect = SKPathEffect.CreateDash([dash, gap], phase);
            paint.PathEffect = effect;
            return (paint, effect);
        }
        return (paint, null);
    }

    private SKPath? ShapePath(SvgaShape shape)
    {
        if (_shapePaths.TryGetValue(shape, out var cached))
            return cached;
        SKPath? path;
        switch (shape.Type)
        {
            case SvgaShapeType.Shape:
                path = ParsePath(shape.PathData);
                break;
            case SvgaShapeType.Rect:
                path = new SKPath();
                if (shape.Width > 0 && shape.Height > 0)
                {
                    var radius = Math.Clamp(shape.CornerRadius, 0, Math.Min(shape.Width, shape.Height) / 2);
                    var rectangle = new SKRect(shape.X, shape.Y, shape.X + shape.Width, shape.Y + shape.Height);
                    if (radius > 0)
                        path.AddRoundRect(rectangle, radius, radius);
                    else
                        path.AddRect(rectangle);
                }
                break;
            case SvgaShapeType.Ellipse:
                path = new SKPath();
                if (shape.RadiusX > 0 && shape.RadiusY > 0)
                    path.AddOval(new SKRect(shape.X - shape.RadiusX, shape.Y - shape.RadiusY, shape.X + shape.RadiusX, shape.Y + shape.RadiusY));
                break;
            default:
                path = null;
                break;
        }
        _shapePaths[shape] = path;
        return path;
    }

    private SKPath? ClipPath(string value)
    {
        if (_clipPaths.TryGetValue(value, out var cached))
            return cached;
        var path = ParsePath(value);
        _clipPaths[value] = path;
        return path;
    }

    private static SKPath? ParsePath(string? pathData)
    {
        if (string.IsNullOrWhiteSpace(pathData))
            return null;
        var trimmed = pathData.Trim();
        if (trimmed[0] is not ('M' or 'm'))
            throw Svga.Refuse("An SVGA vector path does not start with a move command.");
        try
        {
            return SKPath.ParseSvgPathData(trimmed) ?? throw Svga.Refuse("An SVGA vector path is damaged.");
        }
        catch (Exception ex) when (ex is not InvalidDataException)
        {
            throw Svga.Refuse("An SVGA vector path is damaged.", ex);
        }
    }

    private static SKMatrix ToMatrix(SvgaTransform transform) =>
        new(transform.A, transform.C, transform.Tx, transform.B, transform.D, transform.Ty, 0, 0, 1);

    private SKImage? Bitmap(string key)
    {
        if (_images.TryGetValue(key, out var cached))
            return cached;
        if (!_movie.Images.TryGetValue(key, out var bytes) || bytes.Length == 0 || IsAudio(bytes) || _audioKeys.Contains(key))
        {
            _images[key] = null;
            return null;
        }
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null)
            throw Svga.Refuse($"An embedded image '{key}' in the SVGA animation is damaged.");
        var width = codec.Info.Width;
        var height = codec.Info.Height;
        if (width < 1 || height < 1 || width > Svga.MaxSide || height > Svga.MaxSide || (long)width * height > Svga.MaxPixels)
            throw Svga.Refuse($"An embedded image '{key}' in the SVGA animation is too large ({width} x {height}).");
        _assetPixels += (long)width * height;
        if (_assetPixels > Svga.MaxAssetPixels)
            throw Svga.Refuse("The SVGA animation's pictures hold too many pixels.");
        using var bitmap = SKBitmap.Decode(codec, new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (bitmap is null)
            throw Svga.Refuse($"An embedded image '{key}' in the SVGA animation could not be decoded.");
        var image = SKImage.FromBitmap(bitmap);
        _images[key] = image;
        return image;
    }

    /// <summary>True for embedded audio bytes (MP3 with an ID3 tag or an MPEG audio frame sync), which aren't pictures.</summary>
    internal static bool IsAudio(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == (byte)'I' && bytes[1] == (byte)'D' && bytes[2] == (byte)'3')
            return true;
        return bytes.Length >= 2 && bytes[0] == 0xFF && (bytes[1] & 0xE0) == 0xE0;
    }

    private static byte ToByte(float value) => (byte)Math.Clamp((int)MathF.Round(value), 0, 255);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var image in _images.Values)
            image?.Dispose();
        foreach (var path in _shapePaths.Values)
            path?.Dispose();
        foreach (var path in _clipPaths.Values)
            path?.Dispose();
    }
}
