// EQ fields that lay text over text (\o): what Word's "Enclose Characters" makes ("eq \o\ac(○,12)"), read as overlapping
// characters, and the phonetic guide of a .doc file ("EQ \* jc2 \* hps10 \o\ad(\s\up 9(かんじ),漢字)"), read as ruby. Word
// keeps no result text for them, so their text was lost. Other EQ fields (fractions, roots, brackets) aren't read.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Hwp.Hwpx.Docx;

internal sealed partial class DocxReader
{
    /// <summary>The longest instruction read: the longest text set as one character, each with a separator and an escape.</summary>
    private const int MaxOverlayInstruction = 2_000;

    /// <summary>Text laid over text by an EQ field; null for any other field, and for one of another form.</summary>
    private static HTextObject? Overlaid(FieldState field, HCharFormat format)
    {
        if (field.Instruction.Length > MaxOverlayInstruction)
            return null;
        var instruction = field.Instruction.ToString();
        var at = instruction.IndexOf("eq", StringComparison.OrdinalIgnoreCase) + 2;
        HCharFormat FormatAt(int position) => field.Formats.LastOrDefault(f => f.At <= position, (At: 0, Format: format)).Format;

        // The settings of a phonetic guide: \* jc2, \* "Font:...", \* hps10.
        var (align, small) = (HRubyAlign.Center, (int?)null);
        while (Word(instruction, ref at, @"\*"))
        {
            SkipSpaces(instruction, ref at);
            var start = at;
            if (at < instruction.Length && instruction[at] == '"')
                at = instruction.IndexOf('"', at + 1) is > 0 and var quote ? quote + 1 : instruction.Length;
            while (at < instruction.Length && instruction[at] is not (' ' or '\\'))
                at++;
            var setting = instruction[start..at];
            if (setting.StartsWith("jc", StringComparison.OrdinalIgnoreCase))
            {
                align = setting[2..] switch
                {
                    "1" => HRubyAlign.Spread,
                    "2" => HRubyAlign.SpreadAround,
                    "3" => HRubyAlign.Left,
                    "4" => HRubyAlign.Right,
                    _ => HRubyAlign.Center,
                };
            }
            else if (setting.StartsWith("hps", StringComparison.OrdinalIgnoreCase)
                     && int.TryParse(setting.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var halfPoints) && halfPoints is > 0 and < 3_277)
            {
                small = halfPoints * 50;
            }
        }

        if (!Word(instruction, ref at, @"\o"))
            return null;
        while (Word(instruction, ref at, @"\ac") || Word(instruction, ref at, @"\ad") || Word(instruction, ref at, @"\al") || Word(instruction, ref at, @"\ar"))
        {
        }
        if (Arguments(instruction, ref at) is not { Count: >= 2 } parts)
            return null;

        // The small text of a ruby is raised in front of its base.
        var (firstAt, first) = parts[0];
        if (first.StartsWith('\\'))
        {
            var inner = 0;
            if (parts.Count != 2 || !Word(first, ref inner, @"\s") || !Word(first, ref inner, @"\up"))
                return null;
            SkipSpaces(first, ref inner);
            var digits = inner;
            while (inner < first.Length && char.IsAsciiDigit(first[inner]))
                inner++;
            int? raise = int.TryParse(first.AsSpan(digits, inner - digits), NumberStyles.None, CultureInfo.InvariantCulture, out var points) && points is > 0 and < 1_000
                ? points * 100
                : null;
            if (Arguments(first, ref inner) is not [var over] || Plain(over.Text) is not { Length: > 0 and <= HTextObject.MaxLength } guide
                || Plain(parts[1].Text) is not { Length: > 0 and <= HTextObject.MaxLength } main || string.IsNullOrWhiteSpace(guide))
                return null;
            var look = FormatAt(firstAt + over.At);
            return new HRuby(main, FormatAt(parts[1].At), guide, look with { Size = small ?? look.Size }) { Align = align, Raise = raise };
        }

        var texts = parts.Select(p => Plain(p.Text)).ToList();
        if (texts.Any(t => t is not { Length: > 0 }) || texts.Sum(t => t!.Length) > HTextObject.MaxLength)
            return null;
        var (frame, reversed) = texts[0] switch
        {
            "○" or "◯" => (HComposeFrame.Circle, false),
            "●" => (HComposeFrame.Circle, true),
            "□" => (HComposeFrame.Rectangle, false),
            "■" => (HComposeFrame.Rectangle, true),
            "△" => (HComposeFrame.Triangle, false),
            "▲" => (HComposeFrame.Triangle, true),
            "◇" => (HComposeFrame.Rhombus, false),
            "◆" => (HComposeFrame.Rhombus, true),
            _ => (HComposeFrame.None, false),
        };
        if (frame == HComposeFrame.None)
            return new HCompose(string.Concat(texts), format, frame) { Overlap = true };
        // The frame is as high as its symbol, the characters in it as high as they are set.
        var symbol = FormatAt(parts[0].At);
        var size = FormatAt(parts[1].At).Size ?? 1000;
        return new HCompose(string.Concat(texts.Skip(1)), symbol, frame)
        {
            Reversed = reversed,
            Overlap = texts.Count > 2,
            Scale = Math.Clamp((int)Math.Round(size * 100.0 / Math.Max(1, symbol.Size ?? 1000)), 10, 200),
        };
    }

    /// <summary>Goes past <paramref name="word"/> when it comes next, spaces before it aside.</summary>
    private static bool Word(string text, ref int at, string word)
    {
        var start = at;
        SkipSpaces(text, ref start);
        if (string.Compare(text, start, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) != 0)
            return false;
        at = start + word.Length;
        return true;
    }

    private static void SkipSpaces(string text, ref int at)
    {
        while (at < text.Length && text[at] == ' ')
            at++;
    }

    /// <summary>
    /// The arguments in parentheses that come next, as written, and where each starts; a comma or semicolon (the list
    /// separator of the system it was written on) parts them. Null when there are none or the parentheses don't close.
    /// </summary>
    private static List<(int At, string Text)>? Arguments(string text, ref int at)
    {
        SkipSpaces(text, ref at);
        if (at >= text.Length || text[at] != '(')
            return null;
        var arguments = new List<(int, string)>();
        var (start, depth) = (++at, 0);
        for (; at < text.Length; at++)
        {
            if (text[at] == '\\' && at + 1 < text.Length && text[at + 1] is ',' or ';' or '(' or ')' or '\\')
                at++;
            else if (text[at] == '(')
                depth++;
            else if (text[at] is ',' or ';' && depth == 0)
            {
                arguments.Add((start, text[start..at]));
                start = at + 1;
            }
            else if (text[at] == ')' && depth-- == 0)
            {
                arguments.Add((start, text[start..at]));
                at++;
                return arguments;
            }
        }
        return null;
    }

    /// <summary>An argument's text without its escapes; null when it holds another instruction.</summary>
    private static string? Plain(string argument)
    {
        var text = new StringBuilder();
        for (var i = 0; i < argument.Length; i++)
        {
            if (argument[i] == '\\')
            {
                if (++i >= argument.Length || argument[i] is not (',' or ';' or '(' or ')' or '\\'))
                    return null;
            }
            text.Append(argument[i]);
        }
        return text.ToString();
    }
}
