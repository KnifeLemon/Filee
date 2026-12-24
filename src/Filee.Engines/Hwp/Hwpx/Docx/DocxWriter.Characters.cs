// 덧말 as Word's phonetic guide (w:ruby) and 글자 겹치기 as what Word's "Enclose Characters" makes: the enclosed character
// Unicode has (⑫), else an EQ field that lays the characters over each other and over their frame ("eq \o\ac(○,12)"),
// written as Word writes it, without a result: Word works it out when it draws the page.

using System.Text;

namespace Filee.Engines.Hwp.Hwpx.Docx;

internal sealed partial class DocxWriter
{
    /// <summary>The room for characters inside a frame's symbol, and its middle above the baseline, in shares of its size.</summary>
    private const double FrameInside = 0.75;
    private const double FrameMiddle = 0.35;

    /// <summary>A ruby. Word has none below its text: the small text of one that is goes above it.</summary>
    private void Ruby(StringBuilder sb, HRuby ruby, RunContext context)
    {
        var size = SizeOf(ruby.Format);
        var small = Math.Clamp((int)Math.Round(ruby.SmallSize(size) / 50.0), 2, 3276);
        var raise = Math.Clamp((int)Math.Round((ruby.Raise ?? size * 0.85 + ruby.SmallSize(size) * 0.15) / 50.0), 1, 3276);
        var align = ruby.Align switch
        {
            HRubyAlign.Left => "left",
            HRubyAlign.Right => "right",
            HRubyAlign.Spread => "distributeLetter",
            HRubyAlign.SpreadAround => "distributeSpace",
            _ => "center",
        };
        sb.Append("<w:r>").Append(RunPr(ruby.Format, context, CharacterStyle(ruby.Format)))
          .Append($"<w:ruby><w:rubyPr><w:rubyAlign w:val=\"{align}\"/><w:hps w:val=\"{Number(small)}\"/><w:hpsRaise w:val=\"{Number(raise)}\"/>")
          .Append($"<w:hpsBaseText w:val=\"{Number(Math.Clamp((int)Math.Round(size / 50.0), 2, 3276))}\"/><w:lid w:val=\"{Language(ruby)}\"/></w:rubyPr><w:rt>");
        TextRuns(sb, OneLine(ruby.Small), ruby.SmallFormat with { Size = small * 50 }, context);
        sb.Append("</w:rt><w:rubyBase>");
        TextRuns(sb, OneLine(ruby.Text), ruby.Format, context, CharacterStyle(ruby.Format));
        sb.Append("</w:rubyBase></w:ruby></w:r>");
    }

    /// <summary>The size text without one of its own has in the paragraph being written, HWPUNIT.</summary>
    private int SizeOf(HCharFormat format) =>
        format.Size ?? (_paragraph is { HeadingLevel: > 0 and var level } ? HeadingSizes[Math.Min(level, HeadingSizes.Length) - 1] * 50 : DefaultSize);

    /// <summary>A base and its small text are single lines of runs without tabs.</summary>
    private static string OneLine(string text) => text.Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');

    /// <summary>The language of a ruby (w:lid) by its letters: Word asks for one.</summary>
    private static string Language(HRuby ruby)
    {
        var text = ruby.Small + ruby.Text;
        return text.Any(c => c is >= '\u3040' and <= '\u30FF') ? "ja-JP"
            : text.Any(c => c is >= '\uAC00' and <= '\uD7A3' or >= '\u3130' and <= '\u318F') ? "ko-KR"
            : text.Any(c => c is >= '\u3100' and <= '\u312F') ? "zh-TW"
            : text.Any(c => c is >= '\u4E00' and <= '\u9FFF') ? "zh-CN"
            : "en-US";
    }

    private void Compose(StringBuilder sb, HCompose compose, RunContext context)
    {
        var style = CharacterStyle(compose.Format);
        if (compose.Enclosed is { } enclosed)
        {
            TextRuns(sb, enclosed, compose.Format, context, style);
            return;
        }
        var size = SizeOf(compose.Format);
        // Word has no other symbols for its frames; the rest take the nearest of them.
        var frame = compose.Frame switch
        {
            HComposeFrame.None => null,
            HComposeFrame.Rectangle or HComposeFrame.RoundedRectangle => compose.Reversed ? "■" : "□",
            HComposeFrame.Triangle or HComposeFrame.RoundedTriangle or HComposeFrame.ThinRoundedTriangle => compose.Reversed ? "▲" : "△",
            HComposeFrame.Rhombus => compose.Reversed ? "◆" : "◇",
            _ => compose.Reversed ? "●" : "○",
        };
        var plain = RunPr(compose.Format, context, style);
        void Instruction(string text, string properties) =>
            sb.Append("<w:r>").Append(properties).Append("<w:instrText xml:space=\"preserve\">").Append(Escape(text)).Append("</w:instrText></w:r>");

        sb.Append("<w:r>").Append(plain).Append("<w:fldChar w:fldCharType=\"begin\"/></w:r>");
        Instruction(" eq \\o\\ac(", plain);
        if (frame is not null)
            Instruction(frame, plain);
        var stacked = frame is null || compose.Overlap;
        var text = OneLine(compose.Text);
        // The frame is as high as the text, as 한글 draws it, and the characters in it smaller and raised to its middle, as
        // Word's "Shrink text" does. Side by side, they share its width.
        var width = stacked ? 1 : Math.Max(1, text.Sum(c => c < 0x1100 ? 0.55 : 1.0));
        var scale = Math.Min(compose.Scale / 100.0, FrameInside / width);
        for (int i = 0, length; i < text.Length; i += length)
        {
            length = char.IsSurrogatePair(text, i) ? 2 : 1;
            var format = (i < compose.Formats.Count ? compose.Formats[i] : null) ?? compose.Format;
            if (frame is not null)
                format = format with { Size = Math.Max(100, (int)(size * scale)), Color = compose.Reversed ? "#FFFFFF" : format.Color };
            if (i > 0 ? stacked : frame is not null)
                Instruction(",", plain);
            var properties = RunPr(format, context, style);
            if (frame is not null && Math.Round(size * FrameMiddle * (1 - scale) / 50) is > 0 and var raise)
                properties = properties.Insert(properties.IndexOf("<w:sz ", StringComparison.Ordinal), $"<w:position w:val=\"{Number((int)raise)}\"/>");
            // A comma, a parenthesis and a backslash are part of the field's own language.
            Instruction(text[i] is ',' or ';' or '(' or ')' or '\\' ? "\\" + text[i] : text.Substring(i, length), properties);
        }
        Instruction(")", plain);
        sb.Append("<w:r>").Append(plain).Append("<w:fldChar w:fldCharType=\"end\"/></w:r>");
    }
}
