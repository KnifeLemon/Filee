// Content check for uncompressed MusicXML saved with the generic .xml extension.

using System.Text;

namespace Filee.Core.Formats;

/// <summary>
/// Recognises a MusicXML score root element in the first bytes of an XML file, so uncompressed scores
/// (Audiveris, MuseScore, Finale, ...) reach the MusicXML reader instead of the generic XML data engine.
/// </summary>
internal static class MusicXmlSniff
{
    /// <summary>True when <paramref name="head"/> starts with XML declarations, comments and a MusicXML score root.</summary>
    public static bool IsScore(byte[] head)
    {
        if (head.Length == 0)
            return false;
        var text = Decode(head);
        var i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i]))
                i++;
            if (i >= text.Length || text[i] != '<')
                return false;
            if (StartsWith(text, i, "<?"))
            {
                var close = text.IndexOf("?>", i + 2, StringComparison.Ordinal);
                if (close < 0)
                    return false;
                i = close + 2;
                continue;
            }
            if (StartsWith(text, i, "<!--"))
            {
                var close = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (close < 0)
                    return false;
                i = close + 3;
                continue;
            }
            if (StartsWith(text, i, "<!"))
            {
                i = SkipDeclaration(text, i + 2);
                if (i < 0)
                    return false;
                continue;
            }

            var start = i + 1;
            var end = start;
            while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '-' or '.' or ':'))
                end++;
            if (end == start)
                return false;
            var name = text[start..end];
            var colon = name.LastIndexOf(':');
            if (colon >= 0)
                name = name[(colon + 1)..];
            return name is "score-partwise" or "score-timewise";
        }
        return false;
    }

    private static string Decode(byte[] head)
    {
        if (head.Length >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF)
            return Encoding.UTF8.GetString(head, 3, head.Length - 3);
        if (head.Length >= 2 && head[0] == 0xFF && head[1] == 0xFE)
            return Encoding.Unicode.GetString(head, 2, head.Length - 2);
        if (head.Length >= 2 && head[0] == 0xFE && head[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(head, 2, head.Length - 2);
        return Encoding.UTF8.GetString(head);
    }

    private static bool StartsWith(string text, int index, string prefix) =>
        index + prefix.Length <= text.Length && string.CompareOrdinal(text, index, prefix, 0, prefix.Length) == 0;

    // Skips a <!DOCTYPE ...> or other declaration, including an internal subset in square brackets and quoted strings.
    private static int SkipDeclaration(string text, int i)
    {
        var brackets = 0;
        char quote = '\0';
        for (; i < text.Length; i++)
        {
            var ch = text[i];
            if (quote != '\0')
            {
                if (ch == quote)
                    quote = '\0';
                continue;
            }
            if (ch is '"' or '\'')
                quote = ch;
            else if (ch == '[')
                brackets++;
            else if (ch == ']' && brackets > 0)
                brackets--;
            else if (ch == '>' && brackets == 0)
                return i + 1;
        }
        return -1;
    }
}
