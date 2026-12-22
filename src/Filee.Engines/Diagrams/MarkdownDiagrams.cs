// The diagrams of a Markdown file: code blocks marked "mermaid" that hold a flowchart are drawn (#2206, #1309), as a
// picture in a document (MarkdownReader; the Filee renderer draws its vectors and text instead of the picture) or as an
// SVG in a web page (MarkdownConverter). Every other kind of diagram, a flowchart that isn't read to its end, and what
// comes after the limits of one file stay the code block they are.

using System.Diagnostics;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Slides;
using Markdig.Syntax;
using SkiaSharp;

namespace Filee.Engines.Diagrams;

internal sealed class MarkdownDiagrams
{
    /// <summary>Diagrams drawn at most in one file, and the time they may take together.</summary>
    internal const int MaxDiagrams = 200;
    private static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(30);

    /// <summary>The largest a drawing gets on a page, in HWPUNIT: 150 × 210 mm, inside an A4 page's margins.</summary>
    private const int MaxWidth = 42_500;
    private const int MaxHeight = 59_500;

    /// <summary>The picture's resolution, and its longest side in pixels.</summary>
    private const float Dpi = 220;
    private const float MaxPixels = 4_000;

    private readonly Stopwatch _spent = new();
    private int _count;

    /// <summary>Whether <paramref name="block"/> is a fenced block marked mermaid.</summary>
    public static bool IsMermaid(CodeBlock block) =>
        block is FencedCodeBlock { Info: { } info } && info.Trim('{', '}', '.', ' ').Equals("mermaid", StringComparison.OrdinalIgnoreCase);

    /// <summary>The drawing of <paramref name="block"/>; null when it stays code.</summary>
    public FlowchartDrawing? Draw(CodeBlock block)
    {
        if (!IsMermaid(block) || _count >= MaxDiagrams || _spent.Elapsed > MaxTime)
            return null;
        _count++;
        _spent.Start();
        try
        {
            return FlowchartDrawing.Of(block.Lines.ToString());
        }
        finally
        {
            _spent.Stop();
        }
    }

    /// <summary>
    /// The drawing of <paramref name="block"/> as a picture in <paramref name="folder"/>, with its vectors, at most as wide
    /// as a page less <paramref name="indent"/>; null when it stays code.
    /// </summary>
    public HImage? Picture(CodeBlock block, string folder, int indent)
    {
        if (Draw(block) is not { } drawing)
            return null;
        var deck = drawing.Deck();
        _spent.Start();
        try
        {
            var dpi = Math.Min(Dpi, MaxPixels * 72 / Math.Max(deck.Width, deck.Height));
            using var bitmap = SlideOutput.ToBitmaps(deck, dpi).First();
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            if (png is null)
                return null;
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"mermaid-{Guid.NewGuid():N}.png");
            File.WriteAllBytes(path, png.ToArray());
            // Points are HWPUNIT / 100. A drawing keeps its size unless the page is smaller.
            var scale = Math.Min(1, Math.Min(Math.Max(MaxWidth - indent, MaxWidth / 3) / (deck.Width * 100), MaxHeight / (deck.Height * 100)));
            return new HImage(path)
            {
                Width = Math.Max(1, (int)(deck.Width * 100 * scale)),
                Height = Math.Max(1, (int)(deck.Height * 100 * scale)),
                Drawing = deck,
            };
        }
        finally
        {
            _spent.Stop();
        }
    }
}
