// Rendering detail of the document model: what a layout engine needs and the writers do not write.
//
// Values keep the meaning the source gave them: a Word "multiple" line rule stays a multiple of the font's line
// height instead of becoming a 한글 percentage, 한글's seven language slots stay seven, Word's four run fonts stay
// four. The writers keep using the members of HCharFormat / HParaFormat that hold the 한글 approximations, so
// nothing here changes a written file, but for a run's character style and tracked insertion (HCharLayout.Style and
// Inserted), which the DOCX and RTF writers write (and Inserted the ODT and HWPX writers). Lengths are HWPUNIT, sizes 1/100 pt, like the rest of the model.

namespace Filee.Engines.Hwp.Hwpx;

// ───────────────────────── Characters ─────────────────────────

/// <summary>Rendering detail of a character format (see <see cref="HCharFormat.Layout"/>).</summary>
/// <param name="Slots">한글's per-language properties (fonts, 장평, 자간, 상대 크기, 글자 위치).</param>
/// <param name="WordFonts">Word's run fonts by character class.</param>
/// <param name="Scale">Word character scale (w:w) in percent: the width of every glyph, like 한글's 장평.</param>
/// <param name="LetterSpacing">Word letter spacing (w:spacing) as an absolute distance added after each character.</param>
/// <param name="Position">Word baseline shift (w:position): positive raises the text.</param>
/// <param name="FontSpace">
/// 한글 "글꼴에 어울리는 빈칸" (useFontSpace): a space is as wide as the font's own; off, it is half the font size.
/// Null where the source has no such setting (the font's own width). Off too for the half-wide spaces of WPS's documents.
/// </param>
/// <param name="Kerning">한글 "커닝" (useKerning): the font's kerning applies; null = it does (as in Word).</param>
/// <param name="RightToLeft">
/// A right-to-left run (Word w:rtl, RTF \rtlch): its spaces and other neutral characters read right to left, so the
/// words of a Latin phrase typed in it follow each other from the right, as Word shows them.
/// </param>
/// <param name="ComplexScript">Word w:cs: every character of the run takes the complex-script font and formatting.</param>
/// <param name="ComplexSize">Size of complex-script characters (Word w:szCs), 1/100 pt; null = the run's size.</param>
/// <param name="ComplexBold">Complex-script characters are bold (Word w:bCs; w:b does not reach them); null = as the run.</param>
/// <param name="ComplexItalic">Complex-script characters are italic (Word w:iCs); null = as the run.</param>
/// <param name="Symbol">
/// The font and codes a run's characters were read from (Word w:sym, text in Wingdings &amp; co.): the run holds their
/// Unicode characters in the text font, and the layout draws the codes in this font where it is installed. Only the run
/// itself has it: <see cref="Over"/> doesn't pass it on.
/// </param>
/// <param name="NamedFonts">
/// The fonts the run named itself (or through the document's own styles), one per line, set where the style template
/// fills in fonts and one of them is also a template font: such a font isn't a substitute for the backslash rule
/// (ResolvedFont.Substitute), so a run that names 맑은 고딕 draws its ₩ as Word does. Only the run itself has it.
/// </param>
/// <param name="Across">
/// In vertical text the run is set across in one character's room (Word w:eastAsianLayout w:vert, 縦中横), squeezed to
/// an em where it is wider.
/// </param>
/// <param name="Style">
/// The character style the run is in, by its name (Word w:rStyle, RTF \cs, ODF's named text style): the run's
/// formatting is already resolved, so it is only the style's name, which the DOCX and RTF writers write (with a style of
/// that name and no properties of its own). Only the run itself has it.
/// </param>
/// <param name="Inserted">
/// The run was inserted while changes were tracked, by whom and when (Word w:ins, RTF \revised, ODF text:insertion,
/// 한글 hp:insertBegin): the DOCX, RTF, ODT and HWPX writers write it as an insertion; the others write the text as it is. Only the
/// run itself has it. Deleted text is an <see cref="HDeletion"/>.
/// </param>
/// <param name="Effects">
/// The shadow, glow, reflection and other effects of a slide's text (DrawingML a:effectLst of a:rPr): the slide renderer
/// draws them and the PPTX deck writer writes them; the document writers have no use for them.
/// </param>
/// <param name="Paint">How the letters of a slide's text are filled and outlined where one colour doesn't say it; used as the effects are.</param>
internal sealed record HCharLayout(
    HLanguageSlots? Slots = null,
    HWordFonts? WordFonts = null,
    int? Scale = null,
    int? LetterSpacing = null,
    int? Position = null,
    bool? FontSpace = null,
    bool? Kerning = null,
    bool? RightToLeft = null,
    bool? ComplexScript = null,
    int? ComplexSize = null,
    bool? ComplexBold = null,
    bool? ComplexItalic = null,
    HSymbol? Symbol = null,
    string? NamedFonts = null,
    bool? Across = null,
    string? Style = null,
    HRevision? Inserted = null,
    Slides.SlideEffects? Effects = null,
    Slides.SlideTextPaint? Paint = null)
{
    /// <summary>This layout with the members it leaves open taken from <paramref name="baseline"/>.</summary>
    public HCharLayout Over(HCharLayout? baseline) => baseline is null ? this : new HCharLayout(
        Slots is null ? baseline.Slots : Slots.Over(baseline.Slots),
        WordFonts ?? baseline.WordFonts,
        Scale ?? baseline.Scale,
        LetterSpacing ?? baseline.LetterSpacing,
        Position ?? baseline.Position,
        FontSpace ?? baseline.FontSpace,
        Kerning ?? baseline.Kerning,
        RightToLeft ?? baseline.RightToLeft,
        ComplexScript ?? baseline.ComplexScript,
        ComplexSize ?? baseline.ComplexSize,
        ComplexBold ?? baseline.ComplexBold,
        ComplexItalic ?? baseline.ComplexItalic,
        Symbol,
        NamedFonts,
        Across ?? baseline.Across,
        Style,
        Inserted,
        Effects ?? baseline.Effects,
        Paint ?? baseline.Paint);

    /// <summary>Whether the run named <paramref name="family"/> itself (<see cref="NamedFonts"/>).</summary>
    public bool Named(string? family) =>
        family is not null && NamedFonts is { } names && names.Split('\n').Contains(family.Trim(), StringComparer.OrdinalIgnoreCase);
}

