// Effects and 3D of PPTX shapes, pictures, groups and text into the slide model (SlideEffects, SlideThreeD), ECMA-376
// Part 1, 20.1.8 and 20.1.5:
//
// - a:effectLst of the shape's spPr (or the placeholder's it inherits from), else of the theme effect style its
//   p:style effectRef names; of a run's a:rPr (or the list styles it inherits from); of a group's grpSpPr: outerShdw
//   (with its scale, lean and alignment), innerShdw, prstShdw, glow, softEdge, blur, fillOverlay and reflection.
// - a:effectDag where it says no more than a list could: containers of siblings, or a tree of one effect
//   (SimpleDag). SlideCapabilities names the others.
// - prstShdw: the standard's twenty presets (20.1.10.56) are named, not measured; Preset makes an outer shadow of each.
// - The same of a table as a whole (a:tblPr, else the a:tblBg of its style) and of the slide's background (p:bgPr).
// - a:cell3D of a table cell (or of its table's style): the bevel of its edge.
// - a:scene3d (the camera: SlideCamera; the light rig) and a:sp3d (extrusion, contour, bevels, material) of the same
//   spPr, else of the theme effect style, and of a:bodyPr for letters.

using System.Xml.Linq;
using SkiaSharp;

namespace Filee.Engines.Slides;

internal sealed partial class PptxSlideReader
{
    /// <summary>Angles in DrawingML are 60 000ths of a degree.</summary>
    private const double AngleUnit = 60000;

    /// <summary>The largest blur, glow, soft edge or shadow distance read, in points.</summary>
    private const float MaxEffectLength = 500;

    /// <summary>Containers in one another in an effect DAG at most.</summary>
    private const int MaxDagDepth = 16;

    /// <summary>The effects of a shape from its spPr chain, else from the theme effect style its effectRef names; null for none.</summary>
    private SlideEffects? Effects(SlideContext context, string part, IEnumerable<XElement?> properties, XElement? style)
    {
        var list = properties.Select(EffectElement).FirstOrDefault(e => e is not null) ?? EffectElement(ThemeEffect(context, style));
        var reference = style?.Element(A + "effectRef");
        return Effects(context, part, list, reference is null ? null : context.Colors.Color(reference));
    }

    /// <summary>The a:effectLst or a:effectDag of a shape's, group's or run's properties.</summary>
    internal static XElement? EffectElement(XElement? properties) => properties?.Element(A + "effectLst") ?? properties?.Element(A + "effectDag");

    /// <summary>The effects of an a:effectLst or a:effectDag; null for none, or for a DAG the renderer doesn't draw.</summary>
    private SlideEffects? Effects(SlideContext context, string part, XElement? list, SKColor? placeholder)
    {
        if (list is null || (list.Name.LocalName == "effectDag" ? SimpleDag(list) : list.Elements().ToList()) is not { Count: > 0 } effects)
            return null;
        SKColor ColorOf(XElement effect) => context.Colors.Color(effect, placeholder) ?? SKColors.Black;
        var shadows = new List<SlideShadow>();
        var result = new SlideEffects();
        foreach (var effect in effects)
        {
            switch (effect.Name.LocalName)
            {
                case "outerShdw":
                    shadows.Add(Offset(effect, ColorOf(effect)) with
                    {
                        ScaleX = Scale(effect, "sx"),
                        ScaleY = Scale(effect, "sy"),
                        SkewX = Angle(effect, "kx"),
                        SkewY = Angle(effect, "ky"),
                        Align = Alignment((string?)effect.Attribute("algn")),
                        TurnsWithShape = Flag(effect.Attribute("rotWithShape"), true),
                    });
                    break;
                case "prstShdw":
                    shadows.AddRange(PresetShadow((string?)effect.Attribute("prst"), Offset(effect, ColorOf(effect))));
                    break;
                case "innerShdw":
                    result = result with { InnerShadow = Offset(effect, ColorOf(effect)) };
                    break;
                case "glow" when Length(effect, "rad") > 0:
                    result = result with { Glow = new SlideGlow(ColorOf(effect), Length(effect, "rad")) };
                    break;
                case "softEdge":
                    result = result with { SoftEdge = Length(effect, "rad") };
                    break;
                case "blur" when Length(effect, "rad") > 0:
                    result = result with { Blur = new SlideBlur(Length(effect, "rad"), Flag(effect.Attribute("grow"), true)) };
                    break;
                case "fillOverlay" when Fill(context, part, effect, placeholder, null, out _) is { } fill:
                    result = result with { Overlay = new SlideFillOverlay(fill, Blend((string?)effect.Attribute("blend"))) };
                    break;
                case "reflection":
                    result = result with { Reflection = Reflected(effect) };
                    break;
            }
        }
        result = result with { Shadow = shadows.ElementAtOrDefault(0), SecondShadow = shadows.ElementAtOrDefault(1) };
        return result.IsNone ? null : result;
    }

