// Whether the PDF writer can subset an embedded font for the glyphs a page draws with it. Shared by the readers of
// fixed-layout documents that embed fonts (XPS, OFD).

using Filee.Engines.Fonts;
using Filee.Engines.Rendering;

namespace Filee.Engines.Xps;

/// <summary>Tries embedded fonts with the glyphs drawn, each glyph once.</summary>
internal sealed class XpsSubsetCheck
{
    private readonly Dictionary<PageFont, HashSet<int>> _known = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// True when the PDF writer can subset <paramref name="font"/> with <paramref name="glyphs"/>: a font whose outlines,
    /// metrics or cmap are damaged where these glyphs need them would fail the whole PDF, so such a run is drawn with
    /// the fallback font instead. Each glyph is tried once; a font the subsetter doesn't take is embedded whole.
    /// </summary>
    public bool CanSubset(PageFont font, ushort[] glyphs)
    {
        if (!_known.TryGetValue(font, out var known))
        {
            if (!FontSubsetter.CanSubset(font.Sfnt, out _))
                return true;
            _known[font] = known = [];
        }
        var fresh = glyphs.Select(g => (int)g).Where(g => !known.Contains(g)).Distinct().ToList();
        if (fresh.Count == 0)
            return true;
        try
        {
            _ = FontSubsetter.Subset(font.Sfnt, fresh).Write();
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException or NotSupportedException)
        {
            return false;
        }
        known.UnionWith(fresh);
        return true;
    }
}
