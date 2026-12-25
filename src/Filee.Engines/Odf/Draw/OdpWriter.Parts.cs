// Effects ODF has no words for, as pictures beside the shape they belong to (SlideRenderer.Parts draws them):
//
// - Behind a shape: shadows that are scaled or lean, second shadows, reflections that lean, are blurred or show the
//   shape's text, a contour, and the glow of a shape that is text only.
// - Behind a shape's text: glow, reflection and such shadows of its runs. A run's plain shadow is fo:text-shadow.
// - Over a shape: its inner shadow, and the light and shade of its bevelled edge.
// - Instead of the shape's fill and line: the whole body where it is blurred or has a second fill blended over it.
// - Behind a group: its shadows, glow and reflection as a whole.
//
// Shape and pictures are a group, the text above the pictures that lie on the shape. Text stays text everywhere: what
// would change its letters themselves (an inner shadow, blur, soft edges, a second fill, letters as solids) is left out,
// as are glow and reflection of text in tables and on turned solids, effects other than those behind a group, and the
// bevels, contours and materials of turned or extruded shapes, which ODF's extrusions don't have. LosesEffects tells.

using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Slides;
using Filee.Engines.Typesetting;
using SkiaSharp;

namespace Filee.Engines.Odf.Draw;

internal sealed partial class OdpWriter
{
    /// <summary>Points of blur a reflection written as a mirrored copy of its shape loses at most.</summary>
    private const float UnseenBlur = 1;

    private (Shaper Shaper, SlideRenderer Renderer)? _drawer;

    /// <summary>The pictures of elements, which are written twice (Masters).</summary>
    private readonly Dictionary<(SlideElement Element, SKMatrix Parent, string Part), (string Path, SKRect Area)?> _parts = [];

    private SKSize Page => new(_deck.Width, _deck.Height);

    private SlideRenderer Drawer
    {
        get
        {
            if (_drawer is null)
            {
                var shaper = new Shaper();
                _drawer = (shaper, new SlideRenderer(new FontResolver(), shaper, _token));
            }
            return _drawer.Value.Renderer;
        }
    }

    // ───────────────────────── What ODF can say ─────────────────────────

    /// <summary>A shadow that is the outline moved, along the page.</summary>
    private static SlideShadow? Plain(SlideShadow? shadow, SKMatrix matrix)
    {
        if (shadow is not { IsPlain: true })
            return null;
        if (!shadow.TurnsWithShape || matrix.MapVector(1, 0) is not { Length: > 0 } along)
            return shadow;
        var (cos, sin) = (along.X / along.Length, along.Y / along.Length);
        return shadow with { OffsetX = shadow.OffsetX * cos - shadow.OffsetY * sin, OffsetY = shadow.OffsetX * sin + shadow.OffsetY * cos, TurnsWithShape = false };
    }

    /// <summary>The effects of a run's text that go behind it as a picture: all but a plain shadow.</summary>
    private static SlideEffects BehindRun(SlideEffects effects) => new()
    {
        Shadow = effects.Shadow is { IsPlain: true } ? null : effects.Shadow,
        SecondShadow = effects.SecondShadow,
        Glow = effects.Glow,
        Reflection = effects.Reflection,
    };

    /// <summary>The effects of the runs of a text; none twice.</summary>
    private static List<SlideEffects> RunEffects(SlideTextFrame? text) =>
        text is null ? [] : [.. text.Paragraphs.SelectMany(p => HDocumentWalker.InlinesOf(p.Inlines)).OfType<HText>().Select(t => t.Format.Layout?.Effects).OfType<SlideEffects>().Where(e => !e.IsNone).Distinct()];

    /// <summary>A reflection written as a mirrored copy of its shape (<see cref="Reflection"/>): pictures don't fade that way.</summary>
    private static bool IsCopied(SlideShape shape) =>
        shape is { Effects.Reflection: { IsPlain: true, Blur: <= UnseenBlur } reflection, ThreeD: null or { IsFlat: true, HasSurface: false }, Text: null or { IsEmpty: true } }
        && shape.Fill is not PictureFill && (shape.Fill is not null || shape.Line is not null) && (reflection.TurnsWithShape || shape.Rotation == 0);

    /// <summary>Whether effects or 3D of the deck are lost in the file, beyond those the deck's reader names.</summary>
    public static bool LosesEffects(SlideDeck deck)
    {
        var open = new Stack<SlideElement>(deck.Slides.SelectMany(s => s.Elements));
        static bool Changes(SlideEffects? effects) => effects is { } e && (e.InnerShadow is not null || e.Blur is not null || e.Overlay is not null || e.SoftEdge > 0);
        while (open.Count > 0)
        {
            switch (open.Pop())
            {
                case SlideGroup group:
                    if (Changes(group.Effects))
                        return true;
                    foreach (var child in group.Children)
                        open.Push(child);
                    break;
                case SlideTable table:
                    if (table.Rows.SelectMany(r => r.Cells).SelectMany(c => RunEffects(c.Text)).Any(e => Changes(e) || !BehindRun(e).IsNone))
                        return true;
                    break;
                case SlideShape shape:
                    var text = shape.Text is { IsEmpty: false } frame ? frame : null;
                    var turned = shape.ThreeD is { IsFlat: false };
                    var runs = RunEffects(text);
                    if (text is { ThreeD: not null } || runs.Any(Changes) || turned && runs.Any(e => !BehindRun(e).IsNone)
                        || text is not null && shape.Fill is null && shape.Line is null && Changes(shape.Effects)
                        || turned && shape.ThreeD is { } three && (three.HasSurface || three.BevelBottom is not null || three.Material is not (null or "warmMatte" or "matte" or "legacyMatte"))
                        || turned && Changes(shape.Effects))
                        return true;
                    break;
            }
        }
        return false;
    }

