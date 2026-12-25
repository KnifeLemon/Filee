// The shapes a 글맵시 (한글's text art) can have: their OWPML names (textShape) and the numbers HWP 5.0 has for them, with
// the points their curves go by.
//
// HWPML's document numbers the shapes and neither names nor shows them. The names and their order here are OWPML's as far
// as known, not checked against a published list. 한글 comes with a file of 25 styles of text art
// (Toolbox/Preset/textart_preset.hwp) that has 21 of the numbers, each with its point, a picture of the page and one of
// each style: what they look like fits the name at that number in all of them. The mirrored ones among the others are
// taken from those (Drawn). Shapes that no style has and whose name doesn't say what they are have no curve here, and
// names after RECTANGLE no number.

namespace Filee.Engines.Hwp.Hwpx;

/// <param name="Name">OWPML textShape.</param>
/// <param name="Points">The points in thousandths of the box, as 한글 writes them; null = not known.</param>
/// <param name="Kind">How it is drawn; null = not known.</param>
internal sealed record TextArtShape(string Name, HPoint[]? Points = null, HTextWarpKind? Kind = null, bool FlipHorizontal = false, bool FlipVertical = false)
{
    /// <summary>The box itself: the text is stretched over it and not bent.</summary>
    public const string Plain = "RECTANGLE";

    /// <summary>Points of a shape that are read at most; 한글's have two.</summary>
    public const int MaxPoints = 16;

    /// <summary>The shapes by their HWP number.</summary>
    public static readonly IReadOnlyList<TextArtShape> Numbered =
    [
        new("PARALLELOGRAM"),
        new("INVERTED_PARALLELOGRAM"),
        new("INVERTED_UPWARD_CASCADE", [new(1000, 708)], HTextWarpKind.Taper, FlipVertical: true),
        new("INVERTED_DOWNWARD_CASCADE", [new(0, 708)], HTextWarpKind.Taper, FlipHorizontal: true, FlipVertical: true),
        new("UPWARD_CASCADE", [new(1000, 292)], HTextWarpKind.Taper),
        new("DOWNWARD_CASCADE", [new(0, 292)], HTextWarpKind.Taper, FlipHorizontal: true),
        new("REDUCE_RIGHT", null, HTextWarpKind.Reduce),
        new("REDUCE_LEFT", null, HTextWarpKind.Reduce, FlipHorizontal: true),
        new("ISOSCELES_TRAPEZOID", [new(300, 0)], HTextWarpKind.Trapezoid),
        new("INVERTED_ISOSCELES_TRAPEZOID", [new(300, 1000)], HTextWarpKind.Trapezoid, FlipVertical: true),
        new("TOP_RIBBON_RECTANGLE", [new(500, 383)], HTextWarpKind.Notch),
        new("BOTTOM_RIBBON_RECTANGLE", [new(500, 617)], HTextWarpKind.Notch, FlipVertical: true),
        new("CHEVRON_DOWN", [new(0, 752)], HTextWarpKind.Chevron, FlipVertical: true),
        new("CHEVRON", [new(0, 248)], HTextWarpKind.Chevron),
        new("BOW_TIE", [new(500, 383)], HTextWarpKind.BowTie),
        new("HEXAGON", [new(0, 248)], HTextWarpKind.Hexagon),
        new("WAVE1", [new(1000, 250), new(500, 1000)], HTextWarpKind.Wave),
        new("WAVE2", null, HTextWarpKind.Wave, FlipHorizontal: true),
        new("WAVE3", null, HTextWarpKind.Hill, FlipVertical: true),
        new("WAVE4", [new(0, 250), new(500, 1000)], HTextWarpKind.Hill),
        new("LEFT_TILT_CYLINDER"),
        new("RIGHT_TILT_CYLINDER"),
        new("BOTTOM_WIDE_CYLINDER", [], HTextWarpKind.Bowl),
        new("TOP_WIDE_CYLINDER", [], HTextWarpKind.Bowl, FlipVertical: true),
        new("THIN_CURVE_UP1"),
        new("THIN_CURVE_UP2"),
        new("THIN_CURVE_DOWN1"),
        new("THIN_CURVE_DOWN2"),
        new("INVERSED_FINGERNAIL"),
        new("FINGERNAIL"),
        new("GINKO_LEAF1"),
        new("GINKO_LEAF2"),
        new("INFLATE_RIGHT", [new(500, 250)], HTextWarpKind.Grow),
        new("INFLATE_LEFT", [new(500, 250)], HTextWarpKind.Grow, FlipHorizontal: true),
        new("INFLATE_UP_CONVEX", [], HTextWarpKind.Fan, FlipVertical: true),
        new("INFLATE_BOTTOM_CONVEX", [], HTextWarpKind.Fan),
        new("DEFLATE_TOP", [new(500, 580)], HTextWarpKind.SunkenTop),
        new("DEFLATE_BOTTOM", [new(500, 421)], HTextWarpKind.SunkenTop, FlipVertical: true),
        new("DEFLATE", null, HTextWarpKind.Deflate),
        new("INFLATE", [new(0, 197)], HTextWarpKind.Inflate),
        new("INFLATE_TOP", null, HTextWarpKind.RoundTop),
        new("INFLATE_BOTTOM", null, HTextWarpKind.RoundTop, FlipVertical: true),
        new(Plain, [new(500, 1000)]),
    ];

    /// <summary>Shapes whose number isn't known but whose name says what they are.</summary>
    private static readonly TextArtShape[] Others =
    [
        new("ARCH_UP", null, HTextWarpKind.Arch),
        new("ARCH_DOWN", null, HTextWarpKind.Arch, FlipVertical: true),
    ];

    private static readonly Dictionary<string, TextArtShape> ByName =
        Numbered.Concat(Others).ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>The shape of a name; null for one that isn't known.</summary>
    public static TextArtShape? Of(string? name) => name is null ? null : ByName.GetValueOrDefault(name);

    /// <summary>The HWP number, or null.</summary>
    public int? Number
    {
        get
        {
            for (var i = 0; i < Numbered.Count; i++)
            {
                if (Numbered[i].Name == Name)
                    return i;
            }
            return null;
        }
    }

    /// <summary>
    /// How the text is bent, by the first of <paramref name="points"/> or, without any, of the shape's own; null for the
    /// plain box and for shapes that aren't drawn.
    /// </summary>
    public HTextWarp? Drawn(IReadOnlyList<HPoint> points)
    {
        if (Kind is not { } kind)
            return null;
        var amount = kind switch
        {
            HTextWarpKind.Reduce or HTextWarpKind.Wave or HTextWarpKind.Hill or HTextWarpKind.Grow => 0.25,
            HTextWarpKind.Deflate => 0.3,
            HTextWarpKind.RoundTop => 0.42,
            HTextWarpKind.Fan => 0.25,
            HTextWarpKind.Bowl => 0.07,
            HTextWarpKind.Arch => 0.5,
            _ => 0,
        };
        if ((points.Count > 0 ? points : Points ?? []) is { Count: > 0 } known && kind is not (HTextWarpKind.Fan or HTextWarpKind.Bowl or HTextWarpKind.Arch))
        {
            var point = known[0];
            amount = kind == HTextWarpKind.Trapezoid ? Math.Min(point.X, 1000L - point.X) / 1000.0
                : (FlipVertical ? 1000L - point.Y : point.Y) / 1000.0;
        }
        return new HTextWarp(kind, Math.Clamp(amount, 0, 0.95), FlipHorizontal, FlipVertical);
    }
}
