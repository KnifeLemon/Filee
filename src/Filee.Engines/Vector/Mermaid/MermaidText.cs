// Text helpers for Mermaid diagrams: font lookup and measurement (including CJK fallback), word wrapping, and
// decoding of the HTML entities and line breaks Mermaid allows in labels.

using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Filee.Engines.Cad;
using Filee.Engines.Vector.Canvas;
using SkiaSharp;

namespace Filee.Engines.Vector.Mermaid;

/// <summary>Measures and prepares label text for Mermaid drawing.</summary>
internal static class MermaidText
{
    public const double FontSize = 14;
    public const double TitleSize = 16;
    public const double SmallSize = 11;

    private static readonly Regex Entity = new(@"&(?:#\d+|#x[0-9a-fA-F]+|[a-zA-Z]+);", RegexOptions.Compiled);

    public static SKTypeface Face(bool bold = false, bool italic = false, bool mono = false) =>
        mono ? CadFonts.Resolve("Consolas", bold, italic) : CadFonts.Resolve(null, bold, italic);

    /// <summary>Width of <paramref name="text"/> in pixels at <paramref name="size"/>.</summary>
    public static double Width(string text, double size = FontSize, bool bold = false, bool italic = false, bool mono = false)
    {
        if (text.Length == 0)
            return 0;
        var face = Face(bold, italic, mono);
        var em = 0.0;
        foreach (var run in CanvasFonts.Layout(text, face))
            em += run.Advance;
        return em > 0 ? em * size : text.Length * size * 0.55;
    }

    /// <summary>Wraps text to at most <paramref name="maxWidth"/> pixels, keeping explicit line breaks.</summary>
    public static List<string> Wrap(string text, double maxWidth, double size = FontSize, bool bold = false,
        int maxLines = 12)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            var words = paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var current = new StringBuilder();
            foreach (var word in words)
            {
                if (current.Length == 0)
                    current.Append(word);
                else if (Width(current + " " + word, size, bold) <= maxWidth)
                    current.Append(' ').Append(word);
                else
                {
                    lines.Add(current.ToString());
                    current.Clear();
                    if (Width(word, size, bold) <= maxWidth)
                        current.Append(word);
                    else
                        BreakLongWord(word, maxWidth, size, bold, lines);
                }
            }
            if (current.Length > 0)
                lines.Add(current.ToString());
            if (paragraph.Length == 0)
                lines.Add("");
            if (lines.Count >= maxLines)
                break;
        }
        return lines.Count == 0 ? [""] : lines.Take(maxLines).ToList();
    }

    private static void BreakLongWord(string word, double maxWidth, double size, bool bold, List<string> lines)
    {
        var piece = new StringBuilder();
        foreach (var c in word)
        {
            if (piece.Length > 0 && Width(piece.ToString() + c, size, bold) > maxWidth)
            {
                lines.Add(piece.ToString());
                piece.Clear();
            }
            piece.Append(c);
        }
        if (piece.Length > 0)
            lines.Add(piece.ToString());
    }

    /// <summary>Decodes Mermaid's entity syntax and &lt;br&gt; breaks, without interpreting HTML markup.</summary>
    public static string Decode(string text)
    {
        var s = Regex.Replace(text, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<[^>]*>", "", RegexOptions.IgnoreCase);
        return Entity.Replace(s, m =>
        {
            var token = m.Value[1..^1];
            if (token.StartsWith('#'))
            {
                var numeric = token[1..];
                try
                {
                    var code = numeric.StartsWith('x') || numeric.StartsWith('X')
                        ? Convert.ToInt32(numeric[1..], 16)
                        : int.Parse(numeric, System.Globalization.CultureInfo.InvariantCulture);
                    return code is >= 0 and <= 0x10FFFF && !char.IsSurrogate((char)code)
                        ? char.ConvertFromUtf32(code) : "";
                }
                catch (FormatException) { return ""; }
                catch (OverflowException) { return ""; }
            }
            return WebUtility.HtmlDecode(m.Value);
        }).Replace("#quot;", "\"", StringComparison.Ordinal).Replace("#amp;", "&", StringComparison.Ordinal)
          .Replace("#lt;", "<", StringComparison.Ordinal).Replace("#gt;", ">", StringComparison.Ordinal)
          .Replace("#35;", "#", StringComparison.Ordinal).Trim();
    }

    /// <summary>Quoted or plain Mermaid label: strips matching outer quotes and decodes entities.</summary>
    public static string Label(string raw)
    {
        var s = raw.Trim();
        if (s.Length >= 2 && (s[0] == '"' && s[^1] == '"' || s[0] == '\'' && s[^1] == '\''))
            s = s[1..^1];
        return Decode(s);
    }

    /// <summary>Strips Mermaid's optional leading shapes from a state description / class member.</summary>
    public static string CleanId(string raw) => raw.Trim().Trim('"', '\'');
}
