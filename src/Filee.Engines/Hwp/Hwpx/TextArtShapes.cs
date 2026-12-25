// The shapes a 글맵시 (한글's text art) can have: their OWPML names (textShape), the numbers HWP 5.0 has for them, the points
// their curves go by, and the curves.
//
// HWPML's document numbers the shapes and neither names nor shows them; the names and their order are those of the OWPML
// model Hancom publishes. What they look like was measured: each number was set in a document of its own, a text of ten
// by seven squares, and 한글 2024 asked for its picture of the page. In all shapes but those on circles, a point of the text
// u across and v down goes to
//
//   x = left(v) + (right(v) - left(v)) u,   y = top(u) + (bottom(u) - top(u)) v
//
// to a thousandth of the box, whatever its proportions. The four edges are written below as paths, in the notation of the
// slides' text warps (Slides/ShapeGeometry.ParseNotation), and lie within a hundredth of the box of what was measured.
// A shape whose point was moved keeps the curve of the unmoved one, more or less of it; 한글 then draws a slightly rounder
// or straighter one, up to 0.03 of the box away. Text on circles is in Typesetting/TextArtCircles.cs.

using Filee.Engines.Slides;

namespace Filee.Engines.Hwp.Hwpx;

/// <param name="Name">OWPML textShape.</param>
/// <param name="Points">The points in thousandths of the box, as 한글 writes them; empty for a shape that has none.</param>
/// <param name="Curve">The shape's edges in <see cref="Curves"/>, before it is mirrored; null for the box, and for circles.</param>
internal sealed record TextArtShape(string Name, HPoint[] Points, string? Curve = null, bool FlipHorizontal = false, bool FlipVertical = false)
{
    /// <summary>The box itself: the text is stretched over it and not bent.</summary>
    public const string Plain = "RECTANGLE";

    /// <summary>Points of a shape that are read at most; 한글's have two.</summary>
    public const int MaxPoints = 16;

