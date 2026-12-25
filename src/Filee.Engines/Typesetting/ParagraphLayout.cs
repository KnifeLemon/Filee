// Lays out a paragraph into lines (LineBox) for a column of a given width.
//
// 1. Itemise: the text (ParagraphText) splits into items that each shape in one go: one style (the character slot's
//    font, size, spacing ...), one font (FontResolver's fallback for characters the font lacks), one script, one
//    direction. Tabs and line breaks are items of their own.
// 2. Measure: each item is shaped (Shaper) and every grapheme cluster gets its advance, letter spacing included.
// 3. Break: lines fill greedily up to the column width, breaking at the last opportunity LineBreaker allows (한글 and
//    Word break the same way); spaces and tabs at a line end hang past it. A word wider than the line breaks between
//    clusters, where kinsoku is on (Word's paragraphs) not before closing punctuation nor after an opening bracket.
//    Where Word lets punctuation overflow (w:overflowPunct), in a justified paragraph (WPS's PDFs of #280 hang it there,
//    not where the lines end ragged; on a slide in any) an East Asian comma or full stop that doesn't fit hangs past the
//    line end instead of taking the character before it to the next line. A Word line closes up its full-width
//    punctuation and spaces a little for one more character (ParagraphLayout.Punctuation.cs). 한글's 최소 공백 (condense)
//    lets a line keep a word that fits once its spaces shrink. With lineWrap KEEP or SQUEEZE the paragraph stays on one
//    line, squeezed to fit with SQUEEZE. Beside floating objects (text wrap) the page composer gives each line its place and
//    the stretches of the column it has (LineRoom): the line's text fills them in reading order, a part in each, under
//    the same breaking rules, and the parts are one row (LineBox.Beside).
// 4. Place: each line's part of every item is shaped again with its context, so a break inside an Arabic word or
//    after an Indic cluster is shaped as it ends; tabs get their width from the stops (left, right, centre, decimal,
//    with leaders); alignment adds the remaining width before the line (right, centre) or between its spaces
//    (justify; between clusters where a line has no spaces; in Word's paragraphs between Chinese and Japanese characters
//    too) or its clusters (distribute, 한글 배분, the last line too). Word and 한글 put a little space between East Asian
//    text and Latin letters or digits that touch it (auto-spacing); ParagraphLayout.EastAsian.cs has both.
// 5. Line height: by the rule the paragraph carries. 한글's rules (percent, fixed, at least, between lines) measure
//    from the font size, the text taking 85% of it above the baseline as 한글 lays out (its stored line segments put
//    the baseline at 0.85 × the text height); Word's rules, and 한글 "글꼴에 어울리는 줄 높이", measure from the
//    font's own ascent and descent (OS/2 win metrics, as Word on Windows). Word's "at least" and "exactly" lines stand
//    their text on the line's bottom (ParagraphLayout.WordLines.cs).
//
// 한글's own line layout: an HWPX that 한글 saved stores where each line of a paragraph starts and how high it is
// (HLineLayout), and 한글 draws from it when it opens the file instead of breaking the lines again. Where the stored
// starts convert to the model's text and every font of the paragraph is installed (by its name or another of its names),
// the lines start where 한글's started and take their stored height and baseline; a stored line wider than the line
// now (a font a little wider than where the file was saved) is squeezed between its characters, as 한글 squeezes it.
// Lines Filee estimated are never used; otherwise the paragraph is broken again and ParagraphBox says why.
//
// Bidirectional text: the paragraph's levels come from the Unicode Bidirectional Algorithm (BidiAlgorithm), items
// split where the level changes, and each line's parts are reordered by level (UAX #9 rule L2). Spaces and other
// neutral characters of a right-to-left run (Word w:rtl) read right to left, as Word reads them. A right-to-left
// paragraph starts at the right: its alignment and indents name the start and end side (HParaFormat.RightToLeft).
// Tab positions are measured from the paragraph's left indent, as 한글 measures them; a hanging indent is a tab stop
// on the first line (the text after a list number starts there), and stops between the first line's start and the left
// indent count on that line only. A Word number centred on or ending at its place (w:lvlJc) starts the first line that
// much earlier. Default tab stops are 한글's, every 40 pt from the
// left indent, or Word's, every w:defaultTabStop from the margin.
//
// 본 제품은 한글과컴퓨터의 한/글 문서 파일(.hwp) 공개 문서를 참고하여 개발하였습니다.

using Filee.Engines.Documents;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Rendering;
using SkiaSharp;

namespace Filee.Engines.Typesetting;

/// <summary>Where a line laid out anew goes and the room it has there beside floating objects (text wrap).</summary>
/// <param name="Top">The line's top below the paragraph's first line's top, moved down past the objects in its way.</param>
/// <param name="Spans">
/// The stretches of the column its text goes in, from the column's left edge and left to right; null for the whole width.
/// </param>
internal sealed record LineRoom(float Top, IReadOnlyList<(float Start, float End)>? Spans)
{
    /// <summary>The same place and stretches (to a hundredth of a point).</summary>
    public bool Same(LineRoom other)
    {
        static bool Near(float a, float b) => Math.Abs(a - b) < 0.01f;
        if (!Near(Top, other.Top) || Spans?.Count != other.Spans?.Count)
            return false;
        for (var i = 0; i < (Spans?.Count ?? 0); i++)
        {
            if (!Near(Spans![i].Start, other.Spans![i].Start) || !Near(Spans[i].End, other.Spans[i].End))
                return false;
        }
        return true;
    }
}

/// <summary>The room an object at a line's start needs: its width between the line's indents.</summary>
/// <param name="Left">The line's indent from the column's left edge.</param>
/// <param name="Right">The line's indent from the column's right edge.</param>
internal readonly record struct LineNeed(float Width, float Left, float Right)
{
    /// <summary>
    /// The object fits in the stretch from <paramref name="start"/> to <paramref name="end"/> of a column
    /// <paramref name="column"/> wide. As for text, the indent counts at the column's edge, and further in where it
    /// reaches past the object the stretch starts at.
    /// </summary>
    public bool Fits(float start, float end, float column)
    {
        const float Epsilon = 0.01f;
        var left = start <= Epsilon ? Left : Math.Max(Left, start);
        var right = end >= column - Epsilon ? column - Right : Math.Min(column - Right, end);
        return Width <= right - left + Epsilon;
    }
}

/// <summary>Finds a line's room: from its top and height, and what the object it starts with needs (else null).</summary>
internal delegate LineRoom LineWrap(float top, float height, LineNeed? need);

/// <summary>Lays out paragraphs; one per layout job, sharing its font resolver and shaper (not thread-safe).</summary>
internal sealed partial class ParagraphLayouter
{
    /// <summary>Distance between the default tab stops, in points (한글's 40 pt).</summary>
    private const float DefaultTabInterval = 40;

    /// <summary>Part of the text height above the baseline in 한글's line layout.</summary>
    private const float HwpAscent = 0.85f;

    private const float Epsilon = 0.01f;

    private readonly FontResolver _fonts;
    private readonly Shaper _shaper;
    private readonly MathLayout _math;

    /// <summary>
    /// Lays out the content of a text box laid out like a character (TableLayout.Stack, which the page composer sets);
    /// without it such a box is drawn empty.
    /// </summary>
    public BlockStack Stack { get; set; } = (_, _, _) => [];

    /// <summary>The layout job's time budget and cancellation, checked every <see cref="GuardLines"/> lines; null checks nothing.</summary>
    public LayoutGuard? Guard { get; set; }

    /// <summary>
    /// Paragraph borders are Word's (a model of another format): their lines go outside the text. Else they are 한글's,
    /// whose box moves the text in from the margins (see BoxBorder).
    /// </summary>
    public bool WordBorders { get; set; }

    /// <summary>
    /// The document's other names for its fonts (Word font table w:altName, HDocument.FontAlternates): a font that is
    /// not installed is drawn with its other name when that one is.
    /// </summary>
    public IReadOnlyDictionary<string, string>? FontAlternates
    {
        get => _alternates;
        set
        {
            _alternates = value;
            _resolved.Clear();
        }
    }

    private IReadOnlyDictionary<string, string>? _alternates;

    /// <summary>
    /// The fonts the style template fills in where a document of another format names none (StyleResolver.Faces): a
    /// font resolved for one of these names counts as a substitute (ResolvedFont.Substitute), so a Korean or Japanese
    /// template font doesn't turn the text's backslashes into ₩ or ¥.
    /// </summary>
    public IReadOnlySet<string>? TemplateFaces
    {
        get => _templateFaces;
        set
        {
            _templateFaces = value;
            _resolved.Clear();
        }
    }

    private IReadOnlySet<string>? _templateFaces;

    /// <summary>
    /// Word's distance between default tab stops (HDocument.DefaultTabStop), in HWPUNIT, measured from the margin;
    /// null: 한글's 40 pt from the left indent.
    /// </summary>
    public int? DefaultTabStop { get; set; }

    /// <summary><see cref="DefaultTabStop"/> counts from the left indent (HDocument.DefaultTabStopFromIndent: LibreOffice).</summary>
    public bool DefaultTabFromIndent { get; set; }

    /// <summary>Lines laid out between checks of <see cref="Guard"/>.</summary>
    private const int GuardLines = 256;
    private readonly string? _notAtLineStart;
    private readonly string? _notAtLineEnd;
    private readonly Dictionary<(string? Family, FontStyle Style, string Language, bool Named), ResolvedFont> _resolved = [];

    private readonly bool _storedLines;

    /// <param name="kinsoku">The document's own characters forbidden at a line's start or end (Word settings).</param>
    /// <param name="storedLines">Lay paragraphs out on 한글's stored lines where they can be used.</param>
    public ParagraphLayouter(FontResolver fonts, Shaper shaper, IReadOnlyList<HKinsoku>? kinsoku = null, bool storedLines = true)
    {
        _fonts = fonts;
        _shaper = shaper;
        _math = new MathLayout(fonts, shaper);
        _storedLines = storedLines;
        if (kinsoku is { Count: > 0 })
        {
            _notAtLineStart = string.Concat(kinsoku.Select(k => k.NotAtLineStart)) is { Length: > 0 } start ? start : null;
            _notAtLineEnd = string.Concat(kinsoku.Select(k => k.NotAtLineEnd)) is { Length: > 0 } end ? end : null;
        }
    }