/// <summary>Characters of a symbol font as the document stores them (see <see cref="HCharLayout.Symbol"/>).</summary>
/// <param name="Font">The font the codes are in ("Wingdings 2").</param>
/// <param name="Codes">One code per UTF-16 character of the run's text: F020–F0FF for a symbol font (Word's w:char).</param>
internal sealed record HSymbol(string Font, string Codes);

/// <summary>한글's seven language slots (글꼴 언어): each character takes the properties of the slot its script falls into.</summary>
internal enum HLanguage
{
    Hangul,
    Latin,
    Hanja,
    Japanese,
    Other,
    Symbol,
    User,
}

/// <summary>Font and spacing of one language slot; null members are left to the style.</summary>
/// <param name="Ratio">장평: glyph width in percent.</param>
/// <param name="Spacing">자간: extra space in percent of the font size (negative = tighter).</param>
/// <param name="RelativeSize">상대 크기: size in percent of the run's font size.</param>
/// <param name="Offset">글자 위치: baseline shift in percent of the font size (negative = up).</param>
internal readonly record struct HSlotFormat(string? Font = null, int? Ratio = null, int? Spacing = null, int? RelativeSize = null, int? Offset = null)
{
    /// <summary>This slot with the members it leaves open taken from <paramref name="baseline"/>.</summary>
    public HSlotFormat Over(HSlotFormat baseline) => new(
        Font ?? baseline.Font, Ratio ?? baseline.Ratio, Spacing ?? baseline.Spacing, RelativeSize ?? baseline.RelativeSize, Offset ?? baseline.Offset);
}

/// <summary>The seven slots of a 한글 character shape.</summary>
internal sealed record HLanguageSlots(
    HSlotFormat Hangul, HSlotFormat Latin, HSlotFormat Hanja, HSlotFormat Japanese, HSlotFormat Other, HSlotFormat Symbol, HSlotFormat User)
{
    public static readonly HLanguage[] Languages = Enum.GetValues<HLanguage>();

    /// <summary>The same properties in every slot.</summary>
    public static HLanguageSlots All(HSlotFormat slot) => new(slot, slot, slot, slot, slot, slot, slot);

    public HSlotFormat this[HLanguage language] => language switch
    {
        HLanguage.Hangul => Hangul,
        HLanguage.Latin => Latin,
        HLanguage.Hanja => Hanja,
        HLanguage.Japanese => Japanese,
        HLanguage.Other => Other,
        HLanguage.Symbol => Symbol,
        _ => User,
    };

    public HLanguageSlots With(HLanguage language, HSlotFormat slot) => language switch
    {
        HLanguage.Hangul => this with { Hangul = slot },
        HLanguage.Latin => this with { Latin = slot },
        HLanguage.Hanja => this with { Hanja = slot },
        HLanguage.Japanese => this with { Japanese = slot },
        HLanguage.Other => this with { Other = slot },
        HLanguage.Symbol => this with { Symbol = slot },
        _ => this with { User = slot },
    };

    /// <summary>Every slot with the members it leaves open taken from <paramref name="baseline"/>.</summary>
    public HLanguageSlots Over(HLanguageSlots? baseline)
    {
        if (baseline is null)
            return this;
        var result = this;
        foreach (var language in Languages)
            result = result.With(language, this[language].Over(baseline[language]));
        return result;
    }
}

