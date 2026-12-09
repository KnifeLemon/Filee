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
        foreach (var (pattern, outside) in new[]
        {
            (@"/Producer\s*\((?<v>(?:\.|[^\)])*)\)", true),
            (@"/Creator\s*\((?<v>(?:\.|[^\)])*)\)", true),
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