    /// <summary>Lays out <paramref name="paragraph"/> in a column <paramref name="width"/> points wide.</summary>
    /// <param name="marker">The list item's number or bullet, or null.</param>
    /// <param name="fields">The text of page number and total pages fields; null leaves them out.</param>
    /// <param name="notes">The number a note reference shows; null leaves note references out.</param>
    /// <param name="wrap">
    /// The room the lines laid out anew have beside floating objects (text wrap): for a line at a height below the first
    /// line's top and its height, where it goes and the stretches of the column its text goes in. Null leaves the lines
    /// whole.
    /// </param>
    /// <param name="noteNumber">In a note's text, the note's number, put where the text has it (HNoteNumber).</param>
    /// <param name="from">
    /// Where in the text the lines start (a line's LineBox.Start): the rest of a paragraph whose first lines went into
    /// a column of another width. Lines from 0 start with the paragraph's first.
    /// </param>
    public ParagraphBox Layout(HParagraph paragraph, float width, string? marker = null, Func<HField, string>? fields = null,
        Func<HNote, string>? notes = null, LineWrap? wrap = null, string? noteNumber = null, int from = 0)
    {
        var (format, source, language, border, items, advances, starts, breaking, rules, breaks, paragraphLayout) =
            Prepare(paragraph, width, marker, fields, notes, noteNumber);
        var text = source.Text;
        var mark = MarkStyle(paragraph, language);
        var before = (format.Before ?? 0) / 100f;
        var after = (format.After ?? 0) / 100f;

        var (stored, ignored) = _storedLines && from == 0 ? StoredStarts(paragraph, source, marker, items, advances) : (null, null);
        var ranges = new LineIndex(source, items);
        // Auto-spacing on the lines laid out anew; 한글's stored lines already hold what 한글 put there.
        if (stored is null)
        {
            var autoSpace = AutoSpace(source, items, starts, breaking, TextFlow != HTextFlow.Horizontal);
            // Word's punctuation compression (ParagraphLayout.Punctuation.cs).
            paragraphLayout = paragraphLayout with { Room = CompressionRoom(source, items, advances, starts, format.Align == HAlign.Justify, ref autoSpace), AutoSpace = autoSpace };
            for (var i = 0; i < advances.Length && autoSpace is not null; i++)
                advances[i] += autoSpace[i];
        }
        if (stored is not null)
        {
            var segments = paragraph.Lines!.Segments;
            var whole = WholeLine(segments[0], format, width);
            var storedLines = new List<LineBox>();
            for (var i = 0; i < stored.Count; i++)
            {
                if (i % GuardLines == GuardLines - 1)
                    Guard?.Paragraph();
                var end = i + 1 < stored.Count ? stored[i + 1] : text.Length;
                var forced = end == text.Length || text[end - 1] == ParagraphText.LineSeparator;
                storedLines.Add(Place(source, ranges, stored[i], end, forced, i == 0, width, paragraphLayout, mark, (segments[i], whole)));
            }
            return new ParagraphBox(before, after, storedLines) { StoredLines = true, Marker = marker, FloatingAt = source.Floating, Border = border, Width = width };
        }

        var lines = new List<LineBox>();
        var start = Math.Clamp(from, 0, text.Length);
        var y = 0f;
        do
        {
            if (lines.Count % GuardLines == GuardLines - 1)
                Guard?.Paragraph();
            var first = lines.Count == 0 && start == 0;
            if (wrap is not null)
            {
                // The room for a line as high as the one before; once laid out, again for its own height where it is higher.
                var estimate = lines.Count > 0 ? lines[^1].Height : mark.FontSize * 1.6f;
                var need = Need(start, first);
                var room = wrap(y, estimate, need);
                var row = Row(room, start, first);
                if (LineBox.Stacked(row) is var high && high > estimate + Epsilon && wrap(y, high, need) is var again && !again.Same(room))
                    (room, row) = (again, Row(again, start, first));
                lines.AddRange(row);
                y = room.Top + LineBox.Stacked(row);
                start = row[^1].End;
                continue;
            }
            var settings = paragraphLayout;
            var available = width - settings.Left - settings.Right - (first ? settings.FirstLine : 0);
            var (end, forced) = settings.Wrap == HLineWrap.Break
                ? Fit(text, breaks, advances, starts, start, available, x => NextStop(settings, first, x), settings.Condense, settings.AutoSpace,
                    rules, settings.HangPunctuation ? Hangs : null, settings.LineEnds, settings.Room, settings.Align is HAlign.Justify or HAlign.Distribute)
                : (text.Length, true);
            lines.Add(Place(source, ranges, start, end, forced, first, width, settings, mark));
            y += lines[^1].Height;
            start = end;
        }
        while (start < text.Length);
        // A line break at the end of a paragraph leaves an empty last line, as in 한글 and Word.
        if (text.Length > 0 && text[^1] == ParagraphText.LineSeparator)
            lines.Add(Place(source, ranges, text.Length, text.Length, true, false, width, paragraphLayout, mark));

        return new ParagraphBox(before, after, lines) { StoredLinesIgnored = ignored, Marker = marker, FloatingAt = source.Floating, Border = border, Width = width };

        // What an object at the start of a line needs; ruby and composed characters are text.
        LineNeed? Need(int at, bool firstLine)
        {
            if (at >= text.Length || !source.Objects.TryGetValue(at, out var item) || item is HTextObject || advances[at] <= Epsilon)
                return null;
            var (before, behind) = (paragraphLayout.Left + (firstLine ? paragraphLayout.FirstLine : 0), paragraphLayout.Right);
            return paragraphLayout.RightToLeft ? new LineNeed(advances[at], behind, before) : new LineNeed(advances[at], before, behind);
        }

        // One row of text from start in the room's stretches, in reading order: a part of the text in each, as much as
        // fits, until a line break or the end. A stretch the next word doesn't fit in is left empty while another
        // follows; the last takes the text anyway. An object that doesn't fit in it either starts the next row.
        List<LineBox> Row(LineRoom room, int from, bool firstLine)
        {
            IEnumerable<(float Start, float End)> spans = room.Spans is { Count: > 0 } stretches ? stretches : [(0f, width)];
            var order = (paragraphLayout.RightToLeft ? spans.Reverse() : spans).ToList();
            var row = new List<LineBox>();
            for (var k = 0; k < order.Count && (row.Count == 0 || from < text.Length); k++)
            {
                var opening = firstLine && row.Count == 0;
                var settings = Within(paragraphLayout, order[k], width, opening);
                var available = width - settings.Left - settings.Right - (opening ? settings.FirstLine : 0);
                var lastSpan = k == order.Count - 1;
                if (available <= Epsilon && !lastSpan)
                    continue;
                var need = Need(from, opening);
                if (need is not null && advances[from] > available + Epsilon && (!lastSpan || row.Count > 0))
                    continue;
                var (end, forced) = settings.Wrap == HLineWrap.Break
                    ? Fit(text, breaks, advances, starts, from, available, x => NextStop(settings, opening, x), settings.Condense,
                        settings.AutoSpace, rules, settings.HangPunctuation ? Hangs : null, settings.LineEnds, settings.Room, settings.Align is HAlign.Justify or HAlign.Distribute)
                    : (text.Length, true);
                // Broken inside a word because the word is wider than the stretch: it goes on in the next stretch.
                if (!lastSpan && !forced && end < text.Length && breaks[end] != LineBreak.Allowed)
                    continue;
                var line = Place(source, ranges, from, end, forced, opening, width, settings, mark, need: need);
                row.Add(row.Count == 0 ? line : line.Along());
                from = end;
                if (forced)
                    break;
            }
            return row;
        }
    }

    /// <summary>A paragraph's text itemised, measured and with its line break opportunities, before its lines are made.</summary>
    private sealed record Prepared(HParaFormat Format, ParagraphText Source, string Language, BoxBorder? Border, List<Item> Items, float[] Advances,
        bool[] Starts, HLineBreaking? Breaking, LineBreakRules Rules, LineBreak[] Breaks, Settings Settings);

