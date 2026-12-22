// Text shaping for the layout engine: HarfBuzz turns a run of text in one font into glyph IDs with advances, offsets
// and the cluster each glyph belongs to, which is what the page model's GlyphRun takes (Rendering/PageContent.cs).
// Arabic joining, Indic conjuncts and reordered vowel signs, Thai marks and Hangul jamo composition all happen here.
//
// Generalised from Vector/GlyphOutlines.cs (which shapes SVG text for outlines):
// - Results are in font units (HarfBuzz scaled to the font's units per em), so one shaping serves every size; they are
//   cached by font, features, script, direction, language and the run's text with its context.
// - A run is shaped inside its paragraph: up to five characters on either side go to HarfBuzz as context, so a word
//   split into two runs (a colour or font change) still joins (Arabic) and reorders (Indic) as one. The context is part
//   of the cache key.
// - HarfBuzz reads the font from PageFont.Data, pinned for as long as HarfBuzz's face lives: memory HarfBuzz doesn't
//   own must outlive it (Blob.FromStream let HarfBuzz read freed memory in the PDF backend spike).
// - Clusters are HarfBuzz's default (monotone graphemes): marks join their base's cluster, and the clusters run in
//   visual order (descending for right-to-left runs), as PageContent expects.
//
// Variable fonts shape at their default instance: HarfBuzzSharp has no binding for variation coordinates, and the PDF
// writer subsets the default instance too (see FontFace.Variable).

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Filee.Engines.Rendering;
using HarfBuzzSharp;
using SkiaSharp;
using Buffer = HarfBuzzSharp.Buffer;
using HbFont = HarfBuzzSharp.Font;
using HbScript = HarfBuzzSharp.Script;

namespace Filee.Engines.Typesetting;

internal enum TextDirection
{
    LeftToRight,
    RightToLeft,
}

/// <summary>An OpenType feature set for a whole run ("liga" off, "smcp" on, "salt" = 2).</summary>
internal readonly record struct FontFeature(string Tag, uint Value = 1)
{
    public override string ToString() => $"{Tag}={Value}";
}

/// <summary>How a run is shaped; null members are taken from the text.</summary>
/// <param name="Direction">The run's direction from the bidirectional algorithm; null: that of <see cref="Script"/>.</param>
/// <param name="Script">Null: the first script of the run other than Common and Inherited.</param>
/// <param name="Language">BCP 47 language ("ko", "sr", "zh-Hant"): selects language forms (OpenType locl).</param>
internal sealed record ShapeOptions(
    TextDirection? Direction = null,
    UnicodeScript? Script = null,
    string? Language = null,
    IReadOnlyList<FontFeature>? Features = null)
{
    public static readonly ShapeOptions Default = new();
}

/// <summary>
/// A shaped run in font units (multiply by size / <see cref="UnitsPerEm"/>). The arrays hold one entry per glyph in
/// visual order. <see cref="Clusters"/> are UTF-16 offsets from the start of the run. The arrays are shared with the
/// shaper's cache and must not be changed.
/// </summary>
internal sealed class ShapedRun
{
    internal ShapedRun(int unitsPerEm, TextDirection direction, int length, ushort[] glyphs, int[] clusters, int[] xAdvances,
        int[] yAdvances, int[] xOffsets, int[] yOffsets, bool[] unsafeToBreak)
    {
        UnitsPerEm = unitsPerEm;
        Direction = direction;
        Length = length;
        Glyphs = glyphs;
        Clusters = clusters;
        XAdvances = xAdvances;
        YAdvances = yAdvances;
        XOffsets = xOffsets;
        YOffsets = yOffsets;
        UnsafeToBreak = unsafeToBreak;
        Advance = xAdvances.Sum();
    }

    public int UnitsPerEm { get; }

    public TextDirection Direction { get; }

    /// <summary>Length of the shaped text in UTF-16 code units.</summary>
    public int Length { get; }

    public ushort[] Glyphs { get; }

    /// <summary>Per glyph: the UTF-16 offset from the run start where its cluster starts.</summary>
    public int[] Clusters { get; }

