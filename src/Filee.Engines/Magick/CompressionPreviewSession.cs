// The before/after picture preview in "Choose the compression" (#2092): reads one picture once, then renders the visible
// region really compressed at the quality on the slider, and measures the exact bytes of the whole picture when the
// slider rests. Both go through the same ImageEncoder steps as the conversion, so the size shown is the size written.

using Filee.Core.Formats;
using Filee.Core.Presets;
using ImageMagick;

namespace Filee.Engines.Magick;

/// <summary>
/// One picture open for the compression preview. The source is read and turned upright once (<see cref="Open"/>);
/// <see cref="RenderRegion"/> encodes the visible part quickly on every slider change, while <see cref="EncodeFull"/>
/// encodes the whole picture once the slider rests to give the exact output size.
/// </summary>
public sealed class CompressionPreviewSession : IDisposable
{
    /// <summary>Longest side of the source region encoded for the screen: a few milliseconds for JPG, about a second for AVIF.</summary>
    internal const int MaxRegionSide = 1280;

    /// <summary>
    /// Most output pixels encoded for the exact size. AVIF and JPEG XL take tens of seconds and gigabytes on a 48 MP
    /// picture, so beyond this only the zoomed area is shown and the exact size is left unknown.
    /// </summary>
    internal static long MaxFullEncodePixels(string target) => target is "avif" or "jxl" ? 24_000_000 : 64_000_000;

    private readonly string _path;
    private readonly Preset _preset;
    private readonly string _target;
    private readonly MagickImage _upright;
    private readonly double _scaleX;
    private readonly double _scaleY;

    private CompressionPreviewSession(string path, Preset preset, string target, MagickImage upright,
        double scaleX, double scaleY, bool isAnimation)
    {
        (_path, _preset, _target, _upright, _scaleX, _scaleY) = (path, preset, target, upright, scaleX, scaleY);
        IsAnimation = isAnimation;
    }

    /// <summary>The first frame of an animated source is shown; the window says so.</summary>
    public bool IsAnimation { get; }

    public bool HasAlpha => _upright.HasAlpha;

    /// <summary>The JPG's own quality, as ImageMagick reads it (0 when none or not a JPG).</summary>
    public int SourceQuality => _upright.Format == MagickFormat.Jpeg ? (int)_upright.Quality : 0;

    public uint OutputWidth { get; private init; }

    public uint OutputHeight { get; private init; }

    public long SourceBytes { get; private init; }

    /// <summary>
    /// Reads <paramref name="path"/> the way <see cref="MagickImageConverter"/> does and keeps its first frame, turned
    /// upright and turned as the preset says. Returns null when the picture can't be read.
    /// </summary>
    public static CompressionPreviewSession? Open(string path, Preset preset, CancellationToken cancellationToken = default)
    {
        if (FormatRegistry.Detect(path) is not { } source || !ImageEncoder.Sources.Contains(source.Id))
            return null;
        var target = preset.TargetFormat == BuiltInData.SameAsSource ? source.Id : preset.TargetFormat;
        var from = source.Id == "png" && Apng.IsAnimated(path) ? "apng" : AvifSequence.SourceFormat(source.Id, path);
        try
        {
            using var images = ImageReader.Read(path, from, preset, cancellationToken);
            var frames = ImageEncoder.SelectFrames(images, from, target);
            if (frames.Count == 0)
                return null;
            var upright = (MagickImage)frames[0].Clone();
            try
            {
                upright.AutoOrient();
                // Applied here so region coordinates are output coordinates; the region's ApplyOptions leaves turns out.
                ImageEncoder.Turn(upright, preset.Image);
                upright.Orientation = Orientation.TopLeft;
                if (upright.Depth > 8)
                    upright.Depth = 8;

                var (scaleX, scaleY, width, height) = OutputGeometry(upright.Width, upright.Height, preset.Image, target);
                return new CompressionPreviewSession(path, preset, target, upright, scaleX, scaleY,
                    from is "gif" or "webp" or "apng" or "mng" or "jxl" or AvifSequence.Format or "ani" or "aseprite" && images.Count > 1)
                {
                    OutputWidth = width,
                    OutputHeight = height,
                    SourceBytes = File.Exists(path) ? new FileInfo(path).Length : 0,
                };
            }
            catch
            {
                upright.Dispose();
                throw;
            }
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            return null;
        }
    }

    /// <summary>
    /// The scale from the upright source to the output and the output size, with the format's side cap. Custom sizing
    /// without locked aspect stretches to its exact box.
    /// </summary>
    internal static (double ScaleX, double ScaleY, uint Width, uint Height) OutputGeometry(
        uint width, uint height, ImageOptions options, string target)
    {
        var scale = ImageEncoder.ResizeScale(width, height, options);
        double outW, outH;
        if (options.CustomSize is { Width: > 0, Height: > 0 } custom && !custom.LockAspect)
        {
            outW = custom.ClampedWidth;
            outH = custom.ClampedHeight;
            scale = outH / Math.Max(1, height);
        }
        else
        {
            outW = width * scale;
            outH = height * scale;
        }
        var cap = Math.Min(1, ImageEncoder.MaxSide(target) / Math.Max(outW, outH));
        outW = Math.Max(1, Math.Floor(outW * cap));
        outH = Math.Max(1, Math.Floor(outH * cap));
        return (outW / Math.Max(1, (double)width), outH / Math.Max(1, (double)height), (uint)outW, (uint)outH);
    }

