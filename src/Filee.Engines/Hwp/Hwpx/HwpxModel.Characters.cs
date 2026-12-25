// Text set as one character of its line: 덧말 (ruby) and 글자 겹치기 (overlapping characters). HwpxReader and DocxReader
// make both, OdtReader and HtmlReader make ruby.

namespace Filee.Engines.Hwp.Hwpx;

/// <summary>
/// Text the renderer sets as one character (Typesetting/ParagraphLayout.Characters.cs). It is text too, for whatever
/// reads or writes the text only: a ruby's main text, the characters laid over each other one after the other.
/// </summary>
internal abstract class HTextObject(string text, HCharFormat format) : HText(text, format)
{
    /// <summary>The longest text set as one character: it can't break over lines, so more stays plain text.</summary>
    public const int MaxLength = 200;

    /// <summary>The longest base text of a ruby from formats that break it over lines (HTML, ODT); a longer one is its text.</summary>
    public const int MaxFlowingLength = 40;

    public override bool Whole => true;

    /// <summary>The same characters in other formats (a style resolver's).</summary>
    public abstract HTextObject In(Func<HCharFormat, HCharFormat> resolve);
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

    /// <summary>The small text's format; its size is the size it is drawn at, null for half the main text's.</summary>
    public HCharFormat SmallFormat { get; } = smallFormat;

    /// <summary>The small text's size over a main text of <paramref name="size"/>.</summary>
    public int SmallSize(int size) => Math.Max(100, SmallFormat.Size ?? size / 2);

    public bool Below { get; init; }
    public HRubyAlign Align { get; init; }

    /// <summary>The small text's baseline above the main text's (HWPUNIT, Word's w:hpsRaise); null = right over the main text.</summary>
    public int? Raise { get; init; }

    public override HRuby In(Func<HCharFormat, HCharFormat> resolve)
    {
        var format = resolve(Format);
        return new HRuby(Text, format, Small, resolve(SmallFormat) with { Size = SmallSize(format.Size ?? 1000) }) { Below = Below, Align = Align, Raise = Raise };
    }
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

    public override HCompose In(Func<HCharFormat, HCharFormat> resolve) => new(Text, resolve(Format), Frame)
    {
        Reversed = Reversed,
        Overlap = Overlap,
        Scale = Scale,
        Formats = [.. Formats.Select(f => f is { } own ? resolve(own) : f)],
    };

    /// <summary>The enclosed characters from ① on (<see cref="Enclosed"/>): the first of a run and what the run encloses.</summary>
    private static readonly (int First, string Inside)[] Circled =
    [
        (0x24B6, "ABCDEFGHIJKLMNOPQRSTUVWXYZ"), (0x24D0, "abcdefghijklmnopqrstuvwxyz"),
        (0x3260, "ㄱㄴㄷㄹㅁㅂㅅㅇㅈㅊㅋㅌㅍㅎ가나다라마바사아자차카타파하"),
        (0x3280, "一二三四五六七八九十月火水木金土日株有社名特財"), (0x329A, "男女適優印注項休写正上中下左右医宗学監企資協夜"),
        (0x32D0, "アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワヰヱヲ"),
    ];

    /// <summary>
    /// The one Unicode character that is this text in its circle (⑫, ㉮, ❸), for formats without a way to set characters
    /// in a frame; null where there is none. ㊗ and ㊙ are left out: programs show them as coloured pictures.
    /// </summary>
    public string? Enclosed
    {
        get
        {
            if (Frame != HComposeFrame.Circle || Overlap && Text.Length > 1)
                return null;
            if (Text is "0" or [>= '1' and <= '9'] or [>= '1' and <= '9', >= '0' and <= '9'])
            {
                var number = int.Parse(Text, System.Globalization.CultureInfo.InvariantCulture);
                return (Reversed, number) switch
                {
                    (false, 0) => "⓪",
                    (false, <= 20) => ((char)('①' + number - 1)).ToString(),
                    (false, <= 35) => ((char)('㉑' + number - 21)).ToString(),
                    (false, <= 50) => ((char)('㊱' + number - 36)).ToString(),
                    (true, > 0 and <= 10) => ((char)('❶' + number - 1)).ToString(),
                    (true, > 10 and <= 20) => ((char)('⓫' + number - 11)).ToString(),
                    _ => null,
                };
            }
            if (Reversed || Text.Length != 1)
                return null;
            foreach (var (first, inside) in Circled)
            {
                if (inside.IndexOf(Text[0], StringComparison.Ordinal) is >= 0 and var at)
                    return ((char)(first + at)).ToString();
            }
            return null;
        }
    }
}
