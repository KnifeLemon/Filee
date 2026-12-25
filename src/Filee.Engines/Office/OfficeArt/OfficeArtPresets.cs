// Preset shapes between DrawingML's names and OfficeArt's types (MSOSPT, [MS-ODRAW] 2.4.24), for the XLS writer and
// reader; the PPT reader has the table from the types to the names (PptToPptx.Presets).
//
// Both have adjust values, but measure them differently: DrawingML in 1/100,000 of the shape's shorter side (or of a
// side), OfficeArt as a coordinate in the shape's own space of 21,600 × 21,600. [MS-ODRAW] says no more than that their
// meaning depends on the type. An assumption, from how Office itself writes these shapes: the formulas and defaults
// below, for the few types whose outline has one or two such coordinates. Every other shape with adjust values is
// written as its outline (Type gives null), which leaves nothing to assume.

using System.Globalization;

namespace Filee.Engines.Office.OfficeArt;

internal static class OfficeArtPresets
{
    private const double Space = 21600;

    /// <summary>The first adjust value's property; the second follows it.</summary>
    public const int Adjust = 0x0147;

    /// <summary>Shapes with the same outline in a box of any proportions, by their types.</summary>
    private static readonly Dictionary<string, int> Fixed = new(StringComparer.Ordinal)
    {
        ["rect"] = 1,
        ["ellipse"] = 3,
        ["diamond"] = 4,
        ["rtTriangle"] = 6,
        ["star5"] = 12,
        ["line"] = 20,
        ["straightConnector1"] = 20,
        ["irregularSeal1"] = 71,
        ["irregularSeal2"] = 72,
        ["lightningBolt"] = 73,
        ["heart"] = 74,
    };

    /// <summary>The types with adjust values that are translated: OfficeArt's defaults.</summary>
    private static readonly Dictionary<string, (int Type, int First, int Second)> Adjusted = new(StringComparer.Ordinal)
    {
        ["roundRect"] = (2, 3600, 0),
        ["triangle"] = (5, 10800, 0),
        ["parallelogram"] = (7, 5400, 0),
        ["homePlate"] = (15, 16200, 0),
        ["chevron"] = (55, 16200, 0),
        ["rightArrow"] = (13, 16200, 5400),
        ["leftArrow"] = (66, 5400, 5400),
        ["downArrow"] = (67, 16200, 5400),
        ["upArrow"] = (68, 5400, 5400),
    };

    /// <summary>The type of a preset shape of the given size with its adjust values; null when it has none that surely looks the same.</summary>
    public static (int Type, int[] Adjust)? Type(string preset, double width, double height, IReadOnlyDictionary<string, string>? adjust)
    {
        if (Adjusted.TryGetValue(preset, out var known))
        {
            var (name1, default1, name2, default2) = Names(preset);
            if (!(width > 0 && height > 0) || Value(adjust, name1, default1) is not { } first || Value(adjust, name2, default2) is not { } second)
                return null;
            var side = Math.Min(width, height);
            var (own, other) = preset switch
            {
                "roundRect" => (Math.Clamp(first, 0, 0.5), 0),
                "triangle" => (Math.Clamp(first, 0, 1), 0),
                "parallelogram" => (Math.Clamp(first * side / width, 0, 1), 0),
                "homePlate" or "chevron" => (1 - Math.Clamp(first * side / width, 0, 1), 0),
                "rightArrow" => (1 - Math.Clamp(second * side / width, 0, 1), 0.5 - Math.Clamp(first, 0, 1) / 2),
                "leftArrow" => (Math.Clamp(second * side / width, 0, 1), 0.5 - Math.Clamp(first, 0, 1) / 2),
                "downArrow" => (1 - Math.Clamp(second * side / height, 0, 1), 0.5 - Math.Clamp(first, 0, 1) / 2),
                _ => (Math.Clamp(second * side / height, 0, 1), 0.5 - Math.Clamp(first, 0, 1) / 2),
            };
            var values = new[] { (int)Math.Round(own * Space), (int)Math.Round(other * Space) };
            return (known.Type, name2.Length == 0 ? values[..1] : values);
        }
        // Flowchart shapes have no adjust values; those of the others here keep their defaults.
        if (adjust is { Count: > 0 })
            return null;
        if (Fixed.TryGetValue(preset, out var type))
            return (type, []);
        return preset.StartsWith("flowChart", StringComparison.Ordinal) && ByName.Value.TryGetValue(preset, out type) ? (type, []) : null;
    }

    /// <summary>The type of a preset shape Office draws in several shades of its fill, which an outline can't have; null for one without a type.</summary>
    public static int? Shaded(string preset) => ByName.Value.TryGetValue(preset, out var type) ? type : null;

    /// <summary>Whether <see cref="Read"/> translates the adjust values of a preset.</summary>
    public static bool Reads(string preset) => Adjusted.ContainsKey(preset);

    /// <summary>The adjust values of DrawingML for a shape of the given size read from a file; null for the preset's own.</summary>
    /// <param name="own">The values in the file, by their place from 0.</param>
    public static IReadOnlyDictionary<string, string>? Read(string preset, double width, double height, IReadOnlyDictionary<int, int> own)
    {
        if (!Adjusted.TryGetValue(preset, out var known) || !(width > 0 && height > 0))
            return null;
        var (name1, _, name2, _) = Names(preset);
        var first = Math.Clamp(own.GetValueOrDefault(0, known.First) / Space, 0, 1);
        var second = Math.Clamp(own.GetValueOrDefault(1, known.Second) / Space, 0, 0.5);
        var side = Math.Min(width, height);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        void Set(string name, double value) => values[name] = string.Create(CultureInfo.InvariantCulture, $"val {(long)Math.Round(value * 100_000)}");
        switch (preset)
        {
            case "roundRect" or "triangle":
                Set(name1, first);
                break;
            case "parallelogram":
                Set(name1, first * width / side);
                break;
            case "homePlate" or "chevron":
                Set(name1, (1 - first) * width / side);
                break;
            default:
                Set(name1, 1 - 2 * second);
                Set(name2, preset switch
                {
                    "rightArrow" => (1 - first) * width / side,
                    "leftArrow" => first * width / side,
                    "downArrow" => (1 - first) * height / side,
                    _ => first * height / side,
                });
                break;
        }
        return values;
    }

    /// <summary>The names of DrawingML's adjust values and their defaults, as fractions.</summary>
    private static (string First, double Default1, string Second, double Default2) Names(string preset) => preset switch
    {
        "roundRect" => ("adj", 0.16667, "", 0),
        "parallelogram" => ("adj", 0.25, "", 0),
        "triangle" or "homePlate" or "chevron" => ("adj", 0.5, "", 0),
        _ => ("adj1", 0.5, "adj2", 0.5),
    };

    /// <summary>An adjust value as a fraction; null for one that is a formula of others.</summary>
    private static double? Value(IReadOnlyDictionary<string, string>? adjust, string name, double fallback)
    {
        if (name.Length == 0 || adjust is null || !adjust.TryGetValue(name, out var formula))
            return fallback;
        return formula.StartsWith("val ", StringComparison.Ordinal) && double.TryParse(formula.AsSpan(4), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) ? value / 100_000 : null;
    }

    /// <summary>The types by the names the PPT reader gives them; of two for one name, the first.</summary>
    private static readonly Lazy<Dictionary<string, int>> ByName = new(() =>
        Ppt.PptToPptx.Presets.OrderBy(p => p.Key).GroupBy(p => p.Value, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Key, StringComparer.Ordinal));
}
