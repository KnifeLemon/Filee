// Reads Rich Text Format (as Word, WordPad and LibreOffice write it) into the HDocument model, so RTF → DOCX, HWPX,
// PDF, HTML, Markdown, ... need neither Pandoc nor LibreOffice. Split over partial files:
//  * RtfReader.cs        groups and destinations, character and paragraph properties, paragraphs, sections, notes,
//                        fields (hyperlinks, page numbers), bookmarks, headers and footers (the first page's with
//                        \titlepg);
//  * RtfReader.Tables.cs table rows (\trowd ... \cell ... \row), nested tables, merged cells, borders and shading of
//                        cells and paragraphs, lists (\listtable, \ls) and pictures;
//  * RtfReader.Shapes.cs pictures and text boxes in drawing objects (\shp) and pictures' properties;
//  * RtfReader.Fonts.cs  the fonts the text is set in, for the missing-font notice;
//  * RtfReader.Revisions.cs character styles, annotations (comments) and tracked changes;
//  * RtfReader.Lexer.cs  tokens.
//
// Text is decoded with the code page of the font in effect (\fcharset, \cpg) or the document's (\ansicpg), so
// Korean, Chinese and Japanese RTF from older programs reads right; \uN takes Unicode characters and skips their
// \ucN fallback. Destinations the reader doesn't know (\*\... and the index, comment and object data groups) are
// skipped with their content. Group depth and everything built count against DocumentLimits; the text of a run
// collects in a StringBuilder until something else follows it, so a long run costs no more than its length.

using System.Globalization;
using System.Text;
using Filee.Engines.Documents;

namespace Filee.Engines.Hwp.Hwpx;

/// <summary>Reads RTF files into the document model.</summary>
internal sealed partial class RtfReader
{
    /// <summary>Word's single line spacing in 한글 percent, as the DOCX reader has it.</summary>
    private const int SingleLinePercent = 130;

    /// <summary>RTF's default font size: 12 pt, in half points.</summary>
    private const int DefaultHalfPoints = 24;

    private enum Dest
    {
        /// <summary>Text of the document: body, cells, notes, headers, footers, field results.</summary>
        Text,
        Skip,
        FontTable,
        ColorTable,
        StyleSheet,
        Info,
        Title,
        ListTable,
        ListOverrideTable,
        LevelText,
        Picture,
        FieldInstruction,
        BookmarkStart,

        /// <summary>The other name of the font being defined (\falt).</summary>
        FontAlternate,

        /// <summary>The result of a PAGE or NUMPAGES field: the number it showed, kept as <see cref="HField.Shown"/>.</summary>
        FieldNumber,

        /// <summary>A drawing object's placement and properties (\*\shpinst, \*\picprop): words, and \sp groups.</summary>
        Shape,

        /// <summary>The name of a shape property (\sn).</summary>
        ShapeName,

        /// <summary>The value of a shape property (\sv); a picture's (pib) holds a \pict group instead.</summary>
        ShapeValue,

        /// <summary>The revision table's authors (\*\revtbl).</summary>
        RevisionTable,

        /// <summary>An annotation's id or date (\*\atrfstart, \*\atnref, \*\atndate ...), collected.</summary>
        AnnotationId,

        /// <summary>An annotation's author's initials (\*\atnid) and name (\*\atnauthor).</summary>
        AnnotationInitials,
        AnnotationAuthor,
    }

    /// <summary>Where text and paragraphs go: the body of a section, a note, a header or a footer.</summary>
    private sealed class Story
    {
        public List<HBlock> Blocks { get; set; } = [];
        public List<HInline> Inlines { get; } = [];

        /// <summary>The open tables: the one in the text first, then the one nested in its cell (\itap2) ...</summary>
        public List<TableBuilder> Tables { get; } = [];
        public bool PageBreak { get; set; }

        /// <summary>The text of a footnote or endnote, where \chftn is the note's own number.</summary>
        public bool Note { get; init; }

        /// <summary>The text of an annotation (\*\annotation), with its \atnref id and \atndate once read.</summary>
        public bool Annotation { get; init; }
        public string? AnnotationId { get; set; }
        public DateTime? AnnotationDate { get; set; }
    }

    /// <summary>A section with Word's note numbers (1, 2, 3 and i, ii, iii), without 한글's ")" after them.</summary>
    private static HSection NewWordSection() => new()
    {
        Footnotes = HNoteShape.Footnote with { Format = new HNoteFormat("DIGIT", "", "", false) },
        Endnotes = HNoteShape.Endnote with { Format = new HNoteFormat("ROMAN_SMALL", "", "", false) },
    };

    private sealed class FieldContext
    {
        public StringBuilder Instruction { get; } = new();
    }

    /// <param name="RightToLeft">A right-to-left run: \rtlch came after the last \ltrch.</param>
    /// <param name="CharStyle">The character style (\csN), -1 for none.</param>
    /// <param name="Inserted">\revised, by the revision table's author \revauthN at \revdttmN.</param>
    /// <param name="Deleted">\deleted, by \revauthdelN at \revdttmdelN.</param>
    private record struct CharProps(bool Bold, bool Italic, bool Underline, bool Strike, bool Superscript, bool Subscript,
        int HalfPoints, int Font, int Color, int Shade, bool Hidden, bool RightToLeft = false, int CharStyle = -1,
        bool Inserted = false, int InsertAuthor = 0, int InsertDate = 0, bool Deleted = false, int DeleteAuthor = 0, int DeleteDate = 0)
    {
        public static CharProps Default => new() { HalfPoints = DefaultHalfPoints, Font = -1, CharStyle = -1 };
    }

    /// <param name="Align">\ql, \qr ...: the left and right side, also in a right-to-left paragraph.</param>
    /// <param name="Left">\li and \ri: the left and right side.</param>
    /// <param name="Start">\lin and \rin: the start and end side (the right and left one in a right-to-left paragraph); they win.</param>
    /// <param name="RightToLeft">\rtlpar.</param>
    /// <param name="Tabs">Tab stops (\tx, measured from the margin, with their kind and leader), or null.</param>
    /// <param name="TabKind">The kind and leader the next \tx takes (\tqr, \tldot ...).</param>
    /// <param name="Itap">\itapN: the paragraph is in a cell of a table N levels deep (2 = a table in a table's cell); 0 says nothing.</param>
    /// <param name="Box">The paragraph's borders (\brdrt, \box ...), or null.</param>
    /// <param name="Shading">The paragraph's background: \cbpat, \cfpat and \shading.</param>
    private record struct ParaProps(HAlign? Align, int Left, int Right, int FirstLine, int Before, int After, int Line, bool Multiple,
        bool KeepNext, bool Keep, bool PageBreakBefore, bool InTable, int Style, int ListOverride, int ListLevel, int Outline,
        int? Start = null, int? End = null, bool RightToLeft = false, TabList? Tabs = null, (HTabKind Kind, string? Leader) TabKind = default,
        int Itap = 0, ParaBox? Box = null, Shading Shading = default)
    {
        public static ParaProps Default => new() { Style = -1, ListOverride = -1, Outline = -1 };
    }

