// What the slide readers met that the slide renderer leaves out or draws another way, counted by kind for the deck's
// note (SlideDeck.LeftOut, "notice.renderer_left_out.<kind>"): PPTX and PPT through SlideCapabilities' pass over the
// package, ODP and ODG while OdfDrawReader reads. Each kind is named once, in a fixed order: what is left out first,
// then what is drawn another way; effects, animations and WordArt have no count.

using Filee.Core.Conversion;

namespace Filee.Engines.Slides;

internal sealed class SlideLeftOut
{
    /// <summary>Animations and slide transitions, which only a deck written as another one can lose: a picture has none.</summary>
    public const string Animations = "animations";

    /// <summary>The kinds in the order the note names them.</summary>
    private static readonly string[] Order =
    [
        "charts", "smartart", "objects", "form_controls", "videos", "pictures", "shapes_left_out", "ink",
        "objects_pictured", "charts_pictured", "shapes", "wordart", "wordart_pictured", "effects", Animations,
    ];

    /// <summary>Kinds named without a count: they are a look, not things one could count on the slide.</summary>
    private static readonly HashSet<string> Uncounted = ["wordart", "wordart_pictured", "effects", Animations];

    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

    public void Add(string kind, int count = 1) => _counts[kind] = _counts.GetValueOrDefault(kind) + count;

    /// <summary><paramref name="parts"/> with an uncounted <paramref name="kind"/> in its place among them.</summary>
    public static List<LeftOutPart> With(IReadOnlyList<LeftOutPart> parts, string kind)
    {
        const string Prefix = "notice.renderer_left_out.";
        if (parts.Any(p => p.Key == Prefix + kind))
            return [.. parts];
        var place = Array.IndexOf(Order, kind);
        var before = parts.TakeWhile(p => Array.IndexOf(Order, p.Key.Replace(Prefix, "", StringComparison.Ordinal)) is >= 0 and var index && index < place).Count();
        return [.. parts.Take(before), new LeftOutPart(Prefix + kind, 0), .. parts.Skip(before)];
    }

    public bool IsEmpty => _counts.Count == 0;

    /// <summary>The note's parts: each kind met once, with its count (0 for the uncounted ones).</summary>
    public List<LeftOutPart> Parts =>
        [.. _counts.OrderBy(pair => Array.IndexOf(Order, pair.Key) is var index and >= 0 ? index : Order.Length)
            .Select(pair => new LeftOutPart("notice.renderer_left_out." + pair.Key, Uncounted.Contains(pair.Key) ? 0 : pair.Value))];
}
