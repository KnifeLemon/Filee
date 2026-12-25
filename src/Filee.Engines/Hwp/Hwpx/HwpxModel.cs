// In-memory document model between the readers (DOCX, Pandoc AST, plain text) and HwpxWriter.
//
// Lengths are HWPUNIT (1/7200 inch) and font sizes are 1/100 pt, like OWPML itself. A null format field means
// "inherit from the 한글 style" (the Pandoc reader only knows bold/italic/..., the DOCX reader knows everything);
// StyleResolver turns those into concrete values.
//
// Members the writers write describe the document in 한글's terms. What only a renderer needs, kept with the meaning
// the source gave it (Word line rules, 한글's language slots, stored line layout, crops, master pages ...), is in
// HwpxModel.Layout.cs; the writers ignore it, so adding it changes no written file.

namespace Filee.Engines.Hwp.Hwpx;

/// <summary>A document ready to be written as HWPX.</summary>
internal sealed class HDocument
{
    public string? Title { get; set; }

    /// <summary>
    /// Subtitle, authors and date from the source's metadata (a Markdown YAML block, Pandoc's meta), or null / empty.
    /// Only the PPTX writer uses them, for its title slide.
    /// </summary>
    public string? Subtitle { get; set; }
    public List<string> Authors { get; } = [];
    public string? Date { get; set; }

    public List<HSection> Sections { get; } = [];

    /// <summary>Custom East Asian line breaking characters (Word settings), by language; empty = the usual rules.</summary>
    public List<HKinsoku> Kinsoku { get; } = [];

    /// <summary>
    /// What the reader met that the renderer draws only approximately or leaves out (charts, embedded objects,
    /// vertical text …), counted as it read; the writers ignore it.
    /// </summary>
    public HLeftOut LeftOut { get; set; } = new();

    /// <summary>
    /// Other names of the document's fonts (Word font table w:altName), by font name: the font to draw with when the
    /// named one is not installed. Only the layout engine uses it.
    /// </summary>
    public Dictionary<string, string> FontAlternates { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The distance between default tab stops of the source's application (Word's w:defaultTabStop, RTF \deftab,
    /// ODF style:tab-stop-distance), in HWPUNIT, measured from the margin (or the indent, see
    /// <see cref="DefaultTabStopFromIndent"/>); null: 한글's 40 pt from the paragraph's left indent. Only the layout
    /// engine and the RTF writer use it.
    /// </summary>
    public int? DefaultTabStop { get; set; }

    /// <summary>
    /// <see cref="DefaultTabStop"/> counts from the paragraph's left indent, as LibreOffice's own documents have it
    /// (TabsRelativeToIndent), not from the margin as Word's. Only the layout engine uses it.
    /// </summary>
    public bool DefaultTabStopFromIndent { get; set; }

    /// <summary>
    /// Lines are as high as Word makes its fonts' lines: an East Asian font's (one for a Chinese, Japanese or Korean code
    /// page) ascent and descent and 30% more (DOCX, DOC). Only the layout engine uses it.
    /// </summary>
    public bool WordLineHeights { get; set; }

    /// <summary>
    /// What happens to the blank halves of full-width punctuation (Word w:characterSpacingControl). Only the layout engine
    /// and the DOCX writer use it.
    /// </summary>
    public HPunctuationCompression PunctuationCompression { get; set; }

    /// <summary>
    /// Two full-width marks in a row are set close only to make a line fit, not everywhere (Word
    /// w:doNotUseEastAsianBreakRules). Only the layout engine and the DOCX writer use it.
    /// </summary>
    public bool LoosePunctuationPairs { get; set; }

    /// <summary>
    /// The spaces of a justified line and the space between East Asian text and Latin letters or digits shrink a little
    /// when more text fits that way (Word from compatibility mode 15, Word 2013, on). Only the layout engine uses it.
    /// </summary>
    public bool ShrinkSpaces { get; set; }

    /// <summary>
    /// Underlined spaces at the end of a line are underlined too (Word w:ulTrailSpace). Only the layout engine and the DOCX
    /// writer use it.
    /// </summary>
    public bool UnderlineEndSpaces { get; set; }

    /// <summary>
    /// Neighbouring paragraphs keep the larger of the first one's space after and the next one's space before between
    /// them, not both (Word's rule, as in HTML, measured on Word's own PDF of #1152: 6 pt after and 12 pt before give
    /// 12 pt; DOCX without w:doNotUseHTMLParagraphAutoSpacing, where they add up). The paragraphs keep
    /// both values: the layout engine collapses them, and writers for a format that adds them (HWPX) lower the space
    /// after (<see cref="CollapsedAfter"/>).
    /// </summary>
    public bool CollapseParagraphSpacing { get; set; }

    /// <summary>
    /// The space after <paramref name="paragraph"/> when <paramref name="next"/> follows it and the larger of the two
    /// spaces goes between them: what is left of it over the next one's space before. A page or column break before the
    /// next paragraph keeps it.
    /// </summary>
    public static int? CollapsedAfter(HParaFormat paragraph, HParagraph? next, HParaFormat? nextFormat = null)
    {
        if (next is null || next.PageBreakBefore || next.ColumnBreakBefore || paragraph.After is not { } after || after <= 0)
            return paragraph.After;
        return (nextFormat ?? next.Format).Before is { } before && before > 0 ? Math.Max(0, after - before) : after;
    }
}

/// <summary>How full-width punctuation is compressed (Word ST_CharacterSpacing).</summary>
internal enum HPunctuationCompression
{
    /// <summary>Every mark keeps its full width (doNotCompress, and Word without the setting).</summary>
    None,

    /// <summary>compressPunctuation.</summary>
    Punctuation,

    /// <summary>compressPunctuationAndJapaneseKana.</summary>
    PunctuationAndKana,
}

/// <summary>A run of pages sharing page setup, headers and footers (한글 "구역").</summary>
internal sealed class HSection
{
    /// <summary>Paper and margins; null keeps the template's A4 page.</summary>
    public HPage? Page { get; set; }

    public HColumns Columns { get; set; } = HColumns.Single;

    /// <summary>
    /// How the body's text runs (Word sectPr w:textDirection, 한글 secPr textDirection, ODF page writing-mode): written
    /// vertically, the body is laid out turned (PageComposer); headers and footers stay across unless they run
    /// vertically themselves (HHeaderFooter.TextFlow). Read for layout only.
    /// </summary>
    public HTextFlow TextFlow { get; set; }

    public List<HHeaderFooter> Headers { get; } = [];
    public List<HHeaderFooter> Footers { get; } = [];

    /// <summary>Hide header / footer on the first page (DOCX "different first page" with an empty first header).</summary>
    public bool HideFirstHeader { get; set; }
    public bool HideFirstFooter { get; set; }

    /// <summary>Header of the first page only, instead of <see cref="Headers"/> there (DOCX "different first page").</summary>
    public List<HBlock>? FirstPageHeader { get; set; }

    /// <summary>
    /// Footer of the first page only, instead of <see cref="Footers"/> there (DOCX "different first page"). Only the
    /// layout engine draws it; the writers keep the other footer there.
    /// </summary>
    public List<HBlock>? FirstPageFooter { get; set; }

    /// <summary>Restart page numbering at this number; null continues from the previous section.</summary>
    public int? StartPageNumber { get; set; }

    /// <summary>Line and character grid of the pages (Word's document grid, 한글's 줄/글자 격자); null = none.</summary>
    public HDocumentGrid? Grid { get; set; }