    /// <summary>The shapes by their HWP number.</summary>
    public static readonly IReadOnlyList<TextArtShape> Numbered =
    [
        new("PARALLELOGRAM", [new(350, 1000)], "slant"),
        new("INVERTED_PARALLELOGRAM", [new(650, 1000)], "slant", FlipHorizontal: true),
        new("INVERTED_UPWARD_CASCADE", [new(1000, 708)], "taper", FlipVertical: true),
        new("INVERTED_DOWNWARD_CASCADE", [new(0, 708)], "taper", FlipHorizontal: true, FlipVertical: true),
        new("UPWARD_CASCADE", [new(1000, 292)], "taper"),
        new("DOWNWARD_CASCADE", [new(0, 292)], "taper", FlipHorizontal: true),
        new("REDUCE_RIGHT", [new(1000, 340)], "reduce"),
        new("REDUCE_LEFT", [new(0, 340)], "reduce", FlipHorizontal: true),
        new("ISOSCELES_TRAPEZOID", [new(300, 0)], "trapezoid"),
        new("INVERTED_ISOSCELES_TRAPEZOID", [new(300, 1000)], "trapezoid", FlipVertical: true),
        new("TOP_RIBBON_RECTANGLE", [new(500, 383)], "notch"),
        new("BOTTOM_RIBBON_RECTANGLE", [new(500, 617)], "notch", FlipVertical: true),
        new("CHEVRON_DOWN", [new(0, 752)], "chevron", FlipVertical: true),
        new("CHEVRON", [new(0, 248)], "chevron"),
        new("BOW_TIE", [new(500, 383)], "bowTie"),
        new("HEXAGON", [new(0, 248)], "hexagon"),
        new("WAVE1", [new(1000, 250), new(500, 1000)], "wave"),
        new("WAVE2", [new(0, 250), new(500, 1000)], "wave", FlipHorizontal: true),
        new("WAVE3", [new(0, 750), new(500, 1000)], "hill", FlipVertical: true),
        new("WAVE4", [new(0, 250), new(500, 1000)], "hill"),
        new("LEFT_TILT_CYLINDER", [], "tiltedCylinder"),
        new("RIGHT_TILT_CYLINDER", [], "tiltedCylinder", FlipHorizontal: true),
        new("BOTTOM_WIDE_CYLINDER", [], "wideCylinder"),
        new("TOP_WIDE_CYLINDER", [], "wideCylinder", FlipVertical: true),
        new("THIN_CURVE_UP1", [], "thinCurve"),
        new("THIN_CURVE_UP2", [], "thinCurve", FlipVertical: true),
        new("THIN_CURVE_DOWN1", [], "thinCurve", FlipHorizontal: true, FlipVertical: true),
        new("THIN_CURVE_DOWN2", [], "thinCurve", FlipHorizontal: true),
        new("INVERSED_FINGERNAIL", [new(505, 353)], "fingernail"),
        new("FINGERNAIL", [new(506, 647)], "fingernail", FlipVertical: true),
        new("GINKO_LEAF1", [], "ginkgo"),
        new("GINKO_LEAF2", [], "ginkgo", FlipHorizontal: true),
        new("INFLATE_RIGHT", [new(500, 250)], "grow"),
        new("INFLATE_LEFT", [new(500, 250)], "grow", FlipHorizontal: true),
        new("INFLATE_UP_CONVEX", [], "bell"),
        new("INFLATE_BOTTOM_CONVEX", [], "bell", FlipVertical: true),
        new("DEFLATE_TOP", [new(500, 580)], "sunkenTop"),
        new("DEFLATE_BOTTOM", [new(500, 421)], "sunkenTop", FlipVertical: true),
        new("DEFLATE", [new(500, 305)], "deflate"),
        new("INFLATE", [new(0, 197)], "inflate"),
        new("INFLATE_TOP", [new(0, 272)], "roundTop"),
        new("INFLATE_BOTTOM", [new(0, 727)], "roundTop", FlipVertical: true),
        new(Plain, [new(500, 1000)]),
        new("LEFT_CYLINDER", [new(197, 1000)], "leftCylinder"),
        new("CYLINDER", [new(197, 1000)], "cylinder"),
        new("RIGHT_CYLINDER", [new(803, 1000)], "leftCylinder", FlipHorizontal: true),
        new("CIRCLE", [], "disc"),
        new("CURVE_DOWN", [], "curveDown"),
        new("ARCH_UP", []),
        new("ARCH_DOWN", []),
        new("SINGLE_LINE_CIRCLE1", []),
        new("SINGLE_LINE_CIRCLE2", []),
        new("TRIPLE_LINE_CIRCLE1", []),
        new("TRIPLE_LINE_CIRCLE2", []),
        new("DOUBLE_LINE_CIRCLE", []),
    ];

    private static readonly Dictionary<string, TextArtShape> ByName = Numbered.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>The shape of a name; null for one that isn't known.</summary>
    public static TextArtShape? Of(string? name) => name is null ? null : ByName.GetValueOrDefault(name);

    /// <summary>The HWP number.</summary>
    public int Number
    {
        get
        {
            var i = 0;
            while (Numbered[i].Name != Name)
                i++;
            return i;
        }
    }

    /// <summary>
    /// How the text is bent, by the first of <paramref name="points"/> or, without any, of the shape's own; null for the
    /// plain box.
    /// </summary>
    public HTextWarp? Drawn(IReadOnlyList<HPoint> points)
    {
        if (Name == Plain)
            return null;
        if (Curve is null || Points.Length == 0)
            return new HTextWarp(Curve ?? Name, null, FlipHorizontal, FlipVertical);
        var (x, y) = points.Count > 0 ? (points[0].X, points[0].Y) : (Points[0].X, Points[0].Y);
        double amount = Curve switch
        {
            "slant" => 1000 - 2.0 * (FlipHorizontal ? 1000L - x : x),
            "trapezoid" => Math.Min(x, 1000L - x),
            "leftCylinder" or "cylinder" => FlipHorizontal ? 1000L - x : x,
            _ => FlipVertical ? 1000L - y : y,
        };
        // Edges that would meet stay a little apart. (한글 takes no more of a wave than a quarter of the box.)
        var most = Curve switch
        {
            "wave" or "hill" => 250,
            "reduce" or "trapezoid" or "bowTie" or "hexagon" or "grow" or "deflate" or "inflate" or "cylinder" => 490,
            _ => 950,
        };
        return new HTextWarp(Curve, new Dictionary<string, double> { ["a"] = Math.Clamp(amount, 0, most) }, FlipHorizontal, FlipVertical);
    }

