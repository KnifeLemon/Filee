// Text of the PPTX deck writer: the model's paragraphs as a:p, saying only what is different from what they inherit.
//
// The model has every paragraph and run resolved. A placeholder's text inherits the look of its level from its master
// (the title and body styles, a subtitle's from its layout, a footer's from the master's placeholder), other text the
// presentation's default (18 pt in the theme's text font, black, no bullets): each paragraph's and run's properties are
// compared with that and written where they differ. The theme has the font most of the deck's text is in and the one its
// titles are in, so those runs name none.
//
// Bullets and numbers are in the model's text (a label, then a tab to the hanging indent or a space). A paragraph that
// starts so has a:buChar or a:buAutoNum instead, sized and coloured against its first run; a number that doesn't go on
// from the one before it on its level gets startAt. Labels neither can say ("1.1") stay text.
//
// Line heights: multiples of a line as a percentage, exact ones in points; "at least" as a single line or, above one, in
// points; space between lines as the percentage it makes of the paragraph's size.

using System.Text;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Docx;
using Filee.Engines.Odf;
using Filee.Engines.Odf.Draw;
using Filee.Engines.Typesetting;

namespace Filee.Engines.Slides;

internal sealed partial class PptxDeckWriter
{
    /// <summary>Text levels of DrawingML.</summary>
    private const int Levels = 9;

    /// <summary>Tab stops of a paragraph written at most.</summary>
    private const int MaxTabs = 32;

    /// <summary>The size PowerPoint gives text that says none, in hundredths of a point.</summary>
    private const int DefaultSize = 1800;

    /// <summary>The id of every slide number field (any GUID does).</summary>
    private const string SlideNumberField = "{B6F15528-21DE-4FAA-801E-634DDDAF4B2B}";

    /// <summary>The height of a line of a font as a share of its size, where a line height needs one.</summary>
    private const double LineShare = 1.2;

    /// <summary>한글's percent of the font size per percent of a line (as the ODF readers have it).</summary>
    private const double HwpPercent = 1.3;

    private const string LatinFont = "+mn-lt", LatinHeading = "+mj-lt", EastAsianFont = "+mn-ea";

    private readonly ThemeFonts _fonts;
    private readonly string _linkColor;

    /// <summary>How text looks that isn't in a placeholder: the presentation's default text style.</summary>
    private readonly Look _plainText = new(new ParaLook("l", 0, 0, 0, 0, 0, "", false, ""),
        new CharLook(DefaultSize, false, false, false, false, 0, 0, "000000", null, LatinFont, EastAsianFont, ""), "");

    // ───────────────────────── Fonts and colours of the theme ─────────────────────────