/// <summary>
/// Word's run fonts (w:rFonts): ASCII characters, other Latin (high ANSI), East Asian and complex-script text; the
/// hint says which font ambiguous characters (quotes, dashes) take. Theme references are resolved to names.
/// </summary>
internal sealed record HWordFonts(string? Ascii, string? HighAnsi, string? EastAsia, string? ComplexScript, string? Hint = null);

// ───────────────────────── Paragraphs ─────────────────────────

/// <summary>Rendering detail of a paragraph format (see <see cref="HParaFormat.Layout"/>).</summary>
/// <param name="LineHeight">The line rule with the source's meaning (the writers use <see cref="HParaFormat.LineSpacing"/>).</param>
/// <param name="Border">Border and background; <see cref="HParaBorder.None"/> = none, null = left to the style.</param>
/// <param name="SnapToGrid">Lines follow the section's line grid (한글 "줄 격자 사용", Word w:snapToGrid).</param>
/// <param name="FontLineHeight">한글 "글꼴에 어울리는 줄 높이": line height from the font's own metrics.</param>
/// <param name="TextAlignment">Where pictures stand on a line next to its text (Word w:textAlignment).</param>
internal sealed record HParaLayout(
    HLineHeight? LineHeight = null,
    HParaBorder? Border = null,
    HLineBreaking? Breaking = null,
    bool? SnapToGrid = null,
    bool? FontLineHeight = null,
    HTextAlignment? TextAlignment = null)
{
    /// <summary>This layout with the members it leaves open taken from <paramref name="baseline"/>.</summary>
    public HParaLayout Over(HParaLayout? baseline) => baseline is null ? this : new HParaLayout(
        LineHeight ?? baseline.LineHeight,
        Border ?? baseline.Border,
        Breaking is null ? baseline.Breaking : Breaking.Over(baseline.Breaking),
        SnapToGrid ?? baseline.SnapToGrid,
        FontLineHeight ?? baseline.FontLineHeight,
        TextAlignment ?? baseline.TextAlignment);
}

/// <summary>How the characters of a line, pictures laid out like one included, line up (Word ST_TextAlignment).</summary>
internal enum HTextAlignment
{
    /// <summary>On the baseline (Word's auto and baseline).</summary>
    Baseline,
    Top,
    Center,
    Bottom,
}

internal enum HLineHeightRule
{
    /// <summary>한글 percent of the font size (100 = the size itself; 한글's default is 160).</summary>
    Percent,

    /// <summary>Word "multiple" (w:lineRule="auto"): <c>Value</c> in 1/240 of the font's own line height (240 = single).</summary>
    Multiple,

    /// <summary>Exactly <c>Value</c> high (한글 FIXED, Word exact).</summary>
    Exact,

    /// <summary>At least <c>Value</c> high (한글 AT_LEAST, Word atLeast).</summary>
    AtLeast,

    /// <summary>한글 "여백만 지정" (BETWEEN_LINES): the line's own height plus <c>Value</c>.</summary>
    BetweenLines,
}

/// <summary>A line height rule as the source states it.</summary>
/// <param name="GridPitch">
/// Pitch of the document grid the lines snap to (Word: each line takes a whole number of grid lines), 0 = none.
/// Set by the reader where the source snaps this paragraph.
/// </param>
internal readonly record struct HLineHeight(HLineHeightRule Rule, int Value, int GridPitch = 0)
{
    /// <summary>The rule a writer-side <see cref="HLineSpacing"/> stands for, when the source gave no other.</summary>
    public static HLineHeight From(HLineSpacing spacing) => spacing.Kind switch
    {
        HLineSpacingKind.Fixed => new HLineHeight(HLineHeightRule.Exact, spacing.Value),
        HLineSpacingKind.AtLeast => new HLineHeight(HLineHeightRule.AtLeast, spacing.Value),
        _ => new HLineHeight(HLineHeightRule.Percent, spacing.Value),
    };
}