    private Prepared Prepare(HParagraph paragraph, float width, string? marker, Func<HField, string>? fields, Func<HNote, string>? notes,
        string? noteNumber)
    {
        var format = paragraph.Format;
        var source = ParagraphText.From(paragraph, marker, fields, notes, noteNumber, WordEquations ? EquationPieces : null, LinearEquations);
        var text = source.Text;
        var language = FontSubstitution.Language(text);
        var rightToLeft = format.RightToLeft ?? BidiAlgorithm.IsRightToLeft(text);
        // A paragraph border: 한글's moves the text in from the margins (Left and Right name the start and end side of a
        // right-to-left paragraph).
        var border = BoxBorder.Of(format, WordBorders, width, rightToLeft);
        if (border is not null && BoxBorder.TextInset(format, WordBorders) is var (insetLeft, insetRight) && insetLeft + insetRight > 0)
        {
            var (startInset, endInset) = rightToLeft ? (insetRight, insetLeft) : (insetLeft, insetRight);
            format = format with { Left = (format.Left ?? 0) + startInset, Right = (format.Right ?? 0) + endInset };
        }
        var items = AcrossNumbers(text, Itemize(source, language, BidiAlgorithm.Levels(text, rightToLeft, source.RightToLeftRuns())));
        // The room a display equation breaks into lines to fit (ParagraphLayout.Equations.cs).
        _equationRoom = width - ((format.Left ?? 0) + (format.Right ?? 0)) / 100f;
        var (advances, starts) = Measure(source, items);

        var breaking = format.Layout?.Breaking;
        // Kinsoku: the document's own characters (unless it turns kinsoku off), else where it is on (Word's) the usual ones.
        var kinsoku = breaking?.Kinsoku == true;
        var rules = new LineBreakRules(
            KeepNonLatinWords: breaking?.NonLatin == HNonLatinBreak.KeepWord,
            BreakLatinWords: breaking?.Latin == HLatinBreak.BreakWord,
            BreakNonLatinCharacters: breaking?.NonLatin == HNonLatinBreak.BreakWord,
            NotAtLineStart: breaking?.Kinsoku == false ? null : _notAtLineStart ?? (kinsoku ? LineBreaker.StandardNotAtLineStart : null),
            NotAtLineEnd: breaking?.Kinsoku == false ? null : _notAtLineEnd ?? (kinsoku ? LineBreaker.StandardNotAtLineEnd : null),
            KeepKoreanWords: breaking?.NonLatin == HNonLatinBreak.KeepKoreanWord,
            Kinsoku: kinsoku);
        var breaks = LineBreaker.Breaks(text, rules);
        var settings = new Settings(
            format.Align ?? HAlign.Left,
            rightToLeft,
            (format.Left ?? 0) / 100f,
            (format.Right ?? 0) / 100f,
            (format.FirstLine ?? 0) / 100f,
            format.Tabs ?? [],
            breaking?.LineWrap ?? HLineWrap.Break,
            Math.Clamp(breaking?.Condense ?? 0, 0, 100) / 100f,
            format.Layout?.LineHeight ?? HLineHeight.From(format.LineSpacing ?? new HLineSpacing(HLineSpacingKind.Percent, 160)),
            format.Layout?.FontLineHeight == true,
            SpreadEastAsian: breaking?.SpreadEastAsian == true,
            Language: language,
            HangPunctuation: breaking?.OverflowPunctuation == true && (SlidePunctuation || format.Align is HAlign.Justify or HAlign.Distribute),
            WordTabInterval: DefaultTabStop is > 0 and var interval ? interval / 100f : 0,
            TabIntervalFromIndent: DefaultTabFromIndent,
            LineEnds: LineEnds(source),
            TextAlignment: format.Layout?.TextAlignment ?? HTextAlignment.Baseline);
        var listLevel = marker is { Length: > 0 } && paragraph.List is { Numbering.Levels: var levels, Level: var level } && level >= 0 && level < levels.Count
            ? levels[level] : null;
        // A number that indents its paragraph (한글 autoIndent): the lines after the first hang under the text after it.
        if (listLevel is { AutoIndent: true } && marker!.Length + 1 <= text.Length)
        {
            var hang = advances.AsSpan(0, marker.Length + 1).ToArray().Sum();
            settings = settings with { Left = settings.Left + hang, FirstLine = settings.FirstLine - hang };
        }
        // A number centred on or ending at its place (Word w:lvlJc): the first line starts that much earlier, so the
        // number is where Word draws it and what follows it goes to the stops it would from a number starting there.
        if (listLevel is { Align: HAlign.Center or HAlign.Right } && marker!.Length <= text.Length)
        {
            var number = advances.AsSpan(0, marker.Length).ToArray().Sum();
            settings = settings with { FirstLine = settings.FirstLine - (listLevel.Align == HAlign.Center ? number / 2 : number) };
        }
        return new Prepared(format, source, language, border, items, advances, starts, breaking, rules, breaks, settings);
    }

    /// <summary>
    /// The widths a paragraph needs, as Word's autofit tables measure their cells: the narrowest it can be laid out at
    /// without breaking inside a word (its widest piece between break opportunities) and the width at which no line
    /// breaks but where the text does (its widest line). Indents count; spaces at a line's end don't.
    /// </summary>
    public (float Min, float Max) ContentWidths(HParagraph paragraph, string? marker = null, Func<HField, string>? fields = null,
        Func<HNote, string>? notes = null)
    {
        var (_, source, _, _, items, advances, starts, breaking, _, breaks, settings) = Prepare(paragraph, MeasureWidth, marker, fields, notes, null);
        var text = source.Text;
        var autoSpace = AutoSpace(source, items, starts, breaking, TextFlow != HTextFlow.Horizontal);
        CompressionRoom(source, items, advances, starts, justify: false, ref autoSpace);
        for (var i = 0; i < advances.Length && autoSpace is not null; i++)
            advances[i] += autoSpace[i];
        var sides = settings.Left + settings.Right;
        float min = 0, max = 0;
        // Max: each line the text breaks itself, from its start. Min: each piece from one break opportunity to the next,
        // as if it started a line (its tabs go to the stops from there).
        Measure(mandatoryOnly: true, ref max);
        Measure(mandatoryOnly: false, ref min);
        return (Math.Max(0, min), Math.Max(0, max));

        void Measure(bool mandatoryOnly, ref float widest)
        {
            var pen = new Pen();
            var (start, end) = (0, 0f);
            for (var i = 0; i <= text.Length; i++)
            {
                var brk = i == text.Length ? LineBreak.Mandatory : i > start && starts[i] ? breaks[i] : LineBreak.None;
                if (brk == LineBreak.Mandatory || (!mandatoryOnly && brk == LineBreak.Allowed))
                {
                    widest = Math.Max(widest, sides + (start == 0 ? settings.FirstLine : 0) + end);
                    if (i == text.Length)
                        return;
                    (pen, start, end) = (new Pen(), i, 0f);
                }
                if (!starts[i])
                    continue;
                var c = text[i];
                if (c == '\t')
                {
                    pen.Tab(NextStop(settings, start == 0, pen.X));
                    end = pen.X;
                    continue;
                }
                pen.Add(advances[i], c);
                if (!IsSpace(c))
                    end = pen.X + (mandatoryOnly ? 0 : settings.LineEnds?[i] ?? 0);
            }
        }
    }

    /// <summary>The column width paragraphs are prepared at to measure them (only a border's drawing depends on it).</summary>
    private const float MeasureWidth = 10_000;

    /// <summary>
    /// The paragraph's settings for a line in the stretch of the column from <paramref name="span"/>.Start to .End: at
    /// a side where an object ends the stretch, its indent where it reaches further in, else the object's edge (Word's
    /// lines beside an object start at the object, not indented from it); at the column's edge the indent as it is.
    /// </summary>
    private static Settings Within(Settings settings, (float Start, float End) span, float width, bool firstLine)
    {
        var indent = firstLine ? settings.FirstLine : 0;
        var (atLeft, atRight) = (span.Start <= Epsilon, span.End >= width - Epsilon);
        // A right-to-left paragraph's Left and Right name its start (right) and end (left) side; the first line's indent
        // is on the start side.
        return settings.RightToLeft
            ? settings with
            {
                Left = atRight ? settings.Left : Math.Max(settings.Left + indent, width - span.End) - indent,
                Right = atLeft ? settings.Right : Math.Max(settings.Right, span.Start),
            }
            : settings with
            {
                Left = atLeft ? settings.Left : Math.Max(settings.Left + indent, span.Start) - indent,
                Right = atRight ? settings.Right : Math.Max(settings.Right, width - span.End),
            };
    }

    /// <summary>
    /// Where the stored lines of <paramref name="paragraph"/> start in <paramref name="text"/> (the first at 0), or null
    /// with the reason they can't be used (null too when there are none). Text in a font that isn't installed takes
    /// 한글's lines in the font standing in for it while each line's text fits its stored width (Hangul is as wide in
    /// nearly every font); the lines are then squeezed or spread to that width.
    /// </summary>
    private (List<int>? Starts, string? Ignored) StoredStarts(HParagraph paragraph, ParagraphText source, string? marker, List<Item> items, float[] advances)
    {
        var text = source.Text;
        if (paragraph.Lines is not { } lines)
            return (null, null);
        if (lines.Estimated)
            return (null, "the stored lines were estimated by Filee");
        if (lines.Starts is not { Count: > 0 } positions || positions.Count != lines.Segments.Count || positions[0] != 0)
            return (null, "the stored line starts don't map to the text (a table splits the paragraph, or one falls inside an object)");
        var missing = items.FirstOrDefault(item => item.Kind == ItemKind.Text && item.Style.Family is { } family && _fonts.Find(family, item.Style.Style) is null)?.Style.Family;
        // A list item's number and the tab or space after it come first in the text, not in 한글's; fields' text and
        // note numbers are the layout's own too.
        var shift = marker is { Length: > 0 } ? marker.Length + 1 : 0;
        var starts = new List<int> { 0 };
        // The text inserted before each start, summed on as the starts go up (out of order, they are refused below).
        var (inserted, before) = (0, 0);
        foreach (var position in positions.Skip(1))
        {
            for (; before < source.Insertions.Count && source.Insertions[before].Position < position; before++)
                inserted += source.Insertions[before].Length;
            var start = position + shift + inserted;
            if (start <= starts[^1] || start > text.Length)
                return (null, "the stored line starts are out of order");
            starts.Add(start);
        }
        if (missing is not null)
        {
            for (var i = 0; i < starts.Count; i++)
            {
                var end = i + 1 < starts.Count ? starts[i + 1] : text.Length;
                while (end > starts[i] && IsSpace(text[end - 1]))
                    end--;
                var width = advances.AsSpan(starts[i], end - starts[i]).ToArray().Sum();
                var room = lines.Segments[i].HorizontalSize / 100f;
                if (room > 0 && width > room * 1.08f + 1)
                    return (null, $"the font {missing} is not installed and the font standing in for it doesn't fit 한글's lines");
            }
        }
        return (starts, null);
    }

    /// <summary>A whole line's room in the column beside an object's (HWPUNIT), off by more than this a line goes around one.</summary>
    private const int BesideObject = 500;

    /// <summary>
    /// The stored line a line without objects beside it would have, to measure the paragraph's lines against: its first
    /// line, unless that one already goes around an object. 한글 stores a whole line from the paragraph's left margin
    /// (never left of the column; a hanging indent's first line starts there too) to the column's width less the right
    /// margin, so a first line that starts right of that or ends short of it is beside an object, and the whole line is
    /// made from the margins.
    /// </summary>
    private static HLineSegment WholeLine(HLineSegment first, HParaFormat format, float width)
    {
        var left = Math.Max(0, (format.Left ?? 0) + Math.Min(0, format.FirstLine ?? 0));
        var right = (int)Math.Round(width * 100) - Math.Max(0, format.Right ?? 0);
        if (right - left < 2 * BesideObject || (first.HorizontalPosition <= left + BesideObject
                                                && first.HorizontalPosition + first.HorizontalSize >= right - BesideObject))
            return first;
        return first with { HorizontalPosition = left, HorizontalSize = right - left };
    }