    /// <summary>The state of a group; a nested group starts as a copy of its parent's.</summary>
    private sealed class Group
    {
        public Dest Dest { get; set; }
        public CharProps Char { get; set; } = CharProps.Default;
        public ParaProps Para { get; set; } = ParaProps.Default;
        public int Uc { get; set; } = 1;
        public bool Ignorable { get; set; }
        public required Story Story { get; set; }

        /// <summary>Inlines of an open hyperlink, which take the text instead of the paragraph.</summary>
        public List<HInline>? Sink { get; set; }
        public FieldContext? Field { get; set; }

        /// <summary>The page number field whose result is being read (<see cref="Dest.FieldNumber"/>).</summary>
        public HField? Number { get; set; }

        /// <summary>The note this group started is an endnote (\ftnalt).</summary>
        public bool Endnote { get; set; }

        /// <summary>Called when this group closes: it started a destination.</summary>
        public Action? Closer { get; set; }

        /// <summary>The nesting level of the hyperlink this group opened, left when the group closes.</summary>
        public DocumentBudget.Level? Link { get; set; }

        /// <summary>In \*\nesttableprops: the table words define a row of a nested table, not of the table in the text.</summary>
        public bool NestedRow { get; set; }

        /// <summary>The drawing object (\shp) or picture properties (\*\picprop) this group is in, or null.</summary>
        public ShapeContext? Shape { get; set; }

        public Group Clone() => new()
        {
            Dest = Dest,
            Char = Char,
            Para = Para,
            Uc = Uc,
            Story = Story,
            Sink = Sink,
            Field = Field,
            Number = Number,
            NestedRow = NestedRow,
            Shape = Shape,
        };
    }

    private readonly Lexer _lexer;
    private readonly string _mediaFolder;
    private readonly DocumentBudget _budget;
    private readonly HDocument _document = new();
    private readonly Stack<Group> _groups = new();
    private Group _g;
    private HSection _section;
    private readonly Story _body;

    private int _ansiCodePage = 1252;
    private int _defaultFont = -1;
    private readonly Dictionary<int, (string Name, int CodePage, bool EastAsian)> _fonts = [];
    private readonly List<string?> _colors = [];
    private readonly Dictionary<int, (string Name, CharProps Char, ParaProps Para)> _styles = [];

    // What the open font, colour, style, list or picture group is collecting.
    private int _fontIndex = -1;
    private int _fontCharset = -1;
    private int _fontCodePage;
    private readonly StringBuilder _collected = new();
    private readonly StringBuilder _fontAlternate = new();
    private int _red, _green, _blue;
    private int _styleId = -1;

    /// <summary>The text run at the end of an inline list, still collecting text of the same format.</summary>
    private sealed class TextRun(string text, HCharFormat format)
    {
        public StringBuilder Text { get; } = new(text);
        public HCharFormat Format { get; set; } = format;
    }

    private readonly Dictionary<List<HInline>, TextRun> _runs = new(ReferenceEqualityComparer.Instance);

    // Text bytes waiting to be decoded with the code page they came in.
    private readonly List<byte> _pending = [];
    private int _pendingCodePage;
    private int _skipFallback;

    // Page setup: the document's, and the current section's.
    private PageProps _documentPage = PageProps.Default;
    private PageProps _sectionPage = PageProps.Default;

    /// <summary>The first-page headers and footers (\headerf, \footerf) of each section.</summary>
    private readonly Dictionary<HSection, List<HBlock>> _firstHeaders = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<HSection, List<HBlock>> _firstFooters = new(ReferenceEqualityComparer.Instance);

    private static bool IsBlank(List<HBlock>? blocks) =>
        blocks is null || blocks.All(b => b is HParagraph p && p.Inlines.All(i => i is HText t && string.IsNullOrWhiteSpace(t.Text) || i is HBookmark));

    private RtfReader(byte[] rtf, string mediaFolder, DocumentLimits limits)
    {
        _lexer = new Lexer(rtf);
        _mediaFolder = mediaFolder;
        _budget = new DocumentBudget(limits);
        _section = NewWordSection();
        _document.Sections.Add(_section);
        _body = new Story { Blocks = _section.Blocks };
        _g = new Group { Story = _body };
    }

    public static HDocument Read(string path, string mediaFolder)
    {
        var limits = DocumentLimits.Default;
        if (new FileInfo(path).Length > limits.MaxPackageBytes)
            throw TooLarge(limits);
        return Read(File.ReadAllBytes(path), mediaFolder, limits);
    }

    internal static HDocument Read(byte[] rtf, string mediaFolder, DocumentLimits limits)
    {
        if (rtf.Length > limits.MaxPackageBytes)
            throw TooLarge(limits);
        if (!rtf.AsSpan().TrimStart(" \t\r\n"u8).StartsWith("{\\rtf"u8))
            throw new InvalidDataException("The file is not an RTF document.");
        System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return new RtfReader(rtf, mediaFolder, limits).Run();
    }

    private static Filee.Core.Conversion.ConversionRefusedException TooLarge(DocumentLimits limits) =>
        DocumentLimits.TooLarge($"The RTF file is larger than {limits.MaxPackageBytes / (1024 * 1024)} MB.");