    private static float Length(XElement effect, string name) => Math.Clamp(Points(Number(effect.Attribute(name))), 0, MaxEffectLength);

    private static float Fraction(XElement effect, string name, double fallback) => (float)Math.Clamp(Number(effect.Attribute(name), fallback) / 100000, 0, 1);

    private static float Scale(XElement effect, string name, double fallback = 100000) => (float)Math.Clamp(Number(effect.Attribute(name), fallback) / 100000, -100, 100);

    private static float Angle(XElement effect, string name, double fallback = 0) => (float)(Number(effect.Attribute(name), fallback) / AngleUnit % 360);

    /// <summary>A shadow's colour, blur and offset (dist along dir, clockwise from the right).</summary>
    private static SlideShadow Offset(XElement effect, SKColor color)
    {
        var distance = Length(effect, "dist");
        var direction = Angle(effect, "dir") * Math.PI / 180;
        return new SlideShadow(color, Length(effect, "blurRad"), (float)(distance * Math.Cos(direction)), (float)(distance * Math.Sin(direction)));
    }

    private static SlideReflection Reflected(XElement r) =>
        new(Fraction(r, "stA", 100000), Fraction(r, "endA", 0), Fraction(r, "endPos", 100000), Length(r, "dist"), Length(r, "blurRad"))
        {
            StartPosition = Fraction(r, "stPos", 0),
            // Without a direction or a scale of its own a reflection would lie on the shape: below it, mirrored, then.
            Direction = Angle(r, "dir", 90 * AngleUnit),
            FadeDirection = Angle(r, "fadeDir", 90 * AngleUnit),
            ScaleX = Scale(r, "sx"),
            ScaleY = Scale(r, "sy", -100000),
            SkewX = Angle(r, "kx"),
            SkewY = Angle(r, "ky"),
            Align = Alignment((string?)r.Attribute("algn")),
            TurnsWithShape = Flag(r.Attribute("rotWithShape"), true),
        };

    /// <summary>The point of the box an ST_RectAlignment names, as fractions of it; the middle of the bottom without one.</summary>
    private static SKPoint Alignment(string? value) => value switch
    {
        "tl" => new(0, 0),
        "t" => new(0.5f, 0),
        "tr" => new(1, 0),
        "l" => new(0, 0.5f),
        "ctr" => new(0.5f, 0.5f),
        "r" => new(1, 0.5f),
        "bl" => new(0, 1),
        "br" => new(1, 1),
        _ => new(0.5f, 1),
    };

    private static SKBlendMode Blend(string? value) => value switch
    {
        "mult" => SKBlendMode.Multiply,
        "screen" => SKBlendMode.Screen,
        "darken" => SKBlendMode.Darken,
        "lighten" => SKBlendMode.Lighten,
        _ => SKBlendMode.SrcOver,
    };

