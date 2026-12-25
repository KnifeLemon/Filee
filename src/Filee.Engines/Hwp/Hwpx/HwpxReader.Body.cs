// Paragraphs, runs and their content: text with tabs and line breaks, fields (hyperlinks), bookmarks, notes, page
// numbers, section controls and tables. 한글 keeps tables inside runs like characters; in the model a table is a
// block of its own, so the paragraph around it is split.
//
// 한글's stored line layout (hp:linesegarray) gives text positions in 한글's own count: one per character, line break,
// non-breaking, fixed-width space and hyphen, eight per control (section and column definitions, fields, tabs, tables,
// objects, notes, headers and footers, numbers, bookmarks), as Hancom's HWP 5.0 format document defines them. While a
// paragraph is read, the builder counts both ways, so the stored positions convert to the model's (HLineLayout.Starts).

using System.Text;
using System.Xml.Linq;

namespace Filee.Engines.Hwp.Hwpx;

internal sealed partial class HwpxReader
{
    /// <summary>The pictures of the document's OLE objects, read against one budget (Binary/OlePreview.cs).</summary>
    private Binary.OlePreview.Budget OlePreviews => _olePreviews ??= new Binary.OlePreview.Budget(Package.Limits);

    private Binary.OlePreview.Budget? _olePreviews;

    /// <summary>Fields (fieldBegin … fieldEnd) open in the current paragraph list; hyperlinks may span paragraphs.</summary>
    private List<OpenField> _fields = [];

    /// <summary>Fields begun while <see cref="Nesting.MaxDepth"/> others were open, which are not tracked.</summary>
    private int _untrackedFields;

    /// <summary>Paragraph lists (cells, notes, text boxes ...) around the one being read.</summary>
    private int _depth;

    /// <summary>Highlighter colour between hp:markpenBegin and hp:markpenEnd.</summary>
    private string? _markpen;

    /// <summary>Inside tracked deleted text (hp:deleteBegin … hp:deleteEnd), which the finished document does not show.</summary>
    private bool _deleted;

    /// <summary>Numbering of outline paragraphs (개요) in the current section (secPr outlineShapeIDRef).</summary>
    private string? _outlineNumberingId;

    /// <param name="Guide">
    /// A click-here field (누름틀) nobody has filled in (dirty="0"): its text is the guide 한글 shows on screen in place
    /// of the content, and doesn't print.
    /// </param>
    /// <param name="Comment">A memo's comment, placed where the field ends.</param>
    private sealed record OpenField(string? Id, string? Target, bool Guide, HComment? Comment = null);

    /// <summary>Text that is in the file but not on the printed page: tracked deletions, and for layout click-here guides.</summary>
    private bool Hidden => _deleted || _fields.Exists(f => f.Guide);

    /// <summary>
    /// Paragraphs and tables of a paragraph list (cell, header, footer, note, text box, caption). Lists nested deeper
    /// than <see cref="Nesting.MaxDepth"/> give their text only, as plain paragraphs.
    /// </summary>
    /// <param name="turned">The list's holder draws it vertically (a cell, a text box: <see cref="TextFlow"/>), so it isn't counted as left out.</param>
    private List<HBlock> ReadSubList(XElement? subList, bool turned = false)
    {
        var blocks = new List<HBlock>();
        if (subList is null)
            return blocks;
        if (!turned)
            CountVerticalText(subList);
        using var level = _budget.Enter();
        if (_depth >= Nesting.MaxDepth)
            return Nesting.PlainParagraphs(subList, "p", "t");
        // Fields, highlighting and tracked deletions do not reach into or out of a nested paragraph list.
        var (fields, untracked, markpen, deleted) = (_fields, _untrackedFields, _markpen, _deleted);
        var (inserted, deletion) = (_inserted, (_deletionRevision, _deletion, _deletionParagraph));
        (_fields, _untrackedFields, _markpen, _deleted) = ([], 0, null, false);
        (_inserted, _deletionRevision, _deletion, _deletionParagraph) = (null, null, null, null);
        _depth++;
        try
        {
            foreach (var element in Elements(subList))
            {
                if (element.Name.LocalName == "p")
                    ReadParagraph(element, blocks, null);
                else
                    Skip(element);
            }
        }
        finally
        {
            (_fields, _untrackedFields, _markpen, _deleted) = (fields, untracked, markpen, deleted);
            (_inserted, (_deletionRevision, _deletion, _deletionParagraph)) = (inserted, deletion);
            _depth--;
        }
        return blocks;
    }

    // ───────────────────────── Paragraphs ─────────────────────────