    /// <summary>The paragraph settings the line steps share (lengths in points).</summary>
    /// <param name="SpreadEastAsian">Justified lines spread their room between Chinese and Japanese characters too (Word).</param>
    /// <param name="Language">The paragraph's East Asian language (FontSubstitution.Language): "ko" justifies Han at the spaces.</param>
    /// <param name="AutoSpace">
    /// Per UTF-16 index, the auto-spacing after the cluster starting there (negative between two marks set close); null = none.
    /// </param>
    /// <param name="LineEnds">
    /// Per UTF-16 index, how much wider a line ending after the cluster there is than its advance (an inline equation's
    /// piece, ParagraphLayout.Equations.cs); null = none.
    /// </param>
    /// <param name="TextAlignment">Where pictures and objects stand next to the text (AlignObjects).</param>
    /// <param name="Room">What the lines can give up to fit (ParagraphLayout.Punctuation.cs); null = nothing.</param>
    private sealed record Settings(HAlign Align, bool RightToLeft, float Left, float Right, float FirstLine, IReadOnlyList<HTabStop> Tabs,
        HLineWrap Wrap, float Condense, HLineHeight LineHeight, bool FontLineHeight, bool SpreadEastAsian = false, string Language = "",
        float[]? AutoSpace = null, bool HangPunctuation = false, float WordTabInterval = 0, bool TabIntervalFromIndent = false, float[]? LineEnds = null,
        Room? Room = null, HTextAlignment TextAlignment = HTextAlignment.Baseline);

    // ───────────────────────── Items ─────────────────────────

    private enum ItemKind
    {
        Text,
        Tab,
        Break,

        /// <summary>A picture laid out like a character.</summary>
        Object,
    }

    /// <summary>Text shaped in one go, or a tab or line break.</summary>
    /// <param name="Level">Bidirectional embedding level: odd is right to left.</param>
    /// <param name="Drawn">
    /// The paragraph's text with symbol-font codes (ParagraphText.Drawn) when the item draws them in their symbol font.
    /// </param>
    private sealed record Item(int Start, int Length, ItemKind Kind, TextStyle Style, ResolvedFont Font, UnicodeScript Script, int Level, string? Link,
        string? Drawn = null)
    {
        public int End => Start + Length;

        public bool RightToLeft => (Level & 1) == 1;
    }

    private List<Item> Itemize(ParagraphText source, string language, int[] levels)
    {
        var text = source.Text;
        var items = new List<Item>();
        foreach (var span in source.Spans)
        {
            foreach (var (start, length, style) in source.Styles(span, language))
            {
                var fontLanguage = style.Language.Length > 0 ? style.Language : language;
                // Codes of a symbol font that is installed and has them: drawn in it, as Word draws them.
                if (style.Symbol is { } symbol && source.Drawn is { } drawn && SymbolFace(symbol, style.Style, drawn, start, length) is { } symbolFont)
                {
                    Split(text, new FontRun(start, length, symbolFont), style, levels, span.Link, items, drawn);
                    continue;
                }
                var primary = Font(style.Family, style.Style, fontLanguage, style.Named);
                foreach (var run in _fonts.Fallback(text, start, length, primary, style.Style, fontLanguage))
                    Split(text, run, style, levels, span.Link, items);
            }
        }
        return items;
    }

    /// <summary>The installed font <paramref name="family"/> when it has a glyph for each of the codes; else null.</summary>
    private ResolvedFont? SymbolFace(string family, FontStyle style, string drawn, int start, int length)
    {
        if (_fonts.Find(family, style) is not { Face.Cff2: false } font)
            return null;
        for (var i = start; i < start + length; i++)
        {
            if (!char.IsSurrogate(drawn[i]) && !font.Face.Has(drawn[i]))
                return null;
        }
        return font;
    }

    /// <summary>Splits a font run into items of one kind, level and script.</summary>
    private static void Split(string text, FontRun run, TextStyle style, int[] levels, string? link, List<Item> items, string? drawn = null)
    {
        var scripts = new UnicodeScript[run.Length];
        var current = UnicodeScript.Common;
        for (var i = 0; i < run.Length; i++)
        {
            var script = UnicodeData.GetScript(UnicodeData.CodePointAt(text, run.Start + i));
            if (char.IsLowSurrogate(text[run.Start + i]) || script is UnicodeScript.Common or UnicodeScript.Inherited)
                script = current;
            scripts[i] = current = script;
        }
        // Common characters before the run's first script take it.
        var firstScript = scripts.FirstOrDefault(s => s != UnicodeScript.Common);
        for (var i = 0; i < run.Length && scripts[i] == UnicodeScript.Common; i++)
            scripts[i] = firstScript;

        var itemStart = run.Start;
        for (var i = run.Start; i < run.End; i++)
        {
            var kind = KindOf(text[i]);
            var boundary = i + 1 == run.End || kind != ItemKind.Text || KindOf(text[i + 1]) != ItemKind.Text ||
                           levels[i + 1] != levels[i] || scripts[i + 1 - run.Start] != scripts[i - run.Start] && !char.IsLowSurrogate(text[i + 1]);
            if (!boundary)
                continue;
            items.Add(new Item(itemStart, i + 1 - itemStart, kind, style, run.Font, scripts[itemStart - run.Start], levels[itemStart], link, drawn));
            itemStart = i + 1;
        }
    }

    private static ItemKind KindOf(char c) => c switch
    {
        '\t' => ItemKind.Tab,
        ParagraphText.LineSeparator => ItemKind.Break,
        ParagraphText.ObjectReplacement => ItemKind.Object,
        _ => ItemKind.Text,
    };

    /// <param name="named">The run named <paramref name="family"/> itself: a template font of that name is no substitute.</param>
    private ResolvedFont Font(string? family, FontStyle style, string language, bool named = false)
    {
        var key = (family, style, language, named);
        if (!_resolved.TryGetValue(key, out var font))
        {
            _resolved[key] = font = _fonts.Resolve(Alternate(family, style), style, language)
                                    ?? _fonts.Resolve(null, style, language)
                                    ?? throw new InvalidOperationException("No installed font can draw the document's text.");
            if (!named && family is not null && _templateFaces is { } template && template.Contains(family.Trim()))
                _resolved[key] = font = font with { Substitute = true };
        }
        return font;
    }

    /// <summary>The font's other name when the font is not installed and that one is; else the font.</summary>
    private string? Alternate(string? family, FontStyle style) =>
        family is not null && _alternates is { Count: > 0 } && _alternates.TryGetValue(family.Trim(), out var alternate)
        && _fonts.Find(family, style) is null && _fonts.Find(alternate, style) is not null
            ? alternate
            : family;

    /// <summary>The style of the paragraph mark, which gives an empty line its height.</summary>
    private static TextStyle MarkStyle(HParagraph paragraph, string language)
    {
        var format = paragraph.Inlines.Count == 0 ? paragraph.MarkFormat : paragraph.Inlines.OfType<HText>().FirstOrDefault()?.Format ?? paragraph.MarkFormat;
        return format.Layout?.WordFonts is { } word
            ? ParagraphText.WordStyle(format, word, WordFontSlot.Ascii, language)
            : ParagraphText.HwpStyle(format, HLanguage.Hangul, language);
    }

    private static readonly FontFeature[] NoKerning = [new("kern", 0)];

    private ShapedRun Shape(string text, Item item, int start, int length) =>
        _shaper.Shape(item.Font.Font, item.Drawn ?? text, start, length, new ShapeOptions(
            item.RightToLeft ? TextDirection.RightToLeft : TextDirection.LeftToRight,
            item.Script == UnicodeScript.Common ? null : item.Script,
            item.Style.Language.Length > 0 ? item.Style.Language : null,
            item.Style.Kerning ? null : NoKerning));

    /// <summary>The space added after a character whose advance is <paramref name="advance"/>.</summary>
    private static float Spacing(TextStyle style, float advance) => style.LetterSpacing + style.SpacingRatio * advance;

    /// <summary>A glyph's advance in points before the style's scale: a space's as the style sets it.</summary>
    private static float Advance(ShapedRun run, int glyph, string text, int start, TextStyle style) =>
        style.SpaceWidth is { } space && text[start + run.Clusters[glyph]] == ' '
            ? space
            : run.XAdvances[glyph] * style.Size / run.UnitsPerEm;

    /// <summary>Per UTF-16 index: the advance of the cluster starting there (0 elsewhere) and whether one starts there.</summary>
    private (float[] Advances, bool[] Starts) Measure(ParagraphText source, List<Item> items, Func<string, int, int, Item, ShapedRun> shape)
    {
        var text = source.Text;
        var advances = new float[text.Length];
        var starts = new bool[text.Length];
        foreach (var item in items)
        {
            if (item.Kind != ItemKind.Text)
            {
                starts[item.Start] = true;
                if (item.Kind == ItemKind.Object)
                    advances[item.Start] = ObjectSize(source, item.Start).Width;
                continue;
            }
            var run = shape(text, item.Start, item.Length, item);
            for (var g = 0; g < run.Glyphs.Length; g++)
            {
                var index = item.Start + run.Clusters[g];
                starts[index] = true;
                advances[index] += Advance(run, g, text, item.Start, item.Style) * item.Style.Scale;
            }
            for (var i = item.Start; i < item.End; i++)
            {
                if (starts[i])
                    advances[i] += Spacing(item.Style, advances[i]);
            }
            if (SetAcross(item.Style))
                OneEm(advances, null, starts, item.Start, item.End, item.Style.Size);
        }
        return (advances, starts);
    }

    private (float[] Advances, bool[] Starts) Measure(ParagraphText source, List<Item> items) =>
        Measure(source, items, (text, start, length, item) => Shape(text, item, start, length));

    /// <summary>
    /// The size of the object at <paramref name="position"/>: its width, height above the baseline (objects stand on it)
    /// and depth below it (an equation's); nothing for a picture whose size isn't known.
    /// </summary>
    private (float Width, float Height, float Depth) ObjectSize(ParagraphText source, int position)
    {
        if (!source.Objects.TryGetValue(position, out var item))
            return (0, 0, 0);
        if (item is HEquation equation)
        {
            // The box 한글 laid the equation out in, with its baseline; else the equation's own.
            if (equation is { Width: { } width, Height: { } height })
            {
                var above = height / 100f * (equation.BaseLine ?? 85) / 100f;
                return (width / 100f, above, height / 100f - above);
            }
            var box = Equation(equation);
            return (box.Width, box.Ascent, box.Descent);
        }
        if (item is HTextObject set)
        {
            var laid = Laid(set);
            // Composed characters stand upright in vertical text as a whole; ruby's characters one by one, in the line.
            return set is HCompose && UprightObjects
                ? (laid.Ascent + laid.Descent, laid.Width, 0)
                : (laid.Width, laid.Ascent, laid.Descent);
        }
        if (FloatingObjects.Size(item) is not var (w, h))
            return (0, 0, 0);
        if (item is HObject { BaseLine: { } baseLine } character)
        {
            // 한글's: a character as high as the object with its margins, the baseline that far down.
            var margin = character.OuterMargin;
            var full = h + (margin.Top + margin.Bottom) / 100f;
            var wide = w + (margin.Left + margin.Right) / 100f;
            // Upright in vertical text: as long along the line as it is high, standing on the baseline.
            if (UprightObjects)
                return (full, wide, 0);
            var above = full * baseLine / 100f;
            return (wide, above, full - above);
        }
        // Upright in vertical text (ParagraphLayout.Vertical.cs): its height along the line, its width across it.
        if (UprightObjects)
            return (h, w, 0);
        var raise = item is HObject placed ? placed.Raise / 100f : 0;
        return (w, h + raise, -raise);
    }

