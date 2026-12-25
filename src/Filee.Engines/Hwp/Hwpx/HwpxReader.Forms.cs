// Form controls (양식 개체) read for layout: what 한글 prints of a push button, a check box, a radio button, an edit box, a
// combo box, a list box and a scroll bar.

using System.Xml.Linq;

namespace Filee.Engines.Hwp.Hwpx;

internal sealed partial class HwpxReader
{
    private static readonly HashSet<string> FormControls = ["btn", "checkBtn", "radioBtn", "edit", "comboBox", "listBox", "scrollBar"];

    /// <summary>Rows of a list box and characters of a row that are drawn at most, whatever its size says.</summary>
    private const int MaxListRows = 200;
    private const int MaxListText = 500;

    /// <summary>
    /// A form control (read for layout) as 한글 prints it: a box of the control's size and background with its text in
    /// the control's character format and colour, a button's caption centred in a framed box, a check box's or radio
    /// button's caption after a small square or circle (with a check or a dot in it when it is on: value CHECKED), an
    /// edit box's text (masked by its password character) or a combo box's text in a frame, a list box's items with
    /// the chosen one marked, a scroll bar with its two buttons and its thumb.
    /// </summary>
    private HTextBox FormControl(XElement control, HAnchor? anchor)
    {
        _budget.Object();
        var name = control.Name.LocalName;
        var size = Child(control, "sz");
        var format = CharFormat(Attr(Child(control, "formCharPr"), "charPrIDRef"));
        if (Color(Attr(control, "foreColor")) is { } color)
            format = format with { Color = color };
        var framed = name is not ("checkBtn" or "radioBtn") && Attr(control, "drawFrame") != "0";
        var box = new HTextBox
        {
            Width = Int(size, "width"),
            Height = Int(size, "height"),
            Anchor = anchor,
            BaseLine = anchor is null ? 85 : null,
            Fill = name is "checkBtn" or "radioBtn" && Attr(control, "backStyle") == "TRANSPARENT" ? null : Color(Attr(control, "backColor")),
            Line = framed ? new HBorder(HBorderStyle.Solid, 0.12, "#808080") : HBorder.None,
            Padding = new HInsets(141, 141, 0, 0),
            VerticalAlign = HVerticalAlign.Center,
            OuterMargin = Child(control, "outMargin") is { } outMargin
                ? new HInsets(Int(outMargin, "left"), Int(outMargin, "right"), Int(outMargin, "top"), Int(outMargin, "bottom"))
                : default,
        };
        if (name == "listBox")
        {
            ListItems(control, box, format);
            return box;
        }
        if (name == "scrollBar")
        {
            ScrollBarParts(control, box);
            return box;
        }
        // A caption or a text of one line stays on it, however short the control is.
        var wraps = Flag(control, "multiLine") || Flag(Child(control, "formCharPr"), "wordWrap");
        var paragraph = new HParagraph
        {
            Format = new HParaFormat(Align: name == "btn" ? HAlign.Center : HAlign.Left, Left: 0, Right: 0, FirstLine: 0,
                Layout: wraps ? null : new HParaLayout(Breaking: new HLineBreaking(LineWrap: HLineWrap.Keep))),
        };
        if (name is "checkBtn" or "radioBtn")
        {
            // The mark is drawn, not written: a square or a circle as high as the text.
            var mark = Math.Max(500, (format.Size ?? 1000) * 9 / 10);
            var kind = name == "checkBtn" ? HShapeKind.Rectangle : HShapeKind.Ellipse;
            var frame = new HBorder(HBorderStyle.Solid, 0.12, "#808080");
            if (Attr(control, "value") == "CHECKED")
            {
                // On: the same square or circle with a check or a dot in it, as the control shows its value.
                var on = new HTextBox { Width = mark, Height = mark, Shape = kind, Fill = "#FFFFFF", Line = frame, BaseLine = 85, Padding = default, VerticalAlign = HVerticalAlign.Center };
                var inside = new HParagraph { Format = new HParaFormat(Align: HAlign.Center, Left: 0, Right: 0, FirstLine: 0) };
                inside.Inlines.Add(new HText(kind == HShapeKind.Rectangle ? "✓" : "●", format with { Size = mark * 3 / 4 }));
                on.Blocks.Add(inside);
                paragraph.Inlines.Add(on);
            }
            else
            {
                paragraph.Inlines.Add(new HShape(kind) { Width = mark, Height = mark, Fill = "#FFFFFF", Line = frame, BaseLine = 85 });
            }
            paragraph.Inlines.Add(new HText(" ", format));
        }
        var text = name switch
        {
            "edit" => Child(control, "text")?.Value ?? "",
            "comboBox" => ComboBoxText(control),
            _ => Attr(control, "caption") ?? "",
        };
        if (name == "edit" && Attr(control, "passwordChar") is { Length: > 0 } password && text.Length > 0)
            text = new string(password[0], text.Length);
        if (text.Length > 0)
            paragraph.Inlines.Add(new HText(text, format));
        box.Blocks.Add(paragraph);
        return box;
    }

    /// <summary>What a combo box shows: its text, or the chosen value (selectedValue) as its list words it.</summary>
    internal static string ComboBoxText(XElement combo)
    {
        if (Child(combo, "text")?.Value is { Length: > 0 } text)
            return text;
        var value = Attr(combo, "selectedValue") ?? "";
        var item = value.Length == 0 ? null : Children(combo, "listItem").FirstOrDefault(e => Attr(e, "value") == value);
        return Attr(item, "displayText") is { Length: > 0 } shown ? shown : value;
    }