    /// <summary>
    /// Builds the block(s) of one hp:p: a table inside it ends the paragraph so far, becomes a block, and the text
    /// after it continues in a new paragraph with the same format.
    /// </summary>
    private sealed class ParagraphBuilder
    {
        private readonly List<HBlock> _output;
        private readonly List<OpenField> _fields;
        private readonly Stack<List<HInline>> _sinks = new();
        private readonly HParaFormat _format;
        private readonly int _heading;
        private readonly HListRef? _list;
        private readonly bool _keepLayoutRuns;
        private bool _afterTable;
        private List<HBlock>? _objectCaptions;

        /// <summary>What the paragraph holds so far in 한글's text positions, with where each thing starts in the model.</summary>
        private readonly List<Anchor> _anchors = [];
        private int _hangul;
        private int _model;
        private bool _split;

        /// <param name="keepLayoutRuns">Texts are joined only when their layout detail is the same too (read for layout).</param>
        public ParagraphBuilder(List<HBlock> output, List<OpenField> fields, HParaFormat format, int heading, HListRef? list, bool keepLayoutRuns)
        {
            _output = output;
            _keepLayoutRuns = keepLayoutRuns;
            _fields = fields;
            _format = format;
            _heading = heading;
            _list = list;
            Current = NewParagraph(list);
        }

        public HParagraph Current { get; private set; }

        /// <summary>Format of the last run, used for the paragraph mark (the height of an empty paragraph).</summary>
        public HCharFormat MarkFormat { get; set; }

        private List<HInline> Sink => _sinks.Count > 0 ? _sinks.Peek() : Current.Inlines;

        public void Add(HInline inline)
        {
            Settle();
            Sink.Add(inline);
            // The layout's text has a character for each of these (Typesetting/ParagraphText.cs).
            if (inline is HTab or HLineBreak or HImage { Anchor: null } or HShape { Anchor: null } or HTextBox { Anchor: null } or HEquation or HTextObject)
                _model++;
        }

        /// <summary>A memo's comment where its field ends; a memo on nothing (its start just before) is on this point.</summary>
        public void AddComment(HComment comment)
        {
            Settle();
            var sink = Sink;
            if (sink.Count > 0 && sink[^1] is HCommentStart start && ReferenceEquals(start.Comment, comment))
                sink.RemoveAt(sink.Count - 1);
            sink.Add(comment);
        }

        /// <summary>
        /// Counts the next thing of the paragraph: <paramref name="units"/> of 한글's text positions; <paramref name="text"/>
        /// when they are characters the model keeps one to one.
        /// </summary>
        public void Count(int units, bool text = false)
        {
            _anchors.Add(new Anchor(_hangul, _model, text));
            _hangul += units;
        }

        /// <summary>
        /// 한글's stored line starts as positions in the model's paragraph text, or null when one falls inside an object or
        /// past the end, or a table split the paragraph.
        /// </summary>
        public IReadOnlyList<int>? Starts(IEnumerable<int> positions)
        {
            if (_split)
                return null;
            var starts = new List<int>();
            foreach (var position in positions)
            {
                if (position == _hangul)
                {
                    starts.Add(_model);
                    continue;
                }
                var index = LastAnchorAtOrBefore(position);
                if (index < 0 || position > _hangul)
                    return null;
                var anchor = _anchors[index];
                var offset = position - anchor.Hangul;
                if (offset > 0 && !anchor.Text)
                    return null;
                starts.Add(anchor.Model + offset);
            }
            return starts;
        }

        /// <summary>
        /// The index of the last anchor at or before <paramref name="position"/>, -1 when none is. Anchors are added in
        /// order and counts are never negative, so their positions only grow.
        /// </summary>
        private int LastAnchorAtOrBefore(int position)
        {
            var (low, high) = (0, _anchors.Count);
            while (low < high)
            {
                var middle = (low + high) >>> 1;
                if (_anchors[middle].Hangul <= position)
                    low = middle + 1;
                else
                    high = middle;
            }
            return low - 1;
        }

        private readonly record struct Anchor(int Hangul, int Model, bool Text);

        /// <summary>
        /// The sink whose last inline is text still being joined: its text is <see cref="_joined"/> and its format
        /// <see cref="_joinedFormat"/>, written into the inline by <see cref="Settle"/> before anything else touches the
        /// paragraph. Joining in a builder keeps a run of many small texts (each hp:nbSpace is one) linear.
        /// </summary>
        private List<HInline>? _joining;
        private readonly System.Text.StringBuilder _joined = new();
        private HCharFormat _joinedFormat;