    private HDocument Run()
    {
        var maxDepth = _budget.Limits.MaxXmlDepth;
        while (true)
        {
            var token = _lexer.Next();
            if (token.Kind == TokenKind.End)
                break;
            switch (token.Kind)
            {
                case TokenKind.Open:
                    Flush();
                    if (_groups.Count >= maxDepth)
                        throw DocumentLimits.Exceeded($"The RTF groups are nested more than {maxDepth} levels deep.");
                    _groups.Push(_g);
                    _g = _g.Clone();
                    break;
                case TokenKind.Close:
                    Flush();
                    if (_groups.Count == 0)
                        break; // a stray closing brace after the document
                    // The document's group ends: its last paragraph (no \par after it, as Filee writes it) keeps the
                    // properties it has in there.
                    if (_groups.Count == 1 && _g.Story == _body)
                        EndParagraph(_body, force: false);
                    var closing = _g;
                    _g = _groups.Pop();
                    _skipFallback = 0;
                    CloseGroup(closing);
                    break;
                case TokenKind.Word when _g.Dest != Dest.Skip:
                    Flush();
                    Word(token.Word, token.Parameter);
                    break;
                case TokenKind.Symbol when _g.Dest != Dest.Skip:
                    Flush();
                    Symbol(token.Word);
                    break;
                case TokenKind.Hex when _g.Dest != Dest.Skip:
                    if (_skipFallback > 0)
                        _skipFallback--;
                    else if (_g.Dest == Dest.Picture)
                        PictureByte(token.Byte);
                    else
                        Pending([token.Byte]);
                    break;
                case TokenKind.Text when _g.Dest != Dest.Skip:
                    var bytes = _lexer.Data.AsSpan(token.Start, token.Length);
                    var skip = Math.Min(_skipFallback, bytes.Length);
                    _skipFallback -= skip;
                    if (_g.Dest == Dest.Picture)
                        PictureHex(bytes[skip..]);
                    else
                        Pending(bytes[skip..]);
                    break;
                case TokenKind.Binary when _g.Dest == Dest.Picture:
                    PictureBinary(_lexer.Data.AsSpan(token.Start, token.Length));
                    break;
            }
        }
        Flush();
        while (_groups.Count > 0)
        {
            var closing = _g;
            _g = _groups.Pop();
            CloseGroup(closing);
        }
        EndParagraph(_body, force: false);
        CloseTable(_body);
        foreach (var list in _runs.Keys.ToList())
            EndRun(list);
        ApplyPage();
        // Default tab stops every \deftab from the margin, as Word sets them; RTF's default is half an inch.
        _document.DefaultTabStop ??= HwpxUnits.FromTwips(720);
        return _document;
    }

    /// <summary>After <paramref name="closing"/> was popped: its destination ends, and so does a hyperlink it opened.</summary>
    private void CloseGroup(Group closing)
    {
        closing.Closer?.Invoke();
        if (closing.Sink is { } sink && sink != _g.Sink)
            EndRun(sink);
        closing.Link?.Dispose();
    }

    // ───────────────────────── Control words ─────────────────────────

