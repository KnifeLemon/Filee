// Text set as one character of its line: 덧말 (ruby) and 글자 겹치기 (overlapping characters). HwpxReader makes them when
// it reads for layout, DocxReader makes ruby always.

namespace Filee.Engines.Hwp.Hwpx;

/// <summary>
/// Text the renderer sets as one character (Typesetting/ParagraphLayout.Characters.cs). It is text too, for whatever
/// reads or writes the text only: a ruby's main text, the characters laid over each other one after the other.
/// </summary>
internal abstract class HTextObject(string text, HCharFormat format) : HText(text, format)
{
    /// <summary>The longest text set as one character: it can't break over lines, so more stays plain text.</summary>
    public const int MaxLength = 200;
}

/// <summary>How a ruby's small text goes along its main text.</summary>
internal enum HRubyAlign
{
    Center,
    Left,
    Right,

    /// <summary>Spread out to the main text's width, its first and last characters at the ends.</summary>
    Spread,

    /// <summary>Spread out with half a gap at the ends (Word's distributeSpace).</summary>
    SpreadAround,
}

/// <summary>Ruby text (한글 덧말, Word's phonetic guide): <see cref="HText.Text"/> with a small text above or below it.</summary>
internal sealed class HRuby(string text, HCharFormat format, string small, HCharFormat smallFormat) : HTextObject(text, format)
{
    public string Small { get; } = small;

    /// <summary>The small text's format; its size is the size it is drawn at.</summary>
    public HCharFormat SmallFormat { get; } = smallFormat;

    public bool Below { get; init; }
    public HRubyAlign Align { get; init; }

    /// <summary>The small text's baseline above the main text's (HWPUNIT, Word's w:hpsRaise); null = right over the main text.</summary>
    public int? Raise { get; init; }

    /// <summary>The same ruby in other formats (a style resolver's).</summary>
    public HRuby In(HCharFormat format, HCharFormat smallFormat) => new(Text, format, Small, smallFormat) { Below = Below, Align = Align, Raise = Raise };
}

/// <summary>What 글자 겹치기 draws around its characters (hp:compose circleType).</summary>
internal enum HComposeFrame
{
    None,
    Circle,
    Rectangle,
    Triangle,
    Rhombus,
    RoundedRectangle,

    /// <summary>A circle with rays around it.</summary>
    Light,

    /// <summary>A triangle with rounded corners, and one in a thin line.</summary>
    RoundedTriangle,
    ThinRoundedTriangle,
}

/// <summary>글자 겹치기: characters on top of each other, or side by side in a frame, in the room of one character.</summary>
internal sealed class HCompose(string text, HCharFormat format, HComposeFrame frame) : HTextObject(text, format)
{
    public HComposeFrame Frame { get; } = frame;

    /// <summary>The frame is filled with the text's colour and the characters in it are white.</summary>
    public bool Reversed { get; init; }

    /// <summary>In a frame, the characters lie on top of each other; else side by side.</summary>
    public bool Overlap { get; init; }

    /// <summary>The characters' size in the frame, in percent of the text's.</summary>
    public int Scale { get; init; } = 100;

    /// <summary>The format of each character where it has its own; null (or past the end) for the text's.</summary>
    public IReadOnlyList<HCharFormat?> Formats { get; init; } = [];
}