    /// <summary>Master pages (한글 바탕쪽) drawn behind the body of the section's pages.</summary>
    public List<HMasterPage> MasterPages { get; } = [];

    /// <summary>No master page on the section's first page (한글 hideFirstMasterPage).</summary>
    public bool HideFirstMasterPage { get; set; }

    /// <summary>The section's automatic page number (read for layout); null for none.</summary>
    public HPageNumber? PageNumber { get; set; }

    /// <summary>Page borders and backgrounds (한글 쪽 테두리/배경) for both, odd or even pages.</summary>
    public List<HPageBorder> PageBorders { get; } = [];

    /// <summary>Which of the section's pages show their page border and their page background (hp:visibility).</summary>
    public HFirstPageRule PageBorderShows { get; set; }
    public HFirstPageRule PageFillShows { get; set; }

    /// <summary>How the section's footnotes and endnotes are numbered and set (한글 각주 모양, 미주 모양).</summary>
    public HNoteShape Footnotes { get; set; } = HNoteShape.Footnote;
    public HNoteShape Endnotes { get; set; } = HNoteShape.Endnote;

    /// <summary>A header taller than the room above the body moves the body down (Word, unless its top margin is negative).</summary>
    public bool HeaderMovesBody { get; set; }

    /// <summary>A footer taller than the room below the body moves the body up (Word, unless its bottom margin is negative).</summary>
    public bool FooterMovesBody { get; set; }

    /// <summary>
    /// The footer ends at the bottom of its area and grows up from there (Word measures the footer's distance from the
    /// paper's bottom edge to its last line); otherwise it starts at the top of its area (한글).
    /// </summary>
    public bool FooterGrowsUp { get; set; }

    public List<HBlock> Blocks { get; } = [];
}

/// <summary>Paper size and margins.</summary>
/// <param name="Width">Paper width as printed (landscape pages are wider than tall).</param>
/// <param name="Height">Paper height as printed.</param>
/// <param name="Top">Paper edge to the header (한글 "위쪽"); the body starts at <c>Top + Header</c>.</param>
/// <param name="Header">Height of the header area (한글 "머리말").</param>
/// <param name="Bottom">Paper edge to the footer (한글 "아래쪽").</param>
/// <param name="Footer">Height of the footer area (한글 "꼬리말").</param>
internal sealed record HPage(int Width, int Height, int Left, int Right, int Top, int Bottom, int Header, int Footer, int Gutter)
{
    public bool Landscape => Width > Height;
    public int TextWidth => Math.Max(2000, Width - Left - Right - Gutter);
}

/// <summary>What a page hides (한글 hp:pageHiding).</summary>
internal sealed record HPageHiding(bool Header, bool Footer, bool MasterPage = false, bool Border = false, bool Fill = false, bool PageNumber = false);

/// <summary>Pages of a section something shows on: all, all but the first, or only the first.</summary>
internal enum HFirstPageRule
{
    All,
    HideFirst,
    OnlyFirst,
}

/// <summary>Where a page background is painted (한글 채울 영역).</summary>
internal enum HPageFillArea
{
    /// <summary>The whole paper.</summary>
    Paper,

    /// <summary>The page inside its margins (header and footer areas included).</summary>
    Page,

    /// <summary>Inside the page border.</summary>
    Border,
}

/// <summary>
/// A page border and background (한글 hp:pageBorderFill). The border lies around the body, grown by
/// <paramref name="Offsets"/> (and around the header and footer areas when they are inside), or
/// <paramref name="Offsets"/> in from the paper's edges.
/// </summary>
/// <param name="AroundBody">
/// The border is placed against the body (OWPML textBorder="PAPER", as 한글 prints it), else against the paper's
/// edges ("CONTENT").
/// </param>
/// <param name="Picture">A picture filling the area (a file read for layout), drawn over <paramref name="Fill"/>.</param>
internal sealed record HPageBorder(HPageType Pages, HBorders Borders, string? Fill, string? Picture, HInsets Offsets, bool AroundBody,
    bool HeaderInside, bool FooterInside, HPageFillArea FillArea)
{
    /// <summary>
    /// The border's lines go over the page's text and objects (Word w:pgBorders zOrder="front", its default), else
    /// under them with the background. Only the layout engine uses it.
    /// </summary>
    public bool InFront { get; init; }

    /// <summary>Draws nothing.</summary>
    public bool IsEmpty => Fill is null && Picture is null && Borders == HBorders.Empty;
}

/// <summary>Newspaper-style columns.</summary>
/// <param name="Gap">The space between two columns; for columns of their own widths, the one after the first.</param>
/// <param name="RightToLeft">The first column is the rightmost (Word sectPr w:bidi, RTF \rtlsect). Only the layout engine uses it.</param>
/// <param name="Sizes">
/// Columns of their own widths (Word w:cols equalWidth="0", 한글 sameSz="0", ODF style:column): each column's width
/// and the space after it in reading order, one per column; null when the columns are equal. The layout scales them to
/// the text width.
/// </param>
internal sealed record HColumns(int Count, int Gap, bool Separator, bool RightToLeft = false, IReadOnlyList<HColumnSize>? Sizes = null)
{
    public static readonly HColumns Single = new(1, 0, false);

    public bool Equals(HColumns? other) =>
        other is not null && Count == other.Count && Gap == other.Gap && Separator == other.Separator && RightToLeft == other.RightToLeft
        && (Sizes ?? []).SequenceEqual(other.Sizes ?? []);

    public override int GetHashCode() => HashCode.Combine(Count, Gap, Separator, RightToLeft, Sizes?.Count ?? 0);

    /// <summary>The members with the sizes themselves (model dumps compare them).</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Count = {Count}, Gap = {Gap}, Separator = {Separator}, RightToLeft = {RightToLeft}");
        if (Sizes is { } sizes)
            builder.Append(", Sizes = [").AppendJoin(", ", sizes).Append(']');
        return true;
    }

    /// <summary>
    /// <paramref name="count"/> columns (at most 255) of the given <paramref name="sizes"/>, or equal ones
    /// <paramref name="gap"/> apart when the sizes don't give a width for each column or are all the same.
    /// </summary>
    public static HColumns Of(int count, int gap, bool separator, bool rightToLeft, IReadOnlyList<HColumnSize>? sizes)
    {
        count = Math.Min(count, 255);
        if (count <= 1)
            return Single;
        if (sizes is null || sizes.Count != count || sizes.Any(s => s.Width <= 0 || s.Gap < 0))
            return new HColumns(count, gap, separator, rightToLeft);
        var first = sizes[0];
        return sizes.All(s => s.Width == first.Width) && sizes.Take(count - 1).All(s => s.Gap == first.Gap)
            ? new HColumns(count, first.Gap, separator, rightToLeft)
            : new HColumns(count, first.Gap, separator, rightToLeft, [.. sizes]);
    }
}

/// <summary>One of the columns of their own widths: its width and the space after it (HWPUNIT).</summary>
internal readonly record struct HColumnSize(int Width, int Gap);

/// <summary>How a note's number shows: a numbering type (as list numbers, "DIGIT", "ROMAN_SMALL", ...) between characters.</summary>
/// <param name="Superscript">The number in front of the note's text is raised (the reference always is); the layout
/// doesn't raise it yet.</param>
internal sealed record HNoteFormat(string Type, string Prefix, string Suffix, bool Superscript)
{
    public static readonly HNoteFormat Default = new("DIGIT", "", ")", false);
}