    private void Word(string word, int? parameter)
    {
        var ignorable = _g.Ignorable;
        _g.Ignorable = false;
        if (Destination(word, parameter) || RevisionDestination(word, parameter))
            return;
        if (ignorable)
        {
            _g.Dest = Dest.Skip;
            return;
        }

        if (_g.Dest is Dest.ListTable or Dest.ListOverrideTable && Lists(word, parameter))
            return;
        if (_g.Dest == Dest.Shape)
        {
            ShapeWord(word, parameter);
            return;
        }
        var value = parameter ?? 1;
        var on = parameter != 0;
        var c = _g.Char;
        var p = _g.Para;
        switch (word)
        {
            // Document
            case "ansicpg": _ansiCodePage = value; return;
            case "mac": _ansiCodePage = 10000; return;
            case "pc": _ansiCodePage = 437; return;
            case "pca": _ansiCodePage = 850; return;
            case "deff": _defaultFont = value; return;
            case "deftab": _document.DefaultTabStop = parameter is > 0 ? HwpxUnits.FromTwips(Math.Min(parameter.Value, 31680)) : _document.DefaultTabStop; return;
            case "uc": _g.Uc = Math.Clamp(value, 0, 16); return;
            case "u": Unicode(value); return;

            // Font, colour and style tables
            case "f" when _g.Dest == Dest.FontTable: _fontIndex = value; return;
            case "fcharset" when _g.Dest == Dest.FontTable: _fontCharset = value; return;
            case "cpg" when _g.Dest == Dest.FontTable: _fontCodePage = value; return;
            case "red" when _g.Dest == Dest.ColorTable: _red = value; return;
            case "green" when _g.Dest == Dest.ColorTable: _green = value; return;
            case "blue" when _g.Dest == Dest.ColorTable: _blue = value; return;
            case "s" when _g.Dest == Dest.StyleSheet: _styleId = value; _characterStyle = false; break;
            case "s":
                if (_styles.TryGetValue(value, out var style))
                {
                    _g.Char = style.Char;
                    _g.Para = style.Para with { InTable = p.InTable, Style = value, ListOverride = p.ListOverride, ListLevel = p.ListLevel };
                }
                else
                {
                    _g.Para = p with { Style = value };
                }
                return;

            // Character properties
            case "plain": _g.Char = CharProps.Default with { Font = _defaultFont }; return;
            case "b": _g.Char = c with { Bold = on }; return;
            case "i": _g.Char = c with { Italic = on }; return;
            case "ul" or "uld" or "uldb" or "ulw" or "uldash" or "uldashd" or "uldashdd" or "ulth" or "ulwave" or "ulhwave" or "ululdbwave" or "ulthd" or "ulthdash":
                _g.Char = c with { Underline = on };
                return;
            case "ulnone": _g.Char = c with { Underline = false }; return;
            case "strike" or "striked": _g.Char = c with { Strike = on }; return;
            case "super": _g.Char = c with { Superscript = on, Subscript = false }; return;
            case "sub": _g.Char = c with { Subscript = on, Superscript = false }; return;
            case "nosupersub": _g.Char = c with { Superscript = false, Subscript = false }; return;
            case "fs": _g.Char = c with { HalfPoints = Math.Clamp(value, 2, 3276) }; return;
            case "f": _g.Char = c with { Font = value }; return;
            case "cf": _g.Char = c with { Color = value }; return;
            case "highlight" or "cb" or "chcbpat": _g.Char = c with { Shade = value }; return;
            case "v": _g.Char = c with { Hidden = on }; return;
            case "rtlch": _g.Char = c with { RightToLeft = true }; return;
            case "cs": _g.Char = c with { CharStyle = value }; return;
            case "revised": _g.Char = c with { Inserted = on }; return;
            case "revauth": _g.Char = c with { InsertAuthor = value }; return;
            case "revdttm": _g.Char = c with { InsertDate = value }; return;
            case "deleted": _g.Char = c with { Deleted = on }; return;
            case "revauthdel": _g.Char = c with { DeleteAuthor = value }; return;
            case "revdttmdel": _g.Char = c with { DeleteDate = value }; return;
            case "ltrch": _g.Char = c with { RightToLeft = false }; return;

            // Paragraph properties
            case "pard": _g.Para = ParaProps.Default; return;
            case "ql": _g.Para = p with { Align = HAlign.Left }; return;
            case "qc": _g.Para = p with { Align = HAlign.Center }; return;
            case "qr": _g.Para = p with { Align = HAlign.Right }; return;
            case "qj": _g.Para = p with { Align = HAlign.Justify }; return;
            case "qd": _g.Para = p with { Align = HAlign.Distribute }; return;
            case "li": _g.Para = p with { Left = value }; return;
            case "ri": _g.Para = p with { Right = value }; return;
            case "lin": _g.Para = p with { Start = value }; return;
            case "rin": _g.Para = p with { End = value }; return;
            case "rtlpar": _g.Para = p with { RightToLeft = true }; return;
            case "ltrpar": _g.Para = p with { RightToLeft = false }; return;
            case "fi": _g.Para = p with { FirstLine = value }; return;
            case "sb": _g.Para = p with { Before = value }; return;
            case "sa": _g.Para = p with { After = value }; return;
            case "sl": _g.Para = p with { Line = parameter ?? 0 }; return;
            case "slmult": _g.Para = p with { Multiple = on }; return;
            case "keepn": _g.Para = p with { KeepNext = on }; return;
            case "keep": _g.Para = p with { Keep = on }; return;
            case "pagebb": _g.Para = p with { PageBreakBefore = on }; return;
            case "intbl": _g.Para = p with { InTable = true }; return;
            case "itap": _g.Para = p with { Itap = Math.Max(0, value) }; return;
            case "cbpat": _g.Para = p with { Shading = p.Shading with { Back = value } }; return;
            case "cfpat": _g.Para = p with { Shading = p.Shading with { Fore = value } }; return;
            case "shading": _g.Para = p with { Shading = p.Shading with { Percent = Math.Clamp(value, 0, 10000) } }; return;
            case "ls": _g.Para = p with { ListOverride = value }; return;
            case "ilvl": _g.Para = p with { ListLevel = Math.Clamp(value, 0, 8) }; return;
            case "outlinelevel": _g.Para = p with { Outline = value }; return;
            case "tqr": _g.Para = p with { TabKind = (HTabKind.Right, p.TabKind.Leader) }; return;
            case "tqc": _g.Para = p with { TabKind = (HTabKind.Center, p.TabKind.Leader) }; return;
            case "tqdec": _g.Para = p with { TabKind = (HTabKind.Decimal, p.TabKind.Leader) }; return;
            case "tldot" or "tlmdot": _g.Para = p with { TabKind = (p.TabKind.Kind, "DOT") }; return;
            case "tlhyph": _g.Para = p with { TabKind = (p.TabKind.Kind, "DASH") }; return;
            case "tlul" or "tlth" or "tleq": _g.Para = p with { TabKind = (p.TabKind.Kind, "SOLID") }; return;
            case "tx" or "tb":
                _g.Para = p with { Tabs = (p.Tabs ?? TabList.Empty).Add(value, p.TabKind.Kind, p.TabKind.Leader ?? "NONE"), TabKind = default };
                return;

            // Text
            case "par" or "line" or "tab" or "page" or "emdash" or "endash" or "bullet" or "lquote" or "rquote" or "ldblquote"
                or "rdblquote" or "enspace" or "qmspace" or "emspace" when _g.Dest != Dest.Text:
                return;
            case "par": EndParagraph(_g.Story, force: true); return;
            case "sect": EndParagraph(_body, force: false); CloseTable(_body); NewSection(); return;
            case "page":
                EndParagraph(_g.Story, force: false);
                _g.Story.PageBreak = true;
                return;
            case "line": AddInline(new HLineBreak(Format(_g.Char))); return;
            case "tab": AddInline(new HTab(Format(_g.Char))); return;
            case "emdash": Text("—"); return;
            case "endash": Text("–"); return;
            case "bullet": Text("•"); return;
            case "lquote": Text("‘"); return;
            case "rquote": Text("’"); return;
            case "ldblquote": Text("“"); return;
            case "rdblquote": Text("”"); return;
            case "enspace" or "qmspace": Text(" "); return;
            case "emspace": Text(" "); return;
            case "chftn":
                // In the body the note itself stands there; in the note's text it is the note's own number, which stays
                // where the text has it ("(1)" keeps it between the brackets).
                if (_g.Story.Note)
                    AddInline(new HNoteNumber(Format(_g.Char)));
                return;
            case "ftnalt": _g.Endnote = true; return;
        }

        if (Borders(word, parameter) || Table(word, parameter) || Lists(word, parameter) || Picture(word, parameter) || Page(word, parameter))
            return;
    }