/// <summary>Border and background of a paragraph.</summary>
/// <param name="Offsets">Distance between the text and each border line.</param>
/// <param name="Connect">Consecutive paragraphs with the same border share one box (한글 "문단 테두리 연결"; Word always).</param>
/// <param name="IgnoreMargin">The box spans the column, not just the paragraph's indents (한글 "문단 여백 무시").</param>
/// <param name="Between">Line between consecutive paragraphs of one box (Word w:between); null = none.</param>
internal sealed record HParaBorder(HBorders Borders, string? Fill, HInsets Offsets, bool Connect = false, bool IgnoreMargin = false, HBorder? Between = null)
{
    public static readonly HParaBorder None = new(HBorders.Empty, null, default);

    public bool IsVisible => Fill is not null || Between is { Style: not HBorderStyle.None } ||
                             new[] { Borders.Left, Borders.Right, Borders.Top, Borders.Bottom }.Any(b => b.Style != HBorderStyle.None);
}

/// <summary>Where lines may break and how they are fitted. Null members are left to the style (or the default rules).</summary>
/// <param name="Latin">Latin words: kept whole (어절), hyphenated or broken anywhere (한글 breakLatinWord, Word w:wordWrap).</param>
/// <param name="NonLatin">
/// Korean words: kept whole (어절) or broken at any syllable (글자) (한글 breakNonLatinWord, whose BREAK_WORD is 어절 and
/// KEEP_WORD 글자); or Word's: Korean words kept whole, Chinese and Japanese broken between any two characters.
/// </param>
/// <param name="LineWrap">한글 lineWrap: wrap, squeeze the line, or keep it on one line.</param>
/// <param name="Kinsoku">East Asian line start / end rules apply (Word w:kinsoku; 한글 applies its 금칙 characters).</param>
/// <param name="OverflowPunctuation">Punctuation may hang past the line end (Word w:overflowPunct).</param>
/// <param name="CompressPunctuation">Punctuation at the line start is compressed (Word w:topLinePunct).</param>
/// <param name="AutoSpaceLatin">Space between East Asian and Latin text (한글 autoSpacing eAsianEng, Word w:autoSpaceDE).</param>
/// <param name="AutoSpaceDigits">Space between East Asian text and digits (한글 eAsianNum, Word w:autoSpaceDN).</param>
/// <param name="Condense">한글 "최소 공백": how far spaces may shrink to fit a line, in percent.</param>
/// <param name="SpreadEastAsian">
/// Justified lines spread their room between Chinese and Japanese characters too, not only over the spaces (Word's East
/// Asian justification); null or false: over the spaces only, as 한글 justifies.
/// </param>
internal sealed record HLineBreaking(
    HLatinBreak? Latin = null,
    HNonLatinBreak? NonLatin = null,
    HLineWrap? LineWrap = null,
    bool? Kinsoku = null,
    bool? OverflowPunctuation = null,
    bool? CompressPunctuation = null,
    bool? AutoSpaceLatin = null,
    bool? AutoSpaceDigits = null,
    int? Condense = null,
    bool? SpreadEastAsian = null)
{
    /// <summary>These settings with the members they leave open taken from <paramref name="baseline"/>.</summary>
    public HLineBreaking Over(HLineBreaking? baseline) => baseline is null ? this : new HLineBreaking(
        Latin ?? baseline.Latin, NonLatin ?? baseline.NonLatin, LineWrap ?? baseline.LineWrap, Kinsoku ?? baseline.Kinsoku,
        OverflowPunctuation ?? baseline.OverflowPunctuation, CompressPunctuation ?? baseline.CompressPunctuation,
        AutoSpaceLatin ?? baseline.AutoSpaceLatin, AutoSpaceDigits ?? baseline.AutoSpaceDigits, Condense ?? baseline.Condense,
        SpreadEastAsian ?? baseline.SpreadEastAsian);
}

internal enum HLatinBreak
{
    KeepWord,
    Hyphenation,
    BreakWord,
}

internal enum HNonLatinBreak
{
    /// <summary>한글 어절: Korean, Chinese and Japanese text breaks only between words (at spaces).</summary>
    KeepWord,

    /// <summary>한글 글자: a break between any two characters.</summary>
    BreakWord,

    /// <summary>
    /// Word's (and the other formats' that aren't 한글's): Korean words are kept whole, Chinese and Japanese text breaks
    /// between any two characters, by the East Asian rules.
    /// </summary>
    KeepKoreanWord,
}

internal enum HLineWrap
{
    Break,
    Squeeze,
    Keep,
}

