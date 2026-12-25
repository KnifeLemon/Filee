// Parts of a slide's look as pictures, for a writer whose format can't say them (OdpWriter): what lies behind a shape, a
// group or a text, what lies over a shape, or a shape's whole body with the effects that change it. Each part is drawn
// as the renderer draws it on the page, found once in few pixels, then drawn as large as it is.

using Filee.Engines.Rendering;
using SkiaSharp;

namespace Filee.Engines.Slides;

/// <summary>A picture (PNG, see-through where it shows nothing) and the area of the slide it takes, in points.</summary>
internal sealed record SlidePart(byte[] Png, SKRect Area);

internal sealed partial class SlideRenderer
{
    /// <summary>Pixels of the picture a part, or what is in a group, is looked for in before it is drawn.</summary>
    private const float ProbePixels = 60_000;

    /// <summary>Parts drawn for one deck at most; those after them are left out.</summary>
    private const int MaxParts = 5000;

    private int _parts;

    /// <summary>The shadows, glow and reflection of a shape (and, for a flat one, its contour), without the shape.</summary>
    public SlidePart? Behind(SlideShape shape, SKMatrix parent, SlideEffects effects, SKSize page) => Part(page, () =>
    {
        var parts = Pieces(shape, parent, page);
        return canvas =>
        {
            if (parts.Mirrored is not null)
                Reflections(canvas, effects, parts.Mirrored);
            if (parts.Whole is not null)
                Behind(canvas, effects, parts.Whole);
            if (shape.ThreeD is { IsFlat: true, ContourWidth: > 0 })
                parts.Solid?.Under(canvas);
        };
    });

    /// <summary>The inner shadow of a flat shape and the light and shade of its bevelled edge, without the shape.</summary>
    public SlidePart? Over(SlideShape shape, SKMatrix parent, SKSize page) => Part(page, () =>
    {
        var parts = Pieces(shape, parent, page);
        return canvas =>
        {
            parts.Solid?.Over(canvas);
            if (shape.Effects is { InnerShadow: not null } effects && parts.Body is not null)
                Inner(canvas, effects, parts.Body);
        };
    });

    /// <summary>A shape's body with all its effects, without its text (which its reflection shows).</summary>
    public SlidePart? Body(SlideShape shape, SKMatrix parent, SKSize page) => Part(page, () =>
    {
        var parts = Pieces(shape, parent, page);
        return canvas =>
        {
            if (parts.Body is null)
                return;
            Reflections(canvas, shape.Effects ?? new SlideEffects(), parts.Mirrored ?? parts.Body);
            Behind(canvas, shape.Effects ?? new SlideEffects(), parts.Body);
            Finished(canvas, shape.Effects ?? new SlideEffects(), parts.Body);
        };
    });

    /// <summary>What lies behind a shape's text: what <paramref name="behind"/> leaves of the effects of its runs.</summary>
    public SlidePart? BehindText(SlideShape shape, SKMatrix parent, SKSize page, Func<SlideEffects, SlideEffects> behind) => Part(page, () =>
    {
        var parts = Pieces(shape, parent, page);
        var groups = parts.Text?.Items.Select(EffectsOf).OfType<SlideEffects>().Distinct().Select(e => (Effects: behind(e), Subject: Letters(parts.Text, null, null, e))).ToList() ?? [];
        return canvas =>
        {
            foreach (var (effects, subject) in groups)
            {
                Reflections(canvas, effects, subject);
                Behind(canvas, effects, subject);
            }
        };
    });

    /// <summary>A shape's text as it is drawn, with the effects of its runs.</summary>
    public SlidePart? Words(SlideShape shape, SKMatrix parent, SKSize page) => Part(page, () =>
    {
        var drawn = new PageContent(page.Width, page.Height);
        if (Pieces(shape, parent, page).Text is { } text)
            AddText(drawn, text, null);
        return canvas => drawn.Draw(canvas);
    });

    /// <summary>The shadows, glow and reflection of a group as a whole, without the group.</summary>
    public SlidePart? Behind(SlideGroup group, SKMatrix parent, SKSize page) => Part(page, () =>
    {
        var drawn = new PageContent(page.Width, page.Height);
        _effectGroups++;
        Children(drawn, group, parent.PreConcat(Local(group)));
        _effectGroups--;
        var subject = Drawn(drawn, parent.PreConcat(Local(group, mirror: false)), new SKRect(0, 0, group.Bounds.Width, group.Bounds.Height));
        return canvas =>
        {
            Reflections(canvas, group.Effects ?? new SlideEffects(), subject);
            Behind(canvas, group.Effects ?? new SlideEffects(), subject);
        };
    });

    /// <summary>The shadows, glow and reflection of a table as a whole, without the table.</summary>
    public SlidePart? Behind(SlideTable table, SKMatrix parent, SKSize page) => Part(page, () =>
    {
        var drawn = new PageContent(page.Width, page.Height);
        _effectGroups++;
        var size = Table(drawn, table, parent.PreConcat(Local(table)));
        _effectGroups--;
        var subject = Drawn(drawn, parent.PreConcat(Local(table, mirror: false)), SKRect.Create(size));
        return canvas =>
        {
            Reflections(canvas, table.Effects ?? new SlideEffects(), subject);
            Behind(canvas, table.Effects ?? new SlideEffects(), subject);
        };
    });