/// <summary>
/// The footnotes or endnotes of a section (한글 각주 모양, 미주 모양), with 한글's defaults. Lengths in HWPUNIT.
/// </summary>
/// <param name="Line">
/// Length of the separator line above the notes: 0 = none, -1 = 5 cm, -2 = 2 cm, -3 = a third of the column, -4 = the
/// column (한글's choices), else the length.
/// </param>
/// <param name="Between">Space between two notes.</param>
/// <param name="Below">Space between the separator line and the first note.</param>
/// <param name="Above">Space between the text and the separator line.</param>
/// <param name="BeneathText">Endnotes follow the text (else they start a page); footnotes go right under the text.</param>
internal sealed record HNoteShape(HNoteFormat Format, int Line, int Between, int Below, int Above, bool BeneathText)
{
    public static readonly HNoteShape Footnote = new(HNoteFormat.Default, -1, 283, 567, 850, false);
    public static readonly HNoteShape Endnote = new(HNoteFormat.Default, 0, 0, 567, 850, false);

    /// <summary>The separator line's length in points for a column <paramref name="width"/> points wide.</summary>
    public float LineLength(float width) => Line switch
    {
        0 or < -4 => 0,
        -1 => Math.Min(width, 5 * 72 / 2.54f),
        -2 => Math.Min(width, 2 * 72 / 2.54f),
        -3 => width / 3,
        -4 => width,
        _ => Math.Min(width, Line / 100f),
    };
}

/// <summary>Which pages a header or footer applies to.</summary>
internal enum HPageType
{
    Both,
    Even,
    Odd,
}

internal sealed class HHeaderFooter(HPageType pages)
{
    public HPageType Pages { get; } = pages;
    public List<HBlock> Blocks { get; } = [];

    /// <summary>How its text runs (한글 textDirection of its paragraph list). Read for layout only.</summary>
    public HTextFlow TextFlow { get; set; }

    /// <summary>Starts on the page of this paragraph of the section (DOCX continuous section break); null = its first page.</summary>
    public HParagraph? StartsAt { get; set; }
}

// ───────────────────────── Blocks ─────────────────────────

internal abstract class HBlock
{
    /// <summary>The page this block is on hides its header or footer (한글 쪽 감추기); null = none. Read for layout only.</summary>
    public HPageHiding? PageHiding { get; set; }

    /// <summary>
    /// What the block was in a markup source (<see cref="HBlockRole"/>): the PPTX writer uses it, and the layout engine
    /// for code.
    /// </summary>
    public HBlockRole Role { get; set; }

    /// <summary>
    /// The page this block is on is numbered so, and the pages after it on from there (한글 새 번호로 시작 in the middle
    /// of a section); null = none. Read for layout only.
    /// </summary>
    public int? NewPageNumber { get; set; }

    /// <summary>
    /// Word paragraphs that held nothing after their page break, right before this block: the layout leaves them out
    /// (Word keeps their marks on the old page), and plain text writes each as an empty line, as Word and LibreOffice save
    /// it.
    /// </summary>
    public int BreakParagraphsBefore { get; set; }
}

/// <summary>
/// What a block was in a markup source (Markdown, HTML, Pandoc's AST), for a writer that lays such blocks out on their
/// own: the PPTX writer puts code in a monospace box, starts a slide at a rule and moves notes into the speaker notes.
/// The other writers write the blocks as they are.
/// </summary>
internal enum HBlockRole
{
    Body,

    /// <summary>A line of a code block.</summary>
    Code,

    /// <summary>A horizontal rule (thematic break): the paragraph that stands for it.</summary>
    Rule,

    /// <summary>Speaker notes (Pandoc's <c>::: notes</c> div).</summary>
    Notes,
}

internal sealed class HParagraph : HBlock
{
    public HParaFormat Format { get; set; }

    /// <summary>Format of the paragraph mark: decides the height of an empty paragraph.</summary>
    public HCharFormat MarkFormat { get; set; }

    /// <summary>1..9 for headings (mapped to the "Heading n" styles, which are outline levels in 한글), else 0.</summary>
    public int HeadingLevel { get; set; }

    /// <summary>List numbering of this paragraph, or null.</summary>
    public HListRef? List { get; set; }

    public bool PageBreakBefore { get; set; }
    public bool ColumnBreakBefore { get; set; }

    /// <summary>Columns change here without a new page (DOCX continuous section break); null = unchanged.</summary>
    public HColumns? ColumnsChange { get; set; }


    /// <summary>Line layout stored with the paragraph (HWPX hp:linesegarray), or null.</summary>
    public HLineLayout? Lines { get; set; }

    public List<HInline> Inlines { get; } = [];
}

/// <summary>A list a paragraph belongs to.</summary>
/// <param name="Numbering">List definition (shared by all items of one list).</param>
/// <param name="Level">0-based nesting level.</param>
/// <param name="Numbered">False for continuation paragraphs of an item (no bullet or number).</param>
internal sealed record HListRef(HNumbering Numbering, int Level, bool Numbered)
{
    /// <summary>
    /// The character format of this paragraph's number (Word: the paragraph mark's run format with the level's w:rPr
    /// over it); null: the level's <see cref="HNumberingLevel.MarkerFormat"/>, else the text's. Only the layout engine
    /// uses it, so it takes no part in equality.
    /// </summary>
    public HCharFormat? MarkerFormat { get; init; }

    public bool Equals(HListRef? other) =>
        other is not null && ReferenceEquals(Numbering, other.Numbering) && Level == other.Level && Numbered == other.Numbered;

    public override int GetHashCode() => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Numbering), Level, Numbered);
}

/// <summary>A list definition: one entry per nesting level.</summary>
internal sealed class HNumbering
{
    public List<HNumberingLevel> Levels { get; } = [];
}

/// <param name="Format">OWPML numFormat: DIGIT, LATIN_SMALL, HANGUL_SYLLABLE, ... (ignored for bullets).</param>
/// <param name="Text">Number text with <c>^n</c> for the level-n counter ("^1.", "(^2)"), or the bullet character.</param>
internal sealed record HNumberingLevel(string Format, string Text, int Start, bool Bullet)
{
    /// <summary>The character format the number or bullet is drawn in (한글 paraHead charPrIDRef); null = the text's.</summary>
    public HCharFormat? MarkerFormat { get; init; }

    /// <summary>The lines after the first start under the text after the number (한글 paraHead autoIndent).</summary>
    public bool AutoIndent { get; init; }

    /// <summary>
    /// What comes between the number and the text (Word w:suff); null: a tab when the paragraph's first line hangs,
    /// else a space (한글). Only the layout engine uses it, so it takes no part in equality: levels that differ only
    /// here are written alike.
    /// </summary>
    public HNumberSuffix? Suffix { get; init; }

    /// <summary>
    /// How the number lines up with its place, the first line's indent (Word w:lvlJc): it starts there (null, left),
    /// centres on it or ends there. Only the layout engine uses it, so it takes no part in equality.
    /// </summary>
    public HAlign? Align { get; init; }

    public bool Equals(HNumberingLevel? other) =>
        other is not null && Format == other.Format && Text == other.Text && Start == other.Start && Bullet == other.Bullet
        && MarkerFormat == other.MarkerFormat && AutoIndent == other.AutoIndent;

    public override int GetHashCode() => HashCode.Combine(Format, Text, Start, Bullet, MarkerFormat, AutoIndent);
}

/// <summary>What follows a list number (Word w:suff).</summary>
internal enum HNumberSuffix
{
    Tab,
    Space,
    Nothing,
}

internal sealed class HTable : HBlock
{
    public List<HRow> Rows { get; } = [];