        private bool Joins(HCharFormat before, HCharFormat format) =>
            (_keepLayoutRuns ? before.SameLayout(format) : before == format) && before.Layout?.Inserted == format.Layout?.Inserted;

        /// <summary>Adds text, joined to the previous text when it has the same format.</summary>
        public void AddText(string text, HCharFormat format)
        {
            if (text.Length == 0)
                return;
            _model += text.Length;
            var sink = Sink;
            if (_joining is not null && ReferenceEquals(_joining, sink) && Joins(_joinedFormat, format))
            {
                _joined.Append(text);
                _joinedFormat = format;
                return;
            }
            Settle();
            // Text joins the run before it, not an equation or a ruby (which are text too).
            if (sink.Count > 0 && sink[^1] is HText last and not (HEquation or HTextObject) && Joins(last.Format, format))
            {
                _joined.Clear().Append(last.Text).Append(text);
                _joinedFormat = format;
                _joining = sink;
            }
            else
                sink.Add(new HText(text, format));
        }

        /// <summary>Writes the text being joined into its inline.</summary>
        private void Settle()
        {
            if (_joining is null)
                return;
            _joining[^1] = new HText(_joined.ToString(), _joinedFormat);
            _joining = null;
            _joined.Clear();
        }

        public void OpenLink(string target)
        {
            Settle();
            // Links in links beyond the limit keep their text in the link around them.
            if (_sinks.Count >= Nesting.MaxDepth)
            {
                _sinks.Push(Sink);
                return;
            }
            var link = new HLink(target);
            Sink.Add(link);
            _sinks.Push(link.Content);
        }

        public void CloseLink()
        {
            if (_sinks.Count > 0)
                _sinks.Pop();
        }

        public void Table(HTable table)
        {
            Settle();
            // A table set as a character sits on its paragraph's line like a letter, so a centred or right-aligned
            // paragraph moves it. A justified paragraph's last line starts at the left, so the table stays there.
            if (table.AsCharacter && _format.Align is HAlign.Center or HAlign.Right)
                table.Align = _format.Align.Value;
            // Breaks and column changes have no place on a table, so they keep an empty paragraph in front of it.
            if (HasContent || Current.PageBreakBefore || Current.ColumnBreakBefore || Current.ColumnsChange is not null)
            {
                Emit();
                _split = true;
            }
            else if (!_split)
            {
                // Nothing of the paragraph before the table: the part after it is the paragraph, and its text starts
                // where the model's count does (the table is no text), so the stored lines still map.
                table.OpensParagraph = true;
                // What the paragraph's controls asked of its page goes with the table that starts it.
                table.PageHiding = Current.PageHiding;
            }
            _output.Add(table);
            // The rest of a list item is not numbered again.
            Current = NewParagraph(_list is null ? null : _list with { Numbered = false });
            _afterTable = true;
        }

        /// <summary>Keep captions in reading order after the anchor paragraph, even when more text follows the object.</summary>
        public void AddObjectCaption(List<HBlock> blocks) => (_objectCaptions ??= []).AddRange(blocks);

        public void Finish()
        {
            Settle();
            if (!_afterTable || HasContent)
                Emit();
            if (_objectCaptions is not null)
                _output.AddRange(_objectCaptions);
        }

        private bool HasContent => Current.Inlines.Any(i => i is not HLink { Content.Count: 0 });

        private void Emit()
        {
            Settle();
            Current.MarkFormat = MarkFormat;
            _output.Add(Current);
        }

        private HParagraph NewParagraph(HListRef? list)
        {
            Settle();
            Current = new HParagraph { Format = _format, HeadingLevel = _heading, List = list };
            _sinks.Clear();
            // A hyperlink that started in an earlier paragraph (or before a table) continues here.
            foreach (var field in _fields.Where(f => f.Target is not null))
                OpenLink(field.Target!);
            return Current;
        }
    }

