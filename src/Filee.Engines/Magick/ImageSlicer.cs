// "Slice into pictures" (#1701): cuts a rendered page or tall picture into PNG tiles of one aspect ratio, padding
// the last one with the preset's background colour so every tile has the exact ratio. Works on any tall picture,
// including a full-size screenshot from a browser and Filee's own HTML / MHTML → PNG route.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using ImageMagick;

namespace Filee.Engines.Magick;

/// <summary>Turning one tall PNG into a numbered sequence of same-ratio PNG tiles.</summary>
internal static class ImageSlicer
{
    /// <summary>Largest source picture kept in memory; a bigger one is scaled down before slicing.</summary>
    public const int MaxSourcePixels = 64_000_000;

    /// <summary>Largest total pixels written across all tiles of one picture.</summary>
    public const long MaxTotalTilePixels = 200_000_000;

    /// <summary>Largest height of one tile; a taller one scales the source down.</summary>
    public const int MaxTileSide = 16_000;

    /// <summary>The tile layout of one picture.</summary>
    public sealed record Geometry(int Width, int Height, int TileHeight, int Step, IReadOnlyList<int> Tops)
    {
        public int Count => Tops.Count;
    }

    /// <summary>
    /// Computes the tile size, step and top edges of <paramref name="width"/> × <paramref name="height"/> picture for
    /// <paramref name="options"/>. Every tile has the exact ratio (its last rows may be padding). Refuses with a
    /// <see cref="ConversionRefusedException"/> when the ratio is invalid or the tile limit / pixel budget is exceeded.
    /// </summary>
    public static Geometry Plan(int width, int height, ImageSlicesOptions options)
    {
        if (width <= 0 || height <= 0)
            throw new ConversionRefusedException("error.slices_empty_picture");
        if (!ImageSlicesOptions.TryParseRatio(options.Ratio, out var ratio))
            throw new ConversionRefusedException("error.slices_invalid_ratio", options.Ratio);

        var scale = options.EffectiveScalePercent / 100.0;
        var w = Math.Max(1, (int)Math.Round(width * scale));
        var h = Math.Max(1, (int)Math.Round(height * scale));
        var pixels = (long)w * h;
        if (pixels > MaxSourcePixels)
        {
            var down = Math.Sqrt(MaxSourcePixels / (double)pixels);
            w = Math.Max(1, (int)Math.Floor(w * down));
            h = Math.Max(1, (int)Math.Floor(h * down));
        }

        var tileHeight = Math.Max(1, (int)Math.Round(w / ratio));
        if (tileHeight > MaxTileSide)
        {
            var down = (double)MaxTileSide / tileHeight;
            w = Math.Max(1, (int)Math.Floor(w * down));
            h = Math.Max(1, (int)Math.Floor(h * down));
            tileHeight = Math.Max(1, (int)Math.Round(w / ratio));
        }

        var overlap = (int)Math.Round(tileHeight * options.EffectiveOverlapPercent / 100.0);
        var step = Math.Max(1, tileHeight - overlap);
        var count = h <= tileHeight ? 1 : 1 + (int)Math.Ceiling((double)(h - tileHeight) / step);
        var maxTiles = options.EffectiveMaxTiles;
        if (count > maxTiles)
            throw new ConversionRefusedException("error.too_many_slices", $"{count} > {maxTiles}");
        if ((long)count * w * tileHeight > MaxTotalTilePixels)
            throw new ConversionRefusedException("error.slices_too_large", $"{count} tiles");

        var tops = new int[count];
        for (var i = 0; i < count; i++)
            tops[i] = i * step;
        return new Geometry(w, h, tileHeight, step, tops);
    }

    /// <summary>Reads <paramref name="step"/>'s PNG, applies its image options once, and writes the tiles.</summary>
    public static IReadOnlyList<string> Slice(ConversionStep step, IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var options = step.Preset.Image.Slices ?? throw new InvalidOperationException("No slice options on the step.");
        using var image = new MagickImage(step.InputPath, ImageReader.WithoutTiffLayers());
        ImageEncoder.ApplyOptions(image, step.Preset.Image, "png", null);
        var geometry = Plan((int)image.Width, (int)image.Height, options);
        var background = ImageEncoder.ParseColor(options.EffectiveBackground);
        progress?.Report(0.2);

        var planned = new List<(int Top, string Output, string Temp)>(geometry.Count);
        for (var i = 0; i < geometry.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (step.Output.Allocate("png", $"_p{i + 1}") is not { } output)
                continue;
            var directory = Path.GetDirectoryName(Path.GetFullPath(output))!;
            var temp = Path.Combine(directory, $".{Path.GetFileName(output)}.{Guid.NewGuid():N}.tmp");
            planned.Add((geometry.Tops[i], output, temp));
        }
        if (planned.Count == 0)
            return [];

        try
        {
            var written = new List<string>(planned.Count);
            for (var i = 0; i < planned.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (top, output, temp) = planned[i];
                using var tile = new MagickImage(background, (uint)geometry.Width, (uint)geometry.TileHeight);
                var height = Math.Min(geometry.TileHeight, geometry.Height - top);
                if (height > 0)
                {
                    using var part = image.Clone();
                    part.Crop(new MagickGeometry(0, top, (uint)geometry.Width, (uint)height) { IgnoreAspectRatio = true });
                    tile.Composite(part, 0, 0, CompositeOperator.Over);
                }
                tile.Alpha(AlphaAction.Remove);
                tile.Depth = 8;
                if (step.Preset.Image.MaxCompression)
                {
                    tile.Settings.SetDefine(MagickFormat.Png, "compression-level", "9");
                    tile.Settings.SetDefine(MagickFormat.Png, "compression-filter", "5");
                }
                tile.Write(temp, MagickFormat.Png);
                File.Move(temp, output, overwrite: true);
                written.Add(output);
                progress?.Report(0.2 + 0.8 * (i + 1) / planned.Count);
            }
            return written;
        }
        finally
        {
            foreach (var (_, _, temp) in planned)
                if (File.Exists(temp))
                    File.Delete(temp);
        }
    }
}
