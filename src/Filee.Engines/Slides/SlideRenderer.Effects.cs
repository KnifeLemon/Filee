// The slide renderer's effects (SlideEffects), of shapes and of runs of text (ECMA-376 Part 1, 20.1.8). What an effect
// is drawn about is a Subject: a shape's body (its outlines, or the solid it makes in 3D), its text with it where the
// shape has no fill, or the runs of a text frame that share the same effects.
//
// - Shadows: the subject's silhouette in the shadow colour, scaled, leaning and moved by the offset, then blurred, under
//   the subject. A second one lies under the first.
// - Glow: the silhouette grown by part of the radius and blurred over the rest, in the glow colour, under the subject.
// - Reflection: the subject mirrored at the edge of its box (after the gap), faded between the start and end opacity and
//   blurred. It shows a shape's text whether the shape has a fill or not.
// - Fill overlay: the second fill blended over the subject, inside its silhouette.
// - Inner shadow: the shadow colour inside the silhouette where the silhouette, moved and blurred, doesn't reach.
// - Soft edges: the subject faded towards its outline: the silhouette shrunk by half the radius and blurred, as a mask.
// - Blur: the whole subject blurred, cut off at its bounds unless it grows.
//
// What needs no pixels stays vector: hard shadows and reflections (text in them as glyph outlines, so a PDF doesn't
// hold the text twice), overlays, and the shape under its effects. Blurred parts are pictures of their own area only
// (Bake), as fine as the blur needs, and only as large as the canvas shows. Text that is itself blurred or softened is
// a picture with the real text over it, invisible, so it can still be searched and copied.
//
// Hostile input: radii and offsets are bounded, a picture has at most MaxBakePixels, and once a deck's pictures came to
// MaxTotalPixels the ones after them are coarser. Groups with effects are drawn with them only MaxEffectGroups deep.

using Filee.Engines.Rendering;
using SkiaSharp;

namespace Filee.Engines.Slides;

internal sealed partial class SlideRenderer
{
    /// <summary>Pixels per point of an effect's picture at least where it isn't blurred (144 dpi): a PDF's canvas is 1.</summary>
    private const float SharpScale = 2;

    /// <summary>Pixels a blur's sigma takes at least in an effect's picture: finer would show no more.</summary>
    private const float SigmaPixels = 5;

    /// <summary>Pixels of one effect's picture at most.</summary>
    private const long MaxBakePixels = 6_000_000;

    /// <summary>Pixels of a deck's effects drawn in full; those after them have at most <see cref="MaxLatePixels"/> each.</summary>
    private const long MaxTotalPixels = 4_000_000_000;

    private const long MaxLatePixels = 250_000;

    /// <summary>The largest radius and offset of an effect drawn, in points.</summary>
    private const float MaxRadius = 500, MaxOffset = 5000;

    /// <summary>
    /// The pages are drawn on canvases with layers (pictures, PDF). Off for Skia's SVG canvas, which draws what is in a
    /// layer without the layer: what needs one becomes a picture.
    /// </summary>
    public bool Layers { get; init; } = true;

    /// <summary>
    /// Groups with effects inside each other whose effects are drawn, from the outside in: each draws what is in it
    /// several times (behind it, mirrored, as it is), so every level more takes about six times as long.
    /// </summary>
    internal const int MaxEffectGroups = 3;

    /// <summary>The groups with effects around what is being drawn.</summary>
    private int _effectGroups;

    private long _effectPixels;

    /// <summary>What an effect is drawn about, in page coordinates.</summary>
    /// <param name="Body">Draws it; the flag says the canvas is a picture's (so text may be drawn as text).</param>
    /// <param name="Silhouette">Draws its outlines in one colour; null when only its drawing tells its outline (pictures).</param>
    /// <param name="Solid">Its silhouette is opaque, so its shadow is the silhouette in the shadow's colour.</param>
    /// <param name="Bounds">Holds everything it draws.</param>
    /// <param name="Frame">Its box's coordinates → the page's, without its own mirroring.</param>
    /// <param name="Box">The box shadows and reflections are scaled and mirrored about, in the frame.</param>
    internal sealed record Subject(Action<SKCanvas, bool> Body, Action<SKCanvas, SKColor>? Silhouette, bool Solid, SKRect Bounds, SKMatrix Frame, SKRect Box);