    public int[] XAdvances { get; }

    public int[] YAdvances { get; }

    /// <summary>Horizontal offset of each glyph from its pen position.</summary>
    public int[] XOffsets { get; }

    /// <summary>Vertical offset of each glyph from its pen position, upwards (HarfBuzz's convention).</summary>
    public int[] YOffsets { get; }

    /// <summary>
    /// Per glyph: breaking the line before this glyph's cluster changes the shaping, so the text on either side must
    /// be shaped again (HarfBuzz's UNSAFE_TO_BREAK).
    /// </summary>
    public bool[] UnsafeToBreak { get; }

    /// <summary>Total horizontal advance.</summary>
    public int Advance { get; }

    /// <summary>The run's width at <paramref name="size"/> points (or any unit the size is in).</summary>
    public float Width(float size) => Advance * size / UnitsPerEm;

    /// <summary>
    /// The run as the page model draws it, the pen starting at <paramref name="origin"/> (page coordinates, y down)
    /// and moving right; <paramref name="text"/> is the run's text.
    /// </summary>
    /// <param name="scaleX">Horizontal scale of glyphs and advances (한글 장평, Word w:w), 1 = as designed.</param>
    public GlyphRun ToGlyphRun(PageFont font, float size, SKPoint origin, string text, float scaleX = 1)
    {
        if (text.Length != Length)
            throw new ArgumentException("The text is not the text of the run.", nameof(text));
        var scale = size / UnitsPerEm;
        var positions = new SKPoint[Glyphs.Length];
        float x = origin.X, y = origin.Y;
        for (var i = 0; i < Glyphs.Length; i++)
        {
            positions[i] = new SKPoint(x + XOffsets[i] * scale * scaleX, y - YOffsets[i] * scale);
            x += XAdvances[i] * scale * scaleX;
            y -= YAdvances[i] * scale;
        }
        return new GlyphRun(font, size, Glyphs, positions, text, Clusters) { ScaleX = scaleX };
    }
}

/// <summary>Vertical and decoration metrics of a font in font units (y up: descenders are negative).</summary>
/// <param name="Ascender">The typographic ascender HarfBuzz uses (OS/2 typo with USE_TYPO_METRICS, else hhea).</param>
/// <param name="WinAscent">OS/2 usWinAscent (Word's line height on Windows comes from the Win metrics).</param>
/// <param name="WinDescent">OS/2 usWinDescent, as a positive distance below the baseline.</param>
/// <param name="EastAsian">
/// The font is for a Chinese, Japanese or Korean code page (OS/2 ulCodePageRange1 bits 17–21: 932, 936, 949, 950, 1361).
/// </param>
/// <param name="Math">The font has a MATH table (Cambria Math): its Win metrics reach far out for big operators.</param>
/// <param name="ExternalLeading">
/// Windows' external leading (GDI's tmExternalLeading), as the OpenType spec gives it under usWinAscent: the hhea line
/// gap less what the Win metrics reach beyond the hhea ascender and descender, at least 0. Times New Roman's is 87 of
/// 2048 units, Calibri's 0. The fsSelection USE_TYPO_METRICS bit doesn't change it.
/// </param>
internal sealed record FontMetrics(
    int UnitsPerEm, int Ascender, int Descender, int LineGap, int WinAscent, int WinDescent, int XHeight, int CapHeight,
    int UnderlinePosition, int UnderlineThickness, int StrikeoutPosition, int StrikeoutThickness,
    int SuperscriptYOffset, int SuperscriptYSize, int SubscriptYOffset, int SubscriptYSize, bool EastAsian = false, bool Math = false,
    int ExternalLeading = 0);