    /// <summary>Absolute column widths; null = use <see cref="RelativeWidths"/> or share the text width equally.</summary>
    public int[]? ColumnWidths { get; set; }

    /// <summary>Column widths as fractions of the text width (Pandoc); zero entries share the rest.</summary>
    public double[]? RelativeWidths { get; set; }

    public int ColumnCount { get; set; }
    public HAlign Align { get; set; } = HAlign.Left;
    public int Indent { get; set; }

    /// <summary>
    /// How far the table's edge lies before <see cref="Indent"/> (HWPUNIT): a Word 2010 (or older) document measures its
    /// indent to the first cell's text, so the edge is that cell's start margin further out. Only the layout engine uses it.
    /// </summary>
    public int EdgeBeforeIndent { get; set; }

    /// <summary>
    /// The columns run from the right (Word w:bidiVisual, RTF \rtlrow): the first column is the rightmost, and
    /// <see cref="Align"/>, <see cref="Indent"/> and each cell's left and right borders and padding name the start and
    /// the end side, as in a right-to-left paragraph. Only the layout engine uses it.
    /// </summary>
    public bool RightToLeft { get; set; }

    /// <summary>Cell padding; null = 한글 default.</summary>
    public HInsets? CellMargin { get; set; }

    /// <summary>Space kept free around the table (한글 hp:outMargin); null = none. Only the layout engine uses it.</summary>
    public HInsets? OuterMargin { get; set; }

    /// <summary>
    /// Distance from its paragraph's top to a table 한글 places at the paragraph rather than as a character (hp:pos
    /// vertRelTo PARA, vertOffset). Only the layout engine uses it.
    /// </summary>
    public int VerticalOffset { get; set; }

    /// <summary>
    /// The table is the first thing of its 한글 paragraph, whose text is the model paragraph after the table (it keeps
    /// the paragraph's stored lines). Only the layout engine uses it.
    /// </summary>
    public bool OpensParagraph { get; set; }

    /// <summary>
    /// 한글's stored line of a paragraph that holds nothing but the table, as a character (treatAsChar): where the
    /// table's line is and how far it moves the text on (its height and line spacing). Only the layout engine uses it.
    /// </summary>
    public HLineSegment? Line { get; set; }

    /// <summary>한글 lays the table out like a character of its paragraph (treatAsChar). Only the layout engine uses it.</summary>
    public bool AsCharacter { get; set; }

    /// <summary>The height 한글 laid the table out at (hp:sz), in HWPUNIT; null when unknown. Only the layout engine uses it.</summary>
    public int? StoredHeight { get; set; }

    /// <summary>Borders used where a cell does not define its own; null = thin solid grid.</summary>
    public HBorders? Borders { get; set; }

    /// <summary>The table starts a new page (a page break set in Excel).</summary>
    public bool PageBreakBefore { get; set; }

    /// <summary>
    /// The table takes no more height than its rows (fixed layouts: OFD, whose next paragraph has its own distance).
    /// In HWPX it gets no 5 mm space under it and the paragraph holding it no empty line of its own, so a full page
    /// does not run over.
    /// </summary>
    public bool Tight { get; set; }

    /// <summary>How the table splits at the end of a page (한글 "쪽 경계에서"); null = the source does not say.</summary>
    public HTablePageBreak? PageBreak { get; set; }

    /// <summary>
    /// How Word sizes the columns (w:tblLayout, w:tblW, w:tblGrid with the cells' w:tcW); null = by
    /// <see cref="ColumnWidths"/> / <see cref="RelativeWidths"/> as the other formats. Only the layout engine uses it.
    /// </summary>
    public HTableSizing? Sizing { get; set; }

    /// <summary>
    /// A Word floating table (w:tblpPr): placed by the anchor (PARA = the paragraph after the table), text going around
    /// it, kept <see cref="FloatDistance"/> away from that text; null = in the flow. Only the layout engine uses it.
    /// </summary>
    public HAnchor? Float { get; set; }

    /// <summary>The distance a floating table keeps from the text around it (w:leftFromText ...).</summary>
    public HInsets FloatDistance { get; set; }

    /// <summary>
    /// Space around each cell, inside the table (Word w:tblCellSpacing), in HWPUNIT: cells this far from the table's edge
    /// and twice this far from each other; 0 = cells touch. Only the layout engine uses it.
    /// </summary>
    public int CellSpacing { get; set; }

    /// <summary>
    /// The table's own outer border, drawn around its cells when they are spaced apart (<see cref="CellSpacing"/>); null =
    /// none. Only the layout engine uses it.
    /// </summary>
    public HBorders? Frame { get; set; }

    public List<HBlock> Caption { get; } = [];
}

/// <summary>A Word table's column sizing.</summary>
/// <param name="Fixed">w:tblLayout fixed: the columns keep their widths whatever the cells hold; else Word's autofit.</param>
/// <param name="Width">The table's preferred width (w:tblW).</param>
/// <param name="Grid">The grid columns' widths (w:gridCol) in HWPUNIT, 0 where a column has none.</param>
internal sealed record HTableSizing(bool Fixed, HPreferredWidth Width, int[] Grid);

/// <summary>A preferred width as Word gives one (ST_TblWidth): a length, a share of the width around it, or none (auto).</summary>
/// <param name="Value">HWPUNIT for <see cref="HWidthType.Absolute"/>, a fraction (1 = all) for <see cref="HWidthType.Percent"/>.</param>
internal readonly record struct HPreferredWidth(HWidthType Type, double Value)
{
    public static readonly HPreferredWidth Auto = new(HWidthType.Auto, 0);
}

internal enum HWidthType
{
    /// <summary>No preference: the content decides.</summary>
    Auto,

    /// <summary>A length.</summary>
    Absolute,

    /// <summary>A share of the width the table (a cell) or the table's container (the table) has.</summary>
    Percent,
}

internal sealed class HRow
{
    public List<HCell> Cells { get; } = [];

    /// <summary>Minimum row height; null = fit content.</summary>
    public int? Height { get; set; }

    public bool Header { get; set; }

    /// <summary>The row is not split across pages (Word w:cantSplit).</summary>
    public bool CantSplit { get; set; }

    /// <summary>
    /// The width of the grid columns the row leaves empty before its first cell (Word w:gridBefore with w:wBefore); null
    /// when it gives none. Only the layout engine uses it.
    /// </summary>
    public HPreferredWidth? WidthBefore { get; set; }

    /// <summary>Grid columns the row leaves empty after its last cell (Word w:gridAfter). Only the layout engine uses it.</summary>
    public int GridAfter { get; set; }

    /// <summary>The width of those columns (w:wAfter); null when it gives none. Only the layout engine uses it.</summary>
    public HPreferredWidth? WidthAfter { get; set; }
}

internal sealed class HCell
{
    /// <summary>Grid column of the cell; -1 = right after the previous cell (row spans are skipped).</summary>
    public int Column { get; set; } = -1;
    public int RowSpan { get; set; } = 1;
    public int ColSpan { get; set; } = 1;
    public HVerticalAlign VerticalAlign { get; set; }
    public string? Fill { get; set; }

    /// <summary>A picture filling the cell, stretched over it (한글 imgBrush). Read for layout only; the writers have none.</summary>
    public string? FillPicture { get; set; }
    public HBorders? Borders { get; set; }
    /// <summary>Cell-specific padding; null inherits the table's padding.</summary>
    public HInsets? CellMargin { get; set; }

    /// <summary>The cell's preferred width (Word w:tcW); null when it gives none. Only the layout engine uses it.</summary>
    public HPreferredWidth? Width { get; set; }

