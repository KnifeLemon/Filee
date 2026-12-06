// "Clean": from the detectors' character ranges to the parts of a picture to cover. A line's words are joined by single
// spaces (TextLine.Text), so a range falls on whole words or parts of them; the box is the union of what it covers of
// each word, with a little padding so no edge of a letter peeks out. Part of a word (the user's name inside
// C:\Users\name\Desktop) is cut out of the word's box in proportion to its characters: OCR gives words, not letters.

using Filee.Core.Presets;

namespace Filee.Core.Redaction;

/// <summary>Something found, and the part of the picture that covers it.</summary>
public sealed record RedactionHit(PiiKind Kind, string DetectorId, string Text, TextBox Box)
{
    /// <summary>
    /// <see cref="Box"/> as a part of a <paramref name="width"/> × <paramref name="height"/> picture (what the Pixelate /
    /// blur engine takes), clamped to it; null when nothing of it is on the picture.
    /// </summary>
    public HiddenArea? AreaOn(double width, double height, HideStyle? style = null) =>
        width <= 0 || height <= 0
            ? null
            : HideTool.Clamp(new HiddenArea { X = Box.X / width, Y = Box.Y / height, Width = Box.Width / width, Height = Box.Height / height, Style = style });
}

public static class BoxMapper
{
    /// <summary>Padding around a box, as a part of the line's height.</summary>
    public const double PaddingOfLineHeight = 0.15;

    /// <summary>The least padding, in pixels.</summary>
    public const double MinPadding = 2;

    /// <summary>Every hit of <paramref name="detectors"/> on <paramref name="page"/>, line by line.</summary>
    public static List<RedactionHit> Map(RecognizedPage page, IEnumerable<IPiiDetector> detectors)
    {
        var list = detectors as IReadOnlyList<IPiiDetector> ?? [.. detectors];
        var hits = new List<RedactionHit>();
        foreach (var line in page.Lines)
            hits.AddRange(Map(line, list));
        return hits;
    }

    /// <summary>Every hit of <paramref name="detectors"/> on one line.</summary>
    public static IEnumerable<RedactionHit> Map(TextLine line, IReadOnlyList<IPiiDetector> detectors)
    {
        if (line.Words.Count == 0)
            yield break;
        var text = line.Text;
        // Where each word starts in the joined text.
        var starts = new int[line.Words.Count];
        for (int i = 0, at = 0; i < line.Words.Count; i++)
        {
            starts[i] = at;
            at += line.Words[i].Text.Length + 1;
        }
        var lineHeight = line.Words.Max(w => w.Box.Height);
        var padding = Math.Max(MinPadding, lineHeight * PaddingOfLineHeight);
        foreach (var match in PiiDetectors.FindAll(text, detectors))
        {
            if (BoxOf(line, starts, match.Start, match.End) is { } box)
                yield return new RedactionHit(match.Kind, match.DetectorId, text.Substring(match.Start, match.Length), box.Inflate(padding));
        }
    }

    /// <summary>The union of what characters <paramref name="start"/> … <paramref name="end"/> cover of each word.</summary>
    internal static TextBox? BoxOf(TextLine line, int[] starts, int start, int end)
    {
        TextBox? box = null;
        for (var i = 0; i < line.Words.Count; i++)
        {
            var word = line.Words[i];
            var wordStart = starts[i];
            var wordEnd = wordStart + word.Text.Length;
            var from = Math.Max(start, wordStart);
            var to = Math.Min(end, wordEnd);
            if (to <= from || word.Text.Length == 0)
                continue;
            var part = word.Box;
            if (from > wordStart || to < wordEnd)
            {
                var perChar = word.Box.Width / word.Text.Length;
                // One character more on each cut side: letters of proportional fonts aren't all as wide.
                var left = Math.Max(0, from - wordStart - (from > wordStart ? 1 : 0));
                var right = Math.Min(word.Text.Length, to - wordStart + (to < wordEnd ? 1 : 0));
                part = new TextBox(word.Box.X + left * perChar, word.Box.Y, (right - left) * perChar, word.Box.Height);
            }
            box = box is { } b ? b.Union(part) : part;
        }
        return box;
    }
}