/// <summary>
/// A character as vertical text sets it upright (Shaper.Vertical), in font units: its glyph (a vertical alternate where
/// the font has one), the offset from the pen at the top of its cell to the glyph's origin (HarfBuzz's convention, y
/// up) and how far down the pen moves.
/// </summary>
/// <param name="Substituted">
/// <paramref name="Glyph"/> is a vertical alternate (vert / vrt2); otherwise the character keeps the glyph it was laid
/// out with (its language forms).
/// </param>
/// <param name="Metrics">The font has vertical metrics: the offsets place the glyph; else only the glyph counts.</param>
internal readonly record struct VerticalGlyph(ushort Glyph, bool Substituted, int UnitsPerEm, int XOffset, int YOffset, int Advance, bool Metrics);

/// <summary>Keys of Shaper's vertical glyphs: the font by reference, the text by value.</summary>
file sealed class VerticalKeys : IEqualityComparer<(PageFont Font, string Text)>
{
    public static readonly VerticalKeys Instance = new();

    public bool Equals((PageFont Font, string Text) x, (PageFont Font, string Text) y) => ReferenceEquals(x.Font, y.Font) && x.Text == y.Text;

    public int GetHashCode((PageFont Font, string Text) key) => HashCode.Combine(RuntimeHelpers.GetHashCode(key.Font), key.Text);
}

/// <summary>Shapes runs with HarfBuzz and caches the results; one per layout job (not thread-safe).</summary>
internal sealed class Shaper : IDisposable
{
    /// <summary>Characters of context HarfBuzz looks at on either side of a run (HB_BUFFER_CONTEXT_LENGTH).</summary>
    private const int ContextLength = 5;

    /// <summary>Shaped runs kept; the cache starts over when it is full.</summary>
    private const int MaxCached = 20_000;

    private readonly Dictionary<PageFont, HarfBuzzFont> _fonts = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ShapeKey, ShapedRun> _cache = [];

    /// <summary>Runs shaped by HarfBuzz so far (cache misses), for tests.</summary>
    internal int Shaped { get; private set; }

    /// <summary>Shapes all of <paramref name="text"/>.</summary>
    public ShapedRun Shape(PageFont font, string text, ShapeOptions? options = null) => Shape(font, text, 0, text.Length, options);

    /// <summary>
    /// Shapes <c>text[start..start+length]</c> with the characters around it as context; clusters are counted from
    /// <paramref name="start"/>.
    /// </summary>
    public ShapedRun Shape(PageFont font, string text, int start, int length, ShapeOptions? options = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start + length, text.Length);
        options ??= ShapeOptions.Default;
        var script = options.Script ?? ScriptOf(text, start, length);
        var direction = options.Direction ?? DirectionOf(script);
        var language = options.Language ?? "";
        var features = options.Features is { Count: > 0 } list ? string.Join(",", list) : "";

        var contextStart = ContextStart(text, start);
        var contextEnd = ContextEnd(text, start + length);
        // The text's start and end (BOT / EOT) only when the run reaches them: else the context stands for the rest.
        var key = new ShapeKey(font, text[contextStart..contextEnd], start - contextStart, length, start == 0,
            start + length == text.Length, direction, script, language, features);
        if (_cache.TryGetValue(key, out var cached))
            return cached;