    // ───────────────────────── Shapes ─────────────────────────

    /// <summary>Draws a shape with its effects, 3D and text.</summary>
    private void Shape(PageContent page, SlideShape shape, SKMatrix parent)
    {
        var matrix = parent.PreConcat(Local(shape));
        // Text turns with its shape but isn't mirrored; a vertically flipped shape turns it upside down.
        var upright = parent.PreConcat(Local(shape, mirror: false));
        var solid = Solid(shape, matrix);
        var text = shape.Text is { IsEmpty: false } frame ? ShapeText(page, shape, frame, upright, solid) : null;
        var body = shape.Fill is not null || shape.Line is not null ? Body(shape, matrix, upright, solid) : null;
        if (shape.Effects is not { IsNone: false } effects)
        {
            if (body is not null)
                page.Draw(canvas => body.Body(canvas, false));
            if (text is not null)
                AddText(page, text, null);
            return;
        }

        var box = new SKRect(0, 0, shape.Bounds.Width, shape.Bounds.Height);
        var words = text is null ? null : Letters(text, upright, box);
        // Without a fill the text is what the effects are about, with the line there may be.
        var whole = shape.Fill is null && words is not null ? Together(body, words) : body;
        var mirrored = words is null ? body : Together(body, words);
        if (effects.HasUnder)
        {
            page.Draw(canvas =>
            {
                if (mirrored is not null)
                    Reflections(canvas, effects, mirrored);
                if (whole is not null)
                    Behind(canvas, effects, whole);
            });
        }
        if (body is not null)
            page.Draw(canvas => Finished(canvas, effects, body));
        if (text is not null)
            AddText(page, text, shape.Fill is null && effects.WithoutUnder() is { IsNone: false } on ? on : null);
    }

    /// <summary>Adds what a group drew (<paramref name="drawn"/>) with the effects of the group as a whole.</summary>
    private void GroupEffects(PageContent page, PageContent drawn, SlideEffects effects, SKMatrix frame, SKSize size)
    {
        var subject = Drawn(drawn, frame, new SKRect(0, 0, size.Width, size.Height));
        if (effects.HasUnder)
        {
            page.Draw(canvas =>
            {
                Reflections(canvas, effects, subject);
                Behind(canvas, effects, subject);
            });
        }
        AddText(page, drawn, effects.WithoutUnder() is { IsNone: false } own ? own : null, subject);
    }

    /// <summary>Everything on <paramref name="drawn"/> as one subject.</summary>
    private static Subject Drawn(PageContent drawn, SKMatrix frame, SKRect box)
    {
        void All(SKCanvas canvas, bool pixels) => Items(canvas, drawn.Items, pixels);
        return new Subject(All, null, false, Area(new SKSize(drawn.Width, drawn.Height), canvas => All(canvas, true)) ?? SKRect.Empty, frame, box);
    }

    /// <summary>Draws items of a page: glyphs as text on a picture's canvas, else as outlines.</summary>
    private static void Items(SKCanvas canvas, IEnumerable<PageItem> items, bool pixels)
    {
        foreach (var item in items)
        {
            canvas.Save();
            if (item is DrawingItem drawing)
                drawing.Drawing(canvas);
            else if (item is GlyphItem { Run: var run } && pixels)
                PageContent.DrawRun(canvas, run, run.Font.Typeface);
            else if (item is GlyphItem { Run: var outlined })
                SlideOutput.DrawOutlines(canvas, outlined);
            canvas.Restore();
        }
    }