    /// <summary>Starts a destination; false for words that aren't one.</summary>
    private bool Destination(string word, int? parameter)
    {
        switch (word)
        {
            case "fonttbl":
                _g.Dest = Dest.FontTable;
                return true;
            case "colortbl":
                _g.Dest = Dest.ColorTable;
                _colors.Clear();
                return true;
            case "stylesheet":
                _g.Dest = Dest.StyleSheet;
                return true;
            case "info":
                _g.Dest = Dest.Info;
                return true;
            case "title" when _g.Dest == Dest.Info:
                _g.Dest = Dest.Title;
                _collected.Clear();
                _g.Closer = () => _document.Title = _collected.ToString().Trim() is { Length: > 0 } title ? title : null;
                return true;
            case "listtable":
                _g.Dest = Dest.ListTable;
                return true;
            case "listoverridetable":
                _g.Dest = Dest.ListOverrideTable;
                return true;
            case "leveltext" when _g.Dest == Dest.ListTable:
                _g.Dest = Dest.LevelText;
                _collected.Clear();
                _g.Closer = EndLevelText;
                return true;
            case "pict":
                StartPicture();
                return true;
            case "shp" when _g.Dest == Dest.Text:
                StartShape();
                return true;
            case "shpinst" when _g.Shape is { } && _g.Dest == Dest.Text:
                _g.Dest = Dest.Shape;
                return true;
            case "picprop" when _g.Dest == Dest.Picture && _picture is { } described:
                _g.Dest = Dest.Shape;
                _g.Shape = described.Properties;
                return true;
            case "sp" when _g.Dest == Dest.Shape:
                return true;
            case "sn" when _g.Dest == Dest.Shape && _g.Shape is { } named:
                _g.Dest = Dest.ShapeName;
                named.Name.Clear();
                return true;
            case "sv" when _g.Dest == Dest.Shape && _g.Shape is { } valued:
                StartShapeValue(valued);
                return true;
            case "shptxt" when _g.Dest == Dest.Shape && _g.Shape is { } holder:
                StartShapeText(holder);
                return true;
            case "shprslt" when _g.Shape is { } drawn:
                // A picture shape, a text box or a drawing read from the shape itself: the result is another copy of
                // it, for programs without shapes. Other shapes are read from it.
                drawn.Result = true;
                if (drawn.Picture is not null || drawn.Text is not null || DrawnKind(drawn) is not null)
                    _g.Dest = Dest.Skip;
                return true;
            case "shppict" or "shp" or "shprslt" or "object" or "result" or "upr" or "ud":
                return true; // a wrapper: its content is read as text
            case "nesttableprops":
                // The definition of a nested table's row, before its \nestrow.
                _g.NestedRow = true;
                return true;
            case "footnote":
                StartNote();
                return true;
            case "header" or "headerl" or "headerr" or "headerf" or "footer" or "footerl" or "footerr" or "footerf":
                StartHeaderFooter(word);
                return true;
            case "field":
                _g.Field = new FieldContext();
                return true;
            case "fldinst" when _g.Field is not null:
                _g.Dest = Dest.FieldInstruction;
                return true;
            case "fldrslt" when _g.Field is not null:
                StartFieldResult(_g.Field);
                return true;
            case "bkmkstart":
                _g.Dest = Dest.BookmarkStart;
                _collected.Clear();
                _g.Closer = () =>
                {
                    if (_collected.ToString().Trim() is { Length: > 0 } name)
                        AddInline(new HBookmark(name));
                };
                return true;
            case "falt" when _g.Dest == Dest.FontTable:
                // The font's other name, used where the font is not installed (as Word's w:altName).
                _g.Dest = Dest.FontAlternate;
                _fontAlternate.Clear();
                return true;
            case "nonshppict" or "listtext" or "pntext" or "xe" or "tc" or "txe" or "rxe" or "bkmkend" or "template" or "comment" or "author" or "operator" or "company" or "manager" or "category"
                or "keywords" or "subject" or "doccomm" or "hlinkbase" or "creatim" or "revtim" or "printim" or "buptim"
                or "objdata" or "datafield" or "formfield" or "fname" or "falt" or "panose" or "nonesttables" or "shptxt":
                _g.Dest = Dest.Skip;
                return true;
        }
        if (_g.Dest == Dest.Info)
        {
            // Other information groups (author, company, dates, ...).
            _g.Dest = Dest.Skip;
            return true;
        }
        return false;
    }

    private void Symbol(string symbol)
    {
        switch (symbol)
        {
            case "*":
                _g.Ignorable = true;
                return;
            case "~":
                Text(" ");
                return;
            case "_":
                Text("‑");
                return;
            case "-":
                return; // optional hyphen
            case "\\" or "{" or "}":
                Pending([(byte)symbol[0]]);
                return;
            case "|" or ":":
                return; // formula and index characters
        }
    }

    private void Unicode(int value)
    {
        var character = value < 0 ? value + 65536 : value;
        if (_g.Dest == Dest.Picture)
            return;
        Decoded(((char)character).ToString());
        _skipFallback = _g.Uc;
    }

    // ───────────────────────── Text ─────────────────────────

    /// <summary>Queues bytes to decode with the current font's code page.</summary>
    private void Pending(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
            return;
        var codePage = CodePage();
        if (_pending.Count > 0 && codePage != _pendingCodePage)
            Flush();
        _pendingCodePage = codePage;
        foreach (var b in bytes)
            _pending.Add(b);
    }

    /// <summary>Decodes the queued bytes into the current destination.</summary>
    private void Flush()
    {
        if (_pending.Count == 0)
            return;
        var text = CodePageEncoding(_pendingCodePage).GetString([.. _pending]);
        _pending.Clear();
        Decoded(text);
    }

    private void Text(string text)
    {
        Flush();
        Decoded(text);
    }

    private void Decoded(string text)
    {
        switch (_g.Dest)
        {
            case Dest.Text:
                if (!_g.Char.Hidden)
                    AddText(text);
                break;
            case Dest.FontTable:
                FontName(text);
                break;
            case Dest.ColorTable:
                foreach (var c in text)
                {
                    if (c == ';')
                    {
                        Definitions(_colors.Count, "colours");
                        _colors.Add(_colors.Count == 0 && _red == 0 && _green == 0 && _blue == 0 ? null : $"#{_red:X2}{_green:X2}{_blue:X2}");
                        _red = _green = _blue = 0;
                    }
                }
                break;
            case Dest.StyleSheet:
                // Only the new text can hold the ';' that ends the name: the text collected before had none.
                var before = _collected.Length;
                _collected.Append(text);
                if (text.IndexOf(';') is >= 0 and var semicolon)
                {
                    var name = _collected.ToString(0, before + semicolon).Split(',')[0].Trim();
                    if (_styleId >= 0 && _characterStyle)
                    {
                        if (!_characterStyles.ContainsKey(_styleId))
                            Definitions(_characterStyles.Count, "styles");
                        if (name.Length > 0)
                            _characterStyles[_styleId] = name;
                    }
                    else if (_styleId >= 0)
                    {
                        if (!_styles.ContainsKey(_styleId))
                            Definitions(_styles.Count, "styles");
                        _styles[_styleId] = (name, _g.Char, _g.Para);
                    }
                    _collected.Clear();
                    _styleId = -1;
                    _characterStyle = false;
                }
                break;
            case Dest.Title or Dest.LevelText or Dest.BookmarkStart:
                _collected.Append(text);
                break;
            case Dest.FontAlternate:
                if (_fontAlternate.Length < 256)
                    _fontAlternate.Append(text);
                break;
            case Dest.FieldNumber when _g.Number is { } number && (number.Shown?.Length ?? 0) < 32:
                number.Shown += text;
                break;
            case Dest.FieldInstruction:
                _g.Field?.Instruction.Append(text);
                break;
            case Dest.ShapeName when _g.Shape is { } shape && shape.Name.Length < 64:
                shape.Name.Append(text);
                break;
            case Dest.ShapeValue when _g.Shape is { } shape && shape.Value.Length < 256:
                shape.Value.Append(text);
                break;
            case Dest.RevisionTable:
                RevisionAuthor(text);
                break;
            case Dest.AnnotationId when _collected.Length < 256:
                _collected.Append(text);
                break;
            case Dest.AnnotationInitials when _annotationInitials.Length < 256:
                _annotationInitials.Append(text);
                break;
            case Dest.AnnotationAuthor when _annotationAuthor.Length < 256:
                _annotationAuthor.Append(text);
                break;
        }
    }