        var run = Run(For(font), key, options.Features);
        if (_cache.Count >= MaxCached)
            _cache.Clear();
        _cache[key] = run;
        Shaped++;
        return run;
    }

    private readonly Dictionary<(PageFont Font, string Text), VerticalGlyph?> _vertical = new(VerticalKeys.Instance);

    /// <summary>
    /// <paramref name="text"/> (one cluster) set top to bottom, as vertical text sets an upright character: HarfBuzz
    /// shapes it downwards, which applies the font's vertical alternates (OpenType vert; vrt2 where the font has only
    /// that) and places it by the font's vertical metrics (vmtx, VORG). Null when it doesn't come out as one glyph.
    /// </summary>
    public VerticalGlyph? Vertical(PageFont font, string text)
    {
        if (_vertical.TryGetValue((font, text), out var known))
            return known;
        var hb = For(font);
        // The glyph it takes across tells a vertical alternate from it (switching vert off doesn't: HarfBuzz then maps
        // brackets and punctuation to Unicode's vertical forms itself).
        var plain = OneGlyph(hb, text, [], Direction.LeftToRight);
        var glyph = OneGlyph(hb, text, [], Direction.TopToBottom);
        if (glyph is { } first && first.Glyph == plain?.Glyph && OneGlyph(hb, text, [new Feature(Tag.Parse("vrt2"))], Direction.TopToBottom) is { } second)
            glyph = second;
        if (glyph is { } found)
            glyph = found with { Metrics = hb.VerticalMetrics, Substituted = plain is null || found.Glyph != plain.Value.Glyph };
        if (_vertical.Count >= MaxCached)
            _vertical.Clear();
        return _vertical[(font, text)] = glyph;
    }

    /// <summary>
    /// <paramref name="text"/> shaped in <paramref name="direction"/>: its glyph, offsets and advance down; null unless it
    /// comes out as one glyph.
    /// </summary>
    private static VerticalGlyph? OneGlyph(HarfBuzzFont hb, string text, Feature[] features, Direction direction)
    {
        using var buffer = new Buffer();
        buffer.AddUtf16(text);
        buffer.GuessSegmentProperties();
        buffer.Direction = direction;
        hb.Font.Shape(buffer, features);
        var infos = buffer.GetGlyphInfoSpan();
        var positions = buffer.GetGlyphPositionSpan();
        if (infos.Length != 1)
            return null;
        return new VerticalGlyph((ushort)infos[0].Codepoint, false, hb.UnitsPerEm, positions[0].XOffset, positions[0].YOffset, -positions[0].YAdvance, false);
    }

    /// <summary>The font's vertical and decoration metrics.</summary>
    public FontMetrics Metrics(PageFont font)
    {
        var hb = For(font);
        var metrics = hb.Font.OpenTypeMetrics;
        int Get(OpenTypeMetricsTag tag) => metrics.TryGetPosition(tag, out var value) ? value : 0;
        hb.Font.TryGetHorizontalFontExtents(out var extents);
        return new FontMetrics(hb.UnitsPerEm, extents.Ascender, extents.Descender, extents.LineGap,
            Get(OpenTypeMetricsTag.HorizontalClippingAscent), Get(OpenTypeMetricsTag.HorizontalClippingDescent),
            Get(OpenTypeMetricsTag.XHeight), Get(OpenTypeMetricsTag.CapHeight),
            Get(OpenTypeMetricsTag.UnderlineOffset), Get(OpenTypeMetricsTag.UnderlineSize),
            Get(OpenTypeMetricsTag.StrikeoutOffset), Get(OpenTypeMetricsTag.StrikeoutSize),
            Get(OpenTypeMetricsTag.SuperScriptEmYOffset), Get(OpenTypeMetricsTag.SuperScriptEmYSize),
            Get(OpenTypeMetricsTag.SubScriptEmYOffset), Get(OpenTypeMetricsTag.SubScriptEmYSize), hb.EastAsian, hb.Math, hb.ExternalLeading);
    }

    /// <summary>The blank on either side of a glyph's outline within its advance, in font units; zeros for a glyph without one.</summary>
    public (int Left, int Right) Sides(PageFont font, ushort glyph)
    {
        var hb = For(font);
        if (!hb.Font.TryGetGlyphExtents(glyph, out var extents) || extents.Width == 0)
            return (0, 0);
        return (extents.XBearing, hb.Font.GetHorizontalGlyphAdvance(glyph) - extents.XBearing - extents.Width);
    }

    private static ShapedRun Run(HarfBuzzFont hb, ShapeKey key, IReadOnlyList<FontFeature>? features)
    {
        using var buffer = new Buffer();
        buffer.AddUtf16(key.Text, key.Start, key.Length);
        buffer.Direction = key.Direction == TextDirection.RightToLeft ? Direction.RightToLeft : Direction.LeftToRight;
        buffer.Script = HbScript.TryParse(key.Script.IsoCode(), out var script) ? script : HbScript.Common;
        if (key.Language.Length > 0)
            buffer.Language = new Language(key.Language);
        var flags = BufferFlags.Default;
        if (key.BeginningOfText)
            flags |= BufferFlags.BeginningOfText;
        if (key.EndOfText)
            flags |= BufferFlags.EndOfText;
        buffer.Flags = flags;
        hb.Font.Shape(buffer, features is { Count: > 0 } ? [.. features.Select(f => new Feature(Tag.Parse(f.Tag), f.Value))] : []);

        var infos = buffer.GetGlyphInfoSpan();
        var positions = buffer.GetGlyphPositionSpan();
        var count = infos.Length;
        var glyphs = new ushort[count];
        var clusters = new int[count];
        int[] xAdvances = new int[count], yAdvances = new int[count], xOffsets = new int[count], yOffsets = new int[count];
        var unsafeToBreak = new bool[count];
        for (var i = 0; i < count; i++)
        {
            glyphs[i] = (ushort)infos[i].Codepoint;
            clusters[i] = (int)infos[i].Cluster - key.Start;
            unsafeToBreak[i] = (infos[i].GlyphFlags & GlyphFlags.UnsafeToBreak) != 0;
            xAdvances[i] = positions[i].XAdvance;
            yAdvances[i] = positions[i].YAdvance;
            xOffsets[i] = positions[i].XOffset;
            yOffsets[i] = positions[i].YOffset;
        }
        return new ShapedRun(hb.UnitsPerEm, key.Direction, key.Length, glyphs, clusters, xAdvances, yAdvances, xOffsets, yOffsets, unsafeToBreak);
    }

    /// <summary>The first script of the run other than Common and Inherited; Common when it has none.</summary>
    internal static UnicodeScript ScriptOf(string text, int start, int length)
    {
        for (var i = start; i < start + length; i++)
        {
            var codePoint = UnicodeData.CodePointAt(text, i);
            if (codePoint > 0xFFFF)
                i++;
            if (UnicodeData.GetScript(codePoint) is not (UnicodeScript.Common or UnicodeScript.Inherited) and var script)
                return script;
        }
        return UnicodeScript.Common;
    }

    /// <summary>The horizontal direction a script is written in.</summary>
    internal static TextDirection DirectionOf(UnicodeScript script) =>
        HbScript.TryParse(script.IsoCode(), out var hb) && hb.HorizontalDirection == Direction.RightToLeft
            ? TextDirection.RightToLeft
            : TextDirection.LeftToRight;

    /// <summary>Where the context before <paramref name="start"/> begins: up to five code points.</summary>
    private static int ContextStart(string text, int start)
    {
        var position = start;
        for (var n = 0; n < ContextLength && position > 0; n++)
            position -= position >= 2 && char.IsSurrogatePair(text[position - 2], text[position - 1]) ? 2 : 1;
        return position;
    }

    /// <summary>Where the context after <paramref name="end"/> ends: up to five code points.</summary>
    private static int ContextEnd(string text, int end)
    {
        var position = end;
        for (var n = 0; n < ContextLength && position < text.Length; n++)
            position += position + 1 < text.Length && char.IsSurrogatePair(text[position], text[position + 1]) ? 2 : 1;
        return position;
    }

    private HarfBuzzFont For(PageFont font)
    {
        if (!_fonts.TryGetValue(font, out var hb))
            _fonts[font] = hb = new HarfBuzzFont(font);
        return hb;
    }

    public void Dispose()
    {
        foreach (var font in _fonts.Values)
            font.Dispose();
        _fonts.Clear();
        _cache.Clear();
        _vertical.Clear();
    }

    /// <summary>What a result needs: <c>Text</c> is the run with its context, the run is at <c>Start</c>.</summary>
    private readonly record struct ShapeKey(PageFont Font, string Text, int Start, int Length, bool BeginningOfText, bool EndOfText,
        TextDirection Direction, UnicodeScript Script, string Language, string Features)
    {
        public bool Equals(ShapeKey other) => ReferenceEquals(Font, other.Font) && Text == other.Text && Start == other.Start
            && Length == other.Length && BeginningOfText == other.BeginningOfText && EndOfText == other.EndOfText
            && Direction == other.Direction && Script == other.Script && Language == other.Language && Features == other.Features;

        public override int GetHashCode() => HashCode.Combine(RuntimeHelpers.GetHashCode(Font), Text, Start, Length,
            Direction, Script, Language, Features);
    }

    /// <summary>A HarfBuzz font over a PageFont's data, which stays pinned while HarfBuzz may read it.</summary>
    private sealed class HarfBuzzFont : IDisposable
    {
        /// <summary>OS/2 ulCodePageRange1 bits 17–21: code pages 932, 936, 949, 950 and 1361.</summary>
        private const uint EastAsianCodePages = 0x1Fu << 17;

        private readonly Blob _blob;
        private readonly Face _face;

        public HarfBuzzFont(PageFont font)
        {
            var data = font.Data;
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            // HarfBuzz calls the release delegate when it destroys the blob, after the face and font that use it.
            _blob = new Blob(pin.AddrOfPinnedObject(), data.Length, MemoryMode.ReadOnly, () => pin.Free());
            _blob.MakeImmutable();
            _face = new Face(_blob, font.FaceIndex);
            UnitsPerEm = _face.UnitsPerEm;
            Font = new HbFont(_face);
            Font.SetFunctionsOpenType();
            Font.SetScale(UnitsPerEm, UnitsPerEm);
        }

        public HbFont Font { get; }

        public int UnitsPerEm { get; }

        /// <summary>See <see cref="FontMetrics.EastAsian"/>; read from the OS/2 table on first use.</summary>
        public bool EastAsian => _eastAsian ??= CodePages();

        /// <summary>See <see cref="FontMetrics.Math"/>.</summary>
        public bool Math => _math ??= HasTable("MATH");

        /// <summary>The font has vertical metrics (a vmtx table) for HarfBuzz to place glyphs by downwards.</summary>
        public bool VerticalMetrics => _verticalMetrics ??= HasTable("vmtx");

        private bool? _verticalMetrics;

        /// <summary>See <see cref="FontMetrics.ExternalLeading"/>; read from the hhea and OS/2 tables on first use.</summary>
        public int ExternalLeading => _externalLeading ??= WindowsLeading();

        private bool? _eastAsian, _math;
        private int? _externalLeading;

        private bool HasTable(string tag)
        {
            using var table = _face.ReferenceTable(Tag.Parse(tag));
            return table.Length > 0;
        }

        private bool CodePages()
        {
            using var table = _face.ReferenceTable(Tag.Parse("OS/2"));
            var os2 = table.AsSpan();
            // ulCodePageRange1 is at offset 78 from version 1 on.
            if (os2.Length < 82 || BinaryPrimitives.ReadUInt16BigEndian(os2) < 1)
                return false;
            return (BinaryPrimitives.ReadUInt32BigEndian(os2[78..]) & EastAsianCodePages) != 0;
        }

        private int WindowsLeading()
        {
            using var hheaTable = _face.ReferenceTable(Tag.Parse("hhea"));
            using var os2Table = _face.ReferenceTable(Tag.Parse("OS/2"));
            var hhea = hheaTable.AsSpan();
            var os2 = os2Table.AsSpan();
            // hhea ascender, descender and lineGap at 4, 6 and 8; OS/2 usWinAscent and usWinDescent at 74 and 76.
            if (hhea.Length < 10 || os2.Length < 78)
                return 0;
            int ascender = BinaryPrimitives.ReadInt16BigEndian(hhea[4..]), descender = BinaryPrimitives.ReadInt16BigEndian(hhea[6..]);
            int lineGap = BinaryPrimitives.ReadInt16BigEndian(hhea[8..]);
            int winAscent = BinaryPrimitives.ReadUInt16BigEndian(os2[74..]), winDescent = BinaryPrimitives.ReadUInt16BigEndian(os2[76..]);
            return System.Math.Max(0, lineGap - (winAscent + winDescent - (ascender - descender)));
        }

        public void Dispose()
        {
            Font.Dispose();
            _face.Dispose();
            _blob.Dispose();
        }
    }
}
