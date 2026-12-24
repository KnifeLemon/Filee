// Ruby as 덧말 (hp:dutmal) and overlapping characters as 글자 겹치기 (hp:compose), the inverse of HwpxReader.Characters.cs.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Hwp.Hwpx;

internal sealed partial class HwpxWriter
{
    /// <summary>Character shapes of a 글자 겹치기: 한글 always writes ten, one a character.</summary>
    private const int ComposeShapes = 10;

    /// <summary>
    /// A 덧말. It names a character style for the small text, not a look: the small text takes the main text's, and only
    /// its size goes along, as a share of it (0 for 한글's own, half).
    /// </summary>
    private string Ruby(HRuby ruby)
    {
        var size = Math.Max(1, ruby.Format.Size ?? 1000);
        var ratio = ruby.SmallFormat.Size is null ? 50 : (int)Math.Round(ruby.SmallSize(size) * 100.0 / size);
        var align = ruby.Align switch
        {
            HRubyAlign.Left => "LEFT",
            HRubyAlign.Right => "RIGHT",
            HRubyAlign.Spread => "DISTRIBUTE",
            HRubyAlign.SpreadAround => "DISTRIBUTE_SPACE",
            _ => "CENTER",
        };
        return string.Create(CultureInfo.InvariantCulture,
            $"<hp:dutmal posType=\"{(ruby.Below ? "BOTTOM" : "TOP")}\" szRatio=\"{(ratio is >= 48 and <= 52 ? 0 : Math.Clamp(ratio, 10, 200))}\" option=\"4\" styleIDRef=\"0\" align=\"{align}\">")
            + $"<hp:mainText>{Escape(ruby.Text)}</hp:mainText><hp:subText>{Escape(ruby.Small)}</hp:subText></hp:dutmal>";
    }

    private string Compose(HCompose compose, string charPrBase)
    {
        var circle = (compose.Frame, compose.Reversed) switch
        {
            (HComposeFrame.None, _) => "CHAR",
            (HComposeFrame.Circle, false) => "SHAPE_CIRCLE",
            (HComposeFrame.Circle, true) => "SHAPE_REVERSAL_CIRCLE",
            (HComposeFrame.Rectangle, false) => "SHAPE_RECTANGLE",
            (HComposeFrame.Rectangle, true) => "SHAPE_REVERSAL_RECTANGLE",
            (HComposeFrame.Triangle, false) => "SHAPE_TRIANGLE",
            (HComposeFrame.Triangle, true) => "SHAPE_REVERSAL_TIRANGLE", // as OWPML spells it
            (HComposeFrame.Rhombus, false) => "SHAPE_RHOMBUS",
            (HComposeFrame.Rhombus, true) => "SHAPE_REVERSAL_RHOMBUS",
            (HComposeFrame.RoundedRectangle, _) => "SHAPE_ROUNDED_RECTANGLE",
            (HComposeFrame.Light, _) => "SHAPE_LIGHT",
            (HComposeFrame.RoundedTriangle, _) => "SHAPE_EMPTY_CIRCULATE_TRIANGLE",
            _ => "SHAPE_THIN_CIRCULATE_TRIANGLE",
        };
        var sb = new StringBuilder(string.Create(CultureInfo.InvariantCulture,
            $"<hp:compose circleType=\"{circle}\" charSz=\"{(int)Math.Round((compose.Scale - 100) / 10.0)}\" composeType=\"{(compose.Overlap ? "OVERLAP" : "SPREAD")}\" charPrCnt=\"{ComposeShapes}\" composeText=\"{Escape(compose.Text)}\">"));
        for (var i = 0; i < ComposeShapes; i++)
        {
            var shape = i < compose.Formats.Count && compose.Formats[i] is { } own ? CharPr(charPrBase, own) : "4294967295"; // none: the text's own
            sb.Append($"<hp:charPr prIDRef=\"{shape}\"/>");
        }
        return sb.Append("</hp:compose>").ToString();
    }
}
