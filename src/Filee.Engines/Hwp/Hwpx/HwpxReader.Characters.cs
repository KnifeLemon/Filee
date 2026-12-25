// 덧말 (hp:dutmal) and 글자 겹치기 (hp:compose), read for layout as text set as one character.

using System.Xml.Linq;

namespace Filee.Engines.Hwp.Hwpx;

internal sealed partial class HwpxReader
{
    /// <summary>A 덧말; null without a small text, or with more text than is set as one character.</summary>
    private HRuby? Ruby(XElement element, string main, HCharFormat format)
    {
        if ((Attr(element, "subText") ?? Child(element, "subText")?.Value) is not { } small || string.IsNullOrWhiteSpace(small)
            || main.Length > HTextObject.MaxLength || small.Length > HTextObject.MaxLength)
            return null;
        // Its own character style, when it names one; styleIDRef 0 is the first paragraph style ("바탕글").
        var style = Attr(element, "styleIDRef") is { } id && _styles.TryGetValue(id, out var named) && Attr(named, "type") == "CHAR" ? named : null;
        var look = style is null ? format : CharFormat(Attr(style, "charPrIDRef"));
        // Half as high as the main text unless the file gives a ratio (한글 saves 0 for its default).
        var ratio = Int(element, "szRatio") is > 0 and var given ? Math.Clamp(given, 10, 200) : 50;
        return new HRuby(main, format, small, look with
        {
            Size = Math.Max(100, (int)((long)Math.Clamp(format.Size ?? 1000, 100, 1_000_000) * ratio / 100)),
            Underline = false,
            Strike = false,
            Shade = null,
        })
        {
            Below = Attr(element, "posType") == "BOTTOM",
            Align = Attr(element, "align") switch
            {
                "LEFT" => HRubyAlign.Left,
                "RIGHT" => HRubyAlign.Right,
                "CENTER" => HRubyAlign.Center,
                "DISTRIBUTE_SPACE" => HRubyAlign.SpreadAround,
                _ => HRubyAlign.Spread,
            },
        };
    }

    private HCompose Compose(XElement element, string text, HCharFormat format)
    {
        var type = Attr(element, "circleType") ?? "";
        var frame = type.Replace("REVERSAL_", "", StringComparison.Ordinal) switch
        {
            "CHAR" => HComposeFrame.None,
            "SHAPE_RECTANGLE" => HComposeFrame.Rectangle,
            "SHAPE_TRIANGLE" or "SHAPE_TIRANGLE" => HComposeFrame.Triangle, // OWPML spells the reversed one so
            "SHAPE_LIGHT" => HComposeFrame.Light,
            "SHAPE_RHOMBUS" => HComposeFrame.Rhombus,
            "SHAPE_ROUNDED_RECTANGLE" => HComposeFrame.RoundedRectangle,
            "SHAPE_EMPTY_CIRCULATE_TRIANGLE" => HComposeFrame.RoundedTriangle,
            "SHAPE_THIN_CIRCULATE_TRIANGLE" => HComposeFrame.ThinRoundedTriangle,
            _ => HComposeFrame.Circle,
        };
        // Steps of a tenth of the text's size up or down (한글's own default in a circle is -3); more is a percentage.
        var size = Int(element, "charSz");
        return new HCompose(text, format, frame)
        {
            Reversed = type.Contains("REVERSAL", StringComparison.Ordinal),
            Overlap = Attr(element, "composeType") == "OVERLAP",
            Scale = Math.Clamp(size > 10 ? size : 100 + 10 * size, 10, 200),
            // One charPr a character; an id that names nothing (4294967295) is the text's own format.
            Formats = [.. Children(element, "charPr").Take(text.Length)
                .Select(c => Attr(c, "prIDRef") is { } id && _charPrs.ContainsKey(id) ? CharFormat(id) : (HCharFormat?)null)],
        };
    }
}
