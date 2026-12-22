// The DrawingML preset an ODF custom shape may be, with its modifiers as adjust values: a hint for the PPTX writer, which
// compares the preset's outlines with the shape's own before it uses it (Slides/PresetMatch), since a draw:enhanced-path
// may draw anything under a known draw:type.
//
// "ooxml-..." types are the preset itself, their modifiers its adjust values in order. The older types measure their
// modifiers in a view box of 21600 units stretched over the shape, DrawingML most of its adjust values in 100 000ths of
// the shape's shorter side; the shapes whose modifiers mean the same are converted here, others take the defaults.

using Filee.Engines.Slides;
using SkiaSharp;

namespace Filee.Engines.Odf.Draw;

internal static class OdfPresets
{
    /// <summary>The older types' view box.</summary>
    private const double View = 21600;

    /// <param name="modifiers">draw:modifiers.</param>
    /// <param name="width">The shape's size in points.</param>
    /// <param name="height">The shape's size in points.</param>
    public static SlidePreset? Candidate(string? type, IReadOnlyList<double> modifiers, float width, float height)
    {
        if (type is null or "non-primitive" || !(width > 0 && height > 0))
            return null;
        if (type.StartsWith("ooxml-", StringComparison.Ordinal))
        {
            if (PresetShapes.Find(type[6..]) is not { } definition)
                return null;
            var own = new Dictionary<string, double>(StringComparer.Ordinal);
            for (var i = 0; i < Math.Min(modifiers.Count, definition.Adjust.Count); i++)
                own[definition.Adjust[i].Name] = modifiers[i];
            return new SlidePreset(type[6..], own.Count > 0 ? own : null);
        }
        var preset = type switch
        {
            "chevron" => "chevron",
            "pentagon-right" => "homePlate",
            "ring" => "donut",
            _ => OdfEnhancedGeometry.Preset(type),
        };
        if (preset is null || !PresetShapes.Known(preset))
            return null;

        double side = Math.Min(width, height);
        // The n-th modifier as a share of the view box; along the width or height, as an adjust value of the shorter side.
        double? Share(int n) => n < modifiers.Count ? modifiers[n] / View : null;
        double? Across(double? share) => share * width / side * 100_000;
        double? Down(double? share) => share * height / side * 100_000;
        double? Whole(double? share) => share * 100_000;
        double?[] values = preset switch
        {
            "roundRect" or "triangle" or "octagon" or "plus" or "cube" or "frame" or "donut" => [Whole(Share(0))],
            "parallelogram" or "trapezoid" or "hexagon" => [Across(Share(0))],
            "chevron" or "homePlate" => [Across(1 - Share(0))],
            "can" => [Down(Share(0) * 2)],
            // Arrows: where the head ends along the shape, and where the shaft's edge is across it.
            "rightArrow" => [Whole(1 - 2 * Share(1)), Across(1 - Share(0))],
            "leftArrow" => [Whole(1 - 2 * Share(1)), Across(Share(0))],
            "downArrow" => [Whole(1 - 2 * Share(1)), Down(1 - Share(0))],
            "upArrow" => [Whole(1 - 2 * Share(1)), Down(Share(0))],
            "leftRightArrow" => [Whole(1 - 2 * Share(1)), Across(Share(0))],
            "upDownArrow" => [Whole(1 - 2 * Share(0)), Down(Share(1))],
            // Callouts: the tip from the shape's middle.
            "wedgeRectCallout" or "wedgeEllipseCallout" or "wedgeRoundRectCallout" => [Whole(Share(0) - 0.5), Whole(Share(1) - 0.5)],
            _ => [],
        };
        var names = PresetShapes.Find(preset)!.Adjust;
        var adjust = new Dictionary<string, double>(StringComparer.Ordinal);
        for (var i = 0; i < Math.Min(values.Length, names.Count); i++)
        {
            if (values[i] is { } value && double.IsFinite(value))
                adjust[names[i].Name] = Math.Round(Math.Clamp(value, -10_000_000, 10_000_000));
        }
        return new SlidePreset(preset, adjust.Count > 0 ? adjust : null);
    }

    /// <summary>A rectangle whose corners are rounded by <paramref name="radius"/> points; a plain one without.</summary>
    public static SlidePreset RoundRectangle(float radius, SKRect bounds)
    {
        var side = Math.Min(bounds.Width, bounds.Height);
        return radius > 0 && side > 0
            ? new SlidePreset("roundRect", new Dictionary<string, double>(StringComparer.Ordinal) { ["adj"] = Math.Round(Math.Min(radius / side, 0.5) * 100_000) })
            : new SlidePreset("rect");
    }
}