    private void ReadParagraph(XElement p, List<HBlock> output, SectionState? section)
    {
        _budget.Paragraph();
        var shape = ParaShapeOf(Attr(p, "paraPrIDRef"));
        var (heading, list) = HeadingAndList(shape, Attr(p, "styleIDRef"));
        var builder = new ParagraphBuilder(output, _fields, shape.Format, heading, list, _forLayout) { MarkFormat = CharFormat(null) };
        var first = output.Count;
        HLineLayout? lines = null;
        builder.Current.PageBreakBefore = Flag(p, "pageBreak") || shape.PageBreakBefore;
        builder.Current.ColumnBreakBefore = Flag(p, "columnBreak");

        foreach (var child in Elements(p))
        {
            switch (child.Name.LocalName)
            {
                case "run":
                    Run(child, builder, section);
                    break;
                case "linesegarray":
                    lines = LineLayout(child);
                    break;
                default:
                    Skip(child);
                    break;
            }
        }
        builder.Finish();
        // The stored lines belong to the whole 한글 paragraph: they go with its first part when a table splits it. A
        // table that is all the paragraph holds, as a character, is its line.
        if (lines is not null && output.Skip(first).OfType<HParagraph>().FirstOrDefault() is { } part)
            part.Lines = lines with { Starts = builder.Starts(lines.Segments.Select(s => s.TextPosition)) };
        if (lines is not null && output.Count == first + 1 && output[first] is HTable { OpensParagraph: true, AsCharacter: true } opening)
            opening.Line = lines.Segments[0];
    }

    /// <summary>The layout cache 한글 stores with a paragraph (hp:linesegarray); null when it holds no lines.</summary>
    private HLineLayout? LineLayout(XElement array)
    {
        var segments = Children(array, "lineseg").Select(s => new HLineSegment(
            Int(s, "textpos"), Int(s, "vertpos"), Int(s, "vertsize"), Int(s, "textheight"), Int(s, "baseline"), Int(s, "spacing"),
            Int(s, "horzpos"), Int(s, "horzsize"), Int(s, "flags"))).ToList();
        return segments.Count == 0 ? null : new HLineLayout(segments, _estimatedLines);
    }

    /// <summary>
    /// Heading level and list of a paragraph shape. Outline paragraphs (개요) are headings; when the section's outline
    /// numbering shows a number for their level (1., 가., ...), they are numbered too.
    /// </summary>
    private (int Heading, HListRef? List) HeadingAndList(ParaShape shape, string? styleId)
    {
        var heading = 0;
        HListRef? list = null;
        switch (shape.HeadingType)
        {
            case "OUTLINE":
                {
                    heading = Math.Min(shape.HeadingLevel + 1, 9);
                    var numbering = Numbering(shape.HeadingId is { Length: > 0 } id && id != "0" ? id : _outlineNumberingId);
                    if (numbering is not null && shape.HeadingLevel < numbering.Levels.Count && HasCounter(numbering.Levels[shape.HeadingLevel].Text))
                        list = new HListRef(numbering, shape.HeadingLevel, Numbered: true);
                    break;
                }
            case "NUMBER" or "NUMBERING" or "BULLET":
                {
                    var numbering = shape.HeadingType == "BULLET" ? Bullet(shape.HeadingId) : Numbering(shape.HeadingId);
                    if (numbering is { Levels.Count: > 0 })
                        list = new HListRef(numbering, Math.Min(shape.HeadingLevel, numbering.Levels.Count - 1), Numbered: true);
                    break;
                }
        }
        return (heading > 0 ? heading : StyleHeadingLevel(styleId), list);
    }

    // ───────────────────────── Runs ─────────────────────────

    private void Run(XElement run, ParagraphBuilder builder, SectionState? section)
    {
        var format = CharFormat(Attr(run, "charPrIDRef"));
        builder.MarkFormat = format;
        foreach (var item in Elements(run))
        {
            switch (item.Name.LocalName)
            {
                case "t":
                    Text(item, builder, format);
                    break;
                case "secPr":
                    builder.Count(8);
                    break; // read by ReadTopParagraph
                case "ctrl":
                    foreach (var control in Elements(item))
                    {
                        builder.Count(8);
                        Control(control, builder, format, section);
                    }
                    break;
                case "tbl":
                    builder.Count(8);
                    builder.Table(Table(item));
                    break;
                case "colPr" or "header" or "footer" or "footNote" or "endNote" or "fieldBegin" or "fieldEnd" or "bookmark" or "autoNum" or "newNum" or "pageNum":
                    builder.Count(8);
                    Control(item, builder, format, section); // controls outside hp:ctrl (other producers)
                    break;
                default:
                    builder.Count(8);
                    DrawingObject(item, builder, format);
                    break;
            }
        }
    }

    /// <summary>
    /// How a section's, cell's or text box's text runs (secPr, subList textDirection): 세로쓰기 (VERTICAL: Hangul and
    /// Hanja upright, Latin on its side), or with Latin upright too (VERTICALALL).
    /// </summary>
    private static HTextFlow TextFlow(XElement? subList) => Attr(subList, "textDirection") switch
    {
        "VERTICAL" => HTextFlow.Vertical,
        "VERTICALALL" => HTextFlow.Stacked,
        _ => HTextFlow.Horizontal,
    };