    /// <summary>A shape's outlines, or the solid it makes in 3D, as the subject of its effects.</summary>
    private Subject Body(SlideShape shape, SKMatrix matrix, SKMatrix upright, Solid3D? solid)
    {
        var box = new SKRect(0, 0, shape.Bounds.Width, shape.Bounds.Height);
        var bounds = SKRect.Empty;
        foreach (var path in shape.Paths)
            bounds = Union(bounds, path.Path.Bounds);
        var width = shape.Line is { } line ? Math.Max(line.Width, SlideLine.Hairline) : 0;
        // Room for mitred corners and arrowheads.
        bounds = Finite(SKRect.Inflate(bounds, width * 5 + 1, width * 5 + 1));
        var isPicture = shape.Fill is PictureFill;
        var opaque = shape.Fill is null or SolidFill { Color.Alpha: 255 } && shape.Line?.Fill is null or SolidFill { Color.Alpha: 255 };
        if (solid is not null)
        {
            void Whole(SKCanvas canvas) => solid.Draw(canvas, () => Outlines(canvas, shape, solid.Face, box, null));
            var area = solid.Bounds(bounds);
            // (An SVG knows neither perspective nor a see-through whole.)
            var picture = !Layers && (!solid.IsAffine || solid.IsTranslucent);
            return new Subject((canvas, pixels) =>
            {
                if (picture && !pixels)
                    Bake(canvas, area, 0, Whole);
                else
                    Whole(canvas);
            }, null, false, area, upright, box);
        }
        return new Subject((canvas, _) => Outlines(canvas, shape, matrix, box, null),
            isPicture ? null : (canvas, color) => Outlines(canvas, shape, matrix, box, color), opaque && !isPicture, matrix.MapRect(bounds), upright, box);
    }

    /// <summary>
    /// A shape's outlines filled (with the veils of 3D-looking presets) and stroked through <paramref name="matrix"/>, or
    /// all of them in one <paramref name="color"/>.
    /// </summary>
    private void Outlines(SKCanvas canvas, SlideShape shape, SKMatrix matrix, SKRect box, SKColor? color)
    {
        canvas.Save();
        canvas.Concat(in matrix);
        if (shape.Fill is { } fill)
        {
            using var paint = color is { } tint ? new SKPaint { Color = tint, IsAntialias = true, Style = SKPaintStyle.Fill } : null;
            foreach (var path in shape.Paths.Where(p => p.Fill != PathFill.None))
            {
                if (paint is not null)
                {
                    canvas.DrawPath(path.Path, paint);
                    continue;
                }
                if (shape.IsMarker)
                {
                    // An SVG's canvas knows no blending: there the marker is half see-through.
                    var ink = SlidePaint.Representative(fill);
                    using var marker = new SKPaint
                    {
                        Color = Layers ? ink : ink.WithAlpha((byte)(ink.Alpha / 2)),
                        IsAntialias = true,
                        BlendMode = Layers ? SKBlendMode.Multiply : SKBlendMode.SrcOver,
                    };
                    canvas.DrawPath(path.Path, marker);
                    continue;
                }
                SlidePaint.Fill(canvas, path.Path, fill, box, _images);
                Veil(canvas, path);
            }
        }
        if (shape.Line is { } line)
            Stroke(canvas, shape.Paths.Where(p => p.Stroke).Select(p => p.Path).ToList(), color is { } ink ? line with { Fill = new SolidFill(ink) } : line, box);
        canvas.Restore();
    }

    // ───────────────────────── Text ─────────────────────────

    /// <summary>
    /// Adds laid-out text (page coordinates) with the effects of its runs, and <paramref name="shared"/> effects over all
    /// of it: each set of effects is drawn about all the runs that have it, together.
    /// </summary>
    /// <param name="all">What the shared effects are about, when it is more than the text.</param>
    private void AddText(PageContent page, PageContent text, SlideEffects? shared, Subject? all = null)
    {
        var groups = text.Items.Select(EffectsOf).Where(e => e is { IsNone: false }).Distinct().ToList();
        if (groups.Count == 0 && shared is null)
        {
            page.Add(text, SKMatrix.Identity);
            return;
        }
        // What is behind the text first, then the text, then what is over it.
        foreach (var effects in groups)
        {
            if (!effects!.HasUnder)
                continue;
            var subject = Letters(text, null, null, effects);
            page.Draw(canvas =>
            {
                Reflections(canvas, effects, subject);
                Behind(canvas, effects, subject);
            });
        }
        // A picture stands for text that is changed itself; the text stays over it, unseen.
        static bool Changed(SlideEffects? effects) => effects is { } e && (e.Blur is not null || e.SoftEdge > 0 || e.Overlay is not null);
        var whole = Changed(shared);
        foreach (var effects in whole ? [shared] : groups.Where(Changed).ToList())
        {
            var subject = whole ? all ?? Letters(text, null, null) : Letters(text, null, null, effects);
            page.Draw(canvas => Finished(canvas, effects!, subject));
        }
        foreach (var item in text.Items)
        {
            // (With their effects drawn the items have none left: a group's effects may still be to come.)
            var changed = whole || Changed(EffectsOf(item));
            if (item is GlyphItem { Run: var run })
                page.Add(new GlyphItem(run with { Color = changed ? run.Color.WithAlpha(1) : run.Color, Effects = null }));
            else if (item is DrawingItem drawing && !changed)
                page.Add(drawing with { Effects = null });
            else if (item is not DrawingItem)
                page.Add(item);
        }
        foreach (var effects in groups.Append(shared).Where(e => e?.InnerShadow is not null && !Changed(e)))
        {
            var subject = effects == shared ? all ?? Letters(text, null, null) : Letters(text, null, null, effects);
            page.Draw(canvas => Inner(canvas, effects!, subject));
        }
    }

