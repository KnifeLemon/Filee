// "Clean": text read off a picture (by an IOcrProvider) or a PDF page's text layer, in words with their boxes, and the
// interface every text recognizer is put behind, so the detectors and BoxMapper never care which one ran.

namespace Filee.Core.Redaction;

/// <summary>A rectangle in pixels of the picture (or points of the page), from its top-left corner.</summary>
public readonly record struct TextBox(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    /// <summary>The smallest box holding both.</summary>
    public TextBox Union(TextBox other)
    {
        var left = Math.Min(X, other.X);
        var top = Math.Min(Y, other.Y);
        return new(left, top, Math.Max(Right, other.Right) - left, Math.Max(Bottom, other.Bottom) - top);
    }

    /// <summary>The box grown by <paramref name="by"/> on every side.</summary>
    public TextBox Inflate(double by) => new(X - by, Y - by, Width + 2 * by, Height + 2 * by);
}

/// <summary>One word and where it is.</summary>
public sealed record TextWord(string Text, TextBox Box);

/// <summary>A line of words, in reading order.</summary>
public sealed record TextLine(IReadOnlyList<TextWord> Words)
{
    /// <summary>The words joined by single spaces, as the detectors read the line.</summary>
    public string Text => string.Join(' ', Words.Select(w => w.Text));
}

/// <summary>Everything read on one picture or page, and its size in the same units as the boxes.</summary>
public sealed record RecognizedPage(double Width, double Height, IReadOnlyList<TextLine> Lines)
{
    public static RecognizedPage Empty(double width, double height) => new(width, height, []);
}

/// <summary>Reads the words of a picture, with their boxes, on this computer only.</summary>
public interface IOcrProvider
{
    /// <summary>Stable id (<c>windows</c>, <c>vision</c>, <c>tesseract</c>).</summary>
    string Id { get; }

    /// <summary>Whether it can run here now (the OS has it, the engine is installed).</summary>
    bool IsAvailable { get; }

    /// <summary>The words of the picture at <paramref name="imagePath"/>, boxes in its pixels.</summary>
    Task<RecognizedPage> RecognizeAsync(string imagePath, CancellationToken ct);
}