    private void FontName(string text)
    {
        foreach (var c in text)
        {
            if (c != ';')
            {
                _collected.Append(c);
                continue;
            }
            if (_fontIndex >= 0)
            {
                if (!_fonts.ContainsKey(_fontIndex))
                    Definitions(_fonts.Count, "fonts");
                var codePage = _fontCodePage > 0 ? _fontCodePage : CharsetCodePage(_fontCharset);
                var eastAsian = _fontCharset is 128 or 129 or 130 or 134 or 136;
                var name = _collected.ToString().Trim();
                _fonts[_fontIndex] = (name, codePage, eastAsian);
                if (name.Length > 0 && _fontAlternate.ToString().Trim() is { Length: > 0 } alternate && !alternate.Equals(name, StringComparison.OrdinalIgnoreCase))
                    _document.FontAlternates.TryAdd(name, alternate);
            }
            _fontAlternate.Clear();
            _collected.Clear();
            _fontIndex = _fontCharset = -1;
            _fontCodePage = 0;
        }
    }

    /// <summary>The code page text is decoded with: the font's, else the document's.</summary>
    private int CodePage()
    {
        if (_g.Dest is Dest.FontTable or Dest.FontAlternate)
            return _fontCodePage > 0 ? _fontCodePage : CharsetCodePage(_fontCharset) is > 0 and var charset ? charset : _ansiCodePage;
        var font = _g.Char.Font >= 0 ? _g.Char.Font : _defaultFont;
        return _fonts.TryGetValue(font, out var entry) && entry.CodePage > 0 ? entry.CodePage : _ansiCodePage;
    }

    /// <summary>Windows code page of an RTF \fcharset; 0 for the document's own.</summary>
    internal static int CharsetCodePage(int charset) => charset switch
    {
        77 => 10000,
        128 => 932,
        129 => 949,
        130 => 1361,
        134 => 936,
        136 => 950,
        161 => 1253,
        162 => 1254,
        163 => 1258,
        177 => 1255,
        178 => 1256,
        186 => 1257,
        204 => 1251,
        222 => 874,
        238 => 1250,
        // Symbol fonts: each byte is the font's code (SymbolFonts maps the codes to Unicode).
        2 => 28591,
        255 => 437,
        _ => 0,
    };

    private static readonly Dictionary<int, Encoding> Encodings = [];

    private static Encoding CodePageEncoding(int codePage)
    {
        lock (Encodings)
        {
            if (Encodings.TryGetValue(codePage, out var known))
                return known;
            Encoding encoding;
            try
            {
                encoding = System.Text.Encoding.GetEncoding(codePage);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                encoding = System.Text.Encoding.GetEncoding(1252);
            }
            Encodings[codePage] = encoding;
            return encoding;
        }
    }

    private void AddText(string text)
    {
        var format = Format(_g.Char);
        var inlines = TextSink();
        // Text set in Wingdings, Symbol & co.: the characters their codes show, drawn from the font where it is installed.
        if (SymbolFonts.IsSymbolFont(format.Font))
        {
            foreach (var piece in SymbolFonts.Runs(text, format))
                AddText(inlines, piece.Text, piece.Format);
            return;
        }
        AddText(inlines, text, format);
    }

    private void AddText(List<HInline> inlines, string text, HCharFormat format)
    {
        if (_runs.TryGetValue(inlines, out var run))
        {
            if (run.Format.SameLayout(format))
            {
                run.Text.Append(text);
                run.Format = format;
                return;
            }
            EndRun(inlines);
        }
        _runs[inlines] = new TextRun(text, format);
    }

    /// <summary>Adds the run still collecting text at the end of <paramref name="inlines"/> to them.</summary>
    private void EndRun(List<HInline> inlines)
    {
        if (_runs.Remove(inlines, out var run))
            inlines.Add(new HText(run.Text.ToString(), run.Format));
    }

    private void AddInline(HInline inline)
    {
        // Tabs and line breaks in deleted text are deleted too.
        var inlines = inline is HTab or HLineBreak ? TextSink() : NotDeleted();
        EndRun(inlines);
        inlines.Add(inline);

        List<HInline> NotDeleted()
        {
            EndDeletion();
            return _g.Sink ?? _g.Story.Inlines;
        }
    }

    /// <summary>Refuses a font, colour, style or list table with more entries than a document may have objects.</summary>
    private void Definitions(int count, string what)
    {
        if (count >= _budget.Limits.MaxObjects)
            throw DocumentLimits.Exceeded($"The RTF file defines more than {DocumentLimits.Count(_budget.Limits.MaxObjects)} {what}.");
    }

    private HCharFormat Format(CharProps c)
    {
        string? font = null, eastAsian = null;
        var index = c.Font >= 0 ? c.Font : _defaultFont;
        if (_fonts.TryGetValue(index, out var entry) && entry.Name.Length > 0)
        {
            font = entry.Name;
            eastAsian = entry.EastAsian ? entry.Name : null;
        }
        return new HCharFormat(
            Bold: c.Bold ? true : null,
            Italic: c.Italic ? true : null,
            Underline: c.Underline ? true : null,
            Strike: c.Strike ? true : null,
            Superscript: c.Superscript ? true : null,
            Subscript: c.Subscript ? true : null,
            Size: c.HalfPoints * 50,
            Font: font,
            EastAsianFont: eastAsian,
            Color: c.Color > 0 && c.Color < _colors.Count ? _colors[c.Color] : null,
            Shade: c.Shade > 0 && c.Shade < _colors.Count ? _colors[c.Shade] : null,
            Layout: RevisionLayout(c, c.RightToLeft ? new HCharLayout(RightToLeft: true) : null));
    }