/// <summary>Custom East Asian line breaking characters for a language (Word w:noLineBreaksBefore / After).</summary>
/// <param name="Language">Language tag ("ja-JP", "zh-CN" ...); null = every language.</param>
/// <param name="NotAtLineStart">Characters that may not start a line.</param>
/// <param name="NotAtLineEnd">Characters that may not end a line.</param>
internal sealed record HKinsoku(string? Language, string? NotAtLineStart, string? NotAtLineEnd);

/// <summary>
/// Line layout stored in the file (HWPX hp:linesegarray), one segment per line part. A paragraph that a table splits
/// in the model keeps the array on its first part, with text positions counted over the whole stored paragraph.
/// </summary>
/// <param name="Estimated">The values were estimated by Filee, not laid out by 한글, so they must not be trusted.</param>
/// <param name="Starts">
/// Where each segment starts in the paragraph's text as the layout engine counts it (Typesetting/ParagraphText.cs: one
/// character per text character, tab and line break, none for objects, notes, fields and bookmarks), converted from
/// 한글's text positions, in which every object and control takes eight. Null when they can't be: the paragraph was
/// split by a table, or a position falls inside something the model doesn't keep.
/// </param>
internal sealed record HLineLayout(IReadOnlyList<HLineSegment> Segments, bool Estimated, IReadOnlyList<int>? Starts = null);

/// <summary>One stored line (all lengths HWPUNIT).</summary>
/// <param name="TextPosition">First character of the line in the paragraph's text.</param>
/// <param name="VerticalPosition">Top of the line from the top of the paragraph list (column, cell, ...).</param>
/// <param name="VerticalSize">Height of the line including its line spacing share.</param>
/// <param name="TextHeight">Height of the text itself.</param>
/// <param name="Baseline">Distance from the top of the line to its baseline.</param>
/// <param name="Spacing">Space after the line (line spacing).</param>
/// <param name="HorizontalPosition">Start of the line part from the column edge.</param>
/// <param name="HorizontalSize">Width of the line part.</param>
/// <param name="Flags">한글's line flags (first line of a page or column, empty segment, ...).</param>
internal readonly record struct HLineSegment(
    int TextPosition, int VerticalPosition, int VerticalSize, int TextHeight, int Baseline, int Spacing,
    int HorizontalPosition, int HorizontalSize, int Flags);

// ───────────────────────── Sections ─────────────────────────

internal enum HGridKind
{
    None,

    /// <summary>Lines snap to the line pitch.</summary>
    Lines,

    /// <summary>Lines snap to the line pitch and characters to the character pitch.</summary>
    LinesAndChars,

    /// <summary>Characters snap to the character pitch (Word snapToChars).</summary>
    SnapToChars,
}

/// <summary>A page grid.</summary>
/// <param name="LinePitch">Distance between grid lines (Word linePitch, 한글 lineGrid); 0 = none.</param>
/// <param name="CharPitch">Character pitch (한글 charGrid); 0 = none or derived from the font (Word).</param>
/// <param name="CharSpace">Word w:charSpace as stored: extra character pitch in 1/4096 pt over the default font size.</param>
internal sealed record HDocumentGrid(HGridKind Kind, int LinePitch, int CharPitch = 0, int CharSpace = 0);

internal enum HMasterPageKind
{
    Both,
    Even,
    Odd,

    /// <summary>The last page of the section.</summary>
    LastPage,

    /// <summary>The page <see cref="HMasterPage.PageNumber"/>.</summary>
    OptionalPage,
}

/// <summary>A 한글 master page (바탕쪽): paragraphs and objects drawn on every page it applies to.</summary>
internal sealed class HMasterPage(HMasterPageKind kind)
{
    public HMasterPageKind Kind { get; } = kind;

    /// <summary>Page of an <see cref="HMasterPageKind.OptionalPage"/> master page.</summary>
    public int PageNumber { get; set; }

    /// <summary>한글 "겹치기": drawn together with the other master pages of the section.</summary>
    public bool Duplicate { get; set; }

    /// <summary>한글 "앞으로 보내기": drawn in front of the body text.</summary>
    public bool Front { get; set; }

    public List<HBlock> Blocks { get; } = [];
}

// ───────────────────────── Tables and objects ─────────────────────────

/// <summary>How a table splits at the end of a page (OWPML hp:tbl pageBreak).</summary>
internal enum HTablePageBreak
{
    /// <summary>나누지 않음: the table moves to the next page whole.</summary>
    None,

    /// <summary>나눔: the table splits, inside rows too.</summary>
    Table,

    /// <summary>셀 단위로 나눔: the table splits between rows only.</summary>
    Cell,
}