    private static SlideEffects? EffectsOf(PageItem item) => item switch
    {
        GlyphItem glyphs => glyphs.Run.Effects,
        DrawingItem drawing => drawing.Effects,
        _ => null,
    };

    /// <summary>
    /// The runs of <paramref name="text"/> (page coordinates), or those with the effects <paramref name="only"/>, as the
    /// subject of effects; about their own bounds, in the frame they are turned in, without a frame given.
    /// </summary>
    private Subject Letters(PageContent text, SKMatrix? frame, SKRect? box, SlideEffects? only = null)
    {
        var items = text.Items.Where(i => i is GlyphItem or DrawingItem && (only is null || EffectsOf(i) == only) && i is not GlyphItem { Run.Color.Alpha: <= 1 }).ToList();
        var runs = items.OfType<GlyphItem>().Select(g => g.Run).Where(r => r.Glyphs.Length > 0).ToList();
        var outlined = items.OfType<DrawingItem>().Where(d => d.Letters is not null).ToList();
        var turn = frame ?? (runs.Count > 0 ? runs[0].Transform : outlined.Count > 0 ? outlined[0].Place : null) ?? SKMatrix.Identity;
        var back = turn.TryInvert(out var inverse) ? inverse : SKMatrix.Identity;
        var bounds = SKRect.Empty;
        var own = SKRect.Empty;
        foreach (var run in runs)
        {
            // From the ascenders to the baseline: descenders hang below the edge a reflection starts at, so take them in.
            var line = LineOf(run);
            var place = run.Transform ?? SKMatrix.Identity;
            own = Union(own, back.PreConcat(place).MapRect(line));
            bounds = Union(bounds, place.MapRect(SKRect.Inflate(line, run.Size, run.Size)));
        }
        foreach (var drawing in outlined)
        {
            var letters = drawing.Letters!;
            var room = letters.Line is { } line ? Math.Max(line.Width, SlideLine.Hairline) * 5 + 1 : 1;
            own = Union(own, back.PreConcat(drawing.Place).MapRect(letters.Box));
            bounds = Union(bounds, drawing.Place.MapRect(SKRect.Inflate(letters.Path.Bounds, room, room)));
        }
        void Vector(SKCanvas canvas, SKColor color)
        {
            foreach (var item in items)
                Ink(canvas, item, color);
        }
        var plain = items.All(HasOutline);
        return new Subject((canvas, pixels) => Items(canvas, items, pixels), plain ? Vector : null, plain && items.All(IsOpaque), Finite(bounds), turn, box ?? own);
    }

    /// <summary>A shape's body and its text as one subject, in the body's frame.</summary>
    private static Subject Together(Subject? body, Subject text)
    {
        if (body is null)
            return text;
        return new Subject((canvas, pixels) =>
            {
                body.Body(canvas, pixels);
                text.Body(canvas, pixels);
            },
            body.Silhouette is { } outline && text.Silhouette is { } letters
                ? (canvas, color) =>
                {
                    outline(canvas, color);
                    letters(canvas, color);
                }
        : null,
            body.Solid && text.Solid, Union(body.Bounds, text.Bounds), body.Frame, body.Box);
    }

    // ───────────────────────── Behind ─────────────────────────