    /// <summary>
    /// The model's paragraph format. A right-to-left paragraph's Align, Left and Right name its start (right) and end
    /// side, so RTF's left and right ones (\ql, \qr, \li, \ri) change places there; \lin and \rin already are the start
    /// and end.
    /// </summary>
    private HParaFormat Format(ParaProps p) => new(
        Align: p.RightToLeft ? p.Align switch { HAlign.Left => HAlign.Right, HAlign.Right => HAlign.Left, var other => other } : p.Align,
        Left: HwpxUnits.FromTwips(p.Start ?? (p.RightToLeft ? p.Right : p.Left)),
        Right: HwpxUnits.FromTwips(p.End ?? (p.RightToLeft ? p.Left : p.Right)),
        RightToLeft: p.RightToLeft ? true : null,
        FirstLine: HwpxUnits.FromTwips(p.FirstLine),
        Before: HwpxUnits.FromTwips(p.Before),
        After: HwpxUnits.FromTwips(p.After),
        LineSpacing: p.Line switch
        {
            0 => new HLineSpacing(HLineSpacingKind.Percent, SingleLinePercent),
            < 0 => new HLineSpacing(HLineSpacingKind.Fixed, HwpxUnits.FromTwips(-p.Line)),
            _ when p.Multiple => new HLineSpacing(HLineSpacingKind.Percent, (int)Math.Round(p.Line / 240.0 * SingleLinePercent)),
            _ => new HLineSpacing(HLineSpacingKind.AtLeast, HwpxUnits.FromTwips(p.Line)),
        },
        KeepWithNext: p.KeepNext ? true : null,
        KeepLines: p.Keep ? true : null,
        Tabs: TabStops(p),
        Fill: Fill(p.Shading),
        Borders: p.Box is { Visible: true } box ? box.Borders : null,
        Layout: ParagraphBox(p));

    /// <summary>
    /// The paragraph's tab stops as the model has them: measured from its start indent (RTF measures from the margin),
    /// in order; null when it has none.
    /// </summary>
    private static List<HTabStop>? TabStops(ParaProps p)
    {
        if (p.Tabs is not { Count: > 0 } tabs)
            return null;
        var indent = p.Start ?? (p.RightToLeft ? p.Right : p.Left);
        return [.. tabs.Stops.OrderBy(t => t.Position).Select(t => t with { Position = Math.Max(0, HwpxUnits.FromTwips(t.Position - indent)) })];
    }

    /// <summary>
    /// A paragraph's tab stops as read (positions in twips from the margin). It is never changed, so the copies of the
    /// properties each group makes share it.
    /// </summary>
    private sealed class TabList
    {
        /// <summary>Stops a paragraph keeps (Word allows 64); further \tx are ignored.</summary>
        private const int MaxStops = 256;

        public static readonly TabList Empty = new([]);

        private TabList(List<HTabStop> stops) => Stops = stops;

        public IReadOnlyList<HTabStop> Stops { get; }

        public int Count => Stops.Count;

        /// <summary>A list with one more stop (one at the same position is replaced).</summary>
        public TabList Add(int position, HTabKind kind, string leader)
        {
            if (Stops.Count >= MaxStops)
                return this;
            var stops = Stops.Where(t => t.Position != position).ToList();
            stops.Add(new HTabStop(position, kind, leader));
            return new TabList(stops);
        }
    }

    // ───────────────────────── Paragraphs and sections ─────────────────────────

    /// <summary>Ends the paragraph of <paramref name="story"/>; without <paramref name="force"/>, only one with content.</summary>
    private void EndParagraph(Story story, bool force)
    {
        EndDeletion();
        EndRun(story.Inlines);
        if (!force && story.Inlines.Count == 0)
            return;
        _budget.Paragraph();
        var para = _g.Para;
        var paragraph = new HParagraph
        {
            Format = Format(para),
            MarkFormat = Format(_g.Char),
            PageBreakBefore = para.PageBreakBefore || story.PageBreak,
            HeadingLevel = Heading(para),
            List = ListOf(para, _g.Char),
        };
        story.PageBreak = false;
        paragraph.Inlines.AddRange(story.Inlines);
        story.Inlines.Clear();
        // A paragraph in a cell goes to the table of its level; tables nested deeper end before it.
        var depth = TableDepth(para);
        CloseTables(story, depth);
        if (depth > 0)
            TableAt(story, depth).Cell.Add(paragraph);
        else
            story.Blocks.Add(paragraph);
    }