    /// <summary>The theme's fonts: headings, text, and its East Asian text ("" for none).</summary>
    private sealed record ThemeFonts(string Major, string Minor, string EastAsian)
    {
        /// <summary>The fonts most characters of the deck are in, headings' from the first title placeholder.</summary>
        public static ThemeFonts Of(SlideDeck deck)
        {
            var latin = new Dictionary<string, long>(StringComparer.Ordinal);
            var eastAsian = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var (text, format, _) in Runs(deck))
            {
                var (font, asian) = (LatinOf(format) ?? "", EastAsianOf(format) ?? "");
                latin[font] = latin.GetValueOrDefault(font) + text.Length;
                eastAsian[asian] = eastAsian.GetValueOrDefault(asian) + text.Length;
            }
            static string Most(Dictionary<string, long> counts) => counts.Count == 0 ? "" : counts.OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal).First().Key;
            var minor = Most(latin);
            var title = deck.Slides.Select(s => s.Master?.Placeholder(PlaceholderKind.Title)?.Levels[0].Paragraph.MarkFormat).FirstOrDefault(f => f is not null);
            var major = title is { } heading ? LatinOf(heading) : null;
            return new ThemeFonts(major ?? (minor.Length > 0 ? minor : "Calibri Light"), minor.Length > 0 ? minor : "Calibri", Most(eastAsian));
        }

        public static string? LatinOf(HCharFormat format) => Named(format.Font ?? format.Layout?.WordFonts?.Ascii);

        public static string? EastAsianOf(HCharFormat format) => Named(format.EastAsianFont ?? format.Layout?.WordFonts?.EastAsia);

        /// <summary>A font's name; null for none ("+" starts the theme's own references).</summary>
        private static string? Named(string? font) => string.IsNullOrWhiteSpace(font) || font.TrimStart('+').Trim() is not { Length: > 0 } name ? null : name;
    }

    /// <summary>The colour most links of the deck are in, else Office's.</summary>
    private static string CommonLinkColor(SlideDeck deck) =>
        Runs(deck).Where(r => r.Linked).GroupBy(r => ColorOf(r.Format.Color)).OrderByDescending(g => g.Sum(r => (long)r.Text.Length)).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key).FirstOrDefault() ?? "0563C1";

    /// <summary>Every run of text on the deck's slides.</summary>
    private static IEnumerable<(string Text, HCharFormat Format, bool Linked)> Runs(SlideDeck deck)
    {
        var open = new Stack<SlideElement>(deck.Slides.SelectMany(s => s.Elements));
        while (open.Count > 0)
        {
            var frames = new List<SlideTextFrame>();
            switch (open.Pop())
            {
                case SlideGroup group:
                    foreach (var child in group.Children)
                        open.Push(child);
                    break;
                case SlideShape { Text: { } text }:
                    frames.Add(text);
                    break;
                case SlideTable table:
                    frames.AddRange(table.Rows.SelectMany(r => r.Cells).Select(c => c.Text));
                    break;
            }
            foreach (var paragraph in frames.SelectMany(f => f.Paragraphs))
            {
                foreach (var inline in paragraph.Inlines)
                {
                    if (inline is HText run)
                        yield return (run.Text, run.Format, false);
                    foreach (var linked in inline is HLink link ? link.Content.OfType<HText>() : [])
                        yield return (linked.Text, linked.Format, true);
                }
            }
        }
    }

    /// <summary>"#RRGGBB" as RRGGBB; black for none.</summary>
    private static string ColorOf(string? color) => color is { Length: 7 } && color[0] == '#' && color.AsSpan(1).IndexOfAnyExcept("0123456789ABCDEFabcdef") < 0 ? color[1..].ToUpperInvariant() : "000000";

    // ───────────────────────── Looks ─────────────────────────

    /// <summary>A paragraph's properties as they are written: lengths in EMU, spacing in hundredths of a point, line height and tabs as XML.</summary>
    private sealed record ParaLook(string Align, long Left, long Right, long Indent, long Before, long After, string Line, bool RightToLeft, string Tabs);

    /// <summary>A run's properties as they are written; fonts by name or the theme's reference, effects as XML ("" for none).</summary>
    private sealed record CharLook(int Size, bool Bold, bool Italic, bool Underline, bool Strike, int Baseline, int Spacing, string Color, string? Highlight, string Latin, string EastAsian,
        string Effects)
    {
        /// <summary>What fills the letters where the colour doesn't say it (a:gradFill, a:noFill, ...); empty for the colour.</summary>
        public string Fill { get; init; } = "";

        /// <summary>Their outline (a:ln); empty for none.</summary>
        public string Outline { get; init; } = "";
    }

    /// <summary>A text level's look, with its bullet's XML ("" for none).</summary>
    private sealed record Look(ParaLook Para, CharLook Char, string Bullet);

    private readonly Dictionary<(MasterPart Master, PlaceholderKind Kind, int Level), Look> _looks = [];

    /// <summary>The look the text of a placeholder inherits at a level, from the master being written or the slide's.</summary>
    private Look LookOf(PlaceholderKind kind, int level)
    {
        if (_looks.TryGetValue((_master, kind, level), out var known))
            return known;
        var placeholder = kind == PlaceholderKind.Subtitle ? SubtitleOf(_master) : _master.Placeholders.FirstOrDefault(p => p.Kind == kind);
        Look look;
        if (placeholder is null || placeholder.Levels.Count == 0)
        {
            look = _plainText;
        }
        else
        {
            var sample = placeholder.Levels[Math.Min(level, placeholder.Levels.Count - 1)].Paragraph;
            // With text after it, the level's label is read as a paragraph's is.
            var paragraph = new HParagraph { Format = sample.Format, MarkFormat = sample.MarkFormat };
            paragraph.Inlines.AddRange(sample.Inlines);
            paragraph.Inlines.Add(new HText("x", sample.MarkFormat));
            var label = OdpWriter.FindLabel(paragraph) is { } found ? OdpWriter.Numbered(found, null) : null;
            look = new Look(ParaOf(sample.Format, sample.MarkFormat.Size ?? DefaultSize), CharOf(sample.MarkFormat, shared: true), label is null ? "" : Bullet(label, sample.MarkFormat, null));
        }
        return _looks[(_master, kind, level)] = look;
    }

    private ParaLook ParaOf(HParaFormat f, int size)
    {
        var rtl = f.RightToLeft == true;
        var align = f.Align switch
        {
            HAlign.Center => "ctr",
            // The model's sides are the start and end of a right-to-left paragraph, PowerPoint's the frame's.
            HAlign.Right => rtl ? "l" : "r",
            HAlign.Justify => "just",
            HAlign.Distribute => "dist",
            _ => rtl ? "r" : "l",
        };
        var left = Math.Clamp(EmuOf(f.Left ?? 0), 0, 51_206_400);
        var tabs = f.Tabs is { Count: > 0 } stops
            ? "<a:tabLst>" + string.Concat(stops.OrderBy(t => t.Position).Take(MaxTabs).Select(t =>
                $"<a:tab pos=\"{N(EmuOf(t.Position))}\" algn=\"{t.Kind switch { HTabKind.Right => "r", HTabKind.Center => "ctr", HTabKind.Decimal => "dec", _ => "l" }}\"/>")) + "</a:tabLst>"
            : "";
        return new ParaLook(align, left, Math.Clamp(EmuOf(f.Right ?? 0), 0, 51_206_400), Math.Clamp(EmuOf(f.FirstLine ?? 0), -51_206_400, 51_206_400),
            Spacing(f.Before), Spacing(f.After), LineHeight(f, size), rtl, tabs);
    }

    private long Spacing(int? hwp) => (long)Math.Clamp(Math.Round((hwp ?? 0) * _scale), 0, 158_400);

    /// <summary>The line height as a:lnSpc; empty for single lines.</summary>
    private string LineHeight(HParaFormat f, int size)
    {
        if ((f.Layout?.LineHeight ?? (f.LineSpacing is { } spacing ? HLineHeight.From(spacing) : (HLineHeight?)null)) is not { } height)
            return "";
        var line = Math.Max(size, 100) * LineShare;
        var (share, points) = height.Rule switch
        {
            HLineHeightRule.Multiple => (height.Value / 240.0, 0.0),
            HLineHeightRule.Exact => (0.0, height.Value),
            HLineHeightRule.AtLeast => height.Value <= line ? (1.0, 0.0) : (0.0, height.Value),
            HLineHeightRule.BetweenLines => (1 + height.Value / line, 0.0),
            _ => (height.Value / 100.0 / HwpPercent, 0.0),
        };
        if (points > 0)
            return $"<a:lnSpc><a:spcPts val=\"{N((long)Math.Clamp(Math.Round(points * _scale), 1, 158_400))}\"/></a:lnSpc>";
        return Math.Abs(share - 1) < 0.002 ? "" : $"<a:lnSpc><a:spcPct val=\"{Share(share, 0.01, 100)}\"/></a:lnSpc>";
    }

    /// <param name="shared">The look goes into several parts, so it has no picture of one of them.</param>
    private CharLook CharOf(HCharFormat f, bool shared = false)
    {
        SlideFill? Plain(SlideFill? fill) => shared && fill is PictureFill ? new SolidFill(SlidePaint.Representative(fill)) : fill;
        var paint = f.Layout?.Paint;
        var size = f.Size ?? DefaultSize;
        var position = f.Layout?.Position is { } p && p != 0 ? Math.Clamp((int)Math.Round(p * 100_000.0 / Math.Max(size, 1)), -400_000, 400_000) : 0;
        var spacing = f.Layout?.LetterSpacing ?? (int)Math.Round((f.Spacing ?? 0) * size / 100.0);
        var (latin, eastAsian) = (ThemeFonts.LatinOf(f), ThemeFonts.EastAsianOf(f));
        return new CharLook((int)Math.Clamp(Math.Round(size * _scale), 100, 400_000), f.Bold == true, f.Italic == true, f.Underline == true, f.Strike == true,
            f.Superscript == true ? position > 0 ? position : 30_000 : f.Subscript == true ? position < 0 ? position : -25_000 : 0,
            (int)Math.Clamp(Math.Round(spacing * _scale), -400_000, 400_000), ColorOf(f.Color), f.Shade is { } shade ? ColorOf(shade) : null,
            latin is null || latin == _fonts.Minor ? LatinFont : latin == _fonts.Major ? LatinHeading : latin,
            eastAsian is null || eastAsian == _fonts.EastAsian ? EastAsianFont : eastAsian,
            // (A look goes into several parts: no picture of one of them.)
            Effects(f.Layout?.Effects is { Overlay.Fill: PictureFill picture } effects ? effects with { Overlay = effects.Overlay with { Fill = new SolidFill(SlidePaint.Representative(picture)) } }
                : f.Layout?.Effects))
        {
            Fill = paint is { Hollow: true } ? "<a:noFill/>" : paint?.Fill is { } fill ? Fill(Plain(fill)) : "",
            Outline = paint?.Line is { } line ? Line(line) : "",
        };
    }

    // ───────────────────────── Properties ─────────────────────────

    /// <summary>A level of a text style (a:lvl1pPr … a:lvl9pPr) saying everything.</summary>
    private static string LevelXml(int level, Look look)
    {
        var p = look.Para;
        var c = look.Char;
        var sb = new StringBuilder($"<a:lvl{N(level)}pPr marL=\"{N(p.Left)}\"");
        if (p.Right != 0)
            sb.Append($" marR=\"{N(p.Right)}\"");
        sb.Append($" indent=\"{N(p.Indent)}\" algn=\"{p.Align}\" defTabSz=\"914400\" rtl=\"{(p.RightToLeft ? 1 : 0)}\">")
          .Append(p.Line.Length > 0 ? p.Line : "<a:lnSpc><a:spcPct val=\"100000\"/></a:lnSpc>")
          .Append($"<a:spcBef><a:spcPts val=\"{N(p.Before)}\"/></a:spcBef><a:spcAft><a:spcPts val=\"{N(p.After)}\"/></a:spcAft>")
          .Append(look.Bullet.Length > 0 ? look.Bullet : "<a:buNone/>").Append(p.Tabs)
          .Append($"<a:defRPr sz=\"{N(c.Size)}\" b=\"{(c.Bold ? 1 : 0)}\" i=\"{(c.Italic ? 1 : 0)}\" u=\"{(c.Underline ? "sng" : "none")}\" strike=\"{(c.Strike ? "sngStrike" : "noStrike")}\" kern=\"1200\"");
        if (c.Spacing != 0)
            sb.Append($" spc=\"{N(c.Spacing)}\"");
        sb.Append($" baseline=\"{N(c.Baseline)}\">").Append(c.Outline)
          .Append(c.Fill.Length > 0 ? c.Fill : $"<a:solidFill>{(c.Color == "000000" ? "<a:schemeClr val=\"tx1\"/>" : $"<a:srgbClr val=\"{c.Color}\"/>")}</a:solidFill>").Append(c.Effects);
        if (c.Highlight is { } highlight)
            sb.Append($"<a:highlight><a:srgbClr val=\"{highlight}\"/></a:highlight>");
        return sb.Append(Fonts(c.Latin, c.EastAsian)).Append($"</a:defRPr></a:lvl{N(level)}pPr>").ToString();
    }

    /// <summary>a:latin, a:ea and a:cs; null for a font that isn't named. Complex scripts take the Latin font.</summary>
    private static string Fonts(string? latin, string? eastAsian)
    {
        static string Face(string element, string font) => $"<a:{element} typeface=\"{OdfXml.Escape(font)}\"/>";
        return (latin is null ? "" : Face("latin", latin)) + (eastAsian is null ? "" : Face("ea", eastAsian))
               + (latin is null ? "" : Face("cs", latin switch { LatinFont => "+mn-cs", LatinHeading => "+mj-cs", _ => latin }));
    }

    /// <summary>What a run says beyond the look it inherits: the attributes and children of its a:rPr.</summary>
    /// <param name="click">The run's a:hlinkClick; empty for none.</param>
    private static string RunProperties(CharLook run, CharLook inherited, string click, bool themeColor)
    {
        var sb = new StringBuilder();
        if (run.Size != inherited.Size)
            sb.Append($" sz=\"{N(run.Size)}\"");
        if (run.Bold != inherited.Bold)
            sb.Append(run.Bold ? " b=\"1\"" : " b=\"0\"");
        if (run.Italic != inherited.Italic)
            sb.Append(run.Italic ? " i=\"1\"" : " i=\"0\"");
        if (run.Underline != inherited.Underline)
            sb.Append(run.Underline ? " u=\"sng\"" : " u=\"none\"");
        if (run.Strike != inherited.Strike)
            sb.Append(run.Strike ? " strike=\"sngStrike\"" : " strike=\"noStrike\"");
        if (run.Spacing != inherited.Spacing)
            sb.Append($" spc=\"{N(run.Spacing)}\"");
        if (run.Baseline != inherited.Baseline)
            sb.Append($" baseline=\"{N(run.Baseline)}\"");
        sb.Append('>');
        if (run.Outline != inherited.Outline)
            sb.Append(run.Outline.Length > 0 ? run.Outline : "<a:ln><a:noFill/></a:ln>");
        if ((run.Color != inherited.Color || run.Fill != inherited.Fill) && !themeColor)
            sb.Append(run.Fill.Length > 0 ? run.Fill : $"<a:solidFill><a:srgbClr val=\"{run.Color}\"/></a:solidFill>");
        if (run.Effects != inherited.Effects)
            sb.Append(run.Effects.Length > 0 ? run.Effects : "<a:effectLst/>");
        if (run.Highlight is { } highlight && highlight != inherited.Highlight)
            sb.Append($"<a:highlight><a:srgbClr val=\"{highlight}\"/></a:highlight>");
        return sb.Append(Fonts(run.Latin == inherited.Latin ? null : run.Latin, run.EastAsian == inherited.EastAsian ? null : run.EastAsian)).Append(click).ToString();
    }

    /// <summary>An element with <paramref name="properties"/> (attributes, "&gt;", children) as RunProperties makes them; empty when they say nothing.</summary>
    private static string Element(string name, string properties) =>
        properties == ">" ? "" : properties[^1] == '>' && properties.IndexOf('>') == properties.Length - 1 ? $"<{name}{properties[..^1]}/>" : $"<{name}{properties}</{name}>";

    // ───────────────────────── Bodies ─────────────────────────

    private static string Anchor(TextAnchor anchor) => anchor switch { TextAnchor.Middle => "ctr", TextAnchor.Bottom => "b", _ => "t" };

    /// <summary>The direction of vertical text (bodyPr and tcPr vert); null for text across.</summary>
    private static string? Vertical(SlideTextFrame frame) => frame.Direction switch
    {
        TextDirection.Down => frame.Upright switch { UprightGlyphs.EastAsian => "eaVert", UprightGlyphs.All => "wordArtVert", _ => "vert" },
        TextDirection.Up => "vert270",
        _ => null,
    };

    /// <summary>
    /// A frame's a:bodyPr: what is different from <paramref name="inherited"/> (null: PowerPoint's own defaults), and how
    /// the text fits (<paramref name="fit"/>), and letters that are solids.
    /// </summary>
    private string BodyProperties(SlideTextFrame frame, SlideTextFrame? inherited, string fit = "")
    {
        var from = inherited ?? new SlideTextFrame();
        var sb = new StringBuilder("<a:bodyPr");
        if (Angle(frame.Rotation) != Angle(from.Rotation))
            sb.Append($" rot=\"{N(Angle(frame.Rotation))}\"");
        if (Vertical(frame) != Vertical(from))
            sb.Append($" vert=\"{Vertical(frame) ?? "horz"}\"");
        if (frame.Wrap != from.Wrap)
            sb.Append(frame.Wrap ? " wrap=\"square\"" : " wrap=\"none\"");
        foreach (var (name, value, other) in new[]
                 {
                     ("lIns", frame.InsetLeft, from.InsetLeft), ("tIns", frame.InsetTop, from.InsetTop), ("rIns", frame.InsetRight, from.InsetRight), ("bIns", frame.InsetBottom, from.InsetBottom),
                 })
        {
            // PowerPoint's default insets aren't scaled with the deck.
            if (Size(value) != (inherited is null ? (long)Math.Round(other * Hwp.Hwpx.Pptx.PresentationPackage.EmuPerPoint) : Size(other)))
                sb.Append($" {name}=\"{N(Size(value))}\"");
        }
        if (frame.Columns != from.Columns)
            sb.Append($" numCol=\"{N(Math.Clamp(frame.Columns, 1, 16))}\"");
        if (frame.Columns > 1 && frame.ColumnGap > 0 && frame.ColumnGap != from.ColumnGap)
            sb.Append($" spcCol=\"{N(Size(frame.ColumnGap))}\"");
        if (frame.Anchor != from.Anchor)
            sb.Append($" anchor=\"{Anchor(frame.Anchor)}\"");
        if (frame.AnchorCenter != from.AnchorCenter)
            sb.Append(frame.AnchorCenter ? " anchorCtr=\"1\"" : " anchorCtr=\"0\"");
        // (In the schema's order.)
        var children = (Same(frame.Warp, from.Warp) ? "" : WarpXml(frame.Warp ?? new SlidePreset(TextWarps.None))) + fit + (frame.ThreeD == from.ThreeD ? "" : frame.ThreeD is null ? NoThreeD : ThreeD(frame.ThreeD));
        return sb.Append(children.Length == 0 ? "/>" : $">{children}</a:bodyPr>").ToString();
    }

    private static bool Same(SlidePreset? a, SlidePreset? b) => a is null ? b is null : b is not null && WarpXml(a) == WarpXml(b);

    private static string WarpXml(SlidePreset warp) => $"<a:prstTxWarp prst=\"{warp.Name}\">{AdjustValues(warp)}</a:prstTxWarp>";

    private static bool HasMath(SlideTextFrame frame) => frame.Paragraphs.Any(p => p.Inlines.Any(i => i is HEquation));

    /// <summary>A text body.</summary>
    /// <param name="slot">The placeholder it is in; null for none.</param>
    /// <param name="settings">The frame with the settings to write (its insets may make up for the shape's text area).</param>
    /// <param name="math">Equations as Office Math; else their linear text.</param>
    /// <param name="cell">A table cell's, whose settings are the cell's properties.</param>
    private string TextBody(string element, SlideTextFrame text, Slot? slot, SlideTextFrame settings, bool math, bool cell = false)
    {
        var inherited = slot is null ? null : (slot.Kind == PlaceholderKind.Subtitle ? SubtitleOf(_master) : _master.Placeholders.FirstOrDefault(p => p.Kind == slot.Kind))?.Frame;
        var sb = new StringBuilder($"<{element}>").Append(cell ? "<a:bodyPr/>" : BodyProperties(settings, inherited)).Append("<a:lstStyle/>");
        var paragraphs = text.Paragraphs;
        var labels = paragraphs.Select(OdpWriter.FindLabel).ToArray();
        // Without levels of its own, a list's are its distinct indents.
        var indents = paragraphs.Where((_, i) => labels[i] is not null).Select(p => p.Format.Left ?? 0).Distinct().Order().ToList();
        var numbers = new (string Format, int Value)?[Levels];
        var runs = new Sequence?[Levels];
        for (var i = 0; i < paragraphs.Count; i++)
        {
            _token.ThrowIfCancellationRequested();
            var paragraph = paragraphs[i];
            var level = i < text.Levels.Count ? text.Levels[i] : labels[i] is null ? 0 : indents.IndexOf(paragraph.Format.Left ?? 0);
            level = slot is { Kind: not (PlaceholderKind.Body or PlaceholderKind.Subtitle) } ? 0 : Math.Clamp(level, 0, Levels - 1);
            for (var deeper = level + 1; deeper < Levels; deeper++)
                (numbers[deeper], runs[deeper]) = (null, null);
            var label = labels[i] is { } found ? OdpWriter.Numbered(found, numbers[level]) : null;
            numbers[level] = label?.NumberFormat is { } format ? (format, label.Value) : null;
            if (Scheme(label) is { } scheme)
                runs[level] = runs[level] is { } run && run.Scheme == scheme && run.Next == label!.Value ? run with { Next = run.Next + 1 } : new Sequence(scheme, label!.Value, label.Value + 1);
            else if (paragraph.Inlines.Count > 0)
                runs[level] = null;
            sb.Append(Paragraph(paragraph, label, level, slot is null ? _plainText : LookOf(slot.Kind, level), runs[level], slot is not null, math));
        }
        if (paragraphs.Count == 0)
            sb.Append("<a:p/>");
        return sb.Append($"</{element}>").ToString();
    }

    /// <summary>Numbered paragraphs that follow each other on a level: their numbering, the number it started at, the next one.</summary>
    private sealed record Sequence(string Scheme, int Start, int Next);

    // ───────────────────────── Paragraphs ─────────────────────────

    private string Paragraph(HParagraph paragraph, OdpWriter.Label? label, int level, Look look, Sequence? sequence, bool placeholder, bool math)
    {
        var inlines = label is null ? paragraph.Inlines : [.. paragraph.Inlines.Skip(2)];
        var first = HDocumentWalker.InlinesOf(inlines).OfType<HText>().FirstOrDefault()?.Format ?? paragraph.MarkFormat;
        var size = HDocumentWalker.InlinesOf(inlines).OfType<HText>().Select(t => t.Format.Size ?? DefaultSize).DefaultIfEmpty(paragraph.MarkFormat.Size ?? DefaultSize).Max();
        var own = ParaOf(paragraph.Format, size);
        var from = look.Para;

        var attributes = new StringBuilder();
        if (own.Left != from.Left)
            attributes.Append($" marL=\"{N(own.Left)}\"");
        if (own.Right != from.Right)
            attributes.Append($" marR=\"{N(own.Right)}\"");
        if (level > 0 && (placeholder || label is not null))
            attributes.Append($" lvl=\"{N(level)}\"");
        if (own.Indent != from.Indent)
            attributes.Append($" indent=\"{N(own.Indent)}\"");
        if (own.Align != from.Align)
            attributes.Append($" algn=\"{own.Align}\"");
        if (own.RightToLeft != from.RightToLeft)
            attributes.Append(own.RightToLeft ? " rtl=\"1\"" : " rtl=\"0\"");
        var children = new StringBuilder();
        if (own.Line != from.Line)
            children.Append(own.Line.Length > 0 ? own.Line : "<a:lnSpc><a:spcPct val=\"100000\"/></a:lnSpc>");
        if (own.Before != from.Before)
            children.Append($"<a:spcBef><a:spcPts val=\"{N(own.Before)}\"/></a:spcBef>");
        if (own.After != from.After)
            children.Append($"<a:spcAft><a:spcPts val=\"{N(own.After)}\"/></a:spcAft>");
        var bullet = label is null ? "" : Bullet(label, first, sequence);
        // An empty paragraph shows no bullet whatever it inherits.
        if (bullet != look.Bullet && (bullet.Length > 0 || paragraph.Inlines.Count > 0))
            children.Append(bullet.Length > 0 ? bullet : "<a:buNone/>");
        if (own.Tabs != from.Tabs)
            children.Append(own.Tabs.Length > 0 ? own.Tabs : "<a:tabLst/>");

        var sb = new StringBuilder("<a:p>").Append(Element("a:pPr", attributes.Append('>').Append(children).ToString()));
        var writer = new RunWriter(sb);
        Inlines(writer, inlines, look.Char, null, math, paragraph.Format.Align);
        writer.Flush();
        if (inlines.Count == 0)
            sb.Append(Element("a:endParaRPr", RunProperties(CharOf(paragraph.MarkFormat), look.Char, "", themeColor: false)));
        return sb.Append("</a:p>").ToString();
    }

    /// <summary>DrawingML's name for a number's format ("arabicPeriod", "romanLcParenBoth"); null for a bullet or a format it doesn't have.</summary>
    private static string? Scheme(OdpWriter.Label? label)
    {
        if (label?.NumberFormat is not { } format || label.Value is < 1 or > 32767)
            return null;
        var kind = format switch { "a" => "alphaLc", "A" => "alphaUc", "i" => "romanLc", "I" => "romanUc", _ => "arabic" };
        return (label.Prefix, label.Suffix) switch
        {
            ("(", ")") => kind + "ParenBoth",
            ("", ")") => kind + "ParenR",
            ("", ".") => kind + "Period",
            ("", "") when kind == "arabic" => "arabicPlain",
            _ => null,
        };
    }

    /// <summary>A bullet or number: its colour, size and font against the text's (<paramref name="text"/>), then what it is.</summary>
    private static string Bullet(OdpWriter.Label label, HCharFormat text, Sequence? sequence)
    {
        var sb = new StringBuilder();
        var color = ColorOf(label.Format.Color);
        sb.Append(color == ColorOf(text.Color) ? "<a:buClrTx/>" : $"<a:buClr><a:srgbClr val=\"{color}\"/></a:buClr>");
        var share = (label.Format.Size ?? text.Size ?? DefaultSize) / (double)Math.Max(1, text.Size ?? DefaultSize);
        sb.Append(Math.Abs(share - 1) < 0.005 ? "<a:buSzTx/>" : $"<a:buSzPct val=\"{Share(share, 0.25, 4)}\"/>");
        var font = ThemeFonts.LatinOf(label.Format);
        sb.Append(font is null || font == ThemeFonts.LatinOf(text) ? "<a:buFontTx/>" : $"<a:buFont typeface=\"{OdfXml.Escape(font)}\"/>");
        if (Scheme(label) is { } scheme)
        {
            var start = sequence?.Start ?? 1;
            return sb.Append($"<a:buAutoNum type=\"{scheme}\"{(start == 1 ? "" : $" startAt=\"{N(start)}\"")}/>").ToString();
        }
        return sb.Append($"<a:buChar char=\"{OdfXml.Escape(label.Text)}\"/>").ToString();
    }

    // ───────────────────────── Runs ─────────────────────────

    /// <summary>Runs of text, those with the same properties after each other as one.</summary>
    private sealed class RunWriter(StringBuilder output)
    {
        private readonly StringBuilder _text = new();
        private string _properties = "";

        public void Text(string text, string properties)
        {
            if (properties != _properties)
                Flush();
            _properties = properties;
            _text.Append(text);
        }

        public void Xml(string xml)
        {
            Flush();
            output.Append(xml);
        }

        public void Flush()
        {
            if (OdfXml.Escape(_text.ToString()) is { Length: > 0 } text)
                output.Append($"<a:r>{Element("a:rPr", _properties)}<a:t>{text}</a:t></a:r>");
            _text.Clear();
        }
    }

    private void Inlines(RunWriter writer, IEnumerable<HInline> inlines, CharLook inherited, string? link, bool math, HAlign? align)
    {
        string Properties(HCharFormat format)
        {
            var look = CharOf(format);
            var themeColor = link is not null && look.Color == _linkColor;
            var click = Click(link, ownColor: !themeColor);
            return RunProperties(look, inherited, click, themeColor && click.Length > 0);
        }
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case HEquation equation when math:
                    {
                        var look = CharOf(equation.Format);
                        var fill = look.Outline + (look.Fill.Length > 0 ? look.Fill : look.Color == "000000" ? "" : $"<a:solidFill><a:srgbClr val=\"{look.Color}\"/></a:solidFill>") + look.Effects;
                        writer.Xml("<a14:m>" + OmmlWriter.WriteDrawing(equation.Math, equation.Display, $" sz=\"{N(look.Size)}\"", fill, align is HAlign.Left or HAlign.Right ? align : null) + "</a14:m>");
                        break;
                    }
                case HEquation equation:
                    writer.Text(EquationScript.Linear(equation.Math), Properties(equation.Format));
                    break;
                case HText text:
                    {
                        // A line feed in a run is a break of the line.
                        var lines = text.Text.ReplaceLineEndings("\n").Split('\n');
                        for (var i = 0; i < lines.Length; i++)
                        {
                            if (i > 0)
                                writer.Xml(Break(text.Format));
                            if (lines[i].Length > 0)
                                writer.Text(lines[i], Properties(text.Format));
                        }
                        break;
                    }
                case HTab tab:
                    writer.Text("\t", Properties(tab.Format));
                    break;
                case HLineBreak lineBreak:
                    writer.Xml(Break(lineBreak.Format));
                    break;
                case HLink inner:
                    Inlines(writer, inner.Content, inherited, link ?? inner.Target, math, align);
                    break;
                case HField { Kind: HFieldKind.PageNumber } number:
                    writer.Xml($"<a:fld id=\"{SlideNumberField}\" type=\"slidenum\">{Element("a:rPr", Properties(number.Format))}<a:t>‹#›</a:t></a:fld>");
                    break;
                case HField count:
                    // PowerPoint has no field for the number of slides.
                    writer.Text(N(_deck.Slides.Count), Properties(count.Format));
                    break;
            }
        }

        string Break(HCharFormat format) => $"<a:br>{Element("a:rPr", RunProperties(CharOf(format), inherited, "", themeColor: false))}</a:br>";
    }
}