    /// <summary>Draws an object laid out like a character into its area (an equation as <paramref name="edge"/> when given).</summary>
    private Action<PageContent, SKRect> ObjectDrawing(HInline item, EquationBox? edge = null)
    {
        if (item is not HEquation && UprightObjects)
        {
            var flow = TextFlow;
            TextFlow = HTextFlow.Horizontal;
            var across = ObjectDrawing(item);
            TextFlow = flow;
            return Upright(across);
        }
        if (item is HTextObject set)
            return TextDrawing(set);
        if (item is HObject { BaseLine: not null, OuterMargin: var margin })
        {
            return (page, area) => FloatingObjects.Draw(page, item, new SKRect(area.Left + margin.Left / 100f, area.Top + margin.Top / 100f,
                area.Right - margin.Right / 100f, area.Bottom - margin.Bottom / 100f), Stack);
        }
        if (item is not HEquation equation)
            return (page, area) => FloatingObjects.Draw(page, item, area, Stack);
        var box = edge ?? Equation(equation);
        var (effects, paint) = (equation.Format.Layout?.Effects, equation.Format.Layout?.Paint);
        // In 한글's box on its baseline (its own box: on the line's), centred across, and narrowed to the box when 한글
        // laid it out narrower (its glyphs take less room than the fonts' advances).
        return (page, area) =>
        {
            var baseline = equation is { Height: { } height } ? area.Top + height / 100f * (equation.BaseLine ?? 85) / 100f : area.Top + box.Ascent;
            var scale = box.Width > area.Width && area.Width > 0 ? Math.Max(0.7f, area.Width / box.Width) : 1;
            var target = effects is null && paint is null ? page : new PageContent(page.Width, page.Height);
            box.Paint(target, area.Left + (area.Width - box.Width * scale) / 2, baseline, scale);
            if (target == page)
                return;
            // A slide's equation: its signs have the effects and the paint of its text.
            foreach (var part in target.Items)
            {
                page.Add(part switch
                {
                    GlyphItem glyphs => new GlyphItem(glyphs.Run with { Effects = effects, Paint = paint }),
                    DrawingItem drawing => drawing with { Effects = effects, Paint = paint },
                    _ => part,
                });
            }
        };
    }

    // ───────────────────────── Breaking ─────────────────────────

    /// <summary>Where the line starting at <paramref name="start"/> ends, and whether it had to (a line break, the end).</summary>
    /// <param name="autoSpace">Auto-spacing included in <paramref name="advances"/>, which a line ending there leaves out.</param>
    /// <param name="rules">The paragraph's breaking rules: with kinsoku, a word broken inside keeps the East Asian rules.</param>
    /// <param name="hang">An East Asian comma or full stop that doesn't fit hangs past the line end (Word w:overflowPunct).</param>
    /// <param name="ends">
    /// How much wider a line ending after a cluster is than its advance (Settings.LineEnds): less fits it when the line
    /// may end after it, more takes a break there away when the line would not fit.
    /// </param>
    /// <param name="room">What the line can give up to fit (Settings.Room).</param>
    /// <param name="spread">The paragraph is justified: its lines are spread out or closed up to the line's end.</param>
    private static (int End, bool Forced) Fit(string text, LineBreak[] breaks, float[] advances, bool[] starts, int start, float available,
        Func<float, TabStop> nextStop, float condense, float[]? autoSpace = null, LineBreakRules? rules = null, Func<char, bool>? hang = null, float[]? ends = null,
        Room? room = null, bool spread = false)
    {
        var pen = new Pen();
        // What the gaps so far can give up: those after the last tab, which takes the others' room itself.
        var give = 0f;
        // Where the text ends, without the spaces after it; at the last break.
        var (content, lastContent) = (0f, 0f);
        var lastBreak = -1;
        var previous = -1;
        float spaces = 0;
        for (var i = start; i < text.Length; i++)
        {
            if (i > start && breaks[i] == LineBreak.Mandatory)
                return (i, true);
            if (!starts[i])
                continue;
            // An operator Word repeats at a line end that doesn't fit: the line can't end here.
            if (i > start && breaks[i] == LineBreak.Allowed && !(previous >= 0 && ends?[previous] > 0 && pen.X + ends[previous] > available + Epsilon))
                (lastBreak, lastContent) = (i, content);
            previous = i;
            var c = text[i];
            if (c == '\t')
            {
                var stop = nextStop(pen.X);
                pen.Tab(stop);
                (give, content) = (0, pen.X);
                if (stop.Kind != HTabKind.Left)
                    room = null;
                continue;
            }
            var width = advances[i];
            if (IsSpace(c))
            {
                pen.Add(width, c);
                if (IsStretchable(c))
                    spaces += width;
                if (room is not null)
                    give += room.Gaps[i] + room.Spaces[i];
                continue;
            }
            var after = pen.After(width - (autoSpace?[i] ?? 0) + Math.Min(0, ends?[i] ?? 0));
            if (i > start && after > available + Epsilon && !(condense > 0 && after - spaces * condense <= available + Epsilon)
)
            {
                if (room is not null && Pulled(text, breaks, advances, starts, lastBreak, i, pen.X, available, available - lastContent, spread, autoSpace,
                        room, give, hang) is var (pulled, breaksThere))
                    return (pulled, breaksThere);
                if (hang?.Invoke(c) == true && HangingEnd(text, breaks, i) is { } end)
                    return (end, breaks[end] == LineBreak.Mandatory);
                if (lastBreak > start)
                    return (lastBreak, false);
                return (rules is { Kinsoku: true } ? InsideWord(text, starts, start, i, rules) : i, false);
            }
            pen.Add(width, c);
            content = pen.X - (autoSpace?[i] ?? 0);
            if (room is not null)
                give += room.Gaps[i] + room.Spaces[i];
        }
        return (text.Length, true);
    }

    /// <summary>
    /// Where a line ends whose punctuation at <paramref name="index"/> hangs past it: after it and the spaces after it,
    /// when the line may break there; else null.
    /// </summary>
    private static int? HangingEnd(string text, LineBreak[] breaks, int index)
    {
        var end = index + 1;
        while (end < text.Length && IsStretchable(text[end]))
            end++;
        return breaks[end] == LineBreak.None ? null : end;
    }

    /// <summary>
    /// Where a word that overflows at <paramref name="overflow"/> breaks: the last cluster before it that may start a
    /// line under the East Asian rules, else the overflowing cluster.
    /// </summary>
    private static int InsideWord(string text, bool[] starts, int start, int overflow, LineBreakRules rules)
    {
        for (var i = overflow; i > start; i--)
        {
            if (starts[i] && LineBreaker.MayBreakInside(text, i, rules))
                return i;
        }
        return overflow;
    }

    /// <summary>Spaces that hang at a line end and take no part in its width.</summary>
    private static bool IsSpace(char c) => c is ' ' or (char)0x3000 or ParagraphText.LineSeparator;

    /// <summary>Spaces justification widens and 최소 공백 narrows.</summary>
    private static bool IsStretchable(char c) => c is ' ' or (char)0x3000;

    private readonly record struct TabStop(float X, HTabKind Kind, string Leader);

    /// <summary>The first tab stop after <paramref name="x"/> (line coordinates: 0 is where the line starts).</summary>
    private static TabStop NextStop(Settings settings, bool firstLine, float x)
    {
        // Stops are measured from the left indent; the first line starts FirstLine from it.
        var indent = firstLine ? settings.FirstLine : 0;
        TabStop? best = null;
        foreach (var tab in settings.Tabs)
        {
            var position = tab.Position / 100f - indent;
            if (position > x + Epsilon && (best is null || position < best.Value.X))
                best = new TabStop(position, tab.Kind, tab.Leader);
        }
        if (firstLine && settings.FirstLine < 0 && -settings.FirstLine > x + Epsilon && (best is null || -settings.FirstLine < best.Value.X))
            best = new TabStop(-settings.FirstLine, HTabKind.Left, "NONE");
        if (best is { } found)
            return found;
        if (settings.WordTabInterval > 0)
        {
            // Word's default stops are every interval from the margin, not from the indent: a list number wider than its
            // hanging indent sends the text to the next of them. LibreOffice's own documents count from the indent.
            var start = (settings.TabIntervalFromIndent ? 0 : settings.Left) + indent;
            var stop = (MathF.Floor((x + start) / settings.WordTabInterval + Epsilon) + 1) * settings.WordTabInterval - start;
            return new TabStop(stop, HTabKind.Left, "NONE");
        }
        var next = (MathF.Floor((x + indent) / DefaultTabInterval + Epsilon) + 1) * DefaultTabInterval - indent;
        return new TabStop(next, HTabKind.Left, "NONE");
    }

    /// <summary>
    /// A line's width as it fills: text after a right, centre or decimal tab moves the tab's end so the text ends at,
    /// centres on or puts its decimal point at the stop, as long as the text after it doesn't reach back past the tab.
    /// </summary>
    private sealed class Pen
    {
        private float _fixed;
        private TabStop? _tab;
        private float _segment;
        private float _beforeDecimal = -1;

        /// <summary>Where the line's content ends.</summary>
        public float X => Gap() + _fixed + _segment;

        public float After(float width)
        {
            _segment += width;
            var x = X;
            _segment -= width;
            return x;
        }

        public void Add(float width, char c)
        {
            if (_tab is { Kind: HTabKind.Decimal } && _beforeDecimal < 0 && c == '.')
                _beforeDecimal = _segment;
            _segment += width;
        }