    /// <summary>What the deck's note names: what its reader left out, and the effects its file here loses.</summary>
    public static IReadOnlyList<LeftOutPart> LeftOut(SlideDeck deck) => LosesEffects(deck) ? SlideLeftOut.With(deck.LeftOut, "effects") : deck.LeftOut;

    // ───────────────────────── Pictures ─────────────────────────

    /// <summary>Writes a shape with the pictures its effects need; false when it needs none.</summary>
    private bool Composed(StringBuilder sb, SlideShape shape, SKMatrix parent, SKMatrix matrix)
    {
        var text = shape.Text is { IsEmpty: false } frame ? frame : null;
        var effects = shape.Effects is { IsNone: false } own ? own : null;
        var turned = shape.ThreeD is { IsFlat: false };
        var solid = shape.ThreeD is { IsFlat: true, HasSurface: true };
        var runs = !turned && RunEffects(text).Any(e => !BehindRun(e).IsNone);
        if (effects is null && !solid && !runs || shape.Chart is not null)
            return false;

        var filled = shape.Fill is not null || shape.Line is not null;
        var isOver = filled && !turned && (effects?.InnerShadow is not null || solid);
        var isWhole = filled && !turned && (effects is { Blur: not null } or { Overlay: not null } || isOver && effects is { SoftEdge: > 0 });
        // What ODF says of the shape itself; the rest goes behind it.
        var said = effects is null ? null : new SlideEffects
        {
            Shadow = Plain(effects.Shadow, matrix),
            Glow = filled ? effects.Glow : null,
            SoftEdge = effects.SoftEdge,
            Reflection = IsCopied(shape) ? effects.Reflection : null,
        };
        var behind = effects is null ? new SlideEffects() : new SlideEffects
        {
            Shadow = said!.Shadow is null ? effects.Shadow : null,
            SecondShadow = effects.SecondShadow,
            Glow = said.Glow is null ? effects.Glow : null,
            Reflection = said.Reflection is null ? effects.Reflection : null,
        };
        if (isWhole)
            behind = new SlideEffects();
        var under = isWhole || behind.IsNone && !solid ? null : Drawn(shape, parent, "behind", () => Drawer.Behind(shape, parent, behind, Page));
        var whole = isWhole ? Drawn(shape, parent, "body", () => Drawer.Body(shape, parent, Page)) : null;
        var over = isOver && whole is null ? Drawn(shape, parent, "over", () => Drawer.Over(shape, parent, Page)) : null;
        var letters = runs ? Drawn(shape, parent, "text", () => Drawer.BehindText(shape, parent, Page, BehindRun)) : null;

        var bare = shape.Copy();
        bare.Effects = said is { IsNone: false } ? said : null;
        if (!turned)
            bare.ThreeD = null;
        if (under is null && whole is null && over is null && letters is null)
        {
            Shape(sb, bare, matrix);
            return true;
        }
        sb.Append($"<draw:g{_layer}>");
        Part(sb, under, null);
        // Text goes over what lies on the shape, and over what lies behind the text on the shape.
        var apart = text is not null && filled && (whole is not null || over is not null || letters is not null);
        if (whole is not null)
        {
            Part(sb, whole, shape);
        }
        else
        {
            if (!filled)
                Part(sb, letters, null);
            if (apart)
                bare.Text = null;
            Shape(sb, bare, matrix);
            Part(sb, over, null);
        }
        if (filled)
            Part(sb, letters, null);
        if (apart)
        {
            var words = shape.Copy();
            (words.Fill, words.Line, words.Paths, words.Effects, words.Name, words.Description) = (null, null, [], null, null, null);
            if (!turned)
                words.ThreeD = null;
            Shape(sb, words, matrix);
        }
        sb.Append("</draw:g>");
        return true;
    }

    /// <summary>The groups with effects around what is being written.</summary>
    private int _effectGroups;

    /// <summary>The picture behind a group with effects; nothing for one without.</summary>
    private void BehindGroup(StringBuilder sb, SlideGroup group, SKMatrix parent)
    {
        if (group.Effects is { HasUnder: true })
            Part(sb, Drawn(group, parent, "behind", () => Drawer.Behind(group, parent, Page)), null);
    }

    /// <summary>A part's picture in the package and where it goes; null when it shows nothing.</summary>
    private (string Path, SKRect Area)? Drawn(SlideElement element, SKMatrix parent, string part, Func<SlidePart?> draw)
    {
        if (!_parts.TryGetValue((element, parent, part), out var known))
            _parts[(element, parent, part)] = known = draw() is { } drawn ? (_media.Add(drawn.Png, _limits), drawn.Area) : null;
        return known;
    }

    /// <summary>A part's picture in a frame, in place of <paramref name="shape"/> (its name, description and link) or beside one.</summary>
    private void Part(StringBuilder sb, (string Path, SKRect Area)? part, SlideShape? shape)
    {
        if (part is not var (path, area))
            return;
        var style = Graphic(" draw:fill=\"none\" draw:stroke=\"none\" draw:auto-grow-height=\"false\" draw:auto-grow-width=\"false\"");
        var place = new Place(area.Left, area.Top, area.Width, area.Height, 0, false, new SKPoint(area.MidX, area.MidY));
        sb.Append($"<draw:frame{(shape is null ? "" : Name(shape))} draw:style-name=\"{style}\"{_layer} {Placement(place)}>")
          .Append($"<draw:image xlink:href=\"{OdfXml.Escape(path)}\" xlink:type=\"simple\" xlink:show=\"embed\" xlink:actuate=\"onLoad\"/>")
          .Append(shape is null ? "" : Events(shape) + Description(shape)).Append("</draw:frame>");
    }
}
