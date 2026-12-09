// What PDFsharp writes about itself on every save (its name as producer and, in a document without one, as creator, and
// a comment near the end of the file), blanked in place for "Remove metadata" and "Clean": the document's own
// information is gone by then, and a copy that names the tool that cleaned it still says more than it needs to.

using System.Text;
using System.Text.RegularExpressions;

namespace Filee.Engines.Pdf;

/// <summary>Takes out what PDFsharp writes about itself on every save.</summary>
internal static class PdfScrub
{
    /// <summary>
    /// Blanks the producer and creator PDFsharp writes on every save (the document information's <c>/Producer</c> and
    /// <c>/Creator</c>, which it fills in when the document has none, its <c>% Created with PDFsharp</c> comment, and the
    /// XMP's <c>pdf:Producer</c> and <c>xmp:CreatorTool</c>) with spaces of the same length, so every offset in the file
    /// stays right. Call it only on a file whose own information was dropped. Dictionaries and comments are looked for
    /// outside streams only (a picture's bytes are never touched); the XMP tags in PDFsharp's own packet, which it never
    /// compresses.
    /// </summary>
    public static void BlankProducer(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var text = Encoding.Latin1.GetString(bytes);
        var streams = Streams(text);
        bool InStream(int at) => streams.Any(r => at >= r.Start && at < r.End);
        var changed = false;

        // The document information's strings: a literal string may hold balanced parentheses unescaped (PDFsharp writes
        // "(PDFsharp 6.2.4 (www.pdfsharp.com))"), so its end is found by counting them, escapes skipped.
        foreach (Match m in Regex.Matches(text, @"/(?:Producer|Creator)\s*\("))
        {
            if (InStream(m.Index))
                continue;
            var start = m.Index + m.Length;
            if (LiteralEnd(text, start) is not { } end)
                continue;
            for (var i = start; i < end; i++)
                bytes[i] = (byte)' ';
            changed |= end > start;
        }

        foreach (var (pattern, outside) in new[]
        {
            (@"%(?<v> ?Created with PDFsharp[^\r\n]*)", true),
            (@"<pdf:Producer>(?<v>[^<]*)</pdf:Producer>", false),
            (@"<xmp:CreatorTool>(?<v>[^<]*)</xmp:CreatorTool>", false),
        })
        {
            foreach (Match m in Regex.Matches(text, pattern))
            {
                if (outside && InStream(m.Index))
                    continue;
                var v = m.Groups["v"];
                for (var i = v.Index; i < v.Index + v.Length; i++)
                    bytes[i] = (byte)' ';
                changed |= v.Length > 0;
            }
        }
        if (changed)
            File.WriteAllBytes(path, bytes);
    }

    /// <summary>
    /// Where the literal string whose contents start at <paramref name="start"/> (just after its "(") ends: the index of
    /// its closing ")", or null when it doesn't end.
    /// </summary>
    internal static int? LiteralEnd(string text, int start)
    {
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '\\':
                    i++; // the escaped character, whatever it is
                    break;
                case '(':
                    depth++;
                    break;
                case ')':
                    if (depth == 0)
                        return i;
                    depth--;
                    break;
            }
        }
        return null;
    }

    /// <summary>Where the contents of each stream lie (after <c>stream</c>, up to <c>endstream</c>).</summary>
    private static List<(int Start, int End)> Streams(string text)
    {
        var ranges = new List<(int, int)>();
        foreach (Match m in Regex.Matches(text, @"\bstream\r?\n"))
        {
            var end = text.IndexOf("endstream", m.Index + m.Length, StringComparison.Ordinal);
            if (end < 0)
                break;
            ranges.Add((m.Index + m.Length, end));
        }
        return ranges;
    }
}