        /// <summary>Starts the text after a tab; returns the width of the previous pending tab, now known.</summary>
        public float Tab(TabStop stop)
        {
            var gap = Gap();
            var x = X;
            _fixed = stop.Kind == HTabKind.Left ? Math.Max(stop.X, x) : x;
            _tab = stop.Kind == HTabKind.Left ? null : stop;
            _segment = 0;
            _beforeDecimal = -1;
            return gap;
        }

        /// <summary>The width of the pending right, centre or decimal tab (0 when there is none).</summary>
        public float Gap()
        {
            if (_tab is not { } tab)
                return 0;
            var start = tab.Kind switch
            {
                HTabKind.Right => tab.X - _segment,
                HTabKind.Center => tab.X - _segment / 2,
                _ => tab.X - (_beforeDecimal >= 0 ? _beforeDecimal : _segment),
            };
            return Math.Max(0, start - _fixed);
        }
    }

    // ───────────────────────── Placing ─────────────────────────

    /// <summary>A line's piece of an item.</summary>
    private sealed class Part(Item item, int start, int length)
    {
        public Item Item { get; } = item;
        public int Start { get; } = start;
        public int Length { get; } = length;
        public ShapedRun? Run { get; set; }
        public float Width { get; set; }

        /// <summary>An object's size: width, height above the baseline, depth below it.</summary>
        public (float Width, float Height, float Depth) Size { get; set; }

        /// <summary>An equation's piece as it is drawn at the line's start or end, or null.</summary>
        public EquationBox? Edge { get; set; }
    }

    /// <summary>
    /// A paragraph's items, bookmarks and notes found by a line's range: a binary search in each instead of a look
    /// through all of them for every line (a paragraph of many runs in a narrow column has as many lines).
    /// </summary>
    private sealed class LineIndex
    {
        private readonly List<Item> _items;
        private readonly bool _itemsInOrder;
        private readonly IReadOnlyList<(int Position, string Name)> _bookmarks;
        private readonly KeyValuePair<int, HNote>[] _notes;

        public LineIndex(ParagraphText source, List<Item> items)
        {
            _items = items;
            // Itemize makes them in text order, one after the other; a look through all of them stays the fallback.
            _itemsInOrder = true;
            for (var i = 1; i < items.Count && _itemsInOrder; i++)
                _itemsInOrder = items[i].Start >= items[i - 1].End;
            _bookmarks = [.. source.Bookmarks.OrderBy(b => b.Position)];
            _notes = [.. source.Notes.OrderBy(n => n.Key)];
        }

        /// <summary>The items that hold text from <paramref name="start"/> to <paramref name="end"/> (exclusive), and maybe some next to it.</summary>
        public IEnumerable<Item> Items(int start, int end)
        {
            if (!_itemsInOrder)
            {
                foreach (var item in _items)
                    yield return item;
                yield break;
            }
            for (var i = First(_items.Count, k => _items[k].End > start); i < _items.Count && _items[i].Start < end; i++)
                yield return _items[i];
        }

        /// <summary>The bookmarks at <paramref name="start"/> up to <paramref name="end"/>, the paragraph's end included when it is <paramref name="end"/>.</summary>
        public List<(int Position, string Name)> Bookmarks(int start, int end, int length)
        {
            var result = new List<(int, string)>();
            for (var i = First(_bookmarks.Count, k => _bookmarks[k].Position >= start); i < _bookmarks.Count; i++)
            {
                var position = _bookmarks[i].Position;
                if (!(position < end || position == end && end == length))
                    break;
                result.Add(_bookmarks[i]);
            }
            return result;
        }

        /// <summary>The notes referenced from <paramref name="start"/> to <paramref name="end"/> (exclusive), in order.</summary>
        public List<HNote> Notes(int start, int end)
        {
            var result = new List<HNote>();
            for (var i = First(_notes.Length, k => _notes[k].Key >= start); i < _notes.Length && _notes[i].Key < end; i++)
                result.Add(_notes[i].Value);
            return result;
        }