    /// <summary>The edges of a <see cref="Curve"/> in a box 1000 wide and high: the top, the bottom, then the left and the right unless they are the box's.</summary>
    public static GeometryDefinition? Edges(string curve) => Curves.Value.GetValueOrDefault(curve);

    private static readonly Lazy<Dictionary<string, GeometryDefinition>> Curves = new(() => ShapeGeometry.ParseNotation(Notation));

    /// <summary>
    /// One adjust value, a, in thousandths of the box. Curves have their control points at thirds of each piece, so that
    /// they are as far along as they are across.
    /// </summary>
    private const string Notation = """
        slant
          av a 300
          gd b +- 1000 0 a
          path: M 0 0 L 1000 0
          path: M 0 1000 L 1000 1000
          path: M a 0 L 0 1000
          path: M 1000 0 L b 1000
        taper
          av a 292
          path: M 0 0 L 1000 0
          path: M 0 1000 L 1000 a
        reduce
          av a 340
          gd b +- 1000 0 a
          path: M 0 0 L 1000 a
          path: M 0 1000 L 1000 b
        trapezoid
          av a 300
          gd b +- 1000 0 a
          path: M 0 0 L 1000 0
          path: M 0 1000 L 1000 1000
          path: M a 0 L 0 1000
          path: M b 0 L 1000 1000
        notch
          av a 383
          path: M 0 0 L 500 a L 1000 0
          path: M 0 1000 L 1000 1000
        chevron
          av a 248
          gd b +- 1000 0 a
          path: M 0 a L 500 0 L 1000 a
          path: M 0 1000 L 500 b L 1000 1000
        bowTie
          av a 383
          gd b +- 1000 0 a
          path: M 0 0 L 500 a L 1000 0
          path: M 0 1000 L 500 b L 1000 1000
        hexagon
          av a 248
          gd b +- 1000 0 a
          path: M 0 a L 500 0 L 1000 a
          path: M 0 b L 500 1000 L 1000 b
        wave
          av a 250
          gd t1 */ a 1333 1000
          gd t2 */ a 1750 1000
          gd t3 */ a 250 1000
          gd t4 */ a 667 1000
          gd d +- 1000 0 a
          gd b1 +- t1 d a
          gd b2 +- t2 d a
          gd b3 +- t3 d a
          gd b4 +- t4 d a
          path: M 0 a C 83 t1 167 t2 250 t2 C 417 t2 583 t3 750 t3 C 833 t3 917 t4 1000 a
          path: M 0 d C 83 b1 167 b2 250 b2 C 417 b2 583 b3 750 b3 C 833 b3 917 b4 1000 d
        hill
          av a 250
          gd t1 */ a 1100 1000
          gd t2 */ a -100 1000
          gd d +- 1000 0 a
          gd b1 +- d t1 0
          gd b2 +- d t2 0
          path: M 0 a C 167 t1 333 t2 500 0 C 667 t2 833 t1 1000 a
          path: M 0 1000 C 167 b1 333 b2 500 d C 667 b2 833 b1 1000 1000
        tiltedCylinder
          path: M 0 420 C 167 275 333 115 500 25 C 667 -10 833 175 1000 280
          path: M 0 1000 C 167 862 333 710 500 620 C 667 590 833 770 1000 880
          path: M 0 0 L 250 1000
          path: M 795 0 L 1000 1000
        wideCylinder
          path: M 0 0 C 167 67 333 162 500 168 C 667 165 833 92 1000 0
          path: M 0 815 C 167 896 333 982 500 1000 C 667 982 833 912 1000 815
          path: M 188 0 L 0 1000
          path: M 808 0 L 1000 1000
        thinCurve
          path: M 0 420 C 167 195 333 575 500 450 C 667 350 833 180 1000 0
          path: M 0 1000 C 167 680 333 820 500 707 C 667 578 833 346 1000 135
        fingernail
          av a 353
          gd t1 */ a 450 1000
          gd t2 */ a 1020 1000
          path: M 0 0 C 167 t1 333 t2 500 a C 667 t2 833 t1 1000 0
          path: M 0 636 C 167 810 333 943 500 1000 C 667 943 833 810 1000 636
          path: M 0 0 C 3 333 35 667 117 1000
          path: M 1000 0 C 997 333 965 667 883 1000
        ginkgo
          path: M 0 8 C 333 -25 667 37 1000 308
          path: M 0 1000 C 333 830 667 620 1000 655
          path: M 0 0 C 174 333 307 667 425 1000
          path: M 868 0 L 1000 1000
        grow
          av a 250
          gd b +- 1000 0 a
          path: M 0 350 L 500 a L 1000 0
          path: M 0 650 L 500 b L 1000 1000
        bell
          path: M 0 148 C 167 90 333 -13 500 3 C 667 -12 833 87 1000 148
          path: M 0 1000 C 167 911 333 840 500 838 C 667 847 833 903 1000 990
          path: M 337 0 L 0 1000
          path: M 748 0 L 1000 1000
        sunkenTop
          av a 580
          gd t1 */ a 370 1000
          gd t2 */ a 870 1000
          path: M 0 0 C 167 t1 333 t2 500 a C 667 t2 833 t1 1000 0
          path: M 0 1000 L 1000 1000
        deflate
          av a 305
          gd t1 */ a 410 1000
          gd t2 */ a 950 1000
          gd b +- 1000 0 a
          gd b1 +- 1000 0 t1
          gd b2 +- 1000 0 t2
          path: M 0 0 C 167 t1 333 t2 500 a C 667 t2 833 t1 1000 0
          path: M 0 1000 C 167 b1 333 b2 500 b C 667 b2 833 b1 1000 1000
        inflate
          av a 197
          gd t1 */ a 930 1000
          gd t2 */ a 70 1000
          gd b +- 1000 0 a
          gd b1 +- 1000 0 t1
          gd b2 +- 1000 0 t2
          path: M 0 a C 167 t1 333 t2 500 0 C 667 t2 833 t1 1000 a
          path: M 0 b C 167 b1 333 b2 500 1000 C 667 b2 833 b1 1000 b
        roundTop
          av a 272
          gd t1 */ a 900 1000
          gd t2 */ a 100 1000
          path: M 0 a C 167 t1 333 t2 500 0 C 667 t2 833 t1 1000 a
          path: M 0 1000 L 1000 1000
        leftCylinder
          av a 197
          gd l1 */ a 190 1000
          gd l2 */ a -50 1000
          gd d +- 1000 0 a
          gd r1 +- d l1 0
          gd r2 +- d l2 0
          path: M 0 0 L 1000 0
          path: M 0 1000 L 1000 1000
          path: M a 0 C l1 167 l2 333 0 500 C l2 667 l1 833 a 1000
          path: M 1000 0 C r1 167 r2 333 d 500 C r2 667 r1 833 1000 1000
        cylinder
          av a 197
          gd l1 */ a 190 1000
          gd l2 */ a -50 1000
          gd d +- 1000 0 a
          gd r1 +- 1000 0 l1
          gd r2 +- 1000 0 l2
          path: M 0 0 L 1000 0
          path: M 0 1000 L 1000 1000
          path: M a 0 C l1 167 l2 333 0 500 C l2 667 l1 833 a 1000
          path: M d 0 C r1 167 r2 333 1000 500 C r2 667 r1 833 d 1000
        disc
          path: M 0 148 C 167 60 333 6 500 0 C 667 6 833 60 1000 148
          path: M 0 852 C 167 940 333 994 500 1000 C 667 994 833 940 1000 852
          path: M 148 0 C 60 167 6 333 0 500 C 6 667 60 833 148 1000
          path: M 852 0 C 940 167 994 333 1000 500 C 994 667 940 833 852 1000
        curveDown
          path: M 0 0 C 333 480 667 620 1000 165
          path: M 0 1000 C 333 990 667 700 1000 338
        """;
}