    /// <summary>
    /// The shadows a preset shadow (ST_PresetShadowVal, 20.1.10.56) stands for: the standard names them ("Back Left
    /// Perspective Shadow"), the shares and leans are Filee's.
    /// </summary>
    private static IEnumerable<SlideShadow> PresetShadow(string? preset, SlideShadow shadow)
    {
        var (left, right) = (new SKPoint(1, 1), new SKPoint(0, 1));
        SlideShadow Leaning(float height, float lean, SKPoint align) => shadow with { ScaleY = height, SkewX = lean, Align = align };
        SlideShadow Sized(float size, SKPoint align) => shadow with { ScaleX = size, ScaleY = size, Align = align };
        // The other side of the shape, for the box shadows: its light edge.
        var light = shadow with { Color = SKColors.White.WithAlpha(shadow.Color.Alpha), OffsetX = -shadow.OffsetX, OffsetY = -shadow.OffsetY };
        return preset switch
        {
            "shdw3" => [Leaning(0.5f, 40, left)],
            "shdw4" => [Leaning(0.5f, -40, right)],
            "shdw7" => [Leaning(-0.5f, 40, left)],
            "shdw8" => [Leaning(-0.5f, -40, right)],
            "shdw10" => [Sized(1.25f, new(1, 1))],
            "shdw11" => [Leaning(1, 45, left)],
            "shdw12" => [Leaning(1, -45, right)],
            // Two shadows, the second twice as far and half as dark.
            "shdw13" => [shadow, shadow with { OffsetX = 2 * shadow.OffsetX, OffsetY = 2 * shadow.OffsetY, Color = shadow.Color.WithAlpha((byte)(shadow.Color.Alpha / 2)) }],
            "shdw15" => [Leaning(-1, 45, left)],
            "shdw16" => [Leaning(-1, -45, right)],
            "shdw17" => [shadow, light],
            "shdw18" => [light, shadow],
            "shdw19" => [Leaning(0.5f, 0, new(0.5f, 1))],
            "shdw20" => [Leaning(-0.5f, 0, new(0.5f, 1))],
            // 1, 2, 5, 6 and the small ones (9, 14): the shape's shadow at one of its corners.
            _ => [shadow],
        };
    }

    /// <summary>
    /// The effects of an a:effectDag that a list could hold: each effect once (two shadows at most) in containers of
    /// siblings, or alone in a tree. Null for any other: effects built on one another, on alpha masks or on blends.
    /// </summary>
    internal static List<XElement>? SimpleDag(XElement dag)
    {
        var effects = new List<XElement>();
        var shadows = 0;
        bool Read(XElement container, int depth)
        {
            var own = container.Elements().Where(e => e.Name.LocalName != "extLst").ToList();
            if (depth > MaxDagDepth || (string?)container.Attribute("type") == "tree" && own.Count > 1)
                return false;
            foreach (var effect in own)
            {
                switch (effect.Name.LocalName)
                {
                    case "cont":
                        if (!Read(effect, depth + 1))
                            return false;
                        break;
                    case "outerShdw" or "prstShdw":
                        if (++shadows > 2)
                            return false;
                        effects.Add(effect);
                        break;
                    case "innerShdw" or "glow" or "softEdge" or "blur" or "fillOverlay" or "reflection":
                        if (effects.Any(e => e.Name == effect.Name))
                            return false;
                        effects.Add(effect);
                        break;
                    // The shape itself, which is drawn anyway.
                    case "effect" when (string?)effect.Attribute("ref") is "fillLine" or "fill" or "line":
                        break;
                    default:
                        return false;
                }
            }
            return true;
        }
        return Read(dag, 0) ? effects : null;
    }

    /// <summary>The theme effect style (a:effectStyle) a p:style effectRef names, or null.</summary>
    private static XElement? ThemeEffect(SlideContext context, XElement? style)
    {
        var index = (int)Number(style?.Element(A + "effectRef")?.Attribute("idx"));
        return index >= 1 ? context.FormatScheme?.Element(A + "effectStyleLst")?.Elements(A + "effectStyle").ElementAtOrDefault(index - 1) : null;
    }