        /// <summary>The first index of <paramref name="count"/> where <paramref name="from"/> holds (it holds from there on).</summary>
        private static int First(int count, Func<int, bool> from)
        {
            var (low, high) = (0, count);
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (from(middle))
                    high = middle;
                else
                    low = middle + 1;
            }
            return low;
        }
    }

    /// <param name="stored">The stored line this line follows, with the paragraph's whole line (WholeLine), or null.</param>
    private LineBox Place(ParagraphText source, LineIndex ranges, int start, int end, bool forced, bool firstLine, float width, Settings settings,
        TextStyle mark, (HLineSegment Line, HLineSegment First)? stored = null, LineNeed? need = null)
    {
        var text = source.Text;
        var contentEnd = end;
        while (contentEnd > start && IsSpace(text[contentEnd - 1]))
            contentEnd--;
        var indent = firstLine ? settings.FirstLine : 0;
        var available = width - settings.Left - settings.Right - indent;
        // A stored line that starts or ends off the paragraph's whole line goes around an object.
        var shiftLeft = 0f;
        if (stored is var (line, first))
        {
            shiftLeft = (line.HorizontalPosition - first.HorizontalPosition) / 100f;
            var shiftRight = (first.HorizontalPosition + first.HorizontalSize - line.HorizontalPosition - line.HorizontalSize) / 100f;
            available -= shiftLeft + shiftRight;
        }

        // The line's parts, shaped with their context, and each cluster's advance.
        var parts = new List<Part>();
        var advances = new float[contentEnd - start];
        var spacing = new float[contentEnd - start];
        var starts = new bool[contentEnd - start];
        foreach (var item in ranges.Items(start, contentEnd))
        {
            var from = Math.Max(item.Start, start);
            var to = Math.Min(item.End, contentEnd);
            if (from >= to)
                continue;
            var part = new Part(item, from, to - from);
            parts.Add(part);
            if (item.Kind != ItemKind.Text)
            {
                starts[from - start] = true;
                if (item.Kind == ItemKind.Object)
                {
                    // An equation's piece ending or starting the line is drawn as it is there (ParagraphLayout.Equations.cs).
                    if (PieceAt(source, from, from == start, from == contentEnd - 1 && end < text.Length) is { } edge)
                    {
                        part.Edge = edge;
                        part.Size = (edge.Width, edge.Ascent, edge.Descent);
                    }
                    else
                    {
                        part.Size = ObjectSize(source, from);
                    }
                    advances[from - start] = part.Size.Width;
                }
                continue;
            }
            part.Run = Shape(text, item, from, to - from);
            for (var g = 0; g < part.Run.Glyphs.Length; g++)
            {
                var index = from - start + part.Run.Clusters[g];
                starts[index] = true;
                advances[index] += Advance(part.Run, g, text, from, item.Style) * item.Style.Scale;
            }
            for (var i = from - start; i < to - start; i++)
            {
                if (!starts[i])
                    continue;
                spacing[i] = Spacing(item.Style, advances[i]);
                advances[i] += spacing[i];
            }
            if (SetAcross(item.Style))
                OneEm(advances, spacing, starts, from - start, to - start, item.Style.Size);
        }
        if (settings.AutoSpace is { } autoSpace)
        {
            // Auto-spacing between characters that are both on the line.
            var next = contentEnd;
            for (var i = contentEnd - 1; i >= start; i--)
            {
                if (!starts[i - start])
                    continue;
                if (autoSpace[i] != 0 && next < contentEnd)
                {
                    spacing[i - start] += autoSpace[i];
                    advances[i - start] += autoSpace[i];
                }
                next = i;
            }
        }

        AlignObjects(parts, settings, mark, source);

        // Tabs in logical order, then the natural width.
        var pen = new Pen();
        var tabs = new Dictionary<int, (TabStop Stop, float Width)>();
        var pendingTab = -1;
        for (var i = start; i < contentEnd; i++)
        {
            if (!starts[i - start])
                continue;
            if (text[i] == '\t')
            {
                var before = pen.X;
                var stop = NextStop(settings, firstLine, before);
                var gap = pen.Tab(stop);
                if (pendingTab >= 0)
                    tabs[pendingTab] = tabs[pendingTab] with { Width = gap };
                // A left tab's width is known now, the others' once the text after them is.
                tabs[i] = (stop, stop.Kind == HTabKind.Left ? pen.X - before : 0);
                pendingTab = stop.Kind == HTabKind.Left ? -1 : i;
            }
            else
            {
                pen.Add(advances[i - start], text[i]);
            }
        }
        if (pendingTab >= 0)
            tabs[pendingTab] = tabs[pendingTab] with { Width = pen.Gap() };
        var natural = pen.X;
        var gaps = new float[contentEnd - start];
        var clusterIndices = Enumerable.Range(start, contentEnd - start).Where(i => starts[i - start]).ToList();
        // What the line can give up to fit: the blank at its end and those after its last tab.
        var room = stored is null && natural > available + Epsilon && tabs.All(t => t.Value.Stop.Kind == HTabKind.Left) ? settings.Room : null;
        var lastTab = tabs.Count == 0 ? -1 : tabs.Keys.Max();
        var compressible = room is null ? [] : clusterIndices.Where(i => i > lastTab).ToList();
        var last = contentEnd - 1;
        var endBlank = room is not null && last >= start ? room.Ends[last] : 0;
        var give = endBlank + compressible.SkipLast(1).Sum(i => room!.Gaps[i] + room.Spaces[i]);
        // An East Asian comma or full stop hanging past the end of a full line (Fit) takes no part in its alignment.
        if (settings.HangPunctuation && stored is null && natural - give > available + Epsilon && last > start && starts[last - start] &&
            Hangs(text[last]))
            natural -= advances[last - start];
        else
            natural -= endBlank;
        if (room is not null && natural > available)
            natural = available + Compress(room, compressible, start, gaps, natural - available);

        // Alignment: the space left over goes before the line or into it.
        var extra = available - natural;
        var squeeze = 1f;
        var align = settings.Align;
        if (align == HAlign.Justify && forced)
            align = HAlign.Left;
        var spaces = clusterIndices.Where(i => IsStretchable(text[i])).ToList();
        if (stored is not null && extra < 0 && clusterIndices.Count > 1)
        {
            // 한글 squeezes a stored line that no longer fits between all of its characters.
            foreach (var i in clusterIndices.Take(clusterIndices.Count - 1))
                gaps[i - start] = extra / (clusterIndices.Count - 1);
            extra = 0;
        }
        else if (settings.Wrap == HLineWrap.Squeeze && extra < 0 && natural > 0)
        {
            squeeze = available / natural;
            extra = 0;
        }
        else if (extra < 0 && settings.Condense > 0 && spaces.Count > 0)
        {
            // Spaces shrink by up to the condense share of their width.
            var shrink = Math.Max(extra, -spaces.Sum(i => advances[i - start]) * settings.Condense);
            foreach (var i in spaces)
                gaps[i - start] = shrink / spaces.Count;
            extra -= shrink;
        }
        else if (extra > 0 && align == HAlign.Justify)
        {
            var stretch = settings.SpreadEastAsian ? JustifyGaps(text, clusterIndices, settings.Language) : spaces;
            if (stretch.Count == 0)
                stretch = clusterIndices.Take(clusterIndices.Count - 1).ToList();
            foreach (var i in stretch)
                gaps[i - start] = extra / stretch.Count;
            if (stretch.Count > 0)
                extra = 0;
        }
        else if (extra > 0 && align == HAlign.Distribute && clusterIndices.Count > 1)
        {
            foreach (var i in clusterIndices.Take(clusterIndices.Count - 1))
                gaps[i - start] = extra / (clusterIndices.Count - 1);
            extra = 0;
        }
        var offset = Math.Max(0, (align, settings.RightToLeft) switch
        {
            (HAlign.Center, _) => extra / 2,
            (HAlign.Right, false) or (HAlign.Left or HAlign.Justify or HAlign.Distribute, true) => extra,
            _ => 0f,
        });
        // A right-to-left paragraph's start indent is on the right.
        var lineLeft = (settings.RightToLeft ? settings.Right : settings.Left + indent) + shiftLeft;
        CentreUpright(parts, mark, source);

        // Glyph positions, parts in visual order; the runs are kept in logical order, so the PDF's text reads in the
        // order it was written whatever the direction.
        var runs = new List<(int Start, PlacedRun Run)>();
        var fills = new List<Decoration>();
        var strokes = new List<Decoration>();
        var links = new List<LineLink>();
        var pictures = new List<LineObject>();
        var x = lineLeft + offset;
        foreach (var part in Visual(parts))
        {
            var x0 = x;
            if (part.Item.Kind == ItemKind.Object)
            {
                var (pictureWidth, pictureHeight) = (part.Size.Width * squeeze, part.Size.Height);
                if (source.Objects.TryGetValue(part.Start, out var item) && pictureWidth > 0
                    && !(item is HTextObject set && PlaceText(set, part.Start, x, pictures, runs, fills, strokes)))
                    pictures.Add(new LineObject(new SKRect(x, -pictureHeight, x + pictureWidth, part.Size.Depth), ObjectDrawing(item, part.Edge)));
                // Word's equation numbers at the right end of the line (see ParagraphLayout.Equations.cs).
                if (item is HEquation equation)
                    runs.AddRange(Numbers(equation, width - (settings.RightToLeft ? settings.Left : settings.Right)).Select(r => (part.Start, r)));
                x += pictureWidth + (gaps[part.Start - start] + spacing[part.Start - start]) * squeeze;
            }
            else if (part.Item.Kind == ItemKind.Tab)
            {
                var (stop, tabWidth) = tabs.GetValueOrDefault(part.Start);
                tabWidth *= squeeze;
                if (stop.Leader is not (null or "" or "NONE") && tabWidth > 0)
                    strokes.Add(Leader(stop, x, x + tabWidth, part.Item.Style));
                if (WordLineHeights && tabWidth > 0)
                    Decorate(part, x, x + tabWidth, fills, strokes);
                x += tabWidth;
            }
            else if (part.Run is { } run)
            {
                var style = part.Item.Style;
                var scale = style.Size / run.UnitsPerEm;
                var scaleX = style.Scale * squeeze;
                var positions = new SKPoint[run.Glyphs.Length];
                // A number set across: its digits centred in the em it takes (VerticalText stands them up there).
                float? acrossEnd = null;
                if (SetAcross(style) && run.Glyphs.Length > 0)
                {
                    var em = advances.AsSpan(part.Start - start, part.Length).ToArray().Sum() * squeeze;
                    var digits = 0f;
                    for (var g = 0; g < run.Glyphs.Length; g++)
                        digits += Advance(run, g, text, part.Start, style) * scaleX;
                    // (Room a distributed line puts between its digits stays the line's.)
                    var inside = gaps.AsSpan(part.Start - start, part.Length).ToArray().Sum() - gaps[part.Start - start + run.Clusters[^1]];
                    acrossEnd = x + em + inside * squeeze;
                    x += (em - digits) / 2;
                }
                for (var g = 0; g < run.Glyphs.Length; g++)
                {
                    if (g > 0 && run.Clusters[g] != run.Clusters[g - 1])
                        x += (spacing[part.Start - start + run.Clusters[g - 1]] + gaps[part.Start - start + run.Clusters[g - 1]]) * squeeze;
                    positions[g] = new SKPoint(x + run.XOffsets[g] * scale * scaleX, -style.Rise - run.YOffsets[g] * scale);
                    x += Advance(run, g, text, part.Start, style) * scaleX;
                }
                if (acrossEnd is { } acrossX)
                    x = acrossX + gaps[part.Start - start + run.Clusters[^1]] * squeeze;
                else if (run.Glyphs.Length > 0)
                    x += (spacing[part.Start - start + run.Clusters[^1]] + gaps[part.Start - start + run.Clusters[^1]]) * squeeze;
                runs.Add((part.Start, new PlacedRun(part.Item.Font.Font, style.Size, run.Glyphs, positions, text.Substring(part.Start, part.Length), run.Clusters)
                {
                    Color = style.Color,
                    ScaleX = scaleX,
                    Embolden = part.Item.Font.SyntheticBold,
                    Slant = part.Item.Font.SyntheticItalic,
                    Across = style.Across,
                    Effects = style.Effects,
                    Paint = style.Paint,
                }));
                Decorate(part, x0, x, fills, strokes);
            }
            if (part.Item.Link is { } target)
            {
                if (links.Count > 0 && links[^1].Target == target && Math.Abs(links[^1].Right - x0) < Epsilon)
                    links[^1] = links[^1] with { Right = x };
                else
                    links.Add(new LineLink(x0, x, target));
            }
        }

        if (UnderlineEndSpaces && !settings.RightToLeft && contentEnd < end)
            EndSpaces(source, ranges, contentEnd, end, x, lineLeft + available, fills, strokes);

        var (height, baseline, textHeight, below, clipped) = stored is var (segment, _)
            ? ((segment.VerticalSize + segment.Spacing) / 100f, segment.Baseline / 100f, segment.TextHeight / 100f, segment.Spacing / 100f, false)
            : LineHeight(parts, settings, mark, source);
        var bookmarks = ranges.Bookmarks(start, end, text.Length).Select(b => (lineLeft + offset, b.Name)).ToList();
        return new LineBox
        {
            Need = need,
            Start = start,
            End = end,
            Height = height,
            Baseline = baseline,
            TextHeight = textHeight,
            Left = lineLeft + offset,
            Width = x - lineLeft - offset,
            Runs = [.. runs.OrderBy(r => r.Start).Select(r => r.Run)],
            Decorations = [.. fills, .. strokes],
            Links = links,
            Bookmarks = bookmarks,
            Objects = pictures,
            Notes = ranges.Notes(start, Math.Max(end, start + 1)),
            StoredTop = stored is var (top, _) ? top.VerticalPosition / 100f : null,
            Below = below,
            ClipTop = clipped ? 0 : null,
            StoredPageStart = stored is var (flagged, _) && (flagged.Flags & 1) != 0,
            StoredColumnStart = stored is var (column, _) && (column.Flags & 2) != 0,
        };
    }

    private static Decoration Leader(TabStop stop, float from, float to, TextStyle style)
    {
        var thickness = Math.Max(0.5f, style.FontSize / 14);
        var kind = stop.Leader switch
        {
            "DOT" or "CIRCLE" => DecorationKind.Dotted,
            "DASH" or "LONG_DASH" or "DASH_DOT" or "DASH_DOT_DOT" => DecorationKind.Dashed,
            _ => DecorationKind.Line,
        };
        // A little room on either side, as 한글 and Word leave between the leader and the text; at the middle of the
        // lowercase letters.
        var pad = Math.Min(style.FontSize / 4, (to - from) / 4);
        var middle = -style.FontSize / 4;
        return new Decoration(kind, from + pad, to - pad, middle - thickness / 2, middle + thickness / 2, style.Color);
    }

    /// <summary>Shade, underline and strike-through of a part drawn from <paramref name="x0"/> to <paramref name="x1"/>.</summary>
    private void Decorate(Part part, float x0, float x1, List<Decoration> fills, List<Decoration> strokes)
    {
        var style = part.Item.Style;
        if (style.Shade is null && !style.Underline && !style.Strike)
            return;
        var metrics = _shaper.Metrics(part.Item.Font.Font);
        var scale = style.Size / metrics.UnitsPerEm;
        var thickness = metrics.UnderlineThickness > 0 ? metrics.UnderlineThickness * scale : style.Size / 14;
        if (style.Shade is { } shade)
            fills.Add(new Decoration(DecorationKind.Fill, x0, x1, -metrics.Ascender * scale - style.Rise, -metrics.Descender * scale - style.Rise, shade));
        if (style.Underline)
        {
            var position = metrics.UnderlinePosition != 0 ? -metrics.UnderlinePosition * scale : style.Size / 8;
            strokes.Add(new Decoration(DecorationKind.Line, x0, x1, position - style.Rise, position - style.Rise + thickness, style.Color) { Effects = style.Effects, Paint = style.Paint });
        }
        if (style.Strike)
        {
            var strike = metrics.StrikeoutThickness > 0 ? metrics.StrikeoutThickness * scale : thickness;
            var position = metrics.StrikeoutPosition != 0 ? metrics.StrikeoutPosition * scale : style.Size * 0.3f;
            strokes.Add(new Decoration(DecorationKind.Line, x0, x1, -position - style.Rise, -position - style.Rise + strike, style.Color) { Effects = style.Effects, Paint = style.Paint });
        }
    }

    /// <summary>Underlined spaces at a line's end are drawn (HDocument.UnderlineEndSpaces).</summary>
    public bool UnderlineEndSpaces { get; set; }

    /// <summary>
    /// The lines and shades of the spaces that end a line, from <paramref name="x"/> up to the line's end at most, though
    /// they take no part in the line's width: Word draws them where the document says so (w:ulTrailSpace, which Chinese
    /// documents have; exams and forms underline spaces for the blanks to fill in).
    /// </summary>
    private void EndSpaces(ParagraphText source, LineIndex ranges, int start, int end, float x, float limit, List<Decoration> fills, List<Decoration> strokes)
    {
        foreach (var item in ranges.Items(start, end))
        {
            var (from, to) = (Math.Max(item.Start, start), Math.Min(item.End, end));
            if (from >= to || item.Kind != ItemKind.Text)
                continue;
            var run = Shape(source.Text, item, from, to - from);
            var width = 0f;
            for (var g = 0; g < run.Glyphs.Length; g++)
            {
                var advance = Advance(run, g, source.Text, from, item.Style) * item.Style.Scale;
                width += advance + Spacing(item.Style, advance);
            }
            var stop = Math.Min(limit, x + width);
            if (stop > x)
                Decorate(new Part(item, from, to - from), x, stop, fills, strokes);
            x += width;
        }
    }

    /// <summary>
    /// Word's w:textAlignment: the pictures and objects of a line level with its text, centred on the middle of its
    /// highest text or at its top or bottom, instead of standing on the baseline (measured on WPS's PDF of #2452's exam:
    /// 31.7 pt equations centred within 0.2 pt). Equations of Word's own (m:oMath) keep their baseline, and so does text of
    /// several sizes.
    /// </summary>
    private void AlignObjects(List<Part> parts, Settings settings, TextStyle mark, ParagraphText source)
    {
        if (settings.TextAlignment == HTextAlignment.Baseline || !WordLineHeights || UprightObjects)
            return;
        var objects = parts.Where(p => p.Item.Kind == ItemKind.Object && source.Objects.GetValueOrDefault(p.Start) is HObject).ToList();
        if (objects.Count == 0)
            return;
        var (ascent, descent) = parts.Where(p => p.Item.Kind == ItemKind.Text)
            .Select(p => SymbolExtent(p.Item, true) ?? Extent(p.Item.Style, Measured(p.Item, settings.Language), true))
            .DefaultIfEmpty(Extent(mark, Font(mark.Family, mark.Style, mark.Language), true)).MaxBy(e => e.Ascent + e.Descent);
        foreach (var part in objects)
        {
            var height = part.Size.Height + part.Size.Depth;
            var above = settings.TextAlignment switch
            {
                HTextAlignment.Top => ascent,
                HTextAlignment.Bottom => height - descent,
                _ => (ascent - descent + height) / 2,
            };
            part.Size = part.Size with { Height = above, Depth = height - above };
        }
    }

    /// <summary>
    /// The line's pitch, the distance from its top to the baseline, the height of its text, the spacing below the text and
    /// whether what reaches above the line's top is cut off there (Word's exact line too small for its content).
    /// </summary>
    private (float Height, float Baseline, float TextHeight, float Below, bool Clipped) LineHeight(List<Part> parts, Settings settings, TextStyle mark, ParagraphText source)
    {
        var rule = settings.LineHeight;
        // Word's "at least" and "exactly" measure the fonts as its single spacing does (not the font size), and the text
        // stands on the line's bottom (see ParagraphLayout.WordLines.cs).
        var standing = WordLineHeights && rule.Rule is HLineHeightRule.AtLeast or HLineHeightRule.Exact;
        var fromFont = settings.FontLineHeight || rule.Rule == HLineHeightRule.Multiple || standing;
        float objectAscent = 0, objectDescent = 0, textAscent = 0, textDescent = 0;
        // Other formats' multiple spaces text and equations, not pictures: their extent apart.
        float mathAscent = 0, mathDescent = 0;
        bool anyText = false, anyObject = false, anyMath = false;
        // Word: symbols that don't make a line taller than its text (see Symbols).
        float symbolAscent = 0, symbolDescent = 0;
        foreach (var part in parts)
        {
            if (part.Item.Kind == ItemKind.Object)
            {
                // A picture stands on the baseline; an equation reaches below it.
                objectAscent = Math.Max(objectAscent, part.Size.Height);
                objectDescent = Math.Max(objectDescent, part.Size.Depth);
                anyObject = true;
                if (source.Objects.GetValueOrDefault(part.Start) is HTextObject set)
                {
                    // Its text counts as the line's text; the room of a small text over it is the object's.
                    var style = MarkStyle(new HParagraph { MarkFormat = set.Format }, settings.Language);
                    var (above, below) = Extent(style, Font(style.Family, style.Style, style.Language), fromFont);
                    textAscent = Math.Max(textAscent, above);
                    textDescent = Math.Max(textDescent, below);
                    anyText = true;
                }
                if (source.Objects.GetValueOrDefault(part.Start) is HEquation)
                {
                    mathAscent = Math.Max(mathAscent, part.Size.Height);
                    mathDescent = Math.Max(mathDescent, part.Size.Depth);
                    anyMath = true;
                }
                continue;
            }
            if (part.Item.Kind != ItemKind.Text)
                continue;
            // 한글's line height follows the font size alone; raised or lowered text takes room only with font metrics.
            var (a, d) = SymbolExtent(part.Item, fromFont) ?? Extent(part.Item.Style, Measured(part.Item, settings.Language), fromFont);
            var rise = fromFont ? part.Item.Style.Rise : 0;
            if (part.Item.Style.Symbol is null && Symbols(part, source.Text))
            {
                symbolAscent = Math.Max(symbolAscent, a + rise);
                symbolDescent = Math.Max(symbolDescent, d - rise);
                continue;
            }
            textAscent = Math.Max(textAscent, a + rise);
            textDescent = Math.Max(textDescent, d - rise);
            anyText = true;
        }
        if (!anyText && symbolAscent + symbolDescent > 0)
            (textAscent, textDescent, anyText) = (symbolAscent, symbolDescent, true);
        // The text's size; a line without text has the paragraph mark's, which a line of objects only adds no height of.
        var (fontAscent, fontDescent) = anyText ? (textAscent, textDescent) : Extent(mark, Font(mark.Family, mark.Style, mark.Language), fromFont);
        if (!anyText && !anyObject)
            (textAscent, textDescent) = (fontAscent, fontDescent);
        var ascent = Math.Max(objectAscent, textAscent);
        var descent = Math.Max(objectDescent, textDescent);
        var textHeight = ascent + descent;
        // Word's document grid: the line's height comes from the grid, its content in the middle.
        if (rule is { Rule: HLineHeightRule.Multiple, GridPitch: > 0 })
        {
            var gridHeight = GridHeight(rule, textHeight, anyObject);
            return (gridHeight, ascent + (gridHeight - textHeight) / 2, gridHeight, 0, false);
        }
        var value = rule.Value / 100f;
        var height = rule.Rule switch
        {
            // 한글's percentage adds its share of the text's size, not of an object's height: a line holding a 60 pt
            // picture at 160 % with 10 pt text is 66 pt high, as 한글 stores such lines.
            HLineHeightRule.Percent => textHeight + (fontAscent + fontDescent) * (rule.Value - 100) / 100f,
            // Word's multiple spaces the line's text; a picture or an equation taller than it adds its height unspaced: a
            // picture on a 1.5 line with 12 pt text is its height and half the text's line, not 1.5 times the picture (as
            // Word's own PDFs have such lines). A line of pictures or equations only adds the paragraph mark's share, as
            // 한글's does (#356: 16 pt between two display equations at 1.5 lines, as in Word). Other formats space an
            // equation like the text.
            HLineHeightRule.Multiple when anyObject && WordLineHeights && anyText => Spaced(textAscent, textDescent),
            HLineHeightRule.Multiple when anyObject && !WordLineHeights && (anyText || anyMath) => Spaced(Math.Max(textAscent, mathAscent), Math.Max(textDescent, mathDescent)),
            HLineHeightRule.Multiple when anyObject => textHeight + (fontAscent + fontDescent) * (rule.Value - 240) / 240f,
            HLineHeightRule.Multiple => textHeight * rule.Value / 240f,
            HLineHeightRule.Exact => value,
            HLineHeightRule.AtLeast => Math.Max(value, textHeight),
            _ => textHeight + value,
        };
        height = Math.Max(0, height);
        var baseline = standing ? height - descent : ascent;
        // Word cuts an exact line's content off at its top (see ParagraphLayout.WordLines.cs).
        var clipped = standing && rule.Rule == HLineHeightRule.Exact && ascent > baseline + Epsilon;
        return (height, baseline, textHeight, Math.Max(0, height - baseline - descent), clipped);

        // The text's extent spaced by the multiple, with what the pictures reach beyond it.
        float Spaced(float textUp, float textDown) =>
            (textUp + textDown) * rule.Value / 240f + Math.Max(0, ascent - textUp) + Math.Max(0, descent - textDown);
    }

    /// <summary>Ascent and descent of a style: 한글's share of the size, or the font's own metrics (Word's: see WordExtent).</summary>
    private (float Ascent, float Descent) Extent(TextStyle style, ResolvedFont font, bool fromFont)
    {
        if (!fromFont)
            return (style.FontSize * HwpAscent, style.FontSize * (1 - HwpAscent));
        var metrics = _shaper.Metrics(font.Font);
        if (WordLineHeights)
            return WordExtent(style, font, metrics);
        var scale = style.Size / metrics.UnitsPerEm;
        if (metrics.WinAscent > 0 || metrics.WinDescent > 0)
            return (metrics.WinAscent * scale, metrics.WinDescent * scale);
        return (metrics.Ascender * scale, (metrics.LineGap - metrics.Descender) * scale);
    }

    // ───────────────────────── Direction ─────────────────────────

    /// <summary>The parts in visual order (UAX #9 rule L2).</summary>
    private static List<Part> Visual(List<Part> parts)
    {
        if (parts.Count < 2 || parts.All(p => p.Item.Level == 0))
            return parts;
        var order = parts.ToList();
        var highest = order.Max(p => p.Item.Level);
        var lowestOdd = order.Where(p => p.Item.RightToLeft).Select(p => p.Item.Level).DefaultIfEmpty(1).Min();
        for (var level = highest; level >= lowestOdd; level--)
        {
            for (var i = 0; i < order.Count;)
            {
                if (order[i].Item.Level < level)
                {
                    i++;
                    continue;
                }
                var j = i;
                while (j < order.Count && order[j].Item.Level >= level)
                    j++;
                order.Reverse(i, j - i);
                i = j;
            }
        }
        return order;
    }
}