    /// <summary>How the cell's text runs (Word w:textDirection, 한글 textDirection). Read for layout only.</summary>
    public HTextFlow TextFlow { get; set; }
    public List<HBlock> Blocks { get; } = [];
}

internal enum HVerticalAlign
{
    Top,
    Center,
    Bottom,
}

internal readonly record struct HInsets(int Left, int Right, int Top, int Bottom);

/// <summary>One border line. Width is in mm (snapped to the widths 한글 offers when written).</summary>
internal readonly record struct HBorder(HBorderStyle Style, double WidthMm, string Color)
{
    public static readonly HBorder None = new(HBorderStyle.None, 0.1, "#000000");
    public static readonly HBorder Thin = new(HBorderStyle.Solid, 0.12, "#000000");
}

internal enum HBorderStyle
{
    None,
    Solid,
    Dash,
    Dot,
    DashDot,
    Double,
}

internal readonly record struct HBorders(HBorder Left, HBorder Right, HBorder Top, HBorder Bottom)
{
    public static readonly HBorders Grid = new(HBorder.Thin, HBorder.Thin, HBorder.Thin, HBorder.Thin);
    public static readonly HBorders Empty = new(HBorder.None, HBorder.None, HBorder.None, HBorder.None);
}

// ───────────────────────── Inlines ─────────────────────────

internal abstract class HInline;

/// <summary>A picture, shape or text box.</summary>
internal abstract class HObject : HInline
{
    /// <summary>Space kept around the object (한글 hp:outMargin). Read for layout only.</summary>
    public HInsets OuterMargin { get; set; }

    /// <summary>
    /// Laid out like a character, where the baseline crosses it, in percent of its height with the outer margins from
    /// the top (한글 sets such objects like characters of that height: 85); null = it stands on the baseline (Word).
    /// Read for layout only.
    /// </summary>
    public int? BaseLine { get; set; }

    /// <summary>
    /// Laid out like a character, how far above the baseline it stands in HWPUNIT (Word's w:position of its run; below it
    /// when negative, as Word sets an embedded equation level with the text). Only the layout engine and the DOCX writer
    /// use it.
    /// </summary>
    public int Raise { get; set; }

    /// <summary>The object's caption (한글 캡션); read for layout only.</summary>
    public HCaption? Caption { get; set; }
}

/// <summary>Which side of its object a caption is on.</summary>
internal enum HCaptionSide
{
    Bottom,
    Top,
    Left,
    Right,
}

/// <summary>A caption of a picture, shape or text box: paragraphs <see cref="Gap"/> away from the object's side.</summary>
/// <param name="Width">Width of a caption on the left or right (HWPUNIT); one above or below is as wide as the object.</param>
internal sealed class HCaption(HCaptionSide side, int gap, int width)
{
    public HCaptionSide Side { get; } = side;
    public int Gap { get; } = gap;
    public int Width { get; } = width;
    public List<HBlock> Blocks { get; } = [];
}

internal class HText(string text, HCharFormat format) : HInline
{
    public string Text { get; } = text;
    public HCharFormat Format { get; } = format;

    /// <summary>More than its characters (an equation, a ruby ...): not joined with the text beside it, cut or trimmed.</summary>
    public virtual bool Whole => false;
}

/// <summary>
/// Bent WordArt in the line of the text (VML): text for the writers, which have none, and <paramref name="box"/> for the
/// layout engine.
/// </summary>
internal sealed class HWordArt(string text, HCharFormat format, HTextBox box) : HText(text, format)
{
    public HTextBox Box { get; } = box;
}

/// <summary>
/// An equation (from Word math, a 한글 equation or Markdown's TeX math): a 한글 equation object in HWPX, Word math in
/// DOCX, MathML in HTML and EPUB. It is text too, for the writers without equations (Markdown, plain text …): its TeX
/// source as written (<paramref name="source"/>, "$\frac{a}{b}$"), else its linear form ("(a)/(b)", "x^2").
/// </summary>
internal sealed class HEquation(MathNode math, HCharFormat format, string? source = null)
    : HText(source ?? EquationScript.Linear(math), format)
{
    public MathNode Math { get; } = math;

    public override bool Whole => true;

    /// <summary>The TeX of an equation read from TeX math (without its $ or \( delimiters); null for others.</summary>
    public string? Tex { get; init; }

    /// <summary>The StarMath source of an equation read from an OpenDocument formula object that kept one; null for others.</summary>
    public string? StarMath { get; init; }

    /// <summary>
    /// A display equation (TeX's $$ … $$ and \[ … \], Word's m:oMathPara), on a line of its own; inline ones are false.
    /// </summary>
    public bool Display { get; init; }

    /// <summary>
    /// How an equation breaks into lines (Word's m:mathPr): a display one too wide for its column, an inline one across
    /// lines of text; null for Word's defaults. Read for layout only.
    /// </summary>
    public HMathWrap? Wrap { get; init; }

    /// <summary>
    /// Whether <paramref name="paragraph"/> is a display equation: a <see cref="Display"/> one, or a Word equation
    /// alone in a centred paragraph (as DocxReader reads m:oMathPara).
    /// </summary>
    public static bool IsDisplay(HEquation equation, HParagraph paragraph) =>
        equation.Display
        || (paragraph.Format.Align is HAlign.Center && paragraph.Inlines.Count(i => i is not HBookmark) == 1 && paragraph.Inlines.Contains(equation));

    /// <summary>
    /// The box 한글 laid the equation out in (hp:sz), with its baseline in percent of the height from the top
    /// (baseLine), its font size (baseUnit) and colour; null where the source doesn't say. Read for layout only.
    /// </summary>
    public int? Width { get; init; }
    public int? Height { get; init; }
    public int? BaseLine { get; init; }
    public int? Size { get; init; }
    public string? Color { get; init; }
}

/// <summary>Where a line of a display equation breaks at a binary operator (Word's m:brkBin).</summary>
internal enum HMathBreak
{
    /// <summary>Before the operator: it starts the next line.</summary>
    Before,

    /// <summary>After it: it ends the line.</summary>
    After,

    /// <summary>Both: it ends the line and starts the next one again.</summary>
    Repeat,
}

/// <summary>
/// Word's line breaking of display equations (m:mathPr in the settings): where lines break at binary operators, the
/// signs a subtraction repeated across a break shows (m:brkBinSub: "--", "-+" or "+-", the one ending the line first),
/// how far the lines after the first are indented (m:wrapIndent, HWPUNIT) or whether they go to the right instead
/// (m:wrapRight).
/// </summary>
internal sealed record HMathWrap(HMathBreak Break = HMathBreak.Before, string Subtraction = "--", int Indent = 7200, bool Right = false);

internal sealed class HLineBreak(HCharFormat format) : HInline
{
    public HCharFormat Format { get; } = format;
}

internal sealed class HTab(HCharFormat format) : HInline
{
    public HCharFormat Format { get; } = format;
}

/// <summary>Hyperlink to a URL, or to a bookmark when the target starts with '#'.</summary>
internal sealed class HLink(string target) : HInline
{
    public string Target { get; } = target;
    public List<HInline> Content { get; } = [];
}

internal sealed class HBookmark(string name) : HInline
{
    public string Name { get; } = name;
}

internal enum HDirectionKind
{
    /// <summary>Left-to-right embedding (Word w:dir w:val="ltr").</summary>
    LeftToRight,

    /// <summary>Right-to-left embedding (Word w:dir w:val="rtl").</summary>
    RightToLeft,