    /// <summary>The shadows and glow of a subject.</summary>
    private void Behind(SKCanvas canvas, SlideEffects effects, Subject subject)
    {
        if (effects.SoftEdge > 0)
        {
            var hard = subject;
            subject = hard with { Body = (c, pixels) => Sharp(c, effects, hard, pixels), Silhouette = null, Solid = false };
        }
        if (effects.SecondShadow is { } second)
            Shadow(canvas, second, subject);
        if (effects.Shadow is { } first)
            Shadow(canvas, first, subject);
        if (effects.Glow is { Radius: > 0 } glow && float.IsFinite(glow.Radius) && glow.Color.Alpha > 0)
        {
            var radius = Math.Min(glow.Radius, MaxRadius);
            Bake(canvas, SKRect.Inflate(subject.Bounds, radius * 1.6f, radius * 1.6f), radius / 3, target =>
            {
                using var dilate = SKImageFilter.CreateDilate(radius / 2, radius / 2);
                using var blur = SKImageFilter.CreateBlur(radius / 3, radius / 3, dilate);
                using var tint = SKColorFilter.CreateBlendMode(glow.Color, SKBlendMode.SrcIn);
                using var filter = SKImageFilter.CreateColorFilter(tint, blur);
                using var paint = new SKPaint { ImageFilter = filter };
                target.SaveLayer(paint);
                Mask(target, subject);
                target.Restore();
            });
        }
    }

    /// <summary>The subject's silhouette in black on a picture's canvas, as opaque as the subject where only its drawing tells it.</summary>
    private static void Mask(SKCanvas canvas, Subject subject)
    {
        if (subject.Silhouette is { } silhouette)
            silhouette(canvas, SKColors.Black);
        else
            subject.Body(canvas, true);
    }

    private void Shadow(SKCanvas canvas, SlideShadow shadow, Subject subject)
    {
        if (shadow.Color.Alpha == 0)
            return;
        var place = Placed(subject, shadow.TurnsWithShape, shadow.Align, shadow.ScaleX, shadow.ScaleY, shadow.SkewX, shadow.SkewY, shadow.OffsetX, shadow.OffsetY);
        if (place is not { } move)
            return;
        var sigma = Sigma(shadow.Blur);
        // A hard shadow of an opaque shape is its silhouette in the shadow's colour: no pixels needed.
        if (sigma == 0 && subject is { Solid: true, Silhouette: { } silhouette } && (Layers || shadow.Color.Alpha == 255))
        {
            canvas.Save();
            using var veil = new SKPaint { Color = SKColors.Black.WithAlpha(shadow.Color.Alpha) };
            if (shadow.Color.Alpha < 255)
                canvas.SaveLayer(veil);
            canvas.Concat(in move);
            silhouette(canvas, shadow.Color.WithAlpha(255));
            if (shadow.Color.Alpha < 255)
                canvas.Restore();
            canvas.Restore();
            return;
        }
        Bake(canvas, SKRect.Inflate(move.MapRect(subject.Bounds), 3 * sigma, 3 * sigma), sigma, target =>
        {
            using var tint = SKColorFilter.CreateBlendMode(shadow.Color, SKBlendMode.SrcIn);
            using var blur = sigma > 0 ? SKImageFilter.CreateBlur(sigma, sigma) : null;
            using var filter = SKImageFilter.CreateColorFilter(tint, blur);
            using var paint = new SKPaint { ImageFilter = filter };
            target.SaveLayer(paint);
            target.Concat(in move);
            if (subject is { Solid: true, Silhouette: { } outline })
                outline(target, SKColors.Black);
            else
                subject.Body(target, true);
            target.Restore();
        });
    }

    /// <summary>
    /// The mapping of the page onto itself that puts a subject where its shadow or reflection lies: scaled and leaning
    /// about the aligned point of its box, then moved, along its own axes or (about the box's bounds) the page's. Null
    /// when it vanishes.
    /// </summary>
    private static SKMatrix? Placed(Subject subject, bool turns, SKPoint align, float scaleX, float scaleY, float skewX, float skewY, float offsetX, float offsetY)
    {
        static float Number(float value, float limit) => float.IsFinite(value) ? Math.Clamp(value, -limit, limit) : 0;
        static float Lean(float degrees) => MathF.Tan(Number(degrees, 85) * MathF.PI / 180);
        var frame = turns ? subject.Frame : SKMatrix.Identity;
        var box = turns ? subject.Box : subject.Frame.MapRect(subject.Box);
        var (x, y) = (box.Left + box.Width * Number(align.X, 1), box.Top + box.Height * Number(align.Y, 1));
        var move = new SKMatrix(Number(scaleX, 100), Lean(skewX), 0, Lean(skewY), Number(scaleY, 100), 0, 0, 0, 1);
        move = SKMatrix.CreateTranslation(x + Number(offsetX, MaxOffset), y + Number(offsetY, MaxOffset)).PreConcat(move).PreConcat(SKMatrix.CreateTranslation(-x, -y));
        if (!turns)
            return move;
        return frame.TryInvert(out var back) ? frame.PreConcat(move).PreConcat(back) : null;
    }