/// <summary>Parts of a picture cut away at each edge, as fractions (0..1) of the source picture.</summary>
internal readonly record struct HCrop(double Left, double Top, double Right, double Bottom)
{
    public bool IsEmpty => Left == 0 && Top == 0 && Right == 0 && Bottom == 0;
}

/// <summary>
/// Rotation and mirroring of an object about its centre. <c>Rotation</c> is in degrees as the source stores it
/// (DrawingML measures clockwise; 한글's rotationInfo angle is kept as written).
/// </summary>
internal sealed record HTransform(double Rotation = 0, bool FlipHorizontal = false, bool FlipVertical = false)
{
    public bool IsIdentity => Rotation == 0 && !FlipHorizontal && !FlipVertical;
}

/// <summary>
/// WordArt text (VML v:textpath, DrawingML text warps): the text box's paragraphs drawn turned with the box and see-through.
/// </summary>
/// <param name="Fit">
/// The text is stretched to fill the box (VML fitshape, a DrawingML warp other than textNoShape): its lines' width across,
/// their height down, whatever its font size.
/// </param>
/// <param name="Opacity">Of the text's fill, 0 (invisible) to 1.</param>
internal sealed record HTextArt(bool Fit, double Opacity = 1)
{
    /// <summary>
    /// The text is a drawing of its own (한글 글맵시): it is what its glyphs draw that fills the box, not the lines they
    /// stand on, with the members below.
    /// </summary>
    public bool Ink { get; init; }

    /// <summary>The shape the text is bent into; null = the box.</summary>
    public HTextWarp? Warp { get; init; }

    /// <summary>The colours over the whole text; null = the text's own colour.</summary>
    public HGradient? Gradient { get; init; }

    /// <summary>Only its outline is drawn.</summary>
    public bool Hollow { get; init; }

    /// <summary>The line around each character.</summary>
    public HBorder Line { get; init; } = HBorder.None;

    public HTextShadow? Shadow { get; init; }
}

/// <summary>
/// A shape text is bent into (Typesetting/TextWarp.cs has their curves), as one of each kind that differ only in being
/// mirrored.
/// </summary>
/// <param name="Amount">
/// How far: the share of the height (of the width for <see cref="HTextWarpKind.Trapezoid"/>) the kind's edge is away from
/// the box's, 0 to 1.
/// </param>
internal sealed record HTextWarp(HTextWarpKind Kind, double Amount, bool FlipHorizontal = false, bool FlipVertical = false);

/// <summary>What the text's top and bottom edges do, without mirroring.</summary>
internal enum HTextWarpKind
{
    /// <summary>The bottom rises to <c>Amount</c> at the right end; the top is straight.</summary>
    Taper,

    /// <summary>Both edges come together towards the right.</summary>
    Reduce,

    /// <summary>The top is narrower than the bottom by <c>Amount</c> at each side.</summary>
    Trapezoid,

    /// <summary>The top goes down in a V in the middle.</summary>
    Notch,

    /// <summary>Both edges rise to the middle and fall again, straight.</summary>
    Chevron,

    /// <summary>Both edges come together in the middle, straight.</summary>
    BowTie,

    /// <summary>Both edges come together at the ends, straight.</summary>
    Hexagon,

    /// <summary>Both edges down, then up.</summary>
    Wave,

    /// <summary>Both edges up in the middle.</summary>
    Hill,

    /// <summary>The top sinks in the middle, curved.</summary>
    SunkenTop,

    /// <summary>Both edges come together in the middle, curved.</summary>
    Deflate,

    /// <summary>Both edges come together at the ends, curved.</summary>
    Inflate,

    /// <summary>The top is round, high in the middle.</summary>
    RoundTop,

    /// <summary>Low at the left end and as high as the box at the right one, <c>Amount</c> from it halfway.</summary>
    Grow,

    /// <summary>A part of a ring open to the top, its lower edge much shorter.</summary>
    Fan,

    /// <summary>A part of a ring open to the top, its edges nearly as long.</summary>
    Bowl,

    /// <summary>Along the upper half of an ellipse, in a band <c>Amount</c> of its radius wide.</summary>
    Arch,
}

/// <summary>A shadow of text: its colour and how far it is, in percent of the text's width and height.</summary>
/// <param name="Joined">The shadow is joined to the text (한글's 연속), not a copy at its place.</param>
internal sealed record HTextShadow(string Color, double X, double Y, bool Joined = false);