    /// <summary>Left-to-right override: every character reads left to right (Word w:bdo w:val="ltr").</summary>
    OverrideLeftToRight,

    /// <summary>Right-to-left override (Word w:bdo w:val="rtl").</summary>
    OverrideRightToLeft,

    /// <summary>Ends the innermost embedding or override.</summary>
    End,
}

/// <summary>
/// Where an explicit text direction starts or ends inside a paragraph (Word w:dir and w:bdo). The text between the
/// marks stays in the paragraph's inlines; the layout reads the marks as the Unicode embedding and override controls.
/// Read for layout only; the writers leave the marks out.
/// </summary>
internal sealed class HDirectionMark(HDirectionKind kind) : HInline
{
    public HDirectionKind Kind { get; } = kind;
}

internal sealed class HNote(bool endnote) : HInline
{
    public bool Endnote { get; } = endnote;
    public List<HBlock> Blocks { get; } = [];

    /// <summary>
    /// How the note's text runs (한글 subList textDirection): a note written vertically in a section written across is
    /// set vertically in the note area (PageComposer); in a section written vertically notes run with its body. For
    /// layout only.
    /// </summary>
    public HTextFlow TextFlow { get; set; }

    /// <summary>The number 한글 gave the note (its numbering may restart by section or page); null = counted on.</summary>
    public int? Number { get; set; }

    /// <summary>The format of the run the reference is in (its colour, size ...); null = the text's around it.</summary>
    public HCharFormat? Format { get; set; }
}

/// <summary>
/// A comment (Word comment, RTF annotation, ODF office:annotation, 한글 메모) where its mark stands: at the end of
/// the text it is on, which starts at its <see cref="HCommentStart"/> (a comment without one is on a point). Only the
/// DOCX, RTF, ODT and HWPX writers write comments, and the Markdown and HTML writers as notes; the others and the layout leave
/// them out.
/// </summary>
internal sealed class HComment : HInline
{
    public string? Author { get; set; }

    /// <summary>The author's initials (Word w:initials, RTF \atnid); null when the source has none.</summary>
    public string? Initials { get; set; }

    /// <summary>When the comment was written (UTC); null when the source doesn't say.</summary>
    public DateTime? Date { get; set; }

    public List<HBlock> Blocks { get; } = [];
}

/// <summary>Where the text <see cref="Comment"/> is on starts (Word w:commentRangeStart, RTF \atrfstart).</summary>
internal sealed class HCommentStart(HComment comment) : HInline
{
    public HComment Comment { get; } = comment;
}

/// <summary>Who made a tracked change and when (Word w:author / w:date, RTF \revauth / \revdttm); either may be unknown.</summary>
/// <param name="Date">The time of the change in UTC.</param>
internal sealed record HRevision(string? Author, DateTime? Date);

/// <summary>
/// Text deleted while changes were tracked (Word w:del, RTF \deleted, ODF text:deletion, 한글 hp:deleteBegin): kept for
/// the DOCX, RTF, ODT and HWPX writers, which write it as a deletion. The other writers and the layout leave it out, so the
/// document reads with the deletion made, as before. Inserted text is text with <see cref="HCharLayout.Inserted"/>.
/// </summary>
internal sealed class HDeletion(HRevision revision) : HInline
{
    public HRevision Revision { get; } = revision;

    /// <summary>The deleted text, tabs and line breaks.</summary>
    public List<HInline> Content { get; } = [];
}

/// <summary>
/// The number of the note this text belongs to, where the note's text has it (Word w:footnoteRef / w:endnoteRef): in
/// "(1) text" between the brackets. Read for layout only; the writers leave it out (한글 numbers its notes itself).
/// </summary>
internal sealed class HNoteNumber(HCharFormat format) : HInline
{
    public HCharFormat Format { get; } = format;
}

internal enum HFieldKind
{
    PageNumber,
    TotalPages,
}

/// <summary>Automatic number (page number in headers and footers).</summary>
internal sealed class HField(HFieldKind kind, HCharFormat format) : HInline
{
    public HFieldKind Kind { get; } = kind;
    public HCharFormat Format { get; } = format;

    /// <summary>The number's OWPML format (DIGIT, LATIN_CAPITAL, ROMAN_SMALL, ...); null for digits. Read for layout only.</summary>
    public string? NumberFormat { get; init; }

    /// <summary>
    /// The number Word last saved for the field, which the HWPX writer writes as text instead of the field (a page number
    /// in a table in a text box isn't filled in everywhere); null when it writes the field. The layout engine always counts.
    /// </summary>
    public string? Stored { get; set; }

    /// <summary>
    /// The number the source showed for the field when it was saved (Word's field result, the text of ODT's
    /// text:page-number, RTF's \fldrslt); null when it has none. Plain text, which has no pages to count, writes it.
    /// </summary>
    public string? Shown { get; set; }
}

/// <summary>
/// 한글's automatic page number (쪽 번호 매기기, hp:pageNum), drawn on every page of its section apart from the
/// header and footer; read for layout only (the converters get it as a header or footer paragraph).
/// </summary>
/// <param name="Position">BOTTOM_CENTER, TOP_LEFT, INSIDE_BOTTOM, ... (OWPML).</param>
/// <param name="NumberFormat">OWPML number format.</param>
/// <param name="Side">The character on either side of the number ("-" for "- 1 -"), or null.</param>
/// <param name="Format">The character format of 한글's "쪽 번호" style.</param>
internal sealed record HPageNumber(string Position, string? NumberFormat, string? Side, HCharFormat Format);

/// <summary>Picture from a local file.</summary>
internal sealed class HImage(string path) : HObject
{
    public string Path { get; } = path;

    /// <summary>Display size; null = natural size (capped to the text width).</summary>
    public int? Width { get; set; }
    public int? Height { get; set; }

    /// <summary>Position for floating pictures; null = inline, moves with the text like a character.</summary>
    public HAnchor? Anchor { get; set; }

    /// <summary>Parts of the picture cut away; null = the whole picture.</summary>
    public HCrop? Crop { get; set; }

    /// <summary>
    /// Space between the object's box (Width × Height) and the picture in it (한글 inMargin), and the outline drawn
    /// around the box. Read for layout only; the writers write neither.
    /// </summary>
    public HInsets Margin { get; set; }
    public HBorder Line { get; set; } = HBorder.None;

    /// <summary>Rotation and mirroring; null = none.</summary>
    public HTransform? Transform { get; set; }

    /// <summary>Stacking order among floating objects (higher is in front); null = document order.</summary>
    public int? ZOrder { get; set; }

    /// <summary>Colour changes drawn over the picture (Word's washout, grey scale, transparency); null = none. Read for layout only.</summary>
    public HPictureEffects? Effects { get; set; }

    /// <summary>
    /// A chart (DOCX c:chart) the renderer draws instead of the picture, which is a picture of it for the writers;
    /// null for a picture. Read for layout only.
    /// </summary>
    public Charts.Chart? Chart { get; set; }

    /// <summary>
    /// SmartArt (DOCX dgm:relIds) as the drawing Word saved with it, one slide the object's size that the renderer draws
    /// with the slide renderer instead of the picture, which is a picture of it for the writers; null for a picture.
    /// Read for layout only.
    /// </summary>
    public Slides.SlideDeck? Drawing { get; set; }
}

/// <summary>A box with its own paragraphs (DOCX text box, 한글 글상자).</summary>
internal sealed class HTextBox : HObject
{
    public int Width { get; set; }
    public int Height { get; set; }
    public HAnchor? Anchor { get; set; }