    /// <summary>
    /// Counts text a paragraph list other than a section's, a cell's or a text box's (a header, a note) writes top to
    /// bottom (textDirection VERTICAL / VERTICALALL), which is set horizontally.
    /// </summary>
    private void CountVerticalText(XElement element)
    {
        if (Attr(element, "textDirection")?.StartsWith("VERT", StringComparison.Ordinal) == true)
            _leftOut.Add(HLeftOutKind.VerticalText);
    }

    /// <summary>hp:t: text mixed with tabs, line breaks, special spaces, highlighter and change-tracking marks.</summary>
    private void Text(XElement t, ParagraphBuilder builder, HCharFormat format)
    {
        foreach (var node in t.Nodes())
        {
            if (node is XText text)
            {
                var value = text.Value;
                // 한글 never stores a line break as a character (hp:lineBreak does that), so line ends are only the
                // indentation of pretty-printed files.
                if (value.Contains('\n') || value.Contains('\r'))
                {
                    if (string.IsNullOrWhiteSpace(value))
                        continue;
                    value = value.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal);
                }
                builder.Count(value.Length, text: !Hidden);
                if (!Hidden)
                    builder.AddText(value, Highlighted(format));
                else if (_deleted)
                    AddDeleted(builder, new HText(value, format));
                continue;
            }
            if (node is not XElement element)
                continue;
            switch (element.Name.LocalName)
            {
                case "tab":
                    builder.Count(8);
                    if (!Hidden)
                        builder.Add(new HTab(Highlighted(format)));
                    else if (_deleted)
                        AddDeleted(builder, new HTab(format));
                    break;
                case "lineBreak" or "columnBreak":
                    builder.Count(1);
                    if (!Hidden)
                        builder.Add(new HLineBreak(format));
                    break;
                case "nbSpace":
                    builder.Count(1, text: !Hidden);
                    if (!Hidden)
                        builder.AddText(" ", Highlighted(format));
                    break;
                case "fwSpace":
                    builder.Count(1, text: !Hidden);
                    if (!Hidden)
                        builder.AddText(" ", Highlighted(format)); // fixed-width space: as wide as a digit
                    break;
                case "hyphen":
                    builder.Count(1, text: !Hidden);
                    if (!Hidden)
                        builder.AddText("­", Highlighted(format)); // soft hyphen, shown only at a line end
                    break;
                case "markpenBegin":
                    _markpen = Color(Attr(element, "color")) ?? "#FFFF00";
                    break;
                case "markpenEnd":
                    _markpen = null;
                    break;
                case "deleteBegin":
                    DeleteBegin(element);
                    break;
                case "deleteEnd":
                    DeleteEnd();
                    break;
                case "titleMark":
                    builder.Count(8);
                    break; // title marks only feed a table of contents
                case "insertBegin":
                    _inserted = Revision(element);
                    break; // inserted text is shown as it is, marked as inserted
                case "insertEnd":
                    _inserted = null;
                    break;
                default:
                    Skip(element);
                    break;
            }
        }
    }

    private HCharFormat Highlighted(HCharFormat format) => Inserted(_markpen is null ? format : format with { Shade = _markpen });

    // ───────────────────────── Controls ─────────────────────────

    private void Control(XElement control, ParagraphBuilder builder, HCharFormat format, SectionState? section)
    {
        switch (control.Name.LocalName)
        {
            case "colPr" when section is not null:
                if (section.ColumnsSet)
                {
                    builder.Current.ColumnsChange = Columns(control);
                }
                else
                {
                    section.Current.Columns = Columns(control);
                    section.ColumnsSet = true;
                }
                break;
            case "header" or "footer" when section is not null:
                HeaderFooter(control, section.Current);
                break;
            case "footNote" or "endNote":
                {
                    var note = Note(control, endnote: control.Name.LocalName == "endNote");
                    note.Format = format;
                    builder.Add(note);
                    break;
                }
            case "fieldBegin":
                FieldBegin(control, builder);
                break;
            case "fieldEnd":
                FieldEnd(control, builder);
                break;
            case "bookmark":
                if (Attr(control, "name") is { Length: > 0 } name)
                    builder.Add(new HBookmark(name));
                break;
            case "autoNum":
                switch (Attr(control, "numType"))
                {
                    case "PAGE":
                        builder.Add(new HField(HFieldKind.PageNumber, format));
                        break;
                    case "TOTAL_PAGE":
                        builder.Add(new HField(HFieldKind.TotalPages, format));
                        break;
                    case "FOOTNOTE" or "ENDNOTE":
                        break; // the note's own number, written again by every target format
                    default:
                        // Picture, table and equation numbers: keep the number shown when the file was saved.
                        builder.AddText(Attr(control, "num") ?? "", format);
                        break;
                }
                break;
            case "newNum" when section is not null:
                if (Attr(control, "numType") != "PAGE")
                    break;
                // Read for layout, a new number past the section's first paragraph numbers its own page on.
                if (_forLayout && section.Current.Blocks.Count > 0)
                {
                    builder.Current.NewPageNumber = Math.Max(1, Int(control, "num", 1));
                }
                else if (!section.StartNumberSet)
                {
                    section.Current.StartPageNumber = Math.Max(1, Int(control, "num", 1));
                    section.StartNumberSet = true;
                }
                break;
            case "pageNum" when section is not null:
                section.PageNumber = control;
                break;
            case "pageHiding" when _forLayout:
                builder.Current.PageHiding = new HPageHiding(Flag(control, "hideHeader"), Flag(control, "hideFooter"), Flag(control, "hideMasterPage"),
                    Flag(control, "hideBorder"), Flag(control, "hideFill"), Flag(control, "hidePageNum"));
                break;
            default:
                Skip(control); // hidden comments, index marks, page hiding, page number control, ...
                break;
        }
    }

    /// <summary>A header or footer; 한글 lets a later one replace it from its page on, the model keeps the first.</summary>
    private void HeaderFooter(XElement control, HSection section)
    {
        var pages = Attr(control, "applyPageType") switch
        {
            "EVEN" => HPageType.Even,
            "ODD" => HPageType.Odd,
            _ => HPageType.Both,
        };
        var target = control.Name.LocalName == "header" ? section.Headers : section.Footers;
        if (target.Any(h => h.Pages == pages))
        {
            Skip(control);
            return;
        }
        var subList = Child(control, "subList");
        var item = new HHeaderFooter(pages) { TextFlow = TextFlow(subList) };
        item.Blocks.AddRange(ReadSubList(subList, turned: true));
        target.Add(item);
    }

    private HNote Note(XElement control, bool endnote)
    {
        // The number shows in the section's note format (the autoNum in the note keeps a copy of it).
        // A note keeps its own direction: in a section written vertically notes run with the body, and a note written
        // vertically in a section written across is set vertically in the note area. Either way it isn't left out.
        var subList = Child(control, "subList");
        var note = new HNote(endnote) { Number = Attr(control, "number") is not null ? Math.Max(1, Int(control, "number")) : null, TextFlow = TextFlow(subList) };
        note.Blocks.AddRange(ReadSubList(subList, turned: true));
        // The note starts with its number (an autoNum, skipped) and a space.
        if (note.Blocks.FirstOrDefault() is HParagraph first && first.Inlines.FirstOrDefault() is HText { Text: [' ', ..] } lead)
        {
            if (lead.Text.Length == 1)
                first.Inlines.RemoveAt(0);
            else
                first.Inlines[0] = new HText(lead.Text[1..], lead.Format);
        }
        return note;
    }

    // ───────────────────────── Fields ─────────────────────────

    private void FieldBegin(XElement control, ParagraphBuilder builder)
    {
        string? target = null;
        switch (Attr(control, "type"))
        {
            case "HYPERLINK":
                target = HyperlinkTarget(control);
                break;
            case "BOOKMARK":
                if (Attr(control, "name") is { Length: > 0 } name)
                    builder.Add(new HBookmark(name));
                break;
        }
        // Every paragraph opens the links of all open fields again, so fields begun without an end must not pile up:
        // past the budget's limit the document is refused (the untracked count below is a backstop).
        _budget.Fields(_fields.Count + 1);
        if (_fields.Count >= Nesting.MaxDepth)
        {
            _untrackedFields++;
            return;
        }
        // Other fields (click-here, date, file name, ...) keep their result text, which follows until fieldEnd.
        var guide = _forLayout && Attr(control, "type") == "CLICK_HERE" && Attr(control, "dirty") is "0" or "false";
        // A memo (메모): a comment on the text up to the field's end.
        HComment? memo = null;
        if (Attr(control, "type") == "MEMO" && !Hidden)
        {
            memo = Memo(control);
            builder.Add(new HCommentStart(memo));
        }
        _fields.Add(new OpenField(Attr(control, "id"), target, guide, memo));
        if (target is not null)
            builder.OpenLink(target);
    }

    private void FieldEnd(XElement control, ParagraphBuilder builder)
    {
        var id = Attr(control, "beginIDRef");
        var index = id is null && _untrackedFields > 0 ? -1 : _fields.FindLastIndex(f => id is null || f.Id == id);
        if (index < 0 && _untrackedFields > 0)
        {
            _untrackedFields--;
            return;
        }
        if (index < 0)
            index = _fields.Count - 1;
        if (index < 0)
            return;
        var field = _fields[index];
        _fields.RemoveAt(index);
        if (field.Target is not null)
            builder.CloseLink();
        if (field.Comment is { } memo)
            builder.AddComment(memo);
    }

    /// <summary>
    /// The target of a HYPERLINK field, from its "Command" parameter: the target with ':', '?', ';' and '#' escaped
    /// by a backslash, then ";kind;..." ("url;1;0;0;"). An unescaped '?' starts a bookmark name ("?name" = a
    /// bookmark in this document, "file.hwp?name" one in another file).
    /// </summary>
    internal static string? HyperlinkTarget(XElement fieldBegin)
    {
        var parameters = Descendants(fieldBegin, "stringParam").ToList();
        string? Parameter(string name) => parameters.FirstOrDefault(p => Attr(p, "name") == name)?.Value;

        if (Parameter("Command") is { Length: > 0 } command)
        {
            var target = new StringBuilder();
            for (var i = 0; i < command.Length; i++)
            {
                var c = command[i];
                if (c == '\\' && i + 1 < command.Length)
                {
                    target.Append(command[++i]);
                    continue;
                }
                if (c == ';')
                    break;
                // Producers that do not escape keep a URL's query string ('?') as it is.
                if (c == '?' && !target.ToString().Contains("://", StringComparison.Ordinal))
                    c = '#';
                target.Append(c);
            }
            if (target.Length > 0 && target.ToString() != "#")
                return target.ToString();
        }
        return Parameter("Path") is { Length: > 0 } path ? path : null;
    }

    // ───────────────────────── Tables ─────────────────────────

    private HTable Table(XElement tbl)
    {
        _budget.Object();
        // Column numbers and spans of damaged files stay within the limit, so they can't overflow.
        var maxColumns = _budget.Limits.MaxTableColumns;
        var table = new HTable
        {
            ColumnCount = Math.Clamp(Int(tbl, "colCnt"), 0, maxColumns),
            PageBreak = Attr(tbl, "pageBreak") switch
            {
                "NONE" => HTablePageBreak.None,
                "TABLE" => HTablePageBreak.Table,
                "CELL" => HTablePageBreak.Cell,
                _ => null,
            },
        };
        if (Int(Child(tbl, "sz"), "height") is > 0 and var storedHeight)
            table.StoredHeight = storedHeight;
        var pos = Child(tbl, "pos");
        table.AsCharacter = pos is null || Flag(pos, "treatAsChar");
        if (!table.AsCharacter)
        {
            table.Align = Attr(pos, "horzAlign") switch
            {
                "CENTER" => HAlign.Center,
                "RIGHT" => HAlign.Right,
                _ => HAlign.Left,
            };
            if (table.Align == HAlign.Left && Attr(pos, "horzRelTo") is null or "COLUMN" or "PARA")
                table.Indent = Math.Max(0, Int(pos, "horzOffset"));
            if (Attr(pos, "vertRelTo") is null or "PARA" && Attr(pos, "vertAlign") is null or "TOP")
                table.VerticalOffset = Math.Max(0, Int(pos, "vertOffset"));
        }
        if (Child(tbl, "outMargin") is { } outMargin)
            table.OuterMargin = new HInsets(Int(outMargin, "left"), Int(outMargin, "right"), Int(outMargin, "top"), Int(outMargin, "bottom"));
        if (Child(tbl, "inMargin") is { } inMargin)
            table.CellMargin = new HInsets(Int(inMargin, "left"), Int(inMargin, "right"), Int(inMargin, "top"), Int(inMargin, "bottom"));
        table.Borders = BorderFill(Attr(tbl, "borderFillIDRef"))?.Borders;

        var widths = new List<(int Column, int Span, int Width)>();
        var cellMargins = new HashSet<HInsets?>();
        var headerRows = true;
        foreach (var tr in Children(tbl, "tr"))
        {
            var row = new HRow();
            int? height = null;
            var allHeader = true;
            foreach (var tc in Children(tr, "tc"))
            {
                // Some producers wrap the cell properties in hp:tcPr.
                XElement? Part(string name) => Child(tc, name) ?? Child(Child(tc, "tcPr"), name);
                var address = Part("cellAddr");
                var span = Part("cellSpan");
                var size = Part("cellSz");
                var subList = Child(tc, "subList");
                // Addresses and spans past the widest table read (the budget's MaxTableColumns) are cut there.
                var cell = new HCell
                {
                    Column = address is null ? -1 : Math.Clamp(Int(address, "colAddr"), 0, maxColumns - 1),
                    RowSpan = Math.Max(1, Int(span, "rowSpan", 1)),
                    VerticalAlign = VerticalAlign(Attr(subList, "vertAlign")),
                    TextFlow = TextFlow(subList),
                };
                cell.ColSpan = Math.Clamp(Int(span, "colSpan", 1), 1, maxColumns - Math.Max(0, cell.Column));
                if (BorderFill(Attr(tc, "borderFillIDRef")) is { } borderFill)
                    (cell.Borders, cell.Fill, cell.FillPicture) = borderFill;
                cell.Blocks.AddRange(ReadSubList(subList, turned: true));
                row.Cells.Add(cell);

                if (cell.RowSpan == 1 && Int(size, "height") is > 0 and var h)
                    height = Math.Min(height ?? int.MaxValue, h);
                if (cell.Column >= 0)
                    widths.Add((cell.Column, cell.ColSpan, Int(size, "width")));
                allHeader &= Flag(tc, "header");
                cellMargins.Add(Flag(tc, "hasMargin") && Part("cellMargin") is { } margin
                    ? new HInsets(Int(margin, "left"), Int(margin, "right"), Int(margin, "top"), Int(margin, "bottom"))
                    : null);
            }
            if (row.Cells.Count == 0)
                continue;
            row.Height = height;
            // Header rows (제목 줄) are the leading rows whose cells are all marked as header cells.
            headerRows &= allHeader;
            row.Header = headerRows;
            table.Rows.Add(row);
        }

        // Cells with their own margins (hasMargin) set the table's padding when they all agree.
        if (cellMargins.Count == 1 && cellMargins.Single() is { } shared)
            table.CellMargin = shared;
        // A cell can't span rows below the table (writers walk the rows it covers).
        for (var r = 0; r < table.Rows.Count; r++)
        {
            foreach (var cell in table.Rows[r].Cells)
                cell.RowSpan = Math.Min(cell.RowSpan, table.Rows.Count - r);
        }
        table.ColumnCount = Math.Min(maxColumns, Math.Max(table.ColumnCount, widths.Select(w => w.Column + w.Span).DefaultIfEmpty(1).Max()));
        table.ColumnWidths = ColumnWidths(widths, table.ColumnCount);
        if (Child(Child(tbl, "caption"), "subList") is { } caption)
            table.Caption.AddRange(ReadSubList(caption));
        return table;
    }

    private const long MaxCoveredColumns = 4_000_000;

    /// <summary>Column widths from the cell widths: single cells first, then what spanning cells leave over.</summary>
    private static int[]? ColumnWidths(List<(int Column, int Span, int Width)> cells, int columns)
    {
        if (columns <= 0)
            return null;
        var widths = new int?[columns];
        foreach (var (column, span, width) in cells)
        {
            if (span == 1 && column < columns && width > 0)
                widths[column] ??= width;
        }
        // Spanning cells are spread over the columns they cover; past a few million columns covered (a damaged or
        // hostile table, real ones cover thousands) only the single cells count.
        var covered = cells.Sum(c => c.Span > 1 ? (long)Math.Min(c.Span, columns) : 0);
        for (var changed = covered <= MaxCoveredColumns; changed;)
        {
            changed = false;
            foreach (var (column, span, width) in cells.Where(c => c.Span > 1 && c.Width > 0))
            {
                var range = Enumerable.Range(column, Math.Min(span, columns - column)).ToList();
                var unknown = range.Where(i => widths[i] is null).ToList();
                if (unknown.Count == 0)
                    continue;
                var rest = width - range.Sum(i => (long)(widths[i] ?? 0));
                foreach (var i in unknown)
                    widths[i] = (int)Math.Clamp(rest / unknown.Count, 1, int.MaxValue);
                changed = true;
            }
        }
        if (widths.All(w => w is null))
            return null;
        var fallback = (int)widths.Where(w => w is not null).Average(w => w!.Value);
        return widths.Select(w => w ?? fallback).ToArray();
    }

    private static HVerticalAlign VerticalAlign(string? value) => value switch
    {
        "CENTER" => HVerticalAlign.Center,
        "BOTTOM" => HVerticalAlign.Bottom,
        _ => HVerticalAlign.Top,
    };
}