/// <summary>
/// Colour changes of a picture, applied to each channel (0..1) as <c>(c - 0.5) × Contrast + 0.5 + Brightness</c>
/// (Word's washout: contrast 0.3, brightness 0.35), after grey scale and before black and white.
/// </summary>
/// <param name="BlackAndWhite">Each pixel black or white about this threshold (0..1); null = not.</param>
/// <param name="Opacity">0 (invisible) to 1.</param>
internal sealed record HPictureEffects(double Contrast = 1, double Brightness = 0, bool Grayscale = false, double? BlackAndWhite = null, double Opacity = 1)
{
    public bool IsEmpty => Contrast == 1 && Brightness == 0 && !Grayscale && BlackAndWhite is null && Opacity >= 1;
}

internal readonly record struct HPoint(int X, int Y);

/// <summary>
/// Outline of a polygon, curve or arc in the object's own coordinates, which span <c>Width</c> × <c>Height</c>
/// (한글 orgSz); the object is drawn scaled to its displayed size.
/// </summary>
/// <param name="Points">Polygon corners in order (한글 hc:pt).</param>
/// <param name="Segments">Curve segments as 한글 stores them (hp:seg): each a straight or curved piece from start to end.</param>
/// <param name="Arc">Arc of an ellipse (한글 hp:arc).</param>
/// <param name="Path">A path of straight and Bézier pieces (<see cref="HShapeKind.Path"/>).</param>
/// <param name="Connector">
/// <c>Path</c> is a connector's (DrawingML's, ODF's draw:connector, 한글's hp:connectLine), for writers that have connectors
/// or can name its preset again; null for others.
/// </param>
internal sealed record HGeometry(int Width, int Height, IReadOnlyList<HPoint>? Points = null, IReadOnlyList<HCurveSegment>? Segments = null, HArc? Arc = null,
    HPath? Path = null, HConnector? Connector = null);

/// <summary>
/// A path from <c>Start</c> through its segments, mirroring already applied: what a bent or curved connector or a
/// free-form line or shape draws. Its points may lie outside the box (a connector's bend can).
/// </summary>
/// <param name="Closed">
/// The path goes back to its start and is filled with the shape's fill (a closed free-form); else it is an open line
/// with ends for arrowheads.
/// </param>
internal sealed record HPath(HPoint Start, IReadOnlyList<HPathSegment> Segments, bool Closed = false)
{
    /// <summary>
    /// The contours after the first, of a shape with holes or several parts (each a path without further contours of its
    /// own); null for one contour. Start, Segments and Closed are the first contour's.
    /// </summary>
    public IReadOnlyList<HPath>? More { get; init; }

    /// <summary>
    /// The fill covers everything the contours wind around (ODF svg:fill-rule="nonzero"); else, as DrawingML, Word and ODF
    /// fill, what lies inside an odd number of them (a contour in another is a hole).
    /// </summary>
    public bool NonZero { get; init; }

    /// <summary>The first contour and those after it.</summary>
    public IEnumerable<HPath> Contours => More is null ? [this] : More.Prepend(this);

    /// <summary>
    /// The path has an inside for the shape's fill: a contour of it is closed. Such a shape has no ends for arrowheads.
    /// </summary>
    public bool Filled => Closed || More is not null && More.Any(c => c.Closed);

    /// <summary>The point the path ends at.</summary>
    public HPoint End => Segments.Count > 0 ? Segments[^1].End : Start;

    /// <summary>Some piece is a curve.</summary>
    public bool Curved => Segments.Any(s => s.Curved);
}

/// <summary>A straight piece to <c>End</c>, or with both controls a cubic Bézier through them to <c>End</c>.</summary>
internal readonly record struct HPathSegment(HPoint End, HPoint? Control1 = null, HPoint? Control2 = null)
{
    public bool Curved => Control1 is not null && Control2 is not null;
}

/// <summary>
/// A connector: the DrawingML preset that draws it (bentConnector2..5, curvedConnector2..5, ECMA-376 Part 1 §20.1.10.56)
/// with its adjust values (a:avLst "val" guides, 1/100000 of the box) and the mirroring the path was drawn with (a:xfrm
/// flipH / flipV), which DOCX writes back as a:prstGeom so the shape stays a connector. Without a preset
/// (<c>Preset</c> null) its route is one no preset draws (OpenPaths.AsConnector).
/// </summary>
internal sealed record HConnector(string? Preset, IReadOnlyList<HAdjustValue> Adjust, bool FlipHorizontal, bool FlipVertical);

/// <summary>An adjust value of a preset shape: a:gd name (adj1 ...) and its "val" number.</summary>
internal readonly record struct HAdjustValue(string Name, long Value);