    /// <summary>Rotation and mirroring; null = none.</summary>
    public HTransform? Transform { get; set; }

    /// <summary>Stacking order among floating objects (higher is in front); null = document order.</summary>
    public int? ZOrder { get; set; }

    /// <summary>Outline of a polygon, curve, arc or path holding the text (<see cref="Shape"/> says which); else null.</summary>
    public HGeometry? Geometry { get; set; }
    public string? Fill { get; set; }
    public HGradient? Gradient { get; set; }
    public HBorder Line { get; set; } = HBorder.Thin;

    /// <summary>
    /// Outline of the box: <see cref="HShapeKind.Rectangle"/> (default), <see cref="HShapeKind.Ellipse"/> or
    /// <see cref="HShapeKind.Path"/>, a free-form shape with text (<see cref="Geometry"/> has its path; the text is in the
    /// box within the padding, not cut to the path).
    /// </summary>
    public HShapeKind Shape { get; set; }

    /// <summary>The arrowheads of an open path with text; null = none.</summary>
    public HArrow? Head { get; set; }
    public HArrow? Tail { get; set; }

    /// <summary>Corner rounding of a rectangular box in percent (0 = square).</summary>
    public int CornerRatio { get; set; }

    public HInsets Padding { get; set; } = new(283, 283, 283, 283);
    public HVerticalAlign VerticalAlign { get; set; }

    /// <summary>How the box's text runs (wps:bodyPr vert, VML layout-flow, 한글 textDirection). Read for layout only.</summary>
    public HTextFlow TextFlow { get; set; }

    /// <summary>
    /// The box is as wide as its longest line, not <see cref="Width"/> (Word's text that doesn't wrap in a shape resized to
    /// fit it: the page number boxes of WPS's footers). Read for layout only.
    /// </summary>
    public bool FitWidth { get; set; }
    public List<HBlock> Blocks { get; } = [];

    /// <summary>The box is WordArt (a Word watermark ...): how its text is drawn; null = as paragraphs. Read for layout only.</summary>
    public HTextArt? TextArt { get; set; }

    /// <summary>
    /// The box holds the number of the Word equation after it (DocxReader), placed for HWPX; Filee's own layout draws
    /// the number with the equation instead. Read for layout only.
    /// </summary>
    public bool EquationNumber { get; set; }
}

internal enum HShapeKind
{
    Rectangle,
    Ellipse,
    Line,

    /// <summary>한글 다각형: <see cref="HGeometry.Points"/>. Only in models read for layout (the writers have none).</summary>
    Polygon,

    /// <summary>한글 곡선: <see cref="HGeometry.Segments"/>. Only in models read for layout.</summary>
    Curve,

    /// <summary>한글 호: <see cref="HGeometry.Arc"/>. Only in models read for layout.</summary>
    Arc,

    /// <summary>
    /// A path of straight and curved pieces (<see cref="HGeometry.Path"/>): open, with arrowheads, for bent and curved
    /// connectors (Word bentConnector / curvedConnector, ODF draw:connector, 한글 꺾인 / 곡선 연결선) and open
    /// free-form lines; closed (<see cref="HPath.Closed"/>) and filled for free-form shapes (Word custGeom, ODF
    /// draw:path / draw:polygon, 한글 다각형). Every writer writes it.
    /// </summary>
    Path,
}

/// <summary>
/// A drawing without text: rectangle, ellipse, straight line or path (and, read for layout, polygon, curve or arc).
/// </summary>
internal sealed class HShape(HShapeKind kind) : HObject
{
    public HShapeKind Kind { get; } = kind;
    public int Width { get; set; }
    public int Height { get; set; }
    public HAnchor? Anchor { get; set; }

    /// <summary>Rotation and mirroring as the source stores them; null = none.</summary>
    public HTransform? Transform { get; set; }

    /// <summary>Stacking order among floating objects (higher is in front); null = document order.</summary>
    public int? ZOrder { get; set; }

    /// <summary>Outline of a polygon, curve, arc or path; null for the other kinds.</summary>
    public HGeometry? Geometry { get; set; }
    public string? Fill { get; set; }
    public HGradient? Gradient { get; set; }
    public HBorder Line { get; set; } = HBorder.Thin;

    /// <summary>Corner rounding of rectangles in percent (0 = square).</summary>
    public int CornerRatio { get; set; }

    /// <summary>Lines run from top-left to bottom-right unless flipped.</summary>
    public bool FlipHorizontal { get; set; }
    public bool FlipVertical { get; set; }

    /// <summary>
    /// The arrowhead at the start of a line (or of an open path, curve or arc): DrawingML headEnd, 한글 headStyle; null = none.
    /// </summary>
    public HArrow? Head { get; set; }

    /// <summary>The arrowhead at the end of a line: DrawingML tailEnd, 한글 tailStyle; null = none.</summary>
    public HArrow? Tail { get; set; }
}

/// <summary>The kind of mark at a line's end.</summary>
internal enum HArrowKind
{
    /// <summary>A filled triangle: DrawingML triangle, VML block, RTF 1, 한글 ARROW, ODF "Arrow".</summary>
    Triangle,

    /// <summary>A triangle with its back cut in: DrawingML stealth, VML classic, RTF 2, 한글 CONCAVE_ARROW.</summary>
    Stealth,

    /// <summary>한글 SPEAR (창 모양): a narrow kite, its widest point halfway along. Others write it as a triangle.</summary>
    Spear,

    /// <summary>A diamond centred on the line's end: DrawingML diamond, RTF 3, 한글 FILLED_DIAMOND.</summary>
    Diamond,

    /// <summary>An ellipse centred on the line's end: DrawingML oval, RTF 4, 한글 FILLED_CIRCLE.</summary>
    Oval,

    /// <summary>A square centred on the line's end: 한글 FILLED_BOX, ODF "Square". Others write it as a diamond.</summary>
    Square,

    /// <summary>Two strokes, not filled: DrawingML arrow, VML open, RTF 5, ODF "Line Arrow".</summary>
    Open,
}

/// <summary>DrawingML's three sizes (sm, med, lg) of an arrowhead's width and length, relative to the line's width.</summary>
internal enum HArrowSize
{
    Small,
    Medium,
    Large,
}

/// <summary>An arrowhead: its kind, width (across the line) and length (along it).</summary>
/// <param name="Hollow">Only the outline is drawn (한글 EMPTY_DIAMOND, EMPTY_CIRCLE, EMPTY_BOX); others fill it.</param>
internal sealed record HArrow(HArrowKind Kind, HArrowSize Width = HArrowSize.Medium, HArrowSize Length = HArrowSize.Medium, bool Hollow = false);

/// <summary>Linear gradient fill: colours from start to end, angle in degrees.</summary>
internal sealed record HGradient(IReadOnlyList<string> Colors, int Angle);

