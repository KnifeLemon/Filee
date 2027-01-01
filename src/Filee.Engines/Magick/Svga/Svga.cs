// SVGA animations (.svga, #2215), read by Filee itself: 1.x ZIP packages with movie.spec JSON and pictures, and 2.x
// zlib-compressed MovieEntity protobuf (raw or in a ZIP with movie.binary). Frames are drawn with SkiaSharp from bitmap
// assets, vector shapes (paths, rounded rectangles, ellipses), frame transforms, clip paths and alpha mattes; embedded
// audio cues are parsed and checked but animation targets carry no sound. Every container, count and size is bounded
// before pixels are allocated, and the frames together stay inside the same pixel budget as Filee's other readers.

using ImageMagick;

namespace Filee.Engines.Magick;

internal static class Svga
{
    /// <summary>The longest side an SVGA canvas may have.</summary>
    internal const int MaxSide = 65_535;

    /// <summary>The most pixels one frame may hold, and the most pixels all frames together may hold (1 GB of RGBA).</summary>
    internal const long MaxPixels = PaintNet.MaxPixels;

    /// <summary>The most pixels read across all frames (the decoded frames are held in memory together).</summary>
    internal const long MaxTotalPixels = MaxPixels;

    /// <summary>The most pixels all decoded bitmap assets of one animation may hold together.</summary>
    internal const long MaxAssetPixels = MaxPixels;

    /// <summary>The most frames an SVGA timeline may have.</summary>
    internal const int MaxFrames = 4_096;

    /// <summary>The highest frame rate Filee accepts.</summary>
    internal const int MaxFps = 240;

    /// <summary>The most sprites (layers) one animation may hold.</summary>
    internal const int MaxSprites = 2_048;

    /// <summary>The most shapes one frame may hold.</summary>
    internal const int MaxShapesPerFrame = 4_096;

    /// <summary>The most shapes across all frames and sprites of one animation.</summary>
    internal const long MaxShapesTotal = 2_000_000;

    /// <summary>The most bitmap/audio assets one animation may hold.</summary>
    internal const int MaxImages = 4_096;

    /// <summary>The most audio cues one animation may hold.</summary>
    internal const int MaxAudios = 256;

    /// <summary>The most sprite-frame pairs the animation may hold.</summary>
    internal const long MaxSpriteFrames = 2_000_000;

    /// <summary>
    /// The most drawing work Filee does for one animation, counting each visible sprite and each shape it draws on one
    /// frame. Without it a small file could draw many shapes for thousands of frames.
    /// </summary>
    internal const long MaxDrawWork = 4_000_000;

    /// <summary>The longest text (version, asset key, clip path or SVG path data) Filee accepts in one field.</summary>
    internal const int MaxTextLength = 1_048_576;

    /// <summary>Largest SVGA file read into memory.</summary>
    internal const long MaxFileBytes = 1L << 30;

    /// <summary>Largest decompressed 2.x protobuf stream.</summary>
    internal const long MaxDecompressedBytes = 256L << 20;

    /// <summary>Largest movie.spec JSON document.</summary>
    internal const long MaxJsonBytes = 64L << 20;

    /// <summary>Largest ZIP entry (a picture, movie.binary or movie.spec) Filee reads.</summary>
    internal const long MaxEntryBytes = 128L << 20;

    /// <summary>Largest total uncompressed bytes read from one ZIP package.</summary>
    internal const long MaxUncompressedBytes = 256L << 20;

    /// <summary>Most entries one ZIP package may list.</summary>
    internal const int MaxZipEntries = 8_192;

    /// <summary>GIF, WebP, APNG and the other animation writers use hundredths of a second; SVGA's fps is spread evenly over them.</summary>
    private const int TicksPerSecond = 100;

