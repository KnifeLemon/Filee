// Renders a text watermark onto an ImageMagick image using SkiaSharp, matching the live preview in WatermarkWindow.

using System.Runtime.InteropServices;
using Filee.Core.Presets;
using ImageMagick;
using SkiaSharp;

namespace Filee.Engines.Magick;

public static class WatermarkComposer
{
    public static void Apply(IMagickImage<byte> image, ImageWatermarkOptions options)
    {
        var opts = options.Clamped();
        if (string.IsNullOrWhiteSpace(opts.Text) || opts.Opacity <= 0)
            return;

        var width = (int)image.Width;
        var height = (int)image.Height;
        if (width <= 0 || height <= 0)
            return;

        using var pixels = image.GetPixels();
        var raw = pixels.ToByteArray(PixelMapping.RGBA) ?? [];
        if (raw.Length < width * height * 4)
            return;

        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var surface = SKSurface.Create(info);
        if (surface is null)
            return;

        using (var baseBitmap = new SKBitmap(info))
        {
            Marshal.Copy(raw, 0, baseBitmap.GetPixels(), width * height * 4);
            surface.Canvas.DrawBitmap(baseBitmap, 0, 0);
        }

        DrawWatermark(surface.Canvas, width, height, opts);

        var outBytes = new byte[width * height * 4];
        using (var snapshot = surface.Snapshot())
        {
            var handle = GCHandle.Alloc(outBytes, GCHandleType.Pinned);
            try
            {
                snapshot.ReadPixels(info, handle.AddrOfPinnedObject(), width * 4, 0, 0);
            }
            finally
            {
                handle.Free();
            }
        }

        image.ReadPixels(outBytes, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.RGBA));
    }

    public static void DrawWatermark(SKCanvas canvas, int width, int height, ImageWatermarkOptions options)
    {
        var opts = options.Clamped();
        if (string.IsNullOrWhiteSpace(opts.Text) || opts.Opacity <= 0)
            return;

        var color = ParseColor(opts.Color);
        var alpha = (byte)Math.Clamp((int)Math.Round(opts.Opacity * 255.0 / 100.0), 0, 255);
        color = color.WithAlpha(alpha);

        var style = new SKFontStyle(
            opts.Bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
            SKFontStyleWidth.Normal,
            opts.Italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);

        var familyName = string.IsNullOrWhiteSpace(opts.FontFamily)
            ? SKTypeface.Default.FamilyName
            : opts.FontFamily;
        using var typeface = SKTypeface.FromFamilyName(familyName, style) ?? SKTypeface.Default;

        using var font = new SKFont(typeface, opts.FontSize)
        {
            Edging = SKFontEdging.Antialias,
            Embolden = opts.Bold && typeface.FontWeight < (int)SKFontStyleWeight.SemiBold,
            SkewX = opts.Italic && typeface.FontSlant == SKFontStyleSlant.Upright ? -0.25f : 0f,
        };

        using var paint = new SKPaint
        {
            Color = color,
            IsAntialias = true,
        };

        var lines = opts.Text.Replace("\r\n", "\n").Split('\n');
        var lineHeight = font.Spacing;
        var totalHeight = lineHeight * lines.Length;

        void DrawAt(float cx, float cy)
        {
            canvas.Save();
            canvas.Translate(cx, cy);
            canvas.RotateDegrees(opts.Rotation);
            var y = -totalHeight / 2f + lineHeight * 0.78f;
            foreach (var line in lines)
            {
                canvas.DrawText(line, 0, y, SKTextAlign.Center, font, paint);
                y += lineHeight;
            }
            canvas.Restore();
        }

        if (!opts.Repeat)
        {
            DrawAt(width / 2f, height / 2f);
            return;
        }

        var usableW = Math.Max(1, width - opts.MarginX * 2);
        var usableH = Math.Max(1, height - opts.MarginY * 2);
        var cols = Math.Max(1, opts.DensityX);
        var rows = Math.Max(1, opts.DensityY);

        for (var r = 0; r < rows; r++)
        {
            var y = rows == 1
                ? height / 2f
                : opts.MarginY + usableH * (r + 0.5f) / rows;
            for (var c = 0; c < cols; c++)
            {
                var x = cols == 1
                    ? width / 2f
                    : opts.MarginX + usableW * (c + 0.5f) / cols;
                DrawAt(x, y);
            }
        }
    }

    private static SKColor ParseColor(string hex)
    {
        if (SKColor.TryParse(hex, out var parsed))
            return parsed;
        if (!hex.StartsWith('#') && SKColor.TryParse("#" + hex, out parsed))
            return parsed;
        return SKColors.White;
    }
}
