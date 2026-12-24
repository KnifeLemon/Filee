// The conditional formats of a sheet as the readers keep them, for SheetPrinter: what a rule looks at, what
// it changes, the bars and icons it draws. ConditionalFormatting works out which cells they change.

namespace Filee.Engines.Office.Sheets;

/// <summary>What a matching rule changes (Excel's differential format, dxf); null members are left as they are.</summary>
internal sealed record DifferentialStyle
{
    public string? Fill { get; init; }

    /// <summary>A gradient instead of <see cref="Fill"/> (which then holds a colour standing for it), or null.</summary>
    public CellGradient? Gradient { get; init; }
    public string? Color { get; init; }

    /// <summary>A number format code, or null.</summary>
    public string? NumberFormat { get; init; }
    public bool? Bold { get; init; }
    public bool? Italic { get; init; }
    public bool? Underline { get; init; }
    public bool? Strike { get; init; }
    public CellBorder? Left { get; init; }
    public CellBorder? Right { get; init; }
    public CellBorder? Top { get; init; }
    public CellBorder? Bottom { get; init; }

    // What only OpenDocument's rules change: Excel's have neither font, size nor alignment.
    public string? FontName { get; init; }

    /// <summary>Font size in points.</summary>
    public double? FontSize { get; init; }
    public bool? DoubleUnderline { get; init; }

    /// <summary>As <see cref="CellStyle.Script"/>.</summary>
    public int? Script { get; init; }
    public CellAlign? Align { get; init; }
    public CellVerticalAlign? VerticalAlign { get; init; }
    public CellSpecialAlign? SpecialAlign { get; init; }
    public bool? Wrap { get; init; }
    public bool? Shrink { get; init; }
    public int? Indent { get; init; }

    /// <summary>As <see cref="CellStyle.Rotation"/>.</summary>
    public int? Rotation { get; init; }
    public CellBorder? DiagonalUp { get; init; }
    public CellBorder? DiagonalDown { get; init; }

    /// <summary>It also changes something the printer doesn't draw (shadow, outline, spacing, ...): the rule is named as left out.</summary>
    public bool Incomplete { get; init; }
}

/// <summary>One point of a colour scale: cfvo type ("min", "max", "num", "percent", "percentile"), its value and colour.</summary>
internal readonly record struct ScalePoint(string Type, double Value, string Color)
{
    /// <summary>The threshold as a formula (cfvo type "formula", or a value that isn't a number), or null.</summary>
    public string? Formula { get; init; }

    /// <summary>The point without its colour.</summary>
    public Threshold Threshold => new(Type, Value) { Formula = Formula };
}

/// <summary>Where a data bar ends or an icon begins: a cfvo.</summary>
/// <param name="Type">min, max, num, percent, percentile, formula, and for data bars autoMin and autoMax.</param>
internal readonly record struct Threshold(string Type, double Value)
{
    /// <summary>The value as a formula (type "formula", or a value that isn't a number), or null.</summary>
    public string? Formula { get; init; }

    /// <summary>An icon's value itself still belongs to the icon (cfvo gte).</summary>
    public bool OrEqual { get; init; } = true;
}

/// <summary>The bars a data bar rule draws in its cells. The defaults are those of Excel 2007's rules.</summary>
internal sealed record DataBar(Threshold Low, Threshold High, string Color)
{
    /// <summary>The shortest and the longest bar, in percent of the cell.</summary>
    public double MinLength { get; init; } = 10;
    public double MaxLength { get; init; } = 90;
    public bool Gradient { get; init; } = true;
    public string? Border { get; init; }

    /// <summary>The colour of bars below zero, or null for the same as above it.</summary>
    public string? Negative { get; init; }
    public string? NegativeBorder { get; init; }

    /// <summary>Where the axis between negative and positive bars is; None draws every bar from the same side.</summary>
    public DataBarAxis Axis { get; init; } = DataBarAxis.None;
    public string? AxisColor { get; init; }

    /// <summary>Bars run from right to left (true), from left to right (false), or as the sheet's columns do (null).</summary>
    public bool? RightToLeft { get; init; }

    /// <summary>False prints the bar without the cell's value.</summary>
    public bool ShowValue { get; init; } = true;
}

internal enum DataBarAxis
{
    None,

    /// <summary>Where zero falls between the lowest and the highest value; none without negative values.</summary>
    Automatic,
    Middle,
}

/// <summary>The icons an icon set rule draws in its cells: one per threshold, lowest first.</summary>
/// <param name="Name">3Arrows, 3TrafficLights1, 4Rating, 5Quarters, ...</param>
internal sealed record IconSet(string Name, IReadOnlyList<Threshold> Thresholds)
{
    /// <summary>Icons of other sets by position (set, index), of a set put together by hand; "NoIcons" shows none.</summary>
    public IReadOnlyList<(string Set, int Index)>? Custom { get; init; }
    public bool Reverse { get; init; }

    /// <summary>False prints the icon without the cell's value.</summary>
    public bool ShowValue { get; init; } = true;
}

/// <summary>What a printed workbook lost: rules not applied and sparklines not drawn on the printed cells.</summary>
internal readonly record struct SheetLeftOut(int ConditionalFormats, int Sparklines)
{
    public bool Any => ConditionalFormats > 0 || Sparklines > 0;

    public static SheetLeftOut operator +(SheetLeftOut a, SheetLeftOut b) => new(a.ConditionalFormats + b.ConditionalFormats, a.Sparklines + b.Sparklines);
}

/// <summary>A rule and the ranges it applies to.</summary>
/// <param name="Type">cellIs, containsText, notContainsText, beginsWith, endsWith, containsBlanks, notContainsBlanks,
/// containsErrors, notContainsErrors, top10, aboveAverage, duplicateValues, uniqueValues, colorScale, dataBar, iconSet,
/// expression, timePeriod; and <see cref="Unread"/>, which is only named as left out.</param>
internal sealed record ConditionalFormat(IReadOnlyList<CellRange> Ranges, string Type, int Priority)
{
    /// <summary>The type of a rule the reader found and couldn't read: never applied, always named as left out.</summary>
    public const string Unread = "unread";

    public string? Operator { get; init; }

    /// <summary>
    /// What a cellIs rule compares with, an expression rule's condition, or the condition Excel writes with text and
    /// time rules: Excel formulas without "=".
    /// </summary>
    public IReadOnlyList<string> Formulas { get; init; } = [];
    public string? Text { get; init; }

    /// <summary>A timePeriod rule's period: today, yesterday, last7Days, lastWeek, thisMonth, ...</summary>
    public string? Period { get; init; }
    public int Rank { get; init; } = 10;
    public bool Percent { get; init; }
    public bool Bottom { get; init; }
    public bool AboveAverage { get; init; } = true;
    public bool EqualAverage { get; init; }
    public int StdDev { get; init; }
    public bool StopIfTrue { get; init; }
    public DifferentialStyle? Style { get; init; }
    public IReadOnlyList<ScalePoint> Scale { get; init; } = [];
    public DataBar? Bar { get; init; }
    public IconSet? Icons { get; init; }

    /// <summary>
    /// Rules of the same number (not 0) are one list of conditions, of which only the first that holds for a cell gives
    /// its look (OpenDocument). Excel's rules add to each other.
    /// </summary>
    public int Group { get; init; }

    /// <summary>The cell the formulas' relative references are written for: the top-left one of all ranges, unless the file says.</summary>
    public (int Row, int Column) Base { get; init; } = (Ranges.Min(r => r.Top), Ranges.Min(r => r.Left));
}