/// <summary>Position of a floating object.</summary>
/// <param name="HorizontalRelativeTo">PAPER, PAGE (= margin box), COLUMN or PARA — OWPML horzRelTo.</param>
/// <param name="HorizontalAlign">LEFT, CENTER, RIGHT, INSIDE, OUTSIDE — used with a zero offset.</param>
/// <param name="VerticalRelativeTo">PAPER, PAGE or PARA — OWPML vertRelTo.</param>
/// <param name="VerticalAlign">TOP, CENTER, BOTTOM, INSIDE, OUTSIDE.</param>
/// <param name="Wrap">SQUARE, TOP_AND_BOTTOM, BEHIND_TEXT or IN_FRONT_OF_TEXT — OWPML textWrap.</param>
internal sealed record HAnchor(
    string HorizontalRelativeTo, string HorizontalAlign, int HorizontalOffset,
    string VerticalRelativeTo, string VerticalAlign, int VerticalOffset,
    string Wrap, bool AllowOverlap)
{
    /// <summary>
    /// The sides of a SQUARE object text goes on: BOTH_SIDES, LEFT_ONLY, RIGHT_ONLY or LARGEST_ONLY (OWPML textFlow,
    /// Word wrapText). Read for layout only.
    /// </summary>
    public string TextFlow { get; init; } = "BOTH_SIDES";

    /// <summary>
    /// The outline text goes up to beside a tightly wrapped object (Word wp:wrapPolygon), its points as fractions of
    /// the object's width and height; null wraps at the object's box. Read for layout only.
    /// </summary>
    public IReadOnlyList<(double X, double Y)>? WrapPolygon { get; init; }
}

// ───────────────────────── Formats ─────────────────────────

internal enum HAlign
{
    Left,
    Center,
    Right,
    Justify,
    Distribute,
}

internal enum HLineSpacingKind
{
    /// <summary>Percent of the font size (한글 default is 160%).</summary>
    Percent,
    Fixed,
    AtLeast,
}

internal readonly record struct HLineSpacing(HLineSpacingKind Kind, int Value);

/// <summary>Paragraph formatting; null members keep the 한글 style's value.</summary>
/// <param name="FirstLine">First line indent relative to <paramref name="Left"/>; negative = hanging indent.</param>
/// <param name="RightToLeft">
/// A right-to-left paragraph (Arabic, Hebrew): its lines start at the right. <paramref name="Align"/>,
/// <paramref name="Left"/> and <paramref name="Right"/> then name the start and the end side, as Word's w:bidi
/// paragraphs do (Left aligns to the right edge). Written to DOCX only; HWPX has no right-to-left paragraphs.
/// </param>
/// <param name="LineSpacing">Line spacing in 한글's terms, as the writers write it (Word spacing converted).</param>
/// <param name="Layout">
/// Rendering detail the writers do not write (the source's own line rule, borders, line breaking ...), but for the
/// paragraph's box, which the DOCX and RTF writers write. It takes no part in equality: formats that differ only here
/// are written alike in HWPX. <see cref="SameLayout"/> compares it too.
/// </param>
/// <param name="LeftBar">A line down the paragraph's left side (a block quote), joined up with the next paragraph's.</param>
/// <param name="Fill">Background colour behind the paragraph ("#RRGGBB").</param>
internal readonly record struct HParaFormat(
    HAlign? Align = null,
    int? Left = null,
    int? Right = null,
    int? FirstLine = null,
    int? Before = null,
    int? After = null,
    HLineSpacing? LineSpacing = null,
    bool? KeepWithNext = null,
    bool? KeepLines = null,
    bool? WidowOrphan = null,
    IReadOnlyList<HTabStop>? Tabs = null,
    bool? RightToLeft = null,
    HBorder? LeftBar = null,
    string? Fill = null,
    HBorders? Borders = null,
    HInsets? BorderOffsets = null,
    HParaLayout? Layout = null)
{
    /// <summary>No member the writers write is set (<see cref="Layout"/> does not count).</summary>
    public bool IsEmpty => this == default;

    /// <summary>Equal, including <see cref="Layout"/>.</summary>
    public bool SameLayout(HParaFormat other) => Equals(other) && Equals(Layout, other.Layout);

    // Tab stop lists compare by content so equal formats share one paraPr.
    public bool Equals(HParaFormat other) =>
        Align == other.Align && Left == other.Left && Right == other.Right && FirstLine == other.FirstLine &&
        Before == other.Before && After == other.After && LineSpacing == other.LineSpacing &&
        KeepWithNext == other.KeepWithNext && KeepLines == other.KeepLines && WidowOrphan == other.WidowOrphan &&
        RightToLeft == other.RightToLeft && LeftBar == other.LeftBar && Fill == other.Fill && Borders == other.Borders &&
        BorderOffsets == other.BorderOffsets && (Tabs ?? []).SequenceEqual(other.Tabs ?? []);

    public override int GetHashCode() =>
        HashCode.Combine(HashCode.Combine(Align, Left, Right, FirstLine, Before, After, LineSpacing),
            HashCode.Combine(KeepWithNext, KeepLines, WidowOrphan, RightToLeft, LeftBar, Fill), Borders, BorderOffsets, Tabs?.Count ?? 0);
}

internal enum HTabKind
{
    Left,
    Right,
    Center,
    Decimal,
}

/// <param name="Leader">OWPML line type of the leader: NONE, DOT, DASH, SOLID ...</param>
internal readonly record struct HTabStop(int Position, HTabKind Kind, string Leader);

/// <summary>Character formatting; null members keep the 한글 style's value.</summary>
/// <param name="Size">Font size in 1/100 pt.</param>
/// <param name="Font">Font for Latin text.</param>
/// <param name="EastAsianFont">Font for Hangul / Hanja / Japanese text and CJK punctuation (the symbol slot).</param>
/// <param name="Color">Text colour "#RRGGBB".</param>
/// <param name="Shade">Background (highlight) colour "#RRGGBB".</param>
/// <param name="Spacing">Letter spacing in percent of the font size, as 한글 has it (Word's absolute spacing converted).</param>
/// <param name="Layout">
/// Rendering detail the writers do not write (한글's per-language slots, Word's four fonts and exact spacing), and the
/// run's character style and tracked insertion, which the DOCX and RTF writers write (the insertion the ODT and HWPX writers too). It takes no part in equality,
/// hashing or <see cref="ToString"/>: formats that differ only here are written alike (in HWPX).
/// <see cref="SameLayout"/> compares it too.
/// </param>
internal readonly record struct HCharFormat(
    bool? Bold = null,
    bool? Italic = null,
    bool? Underline = null,
    bool? Strike = null,
    bool? Superscript = null,
    bool? Subscript = null,
    int? Size = null,
    string? Font = null,
    string? EastAsianFont = null,
    string? Color = null,
    string? Shade = null,
    int? Spacing = null,
    HCharLayout? Layout = null)
{
    /// <summary>No member the writers write is set (<see cref="Layout"/> does not count).</summary>
    public bool IsEmpty => this == default;

    /// <summary>Equal, including <see cref="Layout"/>.</summary>
    public bool SameLayout(HCharFormat other) => Equals(other) && Equals(Layout, other.Layout);

    public bool Equals(HCharFormat other) =>
        Bold == other.Bold && Italic == other.Italic && Underline == other.Underline && Strike == other.Strike &&
        Superscript == other.Superscript && Subscript == other.Subscript && Size == other.Size &&
        Font == other.Font && EastAsianFont == other.EastAsianFont && Color == other.Color && Shade == other.Shade &&
        Spacing == other.Spacing;

    public override int GetHashCode() =>
        HashCode.Combine(HashCode.Combine(Bold, Italic, Underline, Strike, Superscript, Subscript), Size, Font, EastAsianFont, Color, Shade, Spacing);

    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Bold = {Bold}, Italic = {Italic}, Underline = {Underline}, Strike = {Strike}, Superscript = {Superscript}, ")
               .Append($"Subscript = {Subscript}, Size = {Size}, Font = {Font}, EastAsianFont = {EastAsianFont}, Color = {Color}, ")
               .Append($"Shade = {Shade}, Spacing = {Spacing}");
        return true;
    }
}
