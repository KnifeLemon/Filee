// DOCX formatting: styles (with basedOn inheritance), document defaults, theme fonts and list numbering,
// resolved to the same property bags as direct formatting so each paragraph and run gets one merged format.

using System.Globalization;
using System.Xml.Linq;

namespace Filee.Engines.Hwp.Hwpx.Docx;

internal sealed partial class DocxReader
{
    /// <summary>
    /// 한글 line spacing is a percentage of the font size, Word's "multiple" of the font's natural line height
    /// (about 1.3 em for the fonts Korean documents use). Word "single" therefore corresponds to about 130%.
    /// </summary>
    private const double WordLineToHwpPercent = 130;

    /// <summary>
    /// Word's single line height (ascent, descent and line gap, percent of the font size) of the common Latin fonts, whose
    /// lines are lower than 130%: a page of Calibri came out 6% too tall (#510). Their metric-compatible substitutes
    /// (Carlito, Caladea, Liberation) have the same heights. Other fonts keep <see cref="WordLineToHwpPercent"/>.
    /// </summary>
    private static readonly Dictionary<string, double> SingleLineHeights = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Aptos"] = 122.1,
        ["Aptos Display"] = 122.1,
        ["Arial"] = 115,
        ["Book Antiqua"] = 124.3,
        ["Calibri"] = 122.1,
        ["Calibri Light"] = 122.1,
        ["Cambria"] = 117.2,
        ["Candara"] = 122.1,
        ["Caladea"] = 117.2,
        ["Carlito"] = 122.1,
        ["Century Gothic"] = 122.6,
        ["Consolas"] = 117.1,
        ["Constantia"] = 122.1,
        ["Corbel"] = 122.1,
        ["Courier New"] = 113.3,
        ["Garamond"] = 112.5,
        ["Georgia"] = 113.6,
        ["Liberation Mono"] = 113.3,
        ["Liberation Sans"] = 115,
        ["Liberation Serif"] = 115,
        ["Tahoma"] = 120.7,
        ["Times New Roman"] = 115,
        ["Trebuchet MS"] = 116.1,
        ["Verdana"] = 121.5,
    };

    // ───────────────────────── Property bags ─────────────────────────

    /// <summary>Paragraph properties; later layers (style → numbering → direct) override earlier ones.</summary>
    private sealed class ParaProps
    {
        public string? Jc;
        public int? Left, Right, FirstLine, Hanging, Before, After, Line;

        /// <summary>
        /// w:beforeAutospacing / w:afterAutospacing: the space is HTML's automatic one (see AutoSpace), not Before / After;
        /// false once a layer gives its own space without it.
        /// </summary>
        public bool? BeforeAuto, AfterAuto;

        /// <summary>
        /// Indents in hundredths of a character (w:leftChars ...), which Chinese and Japanese documents use. A
        /// non-zero value wins over the twips one; "0" means the twips value counts again.
        /// </summary>
        public int? LeftChars, RightChars, FirstLineChars, HangingChars;

        public string? LineRule;

        /// <summary>How the characters of a line line up (w:textAlignment).</summary>
        public string? TextAlignment;
        public bool? KeepNext, KeepLines, PageBreakBefore, WidowControl, SnapToGrid;

        /// <summary>w:contextualSpacing: no space between neighbouring paragraphs of the same style (Word's list styles).</summary>
        public bool? ContextualSpacing;

        /// <summary>Style the paragraph uses (set when the paragraph is resolved, not read from w:pPr).</summary>
        public string? StyleId;
        public int? OutlineLevel;
        public string? NumId;
        public int? Ilvl;
        public List<(int Position, string Kind, string Leader)> Tabs = [];
        public XElement? BorderLeft, BorderRight, BorderTop, BorderBottom, BorderBetween;

        /// <summary>Paragraph border edges (w:pBdr: top, left, bottom, right, between) with their distance to the text in points.</summary>
        public Dictionary<string, (HBorder Border, int Space)> Borders = [];

        /// <summary>Paragraph background (w:shd); null = none.</summary>
        public string? Shading;

        /// <summary>East Asian typography switches (w:kinsoku, w:wordWrap, w:overflowPunct, w:topLinePunct, w:autoSpaceDE / DN).</summary>
        public bool? Kinsoku, WordWrap, OverflowPunct, TopLinePunct, AutoSpaceDE, AutoSpaceDN;

        /// <summary>
        /// w:bidi: a right-to-left paragraph. Its w:ind left / right and w:jc left / right then name the start (right) and
        /// the end (left) side, as w:ind start / end and w:jc start / end always do.
        /// </summary>
        public bool? Bidi;

        public ParaProps Clone()
        {
            var copy = (ParaProps)MemberwiseClone();
            copy.Tabs = [.. Tabs];
            copy.Borders = new Dictionary<string, (HBorder, int)>(Borders);
            return copy;
        }

        public void Apply(XElement? pPr)
        {
            if (pPr is null)
                return;
            if (pPr.Element(W + "jc") is { } jc)
                Jc = Val(jc);
            if (pPr.Element(W + "ind") is { } ind)
            {
                Left = Twips(ind, "left") ?? Twips(ind, "start") ?? Left;
                Right = Twips(ind, "right") ?? Twips(ind, "end") ?? Right;
                if (Twips(ind, "hanging") is { } hanging)
                    (Hanging, FirstLine, FirstLineChars) = (hanging, null, null);
                if (Twips(ind, "firstLine") is { } firstLine)
                    (FirstLine, Hanging, HangingChars) = (firstLine, null, null);

                if ((Twips(ind, "leftChars") ?? Twips(ind, "startChars")) is { } leftChars)
                    LeftChars = leftChars != 0 ? leftChars : null;
                if ((Twips(ind, "rightChars") ?? Twips(ind, "endChars")) is { } rightChars)
                    RightChars = rightChars != 0 ? rightChars : null;
                if (Twips(ind, "hangingChars") is { } hangingChars)
                {
                    HangingChars = hangingChars != 0 ? hangingChars : null;
                    if (hangingChars != 0)
                        (FirstLine, FirstLineChars) = (null, null);
                }
                if (Twips(ind, "firstLineChars") is { } firstLineChars)
                {
                    FirstLineChars = firstLineChars != 0 ? firstLineChars : null;
                    if (firstLineChars != 0)
                        (Hanging, HangingChars) = (null, null);
                }
            }
            if (pPr.Element(W + "spacing") is { } spacing)
            {
                Before = Twips(spacing, "before") ?? Before;
                After = Twips(spacing, "after") ?? After;
                BeforeAuto = Bool(spacing, "beforeAutospacing") ?? (Attr(spacing, "before") is not null ? false : BeforeAuto);
                AfterAuto = Bool(spacing, "afterAutospacing") ?? (Attr(spacing, "after") is not null ? false : AfterAuto);
                if (Twips(spacing, "line") is { } line)
                    (Line, LineRule) = (line, Attr(spacing, "lineRule") ?? "auto");
            }
            ContextualSpacing = Toggle(pPr, "contextualSpacing") ?? ContextualSpacing;
            KeepNext = Toggle(pPr, "keepNext") ?? KeepNext;
            KeepLines = Toggle(pPr, "keepLines") ?? KeepLines;
            PageBreakBefore = Toggle(pPr, "pageBreakBefore") ?? PageBreakBefore;
            WidowControl = Toggle(pPr, "widowControl") ?? WidowControl;
            if (pPr.Element(W + "pBdr") is { } borders)
            {
                BorderLeft = borders.Element(W + "left") ?? BorderLeft;
                BorderRight = borders.Element(W + "right") ?? BorderRight;
                BorderTop = borders.Element(W + "top") ?? BorderTop;
                BorderBottom = borders.Element(W + "bottom") ?? BorderBottom;
                BorderBetween = borders.Element(W + "between") ?? BorderBetween;
            }
            SnapToGrid = Toggle(pPr, "snapToGrid") ?? SnapToGrid;
            TextAlignment = Val(pPr.Element(W + "textAlignment")) ?? TextAlignment;
            Kinsoku = Toggle(pPr, "kinsoku") ?? Kinsoku;
            WordWrap = Toggle(pPr, "wordWrap") ?? WordWrap;
            OverflowPunct = Toggle(pPr, "overflowPunct") ?? OverflowPunct;
            TopLinePunct = Toggle(pPr, "topLinePunct") ?? TopLinePunct;
            AutoSpaceDE = Toggle(pPr, "autoSpaceDE") ?? AutoSpaceDE;
            AutoSpaceDN = Toggle(pPr, "autoSpaceDN") ?? AutoSpaceDN;
            Bidi = Toggle(pPr, "bidi") ?? Bidi;
            foreach (var edge in pPr.Element(W + "pBdr")?.Elements() ?? [])
            {
                var side = edge.Name.LocalName switch
                {
                    "start" => "left",
                    "end" => "right",
                    var other => other,
                };
                Borders[side] = (Border(edge), Twips(edge, "space") ?? 0);
            }
            if (pPr.Element(W + "shd") is { } shd)
                Shading = ShadingColor(shd);
            if (pPr.Element(W + "outlineLvl") is { } outline && int.TryParse(Val(outline), out var level))
                OutlineLevel = level;
            if (pPr.Element(W + "numPr") is { } numPr)
            {
                if (numPr.Element(W + "numId") is { } numId)
                    NumId = Val(numId);
                if (numPr.Element(W + "ilvl") is { } ilvl && int.TryParse(Val(ilvl), out var ilvlValue))
                    Ilvl = ilvlValue;
            }
            if (pPr.Element(W + "tabs") is { } tabs)
            {
                foreach (var tab in tabs.Elements(W + "tab"))
                {
                    var position = Twips(tab, "pos") ?? 0;
                    Tabs.RemoveAll(t => t.Position == position);
                    if (Val(tab) is { } kind and not "clear")
                        Tabs.Add((position, kind, Attr(tab, "leader") ?? "none"));
                }
                Tabs.Sort((a, b) => a.Position.CompareTo(b.Position));
            }
        }
    }

    /// <summary>Run (character) properties.</summary>
    private sealed class RunProps
    {
        public bool? Bold, Italic, Underline, Strike, Hidden;
        public string? VertAlign, Color, Highlight, Shade, Ascii, EastAsia, AsciiTheme, EastAsiaTheme;
        public int? Size, Spacing;

        /// <summary>The four Word fonts one by one (Ascii above falls back to hAnsi for the writers) and the hint.</summary>
        public string? AsciiOnly, AsciiOnlyTheme, HighAnsi, HighAnsiTheme, ComplexScript, ComplexScriptTheme, Hint;

        /// <summary>w:w (percent) and w:position (half points).</summary>
        public int? Scale, Position;

        /// <summary>w:rtl (a right-to-left run) and w:cs (complex-script formatting for every character).</summary>
        public bool? RightToLeft, ComplexScriptRun;

        /// <summary>Complex-script formatting: w:bCs, w:iCs and w:szCs (half points).</summary>
        public bool? BoldCs, ItalicCs;
        public int? SizeCs;

        /// <summary>w:eastAsianLayout w:vert: set across in vertical text (縦中横).</summary>
        public bool? Across;

        public RunProps Clone() => (RunProps)MemberwiseClone();

        public void Apply(XElement? rPr)
        {
            if (rPr is null)
                return;
            Bold = Toggle(rPr, "b") ?? Bold;
            Italic = Toggle(rPr, "i") ?? Italic;
            Strike = Toggle(rPr, "strike") ?? Toggle(rPr, "dstrike") ?? Strike;
            Hidden = Toggle(rPr, "vanish") ?? Hidden;
            if (rPr.Element(W + "u") is { } u)
                Underline = Val(u) is not ("none" or null);
            if (rPr.Element(W + "vertAlign") is { } vertAlign)
                VertAlign = Val(vertAlign);
            if (rPr.Element(W + "color") is { } color)
                Color = Val(color) is { Length: 6 } hex ? "#" + hex.ToUpperInvariant() : null;
            if (rPr.Element(W + "highlight") is { } highlight)
                Highlight = HighlightColor(Val(highlight));
            if (rPr.Element(W + "shd") is { } shd)
                Shade = ShadingColor(shd);
            if (rPr.Element(W + "sz") is { } sz && int.TryParse(Val(sz), out var halfPoints))
                Size = halfPoints;
            if (rPr.Element(W + "szCs") is { } szCs && int.TryParse(Val(szCs), out var complexHalfPoints))
                SizeCs = complexHalfPoints;
            BoldCs = Toggle(rPr, "bCs") ?? BoldCs;
            ItalicCs = Toggle(rPr, "iCs") ?? ItalicCs;
            RightToLeft = Toggle(rPr, "rtl") ?? RightToLeft;
            ComplexScriptRun = Toggle(rPr, "cs") ?? ComplexScriptRun;
            if (Attr(rPr.Element(W + "eastAsianLayout"), "vert") is { } across)
                Across = across is "1" or "true" or "on";
            if (rPr.Element(W + "spacing") is { } spacing && int.TryParse(Val(spacing), out var twips))
                Spacing = twips;
            if (rPr.Element(W + "w") is { } scale && int.TryParse(Val(scale), out var percent))
                Scale = percent;
            if (rPr.Element(W + "position") is { } position && int.TryParse(Val(position), out var shift))
                Position = shift;
            if (rPr.Element(W + "rFonts") is { } fonts)
            {
                if (Attr(fonts, "ascii") is { } asciiOnly)
                    (AsciiOnly, AsciiOnlyTheme) = (asciiOnly, null);
                if (Attr(fonts, "asciiTheme") is { } asciiOnlyTheme)
                    AsciiOnlyTheme = asciiOnlyTheme;
                if (Attr(fonts, "hAnsi") is { } highAnsi)
                    (HighAnsi, HighAnsiTheme) = (highAnsi, null);
                if (Attr(fonts, "hAnsiTheme") is { } highAnsiTheme)
                    HighAnsiTheme = highAnsiTheme;
                if (Attr(fonts, "cs") is { } complex)
                    (ComplexScript, ComplexScriptTheme) = (complex, null);
                if (Attr(fonts, "cstheme") is { } complexTheme)
                    ComplexScriptTheme = complexTheme;
                Hint = Attr(fonts, "hint") ?? Hint;

                // A theme reference wins over an explicit name in Word, so a later explicit name clears it.
                if ((Attr(fonts, "ascii") ?? Attr(fonts, "hAnsi")) is { } ascii)
                    (Ascii, AsciiTheme) = (ascii, null);
                if ((Attr(fonts, "asciiTheme") ?? Attr(fonts, "hAnsiTheme")) is { } asciiTheme)
                    AsciiTheme = asciiTheme;
                if (Attr(fonts, "eastAsia") is { } eastAsia)
                    (EastAsia, EastAsiaTheme) = (eastAsia, null);
                if (Attr(fonts, "eastAsiaTheme") is { } eastAsiaTheme)
                    EastAsiaTheme = eastAsiaTheme;
            }
        }
    }

    private sealed class Style
    {
        public required string Id;
        public required string Type;
        public string? Name, BasedOn;
        public XElement? PPr, RPr, TblPr, TcPr;
        public List<XElement> TableConditions = [];
    }

    private sealed class NumberingLevel
    {
        public int Start = 1;
        public string Format = "decimal";
        public string Text = "%1.";
        public string? Suffix, Jc;
        public XElement? PPr, RPr;

        /// <summary>The level's w:rPr without its fonts (a bullet keeps the text's: its character is mapped to Unicode).</summary>
        public XElement? RPrWithoutFonts;
    }

    // ───────────────────────── Loading ─────────────────────────

    private readonly Dictionary<string, Style> _styles = [];
    private readonly Dictionary<string, (ParaProps Para, RunProps Run)> _resolvedStyles = [];
    private readonly Dictionary<string, NumberingLevel[]> _numberingLevels = [];
    private readonly Dictionary<string, HNumbering> _numberings = [];
    private readonly ParaProps _defaultPara = new();
    private readonly RunProps _defaultRun = new();
    private string? _defaultParagraphStyle;
    private string? _defaultTableStyle;
    private (string? Latin, string? EastAsian) _minorFont, _majorFont;
    private string? _minorComplexFont, _majorComplexFont;

    /// <summary>
    /// Word draws text whose styles and document defaults name no font in Times New Roman (Latin and complex script
    /// characters); East Asian text keeps the font of its language.
    /// </summary>
    private void DefaultFonts()
    {
        var run = _defaultRun;
        if (run.Ascii is not null || run.AsciiTheme is not null || run.AsciiOnly is not null || run.AsciiOnlyTheme is not null
            || run.HighAnsi is not null || run.HighAnsiTheme is not null)
            return;
        run.Ascii = run.AsciiOnly = run.HighAnsi = WordDefaultFont;
        if (run.ComplexScript is null && run.ComplexScriptTheme is null)
            run.ComplexScript = WordDefaultFont;
    }

    private const string WordDefaultFont = "Times New Roman";

    private void LoadStyles(Part? part)
    {
        var root = part?.Xml.Root;
        if (root is null)
            return;
        var defaults = root.Element(W + "docDefaults");
        _defaultPara.Apply(defaults?.Element(W + "pPrDefault")?.Element(W + "pPr"));
        _defaultRun.Apply(defaults?.Element(W + "rPrDefault")?.Element(W + "rPr"));

        foreach (var element in root.Elements(W + "style"))
        {
            var style = new Style
            {
                Id = Attr(element, "styleId") ?? "",
                Type = Attr(element, "type") ?? "paragraph",
                Name = Val(element.Element(W + "name")),
                BasedOn = Val(element.Element(W + "basedOn")),
                PPr = element.Element(W + "pPr"),
                RPr = element.Element(W + "rPr"),
                TblPr = element.Element(W + "tblPr"),
                TcPr = element.Element(W + "tcPr"),
                TableConditions = [.. element.Elements(W + "tblStylePr")],
            };
            _styles[style.Id] = style;
            if (Bool(element, "default") == true)
            {
                if (style.Type == "paragraph")
                    _defaultParagraphStyle = style.Id;
                else if (style.Type == "table")
                    _defaultTableStyle = style.Id;
            }
        }
    }

    /// <summary>
    /// The theme's fonts. Its East Asian ones are usually named by script only (an empty a:ea, then a:font script="Hans",
    /// "Jpan", ...): the document's East Asian theme language (settings, w:themeFontLang) picks the script, else
    /// that of its default text (w:docDefaults' w:lang), else Korean.
    /// </summary>
    private void LoadTheme(Part? part, XElement? settings, XElement? styles)
    {
        var script = Script(Attr(settings?.Element(W + "themeFontLang"), "eastAsia"))
                     ?? Script(Attr(styles?.Element(W + "docDefaults")?.Element(W + "rPrDefault")?.Element(W + "rPr")?.Element(W + "lang"), "eastAsia"))
                     ?? "Hang";
        var fonts = part?.Xml.Descendants(A + "fontScheme").FirstOrDefault();
        (string?, string?) Read(string name)
        {
            var font = fonts?.Element(A + name);
            var latin = Attr(font?.Element(A + "latin"), "typeface");
            var eastAsian = Attr(font?.Element(A + "ea"), "typeface");
            if (string.IsNullOrEmpty(eastAsian))
                eastAsian = Attr(font?.Elements(A + "font").FirstOrDefault(f => Attr(f, "script") == script), "typeface");
            return (NullIfEmpty(latin), NullIfEmpty(eastAsian));
        }
        _minorFont = Read("minorFont");
        _majorFont = Read("majorFont");
        _minorComplexFont = NullIfEmpty(Attr(fonts?.Element(A + "minorFont")?.Element(A + "cs"), "typeface"));
        _majorComplexFont = NullIfEmpty(Attr(fonts?.Element(A + "majorFont")?.Element(A + "cs"), "typeface"));
    }

    /// <summary>The script a theme names its East Asian fonts by for language <paramref name="tag"/>; null for another language.</summary>
    private static string? Script(string? tag) => tag?.ToLowerInvariant() switch
    {
        null => null,
        "zh-tw" or "zh-hk" or "zh-mo" => "Hant",
        var zh when zh.StartsWith("zh", StringComparison.Ordinal) => zh.Contains("hant", StringComparison.Ordinal) ? "Hant" : "Hans",
        var ja when ja.StartsWith("ja", StringComparison.Ordinal) => "Jpan",
        var ko when ko.StartsWith("ko", StringComparison.Ordinal) => "Hang",
        _ => null,
    };

    private void LoadNumbering(Part? part)
    {
        var root = part?.Xml.Root;
        if (root is null)
            return;
        // Of two definitions with one id (a damaged file) the first counts.
        var abstracts = new Dictionary<string, XElement>();
        foreach (var abstractNum in root.Elements(W + "abstractNum"))
            abstracts.TryAdd(Attr(abstractNum, "abstractNumId") ?? "", abstractNum);
        foreach (var num in root.Elements(W + "num"))
        {
            var numId = Attr(num, "numId") ?? "";
            if (!abstracts.TryGetValue(Val(num.Element(W + "abstractNumId")) ?? "", out var abstractNum))
                continue;
            var levels = new NumberingLevel[9];
            for (var i = 0; i < levels.Length; i++)
                levels[i] = new NumberingLevel { Text = $"%{i + 1}." };
            foreach (var lvl in abstractNum.Elements(W + "lvl"))
                ApplyLevel(levels, lvl);
            foreach (var over in num.Elements(W + "lvlOverride"))
            {
                if (!int.TryParse(Attr(over, "ilvl"), out var index) || index is < 0 or > 8)
                    continue;
                if (over.Element(W + "lvl") is { } lvl)
                    ApplyLevel(levels, lvl);
                if (int.TryParse(Val(over.Element(W + "startOverride")), out var start))
                    levels[index].Start = start;
            }
            _numberingLevels[numId] = levels;
        }

        static void ApplyLevel(NumberingLevel[] levels, XElement lvl)
        {
            if (!int.TryParse(Attr(lvl, "ilvl"), out var index) || index is < 0 or > 8)
                return;
            var level = levels[index];
            if (int.TryParse(Val(lvl.Element(W + "start")), out var start))
                level.Start = start;
            level.Format = Val(lvl.Element(W + "numFmt")) ?? level.Format;
            level.Text = Val(lvl.Element(W + "lvlText")) ?? level.Text;
            level.Suffix = Val(lvl.Element(W + "suff")) ?? level.Suffix;
            level.Jc = Val(lvl.Element(W + "lvlJc")) ?? level.Jc;
            level.PPr = lvl.Element(W + "pPr") ?? level.PPr;
            level.RPr = lvl.Element(W + "rPr") ?? level.RPr;
        }
    }

    // ───────────────────────── Resolution ─────────────────────────

    /// <summary>Merged properties of a paragraph or character style including everything it is based on.</summary>
    private (ParaProps Para, RunProps Run) ResolveStyle(string? styleId) => ResolveStyle(styleId, 0);

    /// <param name="depth">Styles below this one in the chain: a chain longer than <see cref="MaxStyleChain"/> (a
    /// damaged or hostile file; real chains are a few long) starts from the defaults instead of overflowing the stack.</param>
    private (ParaProps Para, RunProps Run) ResolveStyle(string? styleId, int depth)
    {
        if (styleId is null || !_styles.TryGetValue(styleId, out var style))
            return (_defaultPara.Clone(), _defaultRun.Clone());
        if (_resolvedStyles.TryGetValue(styleId, out var cached))
            return (cached.Para.Clone(), cached.Run.Clone());

        // Guard against basedOn cycles in damaged files.
        _resolvedStyles[styleId] = (_defaultPara.Clone(), _defaultRun.Clone());
        var (para, run) = style.BasedOn is { } parent && parent != styleId && depth < MaxStyleChain
            ? ResolveStyle(parent, depth + 1)
            : (_defaultPara.Clone(), _defaultRun.Clone());
        para.Apply(style.PPr);
        run.Apply(style.RPr);
        _resolvedStyles[styleId] = (para.Clone(), run.Clone());
        return (para, run);
    }

    /// <summary>
    /// The w:pPr and w:rPr of the table style around the cell being read (and of its conditional formatting that
    /// reaches the cell), or null outside tables, in text boxes and in notes.
    /// </summary>
    private (List<XElement> PPr, List<XElement> RPr)? _tableStyleLayer;

    /// <summary>
    /// Merged properties of a paragraph style. In a table cell the table style comes between the document defaults and
    /// the paragraph style, as in Word: Table Grid's "no space after, single line" replaces the defaults' 8 pt and 1.08
    /// lines, but a style that sets its own spacing (Normal included) keeps it.
    /// </summary>
    private (ParaProps Para, RunProps Run) ParagraphStyle(string? styleId)
    {
        if (_tableStyleLayer is not { } layer)
            return ResolveStyle(styleId);
        var para = _defaultPara.Clone();
        var run = _defaultRun.Clone();
        foreach (var pPr in layer.PPr)
            para.Apply(pPr);
        foreach (var rPr in layer.RPr)
            run.Apply(rPr);
        if (styleId is not null && _styles.TryGetValue(styleId, out var style))
        {
            foreach (var current in StyleChain(style))
            {
                para.Apply(current.PPr);
                run.Apply(current.RPr);
            }
        }
        return (para, run);
    }

    /// <summary>Properties of a paragraph: defaults → (table style →) style chain → list level → direct formatting.</summary>
    private (ParaProps Para, RunProps Mark) ParagraphProperties(XElement? pPr)
    {
        var styleId = Val(pPr?.Element(W + "pStyle")) ?? _defaultParagraphStyle;
        var (para, run) = ParagraphStyle(styleId);

        var direct = new ParaProps();
        direct.Apply(pPr);
        var numId = direct.NumId ?? para.NumId;
        var ilvl = direct.Ilvl ?? para.Ilvl ?? 0;
        if (numId is not null && _numberingLevels.TryGetValue(numId, out var levels))
            para.Apply(levels[Math.Clamp(ilvl, 0, 8)].PPr);
        // numId 0 on the paragraph itself turns numbering off, and Word then drops the indents the paragraph would
        // inherit for the list (a style's first-line indent too): only the paragraph's own left and first-line indents
        // count. LibreOffice does the same.
        if (direct.NumId == "0")
        {
            (para.Left, para.FirstLine, para.Hanging) = (null, null, null);
            (para.LeftChars, para.FirstLineChars, para.HangingChars) = (null, null, null);
        }
        para.Apply(pPr);
        para.NumId = numId;
        para.Ilvl = ilvl;
        para.StyleId = styleId;

        run.Apply(pPr?.Element(W + "rPr"));
        return (para, run);
    }

    /// <summary>Properties of a run inside a paragraph whose style gave <paramref name="paragraphRun"/>.</summary>
    private RunProps RunProperties(XElement? rPr, RunProps paragraphRun)
    {
        var run = paragraphRun.Clone();
        // Word and LibreOffice draw the entries of a table of contents in the TOC styles' look, though Word gives each
        // entry's link the Hyperlink character style (blue, underlined).
        if (Val(rPr?.Element(W + "rStyle")) is { } characterStyle && _styles.TryGetValue(characterStyle, out var style)
            && !(InTableOfContents && (style.Id == "Hyperlink" || string.Equals(style.Name, "Hyperlink", StringComparison.OrdinalIgnoreCase))))
        {
            // Character styles only carry run properties; apply their chain on top of the paragraph's.
            var chain = new List<Style>();
            for (var current = style; current is not null && chain.Count < MaxStyleChain; current = current.BasedOn is { } b ? _styles.GetValueOrDefault(b) : null)
                chain.Add(current);
            for (var i = chain.Count - 1; i >= 0; i--)
                run.Apply(chain[i].RPr);
        }
        run.Apply(rPr);
        return run;
    }

    /// <summary>Heading level 1..9 from the outline level (Word's heading styles set it), else 0.</summary>
    private int HeadingLevel(ParaProps para, XElement? pPr)
    {
        if (para.OutlineLevel is >= 0 and <= 8 and var level)
            return level + 1;
        var name = _styles.GetValueOrDefault(Val(pPr?.Element(W + "pStyle")) ?? "")?.Name ?? "";
        return name.StartsWith("heading ", StringComparison.OrdinalIgnoreCase) &&
               int.TryParse(name.AsSpan(8), out var byName) && byName is >= 1 and <= 9 ? byName : 0;
    }

    private static HBorder ParagraphBorder(XElement? edge)
    {
        var border = edge is null ? HBorder.None : Border(edge);
        return border.Style == HBorderStyle.None ? HBorder.None : border;
    }

    private static (HBorders? Borders, HInsets? Offsets) ParagraphBorders(ParaProps p)
    {
        static int Space(XElement? edge, HBorder side, int fallback = 0) => side.Style == HBorderStyle.None
            ? 0 : (Twips(edge, "space") is { } points ? HwpxUnits.FromPoints(Math.Clamp(points, 0, 31)) : fallback);

        var borders = new HBorders(ParagraphBorder(p.BorderLeft), ParagraphBorder(p.BorderRight),
            ParagraphBorder(p.BorderTop), ParagraphBorder(p.BorderBottom));
        if (borders == HBorders.Empty && ParagraphBorder(p.BorderBetween) == HBorder.None)
            return (null, null);
        return (borders, new HInsets(Space(p.BorderLeft, borders.Left, 400), Space(p.BorderRight, borders.Right, 400),
            Space(p.BorderTop, borders.Top), Space(p.BorderBottom, borders.Bottom)));
    }

    // Word joins matching adjacent borders. Write the intervening edge explicitly because rhwp loses the box's
    // bottom line when we use the HWPX connect flag.
    private void JoinBorders(HParagraph previous, HParagraph next, ParagraphBorderGroup? group)
    {
        if (group is null || next.PageBreakBefore || next.ColumnBreakBefore || next.ColumnsChange is not null
            || !_paragraphStyles.TryGetValue(previous, out var original) || original.BorderGroup != group
            || previous.Format.Borders is not { } above
            || previous.Format.Left != next.Format.Left || previous.Format.Right != next.Format.Right)
            return;
        previous.Format = previous.Format with
        {
            Borders = above with { Bottom = group.Between },
            BorderOffsets = previous.Format.BorderOffsets is { } aboveOffsets ? aboveOffsets with { Bottom = 0 } : null,
        };
        next.Format = next.Format with
        {
            Borders = group.Borders with { Top = HBorder.None },
            BorderOffsets = group.Offsets is { } belowOffsets ? belowOffsets with { Top = 0 } : null,
        };
    }

    /// <param name="fontSize">
    /// Font size of the paragraph's text (half points): one character of the first line's indents in characters. The left
    /// and right indents count in characters of the default paragraph style, whatever the paragraph's own size: 200 are
    /// 24 pt with a 12 pt Normal, also in a 10.5 pt caption (measured on WPS's PDFs of #280 and #1823, whose twips
    /// values say the same).
    /// </param>
    private HParaFormat ParaFormat(ParaProps p, int? fontSize)
    {
        // 10.5 pt (21 half points) = 210 twips.
        var character = (fontSize ?? 20) * 10;
        var side = (ParagraphStyle(_defaultParagraphStyle).Run.Size ?? 20) * 10;
        static int? InTwips(int? hundredths, int character) => hundredths is { } value ? (int)Math.Round(value * character / 100.0) : null;
        int? Chars(int? hundredths) => InTwips(hundredths, character);
        var left = InTwips(p.LeftChars, side) ?? p.Left;
        var right = InTwips(p.RightChars, side) ?? p.Right;
        var firstLine = Chars(p.HangingChars) is { } hangingChars ? -hangingChars
            : Chars(p.FirstLineChars) is { } firstLineChars ? firstLineChars
            : p.Hanging is { } hanging ? -hanging : p.FirstLine ?? 0;
        HLineSpacing? lineSpacing = p.Line is not { } line ? null : p.LineRule switch
        {
            "exact" => new HLineSpacing(HLineSpacingKind.Fixed, HwpxUnits.FromTwips(line)),
            "atLeast" => new HLineSpacing(HLineSpacingKind.AtLeast, HwpxUnits.FromTwips(line)),
            _ => new HLineSpacing(HLineSpacingKind.Percent, (int)Math.Round(line / 240.0 * WordLineToHwpPercent)),
        };
        var (borders, offsets) = ParagraphBorders(p);
        return new HParaFormat(
            Align: p.Jc switch
            {
                "center" => HAlign.Center,
                "right" or "end" => HAlign.Right,
                "both" or "lowKashida" or "mediumKashida" or "highKashida" or "thaiDistribute" => HAlign.Justify,
                "distribute" => HAlign.Distribute,
                _ => HAlign.Left,
            },
            Left: HwpxUnits.FromTwips(left ?? 0),
            Right: HwpxUnits.FromTwips(right ?? 0),
            FirstLine: HwpxUnits.FromTwips(firstLine),
            Before: HwpxUnits.FromTwips(p.BeforeAuto == true ? AutoSpace(before: true) : p.Before ?? 0),
            After: HwpxUnits.FromTwips(p.AfterAuto == true ? AutoSpace(before: false) : p.After ?? 0),
            LineSpacing: lineSpacing ?? new HLineSpacing(HLineSpacingKind.Percent, (int)WordLineToHwpPercent),
            KeepWithNext: p.KeepNext ?? false,
            KeepLines: p.KeepLines ?? false,
            WidowOrphan: p.WidowControl ?? true,
            // Left to right unless w:bidi says otherwise (null: left to the style, which is left to right).
            RightToLeft: p.Bidi,
            Borders: borders,
            BorderOffsets: offsets,
            // Word measures tab stops from the left margin, 한글 from the paragraph's left indent. Stops between a
            // hanging first line's start and the left indent count on that line (before the indent: negative).
            Tabs: p.Tabs.Count == 0 ? null : p.Tabs
                .Where(t => t.Kind is not ("bar" or "num") && t.Position != (left ?? 0) && t.Position > (left ?? 0) + Math.Min(0, firstLine))
                .Select(t => new HTabStop(HwpxUnits.FromTwips(t.Position - (left ?? 0)), t.Kind switch
                {
                    "right" or "end" => HTabKind.Right,
                    "center" => HTabKind.Center,
                    "decimal" => HTabKind.Decimal,
                    _ => HTabKind.Left,
                }, t.Leader switch
                {
                    "dot" or "middleDot" => "DOT",
                    "hyphen" => "DASH",
                    "underscore" or "heavy" => "SOLID",
                    _ => "NONE",
                }))
                .ToList(),
            Layout: ParaLayout(p));
    }

    /// <summary>
    /// The paragraph's rendering detail in Word's terms: the line rule as Word means it (see #280; LineSpacing above
    /// holds its 한글 approximation), borders and shading, and the East Asian line breaking switches with Word's defaults.
    /// </summary>
    private static HParaLayout ParaLayout(ParaProps p)
    {
        var lineHeight = p.LineRule switch
        {
            "exact" when p.Line is { } exact => new HLineHeight(HLineHeightRule.Exact, HwpxUnits.FromTwips(exact)),
            "atLeast" when p.Line is { } atLeast => new HLineHeight(HLineHeightRule.AtLeast, HwpxUnits.FromTwips(atLeast)),
            _ => new HLineHeight(HLineHeightRule.Multiple, p.Line ?? 240),
        };

        var border = HParaBorder.None;
        if (p.Borders.Count > 0 || p.Shading is not null)
        {
            (HBorder Border, int Space) Edge(string side) => p.Borders.GetValueOrDefault(side, (HBorder.None, 0));
            // w:space is in points; Word joins consecutive paragraphs with the same borders into one box.
            border = new HParaBorder(
                new HBorders(Edge("left").Border, Edge("right").Border, Edge("top").Border, Edge("bottom").Border),
                p.Shading,
                new HInsets(Edge("left").Space * 100, Edge("right").Space * 100, Edge("top").Space * 100, Edge("bottom").Space * 100),
                Connect: true,
                Between: p.Borders.TryGetValue("between", out var between) && between.Border.Style != HBorderStyle.None ? between.Border : null);
        }

        var breaking = new HLineBreaking(
            Latin: p.WordWrap == false ? HLatinBreak.BreakWord : HLatinBreak.KeepWord,
            Kinsoku: p.Kinsoku ?? true,
            OverflowPunctuation: p.OverflowPunct ?? true,
            CompressPunctuation: p.TopLinePunct ?? false,
            AutoSpaceLatin: p.AutoSpaceDE ?? true,
            AutoSpaceDigits: p.AutoSpaceDN ?? true,
            SpreadEastAsian: true);
        var alignment = p.TextAlignment switch
        {
            "top" => HTextAlignment.Top,
            "center" => HTextAlignment.Center,
            "bottom" => HTextAlignment.Bottom,
            _ => HTextAlignment.Baseline,
        };
        return new HParaLayout(lineHeight, border, breaking, SnapToGrid: p.SnapToGrid ?? true, TextAlignment: alignment);
    }

    private HCharFormat CharFormat(RunProps r)
    {
        var (latin, eastAsian) = Fonts(r);
        var size = r.Size ?? 20;
        return new HCharFormat(
            Bold: r.Bold ?? false,
            Italic: r.Italic ?? false,
            Underline: r.Underline ?? false,
            Strike: r.Strike ?? false,
            Superscript: r.VertAlign == "superscript",
            Subscript: r.VertAlign == "subscript",
            Size: size * 50,
            Font: latin,
            EastAsianFont: eastAsian,
            Color: r.Color ?? "#000000",
            Shade: r.Highlight ?? r.Shade,
            // Word letter spacing is absolute (twips); 한글's is a percentage of the font size.
            Spacing: r.Spacing is { } twips and not 0 ? Math.Clamp((int)Math.Round(twips * 10.0 / size), -50, 50) : 0,
            // The exact values for layout: the four fonts, scale, spacing and position as Word means them.
            Layout: new HCharLayout(
                WordFonts: WordFonts(r),
                Scale: r.Scale ?? 100,
                LetterSpacing: HwpxUnits.FromTwips(r.Spacing ?? 0),
                Position: (r.Position ?? 0) * 50,
                RightToLeft: r.RightToLeft == true ? true : null,
                ComplexScript: r.ComplexScriptRun == true ? true : null,
                // Word draws complex-script characters (Arabic, Hebrew, Thai, the Indic scripts ...) with w:szCs, w:bCs
                // and w:iCs, not w:sz, w:b and w:i; set here where they differ from the run's. A run without w:szCs
                // keeps its w:sz.
                ComplexSize: r.SizeCs is { } complexSize ? Math.Clamp(complexSize, 2, 8192) * 50 : null,
                ComplexBold: (r.BoldCs ?? false) != (r.Bold ?? false) ? r.BoldCs ?? false : null,
                ComplexItalic: (r.ItalicCs ?? false) != (r.Italic ?? false) ? r.ItalicCs ?? false : null,
                Across: r.Across == true ? true : null,
                FontSpace: _halfSpaces ? false : null));
    }

    /// <summary>Word's four run fonts, theme references resolved.</summary>
    private HWordFonts WordFonts(RunProps r)
    {
        string? Latin(string? theme, string? name)
        {
            if (theme is null)
                return name;
            var major = theme.StartsWith("major", StringComparison.Ordinal);
            var (latin, eastAsia) = major ? _majorFont : _minorFont;
            // Latin letters and digits may take the theme's East Asian font too (w:asciiTheme="minorEastAsia").
            return (theme.EndsWith("EastAsia", StringComparison.Ordinal) ? eastAsia ?? latin : latin) ?? name;
        }
        var complex = r.ComplexScriptTheme is { } theme
            ? (theme.StartsWith("major", StringComparison.Ordinal) ? _majorComplexFont : _minorComplexFont) ?? r.ComplexScript
            : r.ComplexScript;
        var eastAsian = r.EastAsiaTheme is { } eastAsiaTheme
            ? (eastAsiaTheme.StartsWith("major", StringComparison.Ordinal) ? _majorFont.EastAsian : _minorFont.EastAsian) ?? r.EastAsia
            : r.EastAsia;
        return new HWordFonts(Latin(r.AsciiOnlyTheme, r.AsciiOnly), Latin(r.HighAnsiTheme, r.HighAnsi), eastAsian, complex, r.Hint);
    }

    private (string? Latin, string? EastAsian) Fonts(RunProps r)
    {
        string? Theme(string? theme) => theme switch
        {
            null => null,
            _ when theme.StartsWith("major", StringComparison.Ordinal) => theme.EndsWith("EastAsia", StringComparison.Ordinal) ? _majorFont.EastAsian : _majorFont.Latin,
            _ => theme.EndsWith("EastAsia", StringComparison.Ordinal) ? _minorFont.EastAsian : _minorFont.Latin,
        };
        var latin = Theme(r.AsciiTheme) ?? r.Ascii;
        var eastAsian = Theme(r.EastAsiaTheme) ?? r.EastAsia;
        return (latin, eastAsian ?? latin);
    }

    /// <summary>List definition for a Word numbering instance (one per numId, shared by all its paragraphs).</summary>
    private HNumbering? Numbering(string? numId)
    {
        if (numId is null or "0" || !_numberingLevels.TryGetValue(numId, out var levels))
            return null;
        if (_numberings.TryGetValue(numId, out var existing))
            return existing;

        var numbering = new HNumbering();
        foreach (var level in levels)
        {
            var bullet = level.Format == "bullet";
            // Word puts a tab after the number unless the level asks for a space or nothing.
            var suffix = level.Suffix switch
            {
                "space" => HNumberSuffix.Space,
                "nothing" => HNumberSuffix.Nothing,
                _ => HNumberSuffix.Tab,
            };
            var definition = bullet
                ? new HNumberingLevel("DIGIT", BulletText(level.Text, LevelFont(level.RPr)), level.Start, Bullet: true)
                : new HNumberingLevel(NumberFormat(level.Format), NumberText(level.Text, level.Format), level.Start, Bullet: false);
            numbering.Levels.Add(definition with
            {
                Suffix = suffix,
                Align = level.Jc switch
                {
                    "center" => HAlign.Center,
                    "right" or "end" => HAlign.Right,
                    _ => null,
                },
            });
        }
        _numberings[numId] = numbering;
        return numbering;
    }

    /// <summary>
    /// The format Word draws a list number in: the paragraph mark's run format (<paramref name="mark"/>) with the
    /// level's w:rPr over it. A bullet keeps the mark's fonts, as its character is mapped from the symbol font to Unicode.
    /// </summary>
    private HCharFormat? MarkerFormat(string? numId, int ilvl, RunProps mark)
    {
        if (numId is null || !_numberingLevels.TryGetValue(numId, out var levels) || ilvl < 0 || ilvl >= levels.Length)
            return null;
        var level = levels[ilvl];
        var rPr = level.RPr;
        if (level.Format == "bullet" && rPr?.Element(W + "rFonts") is not null)
        {
            if (level.RPrWithoutFonts is null)
            {
                level.RPrWithoutFonts = new XElement(rPr);
                level.RPrWithoutFonts.Elements(W + "rFonts").Remove();
            }
            rPr = level.RPrWithoutFonts;
        }
        var run = mark.Clone();
        run.Apply(rPr);
        var format = CharFormat(run);
        // A bullet of Wingdings, Symbol & co. keeps its codes, for the layout to draw them in the font where it is
        // installed (its Unicode character elsewhere).
        if (level.Format == "bullet" && LevelFont(level.RPr) is { } font && SymbolFonts.IsSymbolFont(font)
            && level.Text.Length > 0 && BulletText(level.Text, font).Length == level.Text.Length)
            format = SymbolFonts.Drawn(format, font, level.Text);
        return format;
    }

    private static string NumberFormat(string wordFormat) => wordFormat switch
    {
        "upperRoman" => "ROMAN_CAPITAL",
        "lowerRoman" => "ROMAN_SMALL",
        "upperLetter" => "LATIN_CAPITAL",
        "lowerLetter" => "LATIN_SMALL",
        "ganada" => "HANGUL_SYLLABLE",
        "chosung" => "HANGUL_JAMO",
        "decimalEnclosedCircle" or "decimalEnclosedCircleChinese" => "CIRCLED_DIGIT",
        "koreanDigital" or "koreanCounting" or "koreanLegal" or "koreanDigital2" => "HANGUL_PHONETIC",
        "ideographDigital" or "chineseCounting" or "chineseCountingThousand" or "japaneseCounting" or "ideographTraditional" => "IDEOGRAPH",
        _ => "DIGIT",
    };

    /// <summary>"%1.%2." → "^1.^2."; a "none" level keeps only its literal text.</summary>
    private static string NumberText(string text, string format)
    {
        if (format == "none")
            return string.Concat(text.Where(c => c != '%' && !char.IsDigit(c)));
        var chars = text.ToCharArray();
        for (var i = 0; i + 1 < chars.Length; i++)
        {
            if (chars[i] == '%' && char.IsDigit(chars[i + 1]))
                chars[i] = '^';
        }
        return new string(chars);
    }

    /// <summary>The font of a list level's marker (w:lvl/w:rPr/w:rFonts), e.g. Wingdings for ▪ and ☐ bullets.</summary>
    private static string? LevelFont(XElement? rPr) =>
        rPr?.Element(W + "rFonts") is { } fonts ? Attr(fonts, "ascii") ?? Attr(fonts, "hAnsi") : null;

    /// <summary>
    /// Word bullets often use Symbol/Wingdings private-use code points; map them to Unicode, by the bullet's font
    /// when it is a symbol font (SymbolFonts), else by the usual bullets of those fonts.
    /// </summary>
    private static string BulletText(string text, string? font = null) => SymbolFonts.Map(font, text) ?? text switch
    {
        "" => "●",
        "\uF0B7" or "\uF09F" => "•",
        "o" or "\uF06F" => "○",
        "\uF0A7" => "▪",
        "\uF06E" => "■",
        "\uF0D8" => "➢",
        "\uF076" => "❖",
        "\uF0FC" => "✓",
        "\uF071" => "❑",
        "\uF075" or "\uF0A8" => "◆",
        "\uF02D" => "-",
        _ when text.Length > 0 && text[0] >= '\uF000' => "●",
        _ => text,
    };

    /// <summary>
    /// Colour of a w:shd: the fill, the pattern colour for "solid", and for "pctN" the pattern colour mixed into the
    /// fill at N percent (Word's classic grey header cells are "pct10" or "pct15" with automatic colours).
    /// </summary>
    private static string? ShadingColor(XElement shd)
    {
        static (int R, int G, int B)? Rgb(string? hex) =>
            hex is { Length: 6 } && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
                ? ((value >> 16) & 0xFF, (value >> 8) & 0xFF, value & 0xFF)
                : null;
        static string Hex((int R, int G, int B) c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        var fill = Rgb(Attr(shd, "fill"));
        var color = Rgb(Attr(shd, "color"));
        var pattern = Val(shd);
        if (pattern is null or "clear" or "nil")
            return fill is { } f ? Hex(f) : null;
        if (pattern == "solid")
            return Hex(color ?? (0, 0, 0));
        if (pattern.StartsWith("pct", StringComparison.Ordinal) && int.TryParse(pattern.AsSpan(3), out var percent))
        {
            var background = fill ?? (255, 255, 255);
            var foreground = color ?? (0, 0, 0);
            var t = Math.Clamp(percent, 0, 100) / 100.0;
            return Hex(((int)Math.Round(background.R + (foreground.R - background.R) * t),
                        (int)Math.Round(background.G + (foreground.G - background.G) * t),
                        (int)Math.Round(background.B + (foreground.B - background.B) * t)));
        }
        return fill is { } other ? Hex(other) : null;
    }

    private static string? HighlightColor(string? name) => name switch
    {
        "yellow" => "#FFFF00",
        "green" => "#00FF00",
        "cyan" => "#00FFFF",
        "magenta" => "#FF00FF",
        "blue" => "#0000FF",
        "red" => "#FF0000",
        "darkBlue" => "#000080",
        "darkCyan" => "#008080",
        "darkGreen" => "#008000",
        "darkMagenta" => "#800080",
        "darkRed" => "#800000",
        "darkYellow" => "#808000",
        "darkGray" => "#808080",
        "lightGray" => "#C0C0C0",
        "black" => "#000000",
        "white" => "#FFFFFF",
        _ => null,
    };

    // ───────────────────────── XML helpers ─────────────────────────

    private static string? Attr(XElement? element, string name) =>
        (string?)element?.Attribute(W + name) ?? (string?)element?.Attribute(name);

    private static string? Attr(XElement? element, string name, XNamespace ns) => (string?)element?.Attribute(ns + name);

    private static string? Val(XElement? element) => Attr(element, "val");

    /// <summary>
    /// A length in twips (or another whole number). Values beyond ±100 million (70 km of twips; real ones stay below
    /// 50,000) are cut there, so arithmetic on them (HWPUNIT is 5 twips, Math.Abs) can't overflow.
    /// </summary>
    private static int? Twips(XElement? element, string name) =>
        double.TryParse(Attr(element, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && !double.IsNaN(value)
            ? (int)Math.Clamp(value, -MaxTwips, MaxTwips)
            : null;

    private const int MaxTwips = 100_000_000;

    private static long? Long(XElement? element, string name) =>
        long.TryParse(Attr(element, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static bool? Bool(XElement? element, string name) => Attr(element, name) switch
    {
        null => null,
        "0" or "false" or "off" => false,
        _ => true,
    };

    /// <summary>An on/off property element: present = on unless its val says otherwise; missing = inherit.</summary>
    private static bool? Toggle(XElement parent, string name) =>
        parent.Element(W + name) is not { } element ? null : Val(element) is not ("0" or "false" or "off" or "none");

    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}