    /// <summary>The solid a shape makes, from its spPr chain (else its theme effect style); null for a flat one.</summary>
    private SlideThreeD? ThreeD(SlideContext context, IEnumerable<XElement?> properties, XElement? style)
    {
        var chain = properties.OfType<XElement>().ToList();
        var theme = ThemeEffect(context, style);
        var scene = chain.Select(p => p.Element(A + "scene3d")).FirstOrDefault(e => e is not null) ?? theme?.Element(A + "scene3d");
        var shape = chain.Select(p => p.Element(A + "sp3d")).FirstOrDefault(e => e is not null) ?? theme?.Element(A + "sp3d");
        if (scene is null && shape is null)
            return null;
        var reference = style?.Element(A + "effectRef");
        var placeholder = reference is null ? null : context.Colors.Color(reference);
        var camera = scene?.Element(A + "camera");
        var view = SlideCamera.Preset((string?)camera?.Attribute("prst"));
        if (camera?.Element(A + "rot") is { } rot)
            view = view with { Latitude = Angle(rot, "lat"), Longitude = Angle(rot, "lon"), Revolution = Angle(rot, "rev") };
        if (view.Perspective && camera?.Attribute("fov") is not null)
            view = view with { FieldOfView = Math.Clamp(Angle(camera, "fov"), 1, 150) };
        var (x, y, z) = SlideCamera.Turn(view.Latitude, view.Longitude, view.Revolution);

        SKColor? Colored(string name) => shape?.Element(A + name) is { } element ? context.Colors.Color(element, placeholder) : null;
        float Depth(string name) => shape is null ? 0 : Math.Clamp(Points(Number(shape.Attribute(name))), 0, 10_000);
        var three = new SlideThreeD(x, y, z, Depth("extrusionH"), Colored("extrusionClr"), view.Perspective, view.Skew, view.SkewAngle)
        {
            FieldOfView = view.FieldOfView,
            BevelTop = Bevel(shape?.Element(A + "bevelT")),
            BevelBottom = Bevel(shape?.Element(A + "bevelB")),
            ContourWidth = Depth("contourW"),
            ContourColor = Colored("contourClr"),
            Elevation = shape is null ? 0 : Math.Clamp(Points(Number(shape.Attribute("z"))), -10_000, 10_000),
            Material = NonEmpty((string?)shape?.Attribute("prstMaterial")),
            Light = Light(scene?.Element(A + "lightRig")),
        };
        return three.IsFlat && !three.HasSurface ? null : three;
    }

    private static SlideBevel? Bevel(XElement? bevel) => bevel is not null
        && Points(Number(bevel.Attribute("w"), 76200)) is > 0 and var width && Points(Number(bevel.Attribute("h"), 76200)) is > 0 and var height
        ? new SlideBevel(Math.Min(width, 1000), Math.Min(height, 1000), NonEmpty((string?)bevel.Attribute("prst")) ?? "circle")
        : null;

    private static SlideLight Light(XElement? rig) =>
        new(NonEmpty((string?)rig?.Attribute("rig")) ?? "threePt", NonEmpty((string?)rig?.Attribute("dir")) ?? "t", rig?.Element(A + "rot") is { } turn ? Angle(turn, "rev") : 0);

    /// <summary>The bevelled edge of a table cell (a:cell3D); null for none.</summary>
    private static SlideThreeD? CellBevel(XElement? cell) => Bevel(cell?.Element(A + "bevel")) is { } bevel
        ? new SlideThreeD(0, 0, 0, 0) { BevelTop = bevel, Material = NonEmpty((string?)cell!.Attribute("prstMaterial")) ?? "plastic", Light = Light(cell.Element(A + "lightRig")) }
        : null;
}