/// <summary>A piece of a 한글 curve; <c>Curve</c> is false for a straight piece (seg type LINE).</summary>
internal readonly record struct HCurveSegment(bool Curve, HPoint Start, HPoint End);

/// <summary>Arc of the ellipse around <c>Center</c> with axis end points <c>Axis1</c> and <c>Axis2</c> (한글 hp:arc).</summary>
internal readonly record struct HArc(HArcKind Kind, HPoint Center, HPoint Axis1, HPoint Axis2);

internal enum HArcKind
{
    /// <summary>The open arc.</summary>
    Normal,

    /// <summary>Closed through the centre.</summary>
    Pie,

    /// <summary>Closed by a straight line between the ends.</summary>
    Chord,
}

// ───────────────────────── Vertical text ─────────────────────────

/// <summary>How the text of a table cell or text box runs (VerticalText draws it). Read for layout only.</summary>
internal enum HTextFlow
{
    Horizontal,

    /// <summary>
    /// East Asian vertical writing: top to bottom, the next line to the left, CJK characters upright and other text
    /// turned 90° clockwise (Word tbRl, 한글 세로쓰기, DrawingML eaVert, VML layout-flow vertical).
    /// </summary>
    Vertical,

    /// <summary>Turned 90° clockwise, every character with it (DrawingML vert).</summary>
    Down,

    /// <summary>Turned 270°: bottom to top, the next line to the right (Word btLr, DrawingML vert270).</summary>
    Up,

    /// <summary>Every character upright, one below the other (DrawingML wordArtVert, 한글 영문 세움).</summary>
    Stacked,
}

// ───────────────────────── What the renderer can't draw ─────────────────────────

/// <summary>
/// A kind of thing in a document that the reader met and Filee's renderer draws only approximately or not at all; the
/// order is the order the renderer's note names them in (left out first).
/// </summary>
internal enum HLeftOutKind
{
    /// <summary>A chart (DOCX c:chart, HWPX hp:chart): nothing of it is drawn.</summary>
    Chart,

    /// <summary>SmartArt (DOCX dgm:relIds) without the drawing Word saves with it: nothing of it is drawn.</summary>
    SmartArt,

    /// <summary>An embedded (OLE or ODF) object without a saved picture to draw.</summary>
    ObjectLeftOut,

    /// <summary>
    /// A form control the reader doesn't draw (ODT draw:control, a DOCX ActiveX control without a picture, an HWP control
    /// of a kind that isn't known).
    /// </summary>
    FormControl,

    /// <summary>A video (HWPX hp:video, an HWP video object).</summary>
    Video,

    /// <summary>An embedded object drawn from the picture its program saved with it (an OLE preview, an ODF replacement).</summary>
    ObjectPictured,

    /// <summary>A form control drawn from the picture its program saved with it (a DOCX ActiveX control's picture).</summary>
    FormControlPictured,

    /// <summary>An ODF formula object written as its formula text.</summary>
    FormulaAsText,

    /// <summary>
    /// Vertical text the renderer sets horizontally (a section written top to bottom, a header or note, ODT writing
    /// modes); vertical cells and text boxes are drawn (HTextFlow). Not counted.
    /// </summary>
    VerticalText,

    /// <summary>A chart Filee doesn't draw, drawn from the picture its program saved with it (an ODF chart's replacement).</summary>
    ChartPictured,

    /// <summary>A 한글 글맵시 whose text runs along a shape (a wave, an arch ...), drawn straight in its box. Not counted.</summary>
    TextArtShape,
}

/// <summary>
/// How many of each <see cref="HLeftOutKind"/> a reader met, so the renderer can say what it left out without looking
/// through the file again (see <see cref="HDocument.LeftOut"/>).
/// </summary>
internal sealed class HLeftOut
{
    private readonly Dictionary<HLeftOutKind, int> _counts = [];

    /// <summary>
    /// While set, nothing is counted: a part read again for another place that shows it (a DOCX header shared by
    /// several sections) was counted the first time.
    /// </summary>
    public bool Muted { get; set; }

    public void Add(HLeftOutKind kind, int count = 1)
    {
        if (!Muted)
            _counts[kind] = _counts.GetValueOrDefault(kind) + count;
    }

    public int this[HLeftOutKind kind] => _counts.GetValueOrDefault(kind);

    public bool IsEmpty => _counts.Count == 0;

    /// <summary>Each kind met, with its count, in the enum's order.</summary>
    public IEnumerable<(HLeftOutKind Kind, int Count)> Kinds =>
        _counts.OrderBy(pair => pair.Key).Select(pair => (pair.Key, pair.Value));
}