    private int Heading(ParaProps p)
    {
        if (p.Outline is >= 0 and < 9)
            return p.Outline + 1;
        if (p.Style >= 0 && _styles.TryGetValue(p.Style, out var style)
            && style.Name.StartsWith("heading ", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(style.Name.AsSpan(8), NumberStyles.Integer, CultureInfo.InvariantCulture, out var level) && level is >= 1 and <= 9)
            return level;
        return 0;
    }

    private void NewSection()
    {
        ApplyPage();
        _section = NewWordSection();
        _document.Sections.Add(_section);
        _body.Blocks = _section.Blocks;
    }

    // ───────────────────────── Notes, headers, footers, fields ─────────────────────────

    private void StartNote()
    {
        var parent = _g.Sink ?? _g.Story.Inlines;
        var story = new Story { Note = true };
        _g.Story = story;
        _g.Sink = null;
        _g.Para = ParaProps.Default;
        _budget.Object();
        var level = _budget.Enter();
        var group = _g;
        _g.Closer = () =>
        {
            var inner = _g;
            _g = group; // end the note's last paragraph with the note's own properties
            EndParagraph(story, force: false);
            CloseTable(story);
            _g = inner;
            level.Dispose();
            var note = new HNote(group.Endnote);
            note.Blocks.AddRange(story.Blocks);
            // Word's notes start with their number (\chftn) and a space; the layout puts the number there itself.
            if (note.Blocks.FirstOrDefault() is HParagraph first && first.Inlines.FindIndex(i => i is not HNoteNumber) is var index and > 0
                && first.Inlines[index] is HText { Text: var leading } text)
                first.Inlines[index] = new HText(leading.TrimStart(), text.Format);
            EndRun(parent);
            parent.Add(note);
        };
    }

    private void StartHeaderFooter(string word)
    {
        var story = new Story();
        _g.Story = story;
        _g.Sink = null;
        _g.Para = ParaProps.Default;
        var section = _section;
        var group = _g;
        _g.Closer = () =>
        {
            var inner = _g;
            _g = group;
            EndParagraph(story, force: false);
            CloseTable(story);
            _g = inner;
            // First-page ones count when the section has a different first page (\titlepg); see ApplyPage.
            if (word.EndsWith('f'))
            {
                if (word.StartsWith("header", StringComparison.Ordinal))
                    _firstHeaders[section] = story.Blocks;
                else
                    _firstFooters[section] = story.Blocks;
                return;
            }
            var pages = word is "headerl" or "footerl" ? HPageType.Even : word is "headerr" or "footerr" ? HPageType.Odd : HPageType.Both;
            var part = new HHeaderFooter(pages);
            part.Blocks.AddRange(story.Blocks);
            (word.StartsWith("header", StringComparison.Ordinal) ? section.Headers : section.Footers).Add(part);
        };
    }

    private void StartFieldResult(FieldContext field)
    {
        var instruction = field.Instruction.ToString().Trim();
        var name = instruction.Split(' ', 2)[0].ToUpperInvariant();
        switch (name)
        {
            case "HYPERLINK" when LinkTarget(instruction) is { } target:
                var link = new HLink(target);
                AddInline(link);
                // Links in links nest in the writers too: each counts as a level.
                _g.Link?.Dispose();
                _g.Link = _budget.Enter();
                _g.Sink = link.Content;
                break;
            case "PAGE" or "NUMPAGES" or "SECTIONPAGES":
                _g.Number = new HField(name == "PAGE" ? HFieldKind.PageNumber : HFieldKind.TotalPages, Format(_g.Char));
                AddInline(_g.Number);
                _g.Dest = Dest.FieldNumber;
                break;
        }
    }

    /// <summary>The URL of HYPERLINK "url", or "#bookmark" for HYPERLINK \l "bookmark".</summary>
    private static string? LinkTarget(string instruction)
    {
        var parts = instruction.Split('"');
        var local = instruction.Contains("\\l", StringComparison.Ordinal);
        for (var i = 1; i < parts.Length; i += 2)
        {
            if (parts[i].Length > 0)
                return local && !parts[i].Contains("://", StringComparison.Ordinal) ? "#" + parts[i] : parts[i];
        }
        var bare = instruction.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return bare.Length > 1 && !bare[1].StartsWith('\\') ? bare[1] : null;
    }

    // ───────────────────────── Page setup ─────────────────────────

    /// <param name="RightToLeft">\rtlsect: the columns run from the right.</param>
    /// <param name="TitlePage">\titlepg: the first page has its own header and footer (\headerf, \footerf).</param>
    private record struct PageProps(int Width, int Height, int Left, int Right, int Top, int Bottom, int HeaderFromEdge, int FooterFromEdge,
        int Gutter, bool Landscape, int Columns, int ColumnGap, bool Set, bool RightToLeft = false, bool TitlePage = false)
    {
        public static PageProps Default => new(12240, 15840, 1800, 1800, 1440, 1440, 720, 720, 0, false, 1, 720, false);
    }

    private bool Page(string word, int? parameter)
    {
        var value = parameter ?? 0;
        var document = _documentPage;
        var section = _sectionPage;
        switch (word)
        {
            case "paperw": _documentPage = document with { Width = value, Set = true }; _sectionPage = section with { Width = value, Set = true }; break;
            case "paperh": _documentPage = document with { Height = value, Set = true }; _sectionPage = section with { Height = value, Set = true }; break;
            case "margl": _documentPage = document with { Left = value, Set = true }; _sectionPage = section with { Left = value, Set = true }; break;
            case "margr": _documentPage = document with { Right = value, Set = true }; _sectionPage = section with { Right = value, Set = true }; break;
            case "margt": _documentPage = document with { Top = value, Set = true }; _sectionPage = section with { Top = value, Set = true }; break;
            case "margb": _documentPage = document with { Bottom = value, Set = true }; _sectionPage = section with { Bottom = value, Set = true }; break;
            case "gutter": _documentPage = document with { Gutter = value, Set = true }; _sectionPage = section with { Gutter = value, Set = true }; break;
            case "landscape": _documentPage = document with { Landscape = true }; _sectionPage = section with { Landscape = true }; break;
            case "sectd": _sectionPage = _documentPage; break;
            case "pgwsxn": _sectionPage = section with { Width = value, Set = true }; break;
            case "pghsxn": _sectionPage = section with { Height = value, Set = true }; break;
            case "marglsxn": _sectionPage = section with { Left = value, Set = true }; break;
            case "margrsxn": _sectionPage = section with { Right = value, Set = true }; break;
            case "margtsxn": _sectionPage = section with { Top = value, Set = true }; break;
            case "margbsxn": _sectionPage = section with { Bottom = value, Set = true }; break;
            case "guttersxn": _sectionPage = section with { Gutter = value, Set = true }; break;
            case "headery": _sectionPage = section with { HeaderFromEdge = value, Set = true }; break;
            case "footery": _sectionPage = section with { FooterFromEdge = value, Set = true }; break;
            case "lndscpsxn": _sectionPage = section with { Landscape = true }; break;
            case "cols": _sectionPage = section with { Columns = Math.Clamp(value, 1, 32) }; break;
            case "colsx": _sectionPage = section with { ColumnGap = value }; break;
            case "rtlsect": _sectionPage = section with { RightToLeft = true }; break;
            case "ltrsect": _sectionPage = section with { RightToLeft = false }; break;
            case "titlepg": _sectionPage = section with { TitlePage = parameter != 0 }; break;
            case "pgnstarts": _section.StartPageNumber = value; break;
            case "pgnrestart": _section.StartPageNumber ??= 1; break;
            default: return false;
        }
        return true;
    }

    /// <summary>The current section's page setup into the model.</summary>
    private void ApplyPage()
    {
        var p = _sectionPage;
        if (p.TitlePage)
        {
            // As the DOCX reader: an empty (or missing) first-page header hides the header there; one with content is
            // the first page's.
            var header = _firstHeaders.GetValueOrDefault(_section);
            var footer = _firstFooters.GetValueOrDefault(_section);
            _section.HideFirstHeader = IsBlank(header);
            _section.HideFirstFooter = IsBlank(footer);
            _section.FirstPageHeader = _section.HideFirstHeader ? null : header;
            _section.FirstPageFooter = _section.HideFirstFooter ? null : footer;
        }
        if (p.Columns > 1)
            _section.Columns = new HColumns(p.Columns, HwpxUnits.FromTwips(p.ColumnGap), false, p.RightToLeft);
        if (!p.Set && !p.Landscape)
            return;
        var (width, height) = p.Landscape && p.Width < p.Height ? (p.Height, p.Width) : (p.Width, p.Height);
        // 한글 measures the top margin to the header and the header area under it; Word measures to the body.
        var top = Math.Min(p.HeaderFromEdge, p.Top);
        var bottom = Math.Min(p.FooterFromEdge, p.Bottom);
        _section.Page = new HPage(
            HwpxUnits.FromTwips(width), HwpxUnits.FromTwips(height),
            HwpxUnits.FromTwips(p.Left), HwpxUnits.FromTwips(p.Right),
            HwpxUnits.FromTwips(top), HwpxUnits.FromTwips(bottom),
            HwpxUnits.FromTwips(p.Top - top), HwpxUnits.FromTwips(p.Bottom - bottom),
            HwpxUnits.FromTwips(p.Gutter));
    }
}