    /// <summary>
    /// Renders the visible box at <paramref name="x"/>, <paramref name="y"/> (in output pixels) as before and after pictures,
    /// really encoded at <paramref name="quality"/>. For the Fit view (<paramref name="zoomed"/> false) the whole picture
    /// is rendered down to at most <see cref="MaxRegionSide"/> px so the slider stays quick; the full encode replaces it
    /// once the slider rests.
    /// </summary>
    /// <returns>Owned images; the caller disposes both.</returns>
    public (MagickImage Before, MagickImage After) RenderRegion(Preset applied, int x, int y, int width, int height,
        int quality, bool zoomed, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sx = Math.Clamp(x / _scaleX, 0, _upright.Width);
        var sy = Math.Clamp(y / _scaleY, 0, _upright.Height);
        var sw = Math.Clamp(width / _scaleX, 1, _upright.Width - sx);
        var sh = Math.Clamp(height / _scaleY, 1, _upright.Height - sy);
        var cap = zoomed ? 1 : Math.Min(1, MaxRegionSide / Math.Max(sw, sh));
        // A viewport wider than the zoomed-area budget is rendered down to it; square pixels still follow the zoom.
        if (sw * cap > MaxRegionSide || sh * cap > MaxRegionSide)
            cap = Math.Min(MaxRegionSide / sw, MaxRegionSide / sh);
        var cropW = Math.Max(1, (int)Math.Round(sw * cap));
        var cropH = Math.Max(1, (int)Math.Round(sh * cap));
        var left = (int)Math.Clamp(Math.Round(sx), 0, Math.Max(0, _upright.Width - cropW));
        var top = (int)Math.Clamp(Math.Round(sy), 0, Math.Max(0, _upright.Height - cropH));

        var before = (MagickImage)_upright.Clone();
        try
        {
            before.Crop(new MagickGeometry(left, top, (uint)cropW, (uint)cropH));
            before.ResetPage();
            // Crop resets these; the encoder's "never raise a JPEG's quality" reads both.
            (before.Quality, before.Format) = (_upright.Quality, _upright.Format);
            var regionOptions = RegionOptions(applied, quality);
            // Before is shown at the output size too when the preset resizes (both sides under the line align).
            var shownW = Math.Max(1, (int)Math.Round(cropW * _scaleX * cap));
            var shownH = Math.Max(1, (int)Math.Round(cropH * _scaleY * cap));
            if (shownW != before.Width || shownH != before.Height)
                before.Resize((uint)shownW, (uint)shownH);

            var after = (MagickImage)before.Clone();
            try
            {
                (after.Quality, after.Format) = (before.Quality, before.Format);
                ImageEncoder.ApplyOptions(after, regionOptions, _target);
                var format = ImageEncoder.OutputFormat(_target, regionOptions, _path).Format;
                var encoded = after.ToByteArray(format);
                after.Dispose();
                after = new MagickImage(encoded);
                return (before, after);
            }
            catch
            {
                after.Dispose();
                throw;
            }
        }
        catch
        {
            before.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The quality <see cref="ImageEncoder.ApplyOptions"/> really uses on this picture at <paramref name="slider"/>:
    /// "Compress image" never raises a JPG's own quality, and "keep source quality" always keeps it. A size limit can
    /// lower this further; <see cref="EncodeFull"/> reports that final quality.
    /// </summary>
    public int EffectiveQuality(ImageOptions options, int slider)
    {
        var quality = Math.Clamp(slider, 1, 100);
        var source = _target == "jpg" && _upright.Format == MagickFormat.Jpeg && _upright.Quality is > 0 and <= 100
            ? (int)_upright.Quality : 0;
        if (source > 0 && (options.TurnsOrMirrors || options.MaxCompression))
            quality = Math.Min(quality, source);
        if (source > 0 && options.KeepSourceQuality)
            quality = source;
        return quality;
    }

    /// <summary>
    /// Encodes the whole picture exactly as the conversion does and returns the real byte count and the quality it
    /// ended up using (a source-quality cap or size limit can lower it). <see cref="Result.TooLarge"/> is true when the
    /// picture is above <see cref="MaxFullEncodePixels"/> and only the zoomed area is available.
    /// </summary>
    public Result EncodeFull(Preset applied, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var outputPixels = (double)OutputWidth * OutputHeight;
        if (outputPixels > MaxFullEncodePixels(_target))
            return new Result(null, EffectiveQuality(applied.Image, applied.Image.Quality), true);

        using var prepared = (MagickImage)_upright.Clone();
        prepared.Quality = _upright.Quality;
        prepared.Format = _upright.Format;
        ImageEncoder.ApplyOptions(prepared, applied.Image, _target);
        if (applied.Image.TrimTransparent)
            ImageEncoder.TrimTransparentBorders(prepared);
        var (bytes, quality, width, height) = ImageEncoder.MeasureOne(prepared, applied.Image, _target, _path, cancellationToken);
        return new Result(bytes, quality, false, width, height);
    }

    /// <summary>The options for a screen region: the full preset minus the steps that need the whole picture.</summary>
    private ImageOptions RegionOptions(Preset applied, int quality)
    {
        var options = applied.Image.Clone();
        options.Quality = Math.Clamp(quality, 1, 100);
        (options.Resize, options.CustomSize, options.MinShortEdge) = (ResizeMode.None, null, null);
        options.Rotation = ImageRotation.None;
        options.Flip = ImageFlip.None;
        options.CleanScan = CleanScanMode.Off;
        options.TrimTransparent = false;
        options.RemoveBackground = false;
        options.MaxSizeMb = 0;
        options.MinSizeMb = 0;
        options.TargetSizeBytes = null;
        return options;
    }

    public void Dispose() => _upright.Dispose();

    /// <summary>The exact output of <see cref="EncodeFull"/>: null bytes when it is too large or refused.</summary>
    public sealed record Result(long? Bytes, int Quality, bool TooLarge, uint Width = 0, uint Height = 0);
}