    /// <summary>
    /// The rows of a list box that its height shows, from its first visible one (topIdx) on, the chosen one
    /// (selectedValue) on a grey ground. A row is as high as itemHeight says when that holds a line of the control's text,
    /// else as a line; an item's text ends where the box does, as far as the width of its characters is known here.
    /// </summary>
    private static void ListItems(XElement list, HTextBox box, HCharFormat format)
    {
        box.VerticalAlign = HVerticalAlign.Top;
        var size = Math.Max(100, format.Size ?? 1000);
        var row = Int(list, "itemHeight") is var height && height >= size && height <= box.Height ? height : size * 13 / 10;
        var rows = Math.Clamp(box.Height / row, 1, MaxListRows);
        var room = Math.Clamp((long)(box.Width - box.Padding.Left - box.Padding.Right) * 5 / size, 1, MaxListText);
        var items = Children(list, "listItem").ToList();
        var chosen = Attr(list, "selectedValue") is { Length: > 0 } value
            ? items.Find(i => Attr(i, "value") == value) ?? items.Find(i => Attr(i, "displayText") == value)
            : null;
        foreach (var item in items.Skip(Math.Clamp(Int(list, "topIdx"), 0, Math.Max(0, items.Count - 1))).Take(rows))
        {
            var text = Attr(item, "displayText") is { Length: > 0 } shown ? shown : Attr(item, "value") ?? "";
            var paragraph = new HParagraph
            {
                Format = new HParaFormat(Align: HAlign.Left, Left: 0, Right: 0, FirstLine: 0, Before: 0, After: 0,
                    LineSpacing: new HLineSpacing(HLineSpacingKind.Fixed, row),
                    Layout: item == chosen ? new HParaLayout(Border: new HParaBorder(HBorders.Empty, "#C8C8C8", default)) : null),
                MarkFormat = format,
            };
            if (Fitting(text, room) is { Length: > 0 } fitting)
                paragraph.Inlines.Add(new HText(fitting, format));
            box.Blocks.Add(paragraph);
        }
    }

    /// <summary>
    /// The start of <paramref name="text"/> that fits in <paramref name="room"/> fifths of the font size, with Hangul and
    /// Hanja as wide as it and other characters three fifths of it.
    /// </summary>
    private static string Fitting(string text, long room)
    {
        var end = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            room -= rune.Value >= 0x1100 ? 5 : 3;
            if (room < 0)
                break;
            end += rune.Utf16SequenceLength;
        }
        return text[..end];
    }

    /// <summary>
    /// A scroll bar's parts over its ground: a button with an arrowhead at each end and, between them, the thumb, as long
    /// as the share of the range a page has and as far along as the value is.
    /// </summary>
    private static void ScrollBarParts(XElement bar, HTextBox box)
    {
        box.VerticalAlign = HVerticalAlign.Top;
        box.Padding = default;
        var (width, height) = (box.Width, box.Height);
        if (width <= 0 || height <= 0)
            return;
        var across = Attr(bar, "type") switch { "HORIZONTAL" => true, "VERTICAL" => false, _ => width > height };
        var (length, thickness) = across ? (width, height) : (height, width);
        var button = Math.Min(thickness, length / 3);
        var parts = new HParagraph { Format = new HParaFormat(Align: HAlign.Left, Left: 0, Right: 0, FirstLine: 0, Before: 0, After: 0), MarkFormat = new HCharFormat(Size: 100) };

        // From and to along the bar; a mark is an arrowhead in the middle of its button, half as large.
        void Part(int from, int to, HShapeKind kind, string fill, HBorder line, HGeometry? geometry = null, int inset = 0)
        {
            var (along, side) = (Math.Max(1, to - from), Math.Max(1, thickness - 2 * inset));
            parts.Inlines.Add(new HShape(kind)
            {
                Width = across ? along : side,
                Height = across ? side : along,
                Anchor = new HAnchor("COLUMN", "LEFT", across ? from : inset, "PARA", "TOP", across ? inset : from, "IN_FRONT_OF_TEXT", true),
                Fill = fill,
                Line = line,
                Geometry = geometry,
            });
        }

        var frame = new HBorder(HBorderStyle.Solid, 0.12, "#808080");
        foreach (var back in new[] { true, false })
        {
            var from = back ? 0 : length - button;
            Part(from, from + button, HShapeKind.Rectangle, "#F0F0F0", frame);
            HPoint[] head = (across, back) switch
            {
                (true, true) => [new(100, 0), new(100, 100), new(0, 50)],
                (true, false) => [new(0, 0), new(100, 50), new(0, 100)],
                (false, true) => [new(50, 0), new(100, 100), new(0, 100)],
                _ => [new(0, 0), new(100, 0), new(50, 100)],
            };
            Part(from + button / 3, from + button - button / 3, HShapeKind.Polygon, "#404040", HBorder.None, new HGeometry(100, 100, Points: [.. head, head[0]]), thickness * 3 / 10);
        }

        long least = Int(bar, "min"), most = Int(bar, "max");
        if (most > least)
        {
            var track = length - 2 * button;
            double range = most - least, page = Math.Max(0, Int(bar, "page"));
            var thumb = Math.Min(track, Math.Max(button / 2, (int)(track * (page / (range + page)))));
            var at = button + (int)((track - thumb) * Math.Clamp((Int(bar, "value") - least) / range, 0, 1));
            Part(at, at + thumb, HShapeKind.Rectangle, "#F0F0F0", frame);
        }
        box.Blocks.Add(parts);
    }
}