    /// <summary>
    /// Reads the SVGA animation at <paramref name="path"/> into one image per frame, with its frame timing and a
    /// forever loop. Frames use straight RGBA and the canvas is the rounded viewBox size.
    /// </summary>
    /// <exception cref="InvalidDataException">The file isn't an SVGA animation Filee can read, or it is damaged.</exception>
    public static MagickImageCollection Read(string path, CancellationToken cancellationToken = default)
    {
        var info = new FileInfo(path);
        if (info.Exists && info.Length > MaxFileBytes)
            throw Refuse("The SVGA file is too large to read.");
        var data = File.ReadAllBytes(path);
        var movie = SvgaContainer.Read(data, cancellationToken);
        var width = (int)Math.Max(1, Math.Round(movie.ViewWidth, MidpointRounding.AwayFromZero));
        var height = (int)Math.Max(1, Math.Round(movie.ViewHeight, MidpointRounding.AwayFromZero));
        Validate(movie, width, height);

        var images = new MagickImageCollection();
        try
        {
            using var renderer = new SvgaRenderer(movie, width, height, cancellationToken);
            for (var frameIndex = 0; frameIndex < movie.FrameCount; frameIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var pixels = renderer.RenderFrame(frameIndex);
                var image = new MagickImage();
                try
                {
                    image.ReadPixels(pixels, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.RGBA));
                    image.Page = new MagickGeometry(0, 0, (uint)width, (uint)height);
                    image.AnimationTicksPerSecond = TicksPerSecond;
                    image.AnimationDelay = DelayTicks(frameIndex, movie.Fps);
                    image.AnimationIterations = 0;
                    image.GifDisposeMethod = GifDisposeMethod.Background;
                }
                catch
                {
                    image.Dispose();
                    throw;
                }
                images.Add(image);
            }
            return images;
        }
        catch
        {
            images.Dispose();
            throw;
        }
    }

    /// <summary>
    /// One frame's delay in hundredths of a second, rounded on the running total so a whole timeline keeps its exact
    /// length (30 fps alternates 3 and 4 hundredths, 60 fps alternates 2 and 1, never zero).
    /// </summary>
    internal static uint DelayTicks(int frameIndex, int fps)
    {
        var start = (long)Math.Round(frameIndex * 100.0 / fps, MidpointRounding.AwayFromZero);
        var end = (long)Math.Round((frameIndex + 1) * 100.0 / fps, MidpointRounding.AwayFromZero);
        return (uint)Math.Max(1, end - start);
    }

    /// <summary>Checks the movie's dimensions, timing, sprite/frame/audio references and drawing work before rendering.</summary>
    internal static void Validate(SvgaMovie movie, int width, int height)
    {
        if (!float.IsFinite(movie.ViewWidth) || !float.IsFinite(movie.ViewHeight))
            throw Refuse("The SVGA animation's canvas size is not a finite number.");
        if (movie.ViewWidth <= 0 || movie.ViewHeight <= 0 || width < 1 || height < 1
            || width > MaxSide || height > MaxSide || width * (long)height > MaxPixels)
            throw Refuse($"The SVGA canvas is too large to read ({movie.ViewWidth} x {movie.ViewHeight}).");
        if (movie.Fps <= 0 || movie.Fps > MaxFps)
            throw Refuse($"The SVGA animation's frame rate is out of range ({movie.Fps} fps).");
        if (movie.FrameCount < 1 || movie.FrameCount > MaxFrames)
            throw Refuse($"The SVGA animation has {movie.FrameCount} frames; Filee reads 1 to {MaxFrames}.");
        if (movie.FrameCount * (long)width * height > MaxTotalPixels)
            throw Refuse($"The SVGA animation is too large to read ({movie.FrameCount} frames of {width} x {height}).");
        if (movie.Sprites.Count > MaxSprites)
            throw Refuse($"The SVGA animation has {movie.Sprites.Count} sprites; Filee reads up to {MaxSprites}.");
        if (movie.Images.Count > MaxImages)
            throw Refuse($"The SVGA animation has {movie.Images.Count} assets; Filee reads up to {MaxImages}.");
        if (movie.Audios.Count > MaxAudios)
            throw Refuse($"The SVGA animation has {movie.Audios.Count} audio cues; Filee reads up to {MaxAudios}.");

        long spriteFrames = 0;
        long shapes = 0;
        long work = 0;
        foreach (var sprite in movie.Sprites)
        {
            if (sprite.ImageKey.Length > MaxTextLength || sprite.MatteKey.Length > MaxTextLength)
                throw Refuse("An SVGA sprite key is too long.");
            if (sprite.Frames.Count != movie.FrameCount)
                throw Refuse($"An SVGA sprite has {sprite.Frames.Count} frames, but the animation has {movie.FrameCount}.");
            spriteFrames += sprite.Frames.Count;
            if (spriteFrames > MaxSpriteFrames)
                throw Refuse("The SVGA animation has too many sprite frames to read.");
            List<SvgaShape>? previous = null;
            foreach (var frame in sprite.Frames)
            {
                if (frame.Shapes.Count > MaxShapesPerFrame)
                    throw Refuse($"An SVGA frame has {frame.Shapes.Count} shapes; Filee reads up to {MaxShapesPerFrame}.");
                shapes += frame.Shapes.Count;
                if (shapes > MaxShapesTotal)
                    throw Refuse("The SVGA animation has too many vector shapes to read.");
                if (frame.ClipPath.Length > MaxTextLength)
                    throw Refuse("An SVGA clip path is too long.");
                var effective = frame.Shapes.Count > 0 && frame.Shapes[0].Type == SvgaShapeType.Keep
                    ? previous ?? []
                    : frame.Shapes;
                previous = effective;
                if (frame.Alpha > 0)
                {
                    work++;
                    foreach (var shape in effective)
                        if (shape.Type != SvgaShapeType.Keep)
                            work++;
                    if (work > MaxDrawWork)
                        throw Refuse("The SVGA animation has too many sprites and shapes to draw.");
                }
                CheckFrame(frame);
            }
        }

        var matteKeys = movie.Sprites.Where(sprite => SvgaMovie.IsMatte(sprite.ImageKey))
            .Select(sprite => sprite.ImageKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var matteAssetKeys = matteKeys.Select(SvgaMovie.AssetKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var sprite in movie.Sprites)
        {
            if (sprite.MatteKey.Length == 0)
                continue;
            if (!matteKeys.Contains(sprite.MatteKey) && !matteAssetKeys.Contains(SvgaMovie.AssetKey(sprite.MatteKey)))
                throw Refuse($"An SVGA sprite refers to matte '{sprite.MatteKey}', which the animation doesn't have.");
        }

        foreach (var audio in movie.Audios)
        {
            if (audio.AudioKey.Length > MaxTextLength)
                throw Refuse("An SVGA audio key is too long.");
            if (audio.StartFrame < 0 || audio.StartFrame > movie.FrameCount
                || audio.EndFrame < 0 || audio.EndFrame > movie.FrameCount
                || audio.StartTime < 0 || audio.TotalTime < 0)
                throw Refuse("An SVGA audio cue is out of range.");
        }
    }

    private static void CheckFrame(SvgaFrame frame)
    {
        CheckFinite(frame.Alpha, "alpha");
        CheckFinite(frame.Layout.X, "layout");
        CheckFinite(frame.Layout.Y, "layout");
        CheckFinite(frame.Layout.Width, "layout");
        CheckFinite(frame.Layout.Height, "layout");
        CheckTransform(frame.Transform);
        foreach (var shape in frame.Shapes)
        {
            CheckFinite(shape.X, "shape");
            CheckFinite(shape.Y, "shape");
            CheckFinite(shape.Width, "shape");
            CheckFinite(shape.Height, "shape");
            CheckFinite(shape.CornerRadius, "shape");
            CheckFinite(shape.RadiusX, "shape");
            CheckFinite(shape.RadiusY, "shape");
            CheckTransform(shape.Transform);
            if (shape.PathData.Length > MaxTextLength)
                throw Refuse("An SVGA vector path is too long.");
            if (shape.Style is not { } style)
                continue;
            CheckColor(style.Fill);
            CheckColor(style.Stroke);
            CheckFinite(style.StrokeWidth, "stroke width");
            CheckFinite(style.MiterLimit, "miter limit");
            CheckFinite(style.LineDashI, "dash");
            CheckFinite(style.LineDashII, "dash");
            CheckFinite(style.LineDashIII, "dash");
            if (style.LineCap is < 0 or > 2 || style.LineJoin is < 0 or > 2)
                throw Refuse("An SVGA shape uses an unknown line cap or join.");
        }
    }

    private static void CheckTransform(SvgaTransform transform)
    {
        CheckFinite(transform.A, "transform");
        CheckFinite(transform.B, "transform");
        CheckFinite(transform.C, "transform");
        CheckFinite(transform.D, "transform");
        CheckFinite(transform.Tx, "transform");
        CheckFinite(transform.Ty, "transform");
    }

    private static void CheckColor(SvgaColor? color)
    {
        if (color is not { } value)
            return;
        CheckFinite(value.R, "colour");
        CheckFinite(value.G, "colour");
        CheckFinite(value.B, "colour");
        CheckFinite(value.A, "colour");
    }

    internal static void CheckFinite(float value, string what)
    {
        if (!float.IsFinite(value))
            throw Refuse($"An SVGA {what} is not a finite number.");
    }

    internal static InvalidDataException Refuse(string message) => new(message);

    internal static InvalidDataException Refuse(string message, Exception inner) => new(message, inner);
}