    /// <summary>The fill of a cell with its bevelled edge, <paramref name="size"/> points large; null for a cell without.</summary>
    public SlidePart? Bevelled(SlideTableCell cell, SKSize size) => Part(size, () =>
    {
        var solid = Bevelled(cell, size, SKMatrix.Identity);
        return canvas =>
        {
            if (solid is null || cell.Fill is not { } fill)
                return;
            canvas.ClipRect(SKRect.Create(size));
            using var path = new SKPath();
            path.AddRect(SKRect.Create(size));
            SlidePaint.Fill(canvas, path, fill, SKRect.Create(size), _images);
            solid.Over(canvas);
        };
    });

    /// <summary>A slide's background with its effects, over white.</summary>
    public SlidePart? Background(Slide slide, SKSize page) => Part(page, () => canvas =>
    {
        canvas.ClipRect(SKRect.Create(page));
        canvas.Clear(SKColors.White);
        Background(canvas, slide, SKRect.Create(page));
    });

    /// <summary>What a shape's effects are about, as <see cref="Shape"/> takes them.</summary>
    private (Subject? Body, Subject? Whole, Subject? Mirrored, PageContent? Text, Solid3D? Solid) Pieces(SlideShape shape, SKMatrix parent, SKSize page)
    {
        var matrix = parent.PreConcat(Local(shape));
        var upright = parent.PreConcat(Local(shape, mirror: false));
        var solid = Solid(shape, matrix);
        var body = shape.Fill is not null || shape.Line is not null ? Body(shape, matrix, upright, solid) : null;
        if (shape.Text is not { IsEmpty: false } frame)
            return (body, body, body, null, solid);
        var text = ShapeText(new PageContent(page.Width, page.Height), shape, frame, upright, solid);
        var words = Letters(text, upright, new SKRect(0, 0, shape.Bounds.Width, shape.Bounds.Height));
        var all = Together(body, words);
        return (body, shape.Fill is null ? all : body, all, text, solid);
    }

    /// <summary>What <paramref name="prepare"/>'s drawing shows, up to a quarter of the page beyond its edges; null when it shows nothing.</summary>
    private SlidePart? Part(SKSize page, Func<Action<SKCanvas>> prepare)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (++_parts > MaxParts || !(page.Width > 0 && page.Height > 0))
            return null;
        var draw = prepare();
        if (Area(page, draw) is not { } area)
            return null;
        var limit = _effectPixels > MaxTotalPixels ? MaxLatePixels : MaxBakePixels;
        var scale = Math.Min(SharpScale, MathF.Sqrt(limit / (area.Width * area.Height)));
        using var full = Pixels(area, scale, draw);
        _effectPixels += (long)full.Width * full.Height;
        if (Shown(full) is not { } used)
            return null;
        using var cut = new SKBitmap();
        if (!full.ExtractSubset(cut, used))
            return null;
        using var data = cut.Encode(SKEncodedImageFormat.Png, 100);
        return data is null ? null : new SlidePart(data.ToArray(), SKRect.Create(area.Left + used.Left / scale, area.Top + used.Top / scale, used.Width / scale, used.Height / scale));
    }

    /// <summary>About where a drawing shows something, up to a quarter of the page beyond its edges; null for nowhere.</summary>
    private static SKRect? Area(SKSize page, Action<SKCanvas> draw)
    {
        var reach = SKRect.Inflate(new SKRect(0, 0, page.Width, page.Height), page.Width / 4, page.Height / 4);
        var coarse = MathF.Sqrt(ProbePixels / Math.Max(1, reach.Width * reach.Height));
        using var probe = Pixels(reach, coarse, draw);
        return Shown(probe) is { } shown
            ? SKRect.Create(reach.Left + (shown.Left - 1) / coarse, reach.Top + (shown.Top - 1) / coarse, (shown.Width + 2) / coarse, (shown.Height + 2) / coarse)
            : null;
    }

    private static SKBitmap Pixels(SKRect area, float scale, Action<SKCanvas> draw)
    {
        var bitmap = new SKBitmap(new SKImageInfo(Math.Clamp((int)MathF.Ceiling(area.Width * scale), 1, 16384), Math.Clamp((int)MathF.Ceiling(area.Height * scale), 1, 16384),
            SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(scale);
        canvas.Translate(-area.Left, -area.Top);
        draw(canvas);
        return bitmap;
    }

    /// <summary>The smallest box of a picture's pixels that show something; null for none.</summary>
    private static SKRectI? Shown(SKBitmap bitmap)
    {
        var pixels = bitmap.GetPixelSpan();
        var (left, top, right, bottom) = (bitmap.Width, bitmap.Height, -1, -1);
        for (var y = 0; y < bitmap.Height; y++)
        {
            var row = pixels.Slice(y * bitmap.RowBytes, bitmap.Width * 4);
            for (var x = 0; x < bitmap.Width; x++)
            {
                if (row[x * 4 + 3] == 0)
                    continue;
                (left, right) = (Math.Min(left, x), Math.Max(right, x));
                top = Math.Min(top, y);
                bottom = y;
            }
        }
        return right < 0 ? null : new SKRectI(left, top, right + 1, bottom + 1);
    }
}