    private void Reflections(SKCanvas canvas, SlideEffects effects, Subject subject)
    {
        if (effects.Reflection is not { } reflection)
            return;
        var angle = float.IsFinite(reflection.Direction) ? reflection.Direction * MathF.PI / 180 : MathF.PI / 2;
        var height = Math.Max(1, subject.Box.Height);
        var distance = float.IsFinite(reflection.Distance) ? Math.Clamp(reflection.Distance, -height, 10 * height) : 0;
        var place = Placed(subject, reflection.TurnsWithShape, reflection.Align, reflection.ScaleX, reflection.ScaleY, reflection.SkewX, reflection.SkewY,
            distance * MathF.Cos(angle), distance * MathF.Sin(angle));
        if (place is not { } move)
            return;

        // The fade runs over the reflected box, along its direction.
        var frame = reflection.TurnsWithShape ? subject.Frame : SKMatrix.Identity;
        if (!frame.TryInvert(out var back))
            return;
        var image = back.PreConcat(move).PreConcat(subject.Frame).MapRect(subject.Box);
        var fadeAngle = float.IsFinite(reflection.FadeDirection) ? reflection.FadeDirection * MathF.PI / 180 : MathF.PI / 2;
        var along = new SKPoint(MathF.Cos(fadeAngle), MathF.Sin(fadeAngle));
        var reach = (Math.Abs(along.X) * image.Width + Math.Abs(along.Y) * image.Height) / 2;
        static float Fraction(float value, float fallback) => float.IsFinite(value) ? Math.Clamp(value, 0, 1) : fallback;
        var start = Fraction(reflection.StartPosition, 0);
        var end = Math.Max(Fraction(reflection.EndPosition, 1), start + 0.01f);
        SKPoint At(float share) => new(image.MidX + along.X * reach * (2 * share - 1), image.MidY + along.Y * reach * (2 * share - 1));
        static byte Alpha(float a) => (byte)Math.Round(Math.Clamp(float.IsFinite(a) ? a : 0, 0, 1) * 255);

        void Draw(SKCanvas target, bool pixels)
        {
            var sigma = Sigma(reflection.Blur);
            using var blur = sigma > 0 ? SKImageFilter.CreateBlur(sigma, sigma) : null;
            using var layer = new SKPaint { ImageFilter = blur };
            target.SaveLayer();
            target.SaveLayer(layer);
            target.Concat(in move);
            if (effects.WithoutUnder() is { IsNone: false } own)
                Sharp(target, own, subject, pixels);
            else
                subject.Body(target, pixels);
            target.Restore();
            var shown = back.MapRect(target.LocalClipBounds);
            target.Concat(in frame);
            Fade(target, shown, At(start), At(end), Alpha(reflection.StartAlpha), Alpha(reflection.EndAlpha));
            target.Restore();
        }
        var spread = 3 * Sigma(reflection.Blur);
        if (spread == 0 && Layers)
            Draw(canvas, false);
        else
            Bake(canvas, SKRect.Inflate(move.MapRect(subject.Bounds), spread, spread), 0, target => Draw(target, true));
    }

