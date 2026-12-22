// Sparklines, the small charts inside cells: how the readers keep them and the figures each one draws. SparklineDrawer
// draws them. One whose cells can't be found or that Filee doesn't draw (points spaced by dates) is counted, so the
// file's notice names it.

namespace Filee.Engines.Office.Sheets;

internal enum SparklineType
{
    Line,
    Column,
    WinLoss,
}

/// <summary>What a sparkline makes of empty cells.</summary>
internal enum SparklineBlanks
{
    Gap,
    Zero,

    /// <summary>A line goes on to the next point.</summary>
    Span,
}

/// <summary>Where the lowest or highest end of the scale is.</summary>
internal enum SparklineEnd
{
    Individual,

    /// <summary>The same for all sparklines of the group.</summary>
    Group,

    /// <summary>A number of its own.</summary>
    Custom,
}

/// <summary>What the sparklines of a group have in common. Points without a colour aren't marked.</summary>
internal sealed record SparklineGroup(SparklineType Type)
{
    public SparklineBlanks Blanks { get; init; } = SparklineBlanks.Zero;
    public string Color { get; init; } = "#376092";

    /// <summary>The colours of points that are marked: every one (lines only), or those below zero, at the ends, the highest and lowest.</summary>
    public string? Markers { get; init; }
    public string? Negative { get; init; }
    public string? First { get; init; }
    public string? Last { get; init; }
    public string? High { get; init; }
    public string? Low { get; init; }

    /// <summary>The colour of a line at zero, drawn when the scale reaches it, or null.</summary>
    public string? Axis { get; init; }
    public SparklineEnd MinType { get; init; }
    public SparklineEnd MaxType { get; init; }
    public double Min { get; init; }
    public double Max { get; init; }

    /// <summary>The line's width in points.</summary>
    public double Weight { get; init; } = 0.75;

    /// <summary>Cells in hidden rows and columns are drawn too.</summary>
    public bool Hidden { get; init; }
    public bool RightToLeft { get; init; }

    /// <summary>Points are spaced by the dates in other cells, which Filee doesn't draw.</summary>
    public bool ByDate { get; init; }
}

/// <summary>A sparkline by the cell it is drawn in.</summary>
/// <param name="Source">The cells it shows as an Excel formula (Data!A1:A5), or null when the file doesn't say.</param>
internal sealed record Sparkline(int Row, int Column, SparklineGroup? Group = null, string? Source = null);

/// <summary>A sparkline's points (null: a gap) and the ends of its scale.</summary>
internal sealed record SparklineFigures(SparklineGroup Group, IReadOnlyList<double?> Points, double Low, double High);

/// <summary>The sparklines of the printed cells of a sheet, and how many of them can't be drawn.</summary>
internal sealed class SparklineLook
{
    public Dictionary<(int Row, int Column), SparklineFigures> Drawn { get; } = [];
    public int LeftOut { get; private set; }

    /// <summary>Points of one sparkline at most (a whole column is a million), and of all of a sheet's.</summary>
    private const int MaxPoints = 20_000;
    private const int MaxAllPoints = 2_000_000;

    /// <param name="book">The workbook, whose other sheets sparklines may show.</param>
    /// <param name="area">The cells that are printed.</param>
    public static SparklineLook Of(Worksheet sheet, Workbook? book, CellRange area, CancellationToken cancellationToken = default)
    {
        var look = new SparklineLook();
        if (!sheet.Sparklines.Any(s => area.Contains(s.Row, s.Column)))
            return look;
        var left = MaxAllPoints;
        var sheets = new Dictionary<string, Worksheet>(StringComparer.OrdinalIgnoreCase) { [sheet.Name] = sheet };
        foreach (var other in (book?.Sheets ?? []).Concat(book?.FormulaSheets ?? []))
            sheets.TryAdd(other.Name, other);
        foreach (var group in sheet.Sparklines.GroupBy(s => s.Group, ReferenceEqualityComparer.Instance))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = new List<(Sparkline Sparkline, List<double?> Points)>();
            var shared = group.Key is SparklineGroup { MinType: SparklineEnd.Group } or SparklineGroup { MaxType: SparklineEnd.Group };
            foreach (var sparkline in group)
            {
                var printed = area.Contains(sparkline.Row, sparkline.Column);
                // A scale all share needs the ones that aren't printed too.
                if (!printed && !shared)
                    continue;
                if (Points(sparkline, sheet, sheets, book, ref left) is { } points)
                    read.Add((sparkline, points));
                else if (printed)
                    look.LeftOut++;
            }
            if (read.Count == 0 || group.Key is not SparklineGroup of)
                continue;
            var (low, high) = Ends(read.SelectMany(r => r.Points));
            foreach (var (sparkline, points) in read.Where(r => area.Contains(r.Sparkline.Row, r.Sparkline.Column)))
            {
                var own = Ends(points);
                look.Drawn[(sparkline.Row, sparkline.Column)] = new SparklineFigures(of, points,
                    of.MinType switch { SparklineEnd.Group => low, SparklineEnd.Custom => of.Min, _ => own.Low },
                    of.MaxType switch { SparklineEnd.Group => high, SparklineEnd.Custom => of.Max, _ => own.High });
            }
        }
        return look;
    }

    private static (double Low, double High) Ends(IEnumerable<double?> points)
    {
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        foreach (var point in points)
        {
            if (point is { } value)
                (low, high) = (Math.Min(low, value), Math.Max(high, value));
        }
        return low <= high ? (low, high) : (0, 0);
    }

    /// <summary>The values of the cells a sparkline shows; null when they can't be found or are too many.</summary>
    private static List<double?>? Points(Sparkline sparkline, Worksheet sheet, Dictionary<string, Worksheet> sheets, Workbook? book, ref int left)
    {
        if (sparkline is not { Group: { ByDate: false } group, Source: { } source }
            || CellFormula.Parse(source, (sparkline.Row, sparkline.Column), name => sheet.Names.TryGetValue(name, out var own) ? own : book?.Names.GetValueOrDefault(name)) is not ReferenceNode reference)
            return null;
        var from = reference.Sheet is { } name ? sheets.GetValueOrDefault(name) : sheet;
        var range = reference.At(sparkline.Row, sparkline.Column);
        var count = Math.Max(range.Bottom - range.Top, range.Right - range.Left) + 1;
        if (from is null || range.Top != range.Bottom && range.Left != range.Right || count > MaxPoints || (left -= count) < 0)
            return null;
        var points = new List<double?>();
        for (var i = 0; i < count; i++)
        {
            var (row, column) = range.Left == range.Right ? (range.Top + i, range.Left) : (range.Top, range.Left + i);
            if (!group.Hidden && (from.HiddenRows.Contains(row) || from.HiddenColumns.Contains(column)))
                continue;
            points.Add(from.Get(row, column) switch
            {
                { IsError: true } => null,
                { Value: { } value } => value,
                // Text counts as zero, as in charts.
                { Text.Length: > 0 } => 0,
                _ => group.Blanks == SparklineBlanks.Zero ? 0 : null,
            });
        }
        return points;
    }
}