    /// <summary>
    /// Fades the layer that is open within <paramref name="area"/>: from one opacity at <paramref name="from"/> to the
    /// other at <paramref name="to"/>, even beyond them.
    /// </summary>
    private static void Fade(SKCanvas canvas, SKRect area, SKPoint from, SKPoint to, byte start, byte end)
    {
        // As a strip of pixels: PDF viewers show a gradient's opacity inside a mask as an even one.
        var (dx, dy) = (to.X - from.X, to.Y - from.Y);
        var length = MathF.Sqrt(dx * dx + dy * dy);
        if (!(length > 0) || !float.IsFinite(length))
            return;
        // Along the fade (x) and across it (y), about its start.
        var turn = new SKMatrix(dx / length, -dy / length, from.X, dy / length, dx / length, from.Y, 0, 0, 1);
        if (!turn.TryInvert(out var back))
            return;
        var reach = back.MapRect(area);
        using var mask = new SKPaint { BlendMode = SKBlendMode.DstIn };
        canvas.SaveLayer(mask);
        canvas.Concat(in turn);
        using var paint = new SKPaint { Color = SKColors.Black.WithAlpha(start) };
        if (reach.Left < 0)
            canvas.DrawRect(new SKRect(reach.Left, reach.Top, 0, reach.Bottom), paint);
        using var strip = new SKBitmap(new SKImageInfo(256, 1, SKColorType.Rgba8888, SKAlphaType.Premul));
        for (var i = 0; i < strip.Width; i++)
            strip.SetPixel(i, 0, SKColors.Black.WithAlpha((byte)Math.Round(start + (end - start) * (i + 0.5f) / strip.Width)));
        using (var image = SKImage.FromBitmap(strip))
            canvas.DrawImage(image, new SKRect(0, reach.Top, length, reach.Bottom), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        paint.Color = SKColors.Black.WithAlpha(end);
        if (reach.Right > length)
            canvas.DrawRect(new SKRect(length, reach.Top, reach.Right, reach.Bottom), paint);
        canvas.Restore();
    }

    // ───────────────────────── The subject itself ─────────────────────────

    /// <summary>The subject with the effects that change it: overlay, inner shadow, soft edges and blur.</summary>
    private void Finished(SKCanvas canvas, SlideEffects effects, Subject subject)
    {
        if (effects.Blur is { Radius: > 0 } blur && Sigma(blur.Radius) is > 0 and var sigma)
        {
            var spread = blur.Grows ? 3 * sigma : 0;
            Bake(canvas, SKRect.Inflate(subject.Bounds, spread, spread), sigma, target =>
            {
                if (!blur.Grows)
                    target.ClipRect(subject.Frame.MapRect(subject.Box));
                using var filter = SKImageFilter.CreateBlur(sigma, sigma);
                using var paint = new SKPaint { ImageFilter = filter };
                target.SaveLayer(paint);
                Sharp(target, effects, subject, true);
                target.Restore();
            });
            return;
        }
        Sharp(canvas, effects, subject);
    }

    /// <summary><see cref="Finished"/> before the blur.</summary>
    private void Sharp(SKCanvas canvas, SlideEffects effects, Subject subject, bool pixels = false)
    {
        var softened = effects.SoftEdge > 0 && float.IsFinite(effects.SoftEdge);
        if (!softened && effects.Overlay is null)
        {
            subject.Body(canvas, pixels);
            Inner(canvas, effects, subject);
            return;
        }
        if (!Layers && !pixels)
        {
            Bake(canvas, subject.Bounds, 0, target => Sharp(target, effects, subject, true));
            return;
        }
        canvas.SaveLayer();
        subject.Body(canvas, pixels);
        if (effects.Overlay is { } overlay)
        {
            using var blend = new SKPaint { BlendMode = overlay.Blend };
            canvas.SaveLayer(blend);
            var box = subject.Frame.MapRect(subject.Box);
            using (var area = new SKPath())
            {
                area.AddRect(subject.Bounds);
                SlidePaint.Fill(canvas, area, overlay.Fill, box, _images);
            }
            using var inside = new SKPaint { BlendMode = SKBlendMode.DstIn };
            canvas.SaveLayer(inside);
            if (subject.Silhouette is { } silhouette)
                silhouette(canvas, SKColors.Black);
            else
                subject.Body(canvas, pixels);
            canvas.Restore();
            canvas.Restore();
        }
        Inner(canvas, effects, subject);
        if (softened)
        {
            var radius = Math.Min(effects.SoftEdge, MaxRadius);
            using var fade = new SKPaint { BlendMode = SKBlendMode.DstIn };
            canvas.SaveLayer(fade);
            Bake(canvas, subject.Bounds, radius / 4, target =>
            {
                using var erode = SKImageFilter.CreateErode(radius / 2, radius / 2);
                using var filter = SKImageFilter.CreateBlur(radius / 4, radius / 4, erode);
                using var paint = new SKPaint { ImageFilter = filter };
                target.SaveLayer(paint);
                Mask(target, subject);
                target.Restore();
            });
            canvas.Restore();
        }
        canvas.Restore();
    }

    /// <summary>The inner shadow of a subject, over it.</summary>
    private void Inner(SKCanvas canvas, SlideEffects effects, Subject subject)
    {
        if (effects.InnerShadow is not { Color.Alpha: > 0 } shadow
            || Placed(subject, shadow.TurnsWithShape, shadow.Align, 1, 1, 0, 0, shadow.OffsetX, shadow.OffsetY) is not { } move)
            return;
        Bake(canvas, subject.Bounds, 0, target =>
        {
            target.DrawColor(shadow.Color, SKBlendMode.Src);
            var sigma = Sigma(shadow.Blur);
            using var blur = sigma > 0 ? SKImageFilter.CreateBlur(sigma, sigma) : null;
            using var hole = new SKPaint { BlendMode = SKBlendMode.DstOut, ImageFilter = blur };
            target.SaveLayer(hole);
            target.Concat(in move);
            Mask(target, subject);
            target.Restore();
            using var inside = new SKPaint { BlendMode = SKBlendMode.DstIn };
            target.SaveLayer(inside);
            Mask(target, subject);
            target.Restore();
        });
    }

    // ───────────────────────── Pictures ─────────────────────────

    /// <summary>Blur sigma for a blur radius in points.</summary>
    private static float Sigma(float radius) => float.IsFinite(radius) ? Math.Clamp(radius, 0, MaxRadius) / 2 : 0;

    /// <summary>
    /// Draws what <paramref name="draw"/> draws (in the canvas's coordinates) as a picture of <paramref name="area"/>, as
    /// much of it as the canvas shows: as fine as the canvas (<see cref="SharpScale"/> at least), or as a blur of
    /// <paramref name="sigma"/> needs.
    /// </summary>
    private void Bake(SKCanvas canvas, SKRect area, float sigma, Action<SKCanvas> draw)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (!canvas.LocalClipBounds.IntersectsWith(area))
            return;
        area = SKRect.Intersect(area, canvas.LocalClipBounds);
        if (!(area.Width > 0 && area.Height > 0) || !float.IsFinite(area.Width * area.Height))
            return;
        var matrix = canvas.TotalMatrix;
        var fine = Math.Max(matrix.MapVector(1, 0).Length, matrix.MapVector(0, 1).Length);
        var scale = Math.Clamp(float.IsFinite(fine) ? fine : 1, SharpScale, 64);
        if (sigma > 0)
            scale = Math.Min(scale, Math.Max(SigmaPixels / sigma, 0.05f));
        var limit = _effectPixels > MaxTotalPixels ? MaxLatePixels : MaxBakePixels;
        scale = Math.Min(scale, MathF.Sqrt(limit / (area.Width * area.Height)));
        // On whole pixels, so a picture as fine as the canvas falls on the canvas's own.
        var (left, top) = (Math.Floor(area.Left * scale), Math.Floor(area.Top * scale));
        var width = (int)Math.Clamp(Math.Ceiling(area.Right * scale) - left, 1, 16384);
        var height = (int)Math.Clamp(Math.Ceiling(area.Bottom * scale) - top, 1, 16384);
        _effectPixels += (long)width * height;
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var target = new SKCanvas(bitmap))
        {
            target.Clear(SKColors.Transparent);
            target.Translate((float)-left, (float)-top);
            target.Scale(scale);
            draw(target);
        }
        bitmap.SetImmutable();
        using var image = SKImage.FromBitmap(bitmap);
        var place = SKRect.Create((float)(left / scale), (float)(top / scale), width / scale, height / scale);
        canvas.DrawImage(image, place, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
    }

    private static SKRect Union(SKRect a, SKRect b) => a.IsEmpty ? b : b.IsEmpty ? a : SKRect.Union(a, b);

    /// <summary>A rectangle with numbers a canvas can take.</summary>
    private static SKRect Finite(SKRect rect)
    {
        static float Number(float value) => float.IsFinite(value) ? Math.Clamp(value, -1e6f, 1e6f) : 0;
        return new SKRect(Number(rect.Left), Number(rect.Top), Number(rect.Right), Number(rect.Bottom));
    }
}
