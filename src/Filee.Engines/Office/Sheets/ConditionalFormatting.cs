// Works out what a sheet's conditional formats make of its cells, for SheetPrinter: comparisons with constants, text
// contains / begins / ends, blanks, errors, top / bottom N (or %), above / below average, duplicate and unique values,
// two- and three-colour scales, data bars and icon sets. A rule that can't be worked out is never guessed: its cells
// keep their own look and it is counted, so the file's notice names it.
//
// Rules are applied in priority order; a property set by a rule of higher priority wins, and stopIfTrue ends the
// cell's rules, as in Excel.

using System.Globalization;
using System.Runtime.InteropServices;

namespace Filee.Engines.Office.Sheets;

/// <summary>A data bar in a cell.</summary>
/// <param name="From">Where the bar starts, as a fraction of the cell from the side its bars start at.</param>
/// <param name="To">Where it ends; less than <paramref name="From"/> for a bar that runs back from the axis.</param>
/// <param name="Axis">Where the line between negative and positive bars is, or null for none.</param>
internal sealed record CellBar(DataBar Bar, double From, double To, double? Axis, bool Negative);

/// <summary>An icon in a cell: a set's name and the icon's place in it, the lowest first.</summary>
internal readonly record struct CellIcon(string Set, int Index);

/// <summary>What a sheet's conditional formats make of its cells, by (row, column).</summary>
internal sealed class ConditionalLook
{
    /// <summary>The cells' styles with the rules applied, where a rule changes something.</summary>
    public Dictionary<(int Row, int Column), CellStyle> Styles { get; } = [];
    public Dictionary<(int Row, int Column), CellBar> Bars { get; } = [];
    public Dictionary<(int Row, int Column), CellIcon> Icons { get; } = [];

    /// <summary>Cells that show their bar or icon without their value.</summary>
    public HashSet<(int Row, int Column)> WithoutValue { get; } = [];

    /// <summary>Rules on the printed cells that weren't applied.</summary>
    public int LeftOut { get; set; }
}

internal static class ConditionalFormatting
{
    /// <summary>Cells one sheet's rules look at in all; the rules past it aren't applied.</summary>
    private const int MaxCells = 2_000_000;

    /// <summary>
    /// Rows with cells the ranges of one sheet's rules pass over in all (a million ranges over whole columns would
    /// otherwise walk the sheet a million times); past it the remaining rules aren't applied.
    /// </summary>
    private const long MaxRowVisits = 20_000_000;

    /// <summary>Whether the rule can be applied; one that can't is named as left out, never guessed.</summary>
    public static bool CanApply(ConditionalFormat rule) => rule.Type switch
    {
        "cellIs" => rule.Formulas.Count >= (rule.Operator is "between" or "notBetween" ? 2 : 1) && rule.Formulas.All(f => Constant(f) is not null),
        "containsText" or "notContainsText" or "beginsWith" or "endsWith" => rule.Text is not null,
        "containsBlanks" or "notContainsBlanks" or "containsErrors" or "notContainsErrors" or "top10" or "aboveAverage"
            or "duplicateValues" or "uniqueValues" => true,
        "colorScale" => rule.Scale.Count >= 2 && rule.Scale.All(p => CanResolve(p.Threshold)),
        "dataBar" => rule.Bar is { } bar && CanResolve(bar.Low) && CanResolve(bar.High),
        "iconSet" => rule.Icons is { } icons && CanDraw(icons) && icons.Thresholds.All(CanResolve),
        _ => false,
    };

    private static bool CanResolve(Threshold threshold) => threshold.Formula is null
        && threshold.Type is "min" or "max" or "num" or "percent" or "percentile" or "autoMin" or "autoMax";

    /// <summary>Whether the set has as many icons as thresholds, all of them ones ConditionalIcons draws.</summary>
    private static bool CanDraw(IconSet icons) => icons.Custom is { } custom
        ? custom.Count == icons.Thresholds.Count && custom.All(icon => icon.Set == ConditionalIcons.None || icon.Index < ConditionalIcons.Count(icon.Set))
        : ConditionalIcons.Count(icons.Name) == icons.Thresholds.Count;

    /// <summary>
    /// The rules whose ranges reach the cells of <paramref name="area"/> and that can't be applied. A rule without a
    /// look of its own changes nothing and isn't counted.
    /// </summary>
    public static int CountLeftOut(Worksheet sheet, CellRange area) =>
        sheet.ConditionalFormats.Count(rule => !CanApply(rule) && Counts(rule, area));

    private static bool Counts(ConditionalFormat rule, CellRange area) =>
        (rule.Type is "dataBar" or "iconSet" or "colorScale" or ConditionalFormat.Unread || rule.Style is not null)
        && rule.Ranges.Any(range => range.Overlaps(area));

    /// <summary>The styles of the cells the rules change (<see cref="Evaluate"/>), without bars and icons.</summary>
    public static Dictionary<(int Row, int Column), CellStyle> Apply(Worksheet sheet, CellRange area, SheetIndex? index = null) =>
        Evaluate(sheet, area, index).Styles;

    /// <summary>What the rules make of the cells of <paramref name="area"/>.</summary>
    /// <param name="area">The cells that are printed: nothing outside is worked out (blank cells especially), though
    /// averages, ranks and scales look at the rule's whole range, as Excel's do.</param>
    /// <param name="index">The sheet's cell index, when the caller has one.</param>
    public static ConditionalLook Evaluate(Worksheet sheet, CellRange area, SheetIndex? index = null, CancellationToken cancellationToken = default)
    {
        var look = new ConditionalLook();
        if (sheet.ConditionalFormats.Count == 0)
            return look;
        index ??= new SheetIndex(sheet);
        var decided = new Dictionary<(int, int), Decided>();
        var budget = new Budget(cancellationToken);
        foreach (var rule in sheet.ConditionalFormats.OrderBy(r => r.Priority))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!CanApply(rule) || Cells(index, rule, area, budget) is not { } cells)
            {
                if (Counts(rule, area))
                    look.LeftOut++;
                continue;
            }
            if (cells.Count > 0)
                Apply(rule, cells, area, decided, look);
        }
        foreach (var (position, state) in decided)
        {
            var style = sheet.Get(position.Item1, position.Item2)?.Style ?? CellStyle.Default;
            var changed = state.On(style);
            if (!ReferenceEquals(changed, style))
                look.Styles[position] = changed;
        }
        return look;
    }

    private static void Apply(ConditionalFormat rule, List<((int Row, int Column) Position, SheetCell? Cell)> cells, CellRange area,
        Dictionary<(int, int), Decided> decided, ConditionalLook look)
    {
        bool Reaches((int Row, int Column) position) => area.Contains(position.Row, position.Column)
            && !(decided.TryGetValue(position, out var state) && state.Stopped);
        switch (rule.Type)
        {
            case "dataBar":
                foreach (var (position, bar) in Bars(rule.Bar!, cells))
                {
                    if (Reaches(position) && look.Bars.TryAdd(position, bar) && !rule.Bar!.ShowValue)
                        look.WithoutValue.Add(position);
                }
                return;
            case "iconSet":
                foreach (var (position, icon) in Icons(rule.Icons!, cells))
                {
                    if (Reaches(position) && look.Icons.TryAdd(position, icon) && !rule.Icons!.ShowValue)
                        look.WithoutValue.Add(position);
                }
                return;
        }
        foreach (var (position, color) in Matches(rule, cells))
        {
            if (!Reaches(position))
                continue;
            ref var state = ref CollectionsMarshal.GetValueRefOrAddDefault(decided, position, out _);
            state.Apply(rule.Style, color);
            if (rule.StopIfTrue)
                state.Stopped = true;
        }
    }

    /// <summary>What the rules of one sheet may still cost.</summary>
    private sealed class Budget(CancellationToken cancellationToken)
    {
        private int _cells = MaxCells;
        private long _rows = MaxRowVisits;

        public CancellationToken Cancellation { get; } = cancellationToken;

        public bool Cells(long count)
        {
            if (count > _cells)
                return false;
            _cells -= (int)count;
            return true;
        }

        public bool Rows(int count) => (_rows -= count) >= 0;
    }

    /// <summary>Rules that compare a cell with the others: they look at their whole range, printed or not.</summary>
    private static bool LooksAtAll(ConditionalFormat rule) =>
        rule.Type is "top10" or "aboveAverage" or "duplicateValues" or "uniqueValues" or "colorScale" or "dataBar" or "iconSet";

    /// <summary>
    /// The cells of the rule's ranges it looks at, each once: the ones with a value (looked up in the index, so a range
    /// costs the rows with cells it covers), and blanks for blank rules. Null past the budget.
    /// </summary>
    private static List<((int Row, int Column) Position, SheetCell? Cell)>? Cells(SheetIndex index, ConditionalFormat rule, CellRange area, Budget budget)
    {
        var cells = new List<((int, int), SheetCell?)>();
        if (!rule.Ranges.Any(range => range.Overlaps(area)))
            return cells;
        var blanks = rule.Type is "containsBlanks" or "notContainsBlanks";
        var all = LooksAtAll(rule);
        var ranges = rule.Ranges.Distinct().ToList();
        var seen = ranges.Count > 1 ? new HashSet<(int, int)>() : null;
        var walked = 0;
        foreach (var range in ranges)
        {
            if ((++walked & 0xFFF) == 0)
                budget.Cancellation.ThrowIfCancellationRequested();
            var top = all ? range.Top : Math.Max(range.Top, area.Top);
            var bottom = all ? range.Bottom : Math.Min(range.Bottom, area.Bottom);
            var left = all ? range.Left : Math.Max(range.Left, area.Left);
            var right = all ? range.Right : Math.Min(range.Right, area.Right);
            if (top > bottom || left > right)
                continue;
            if (blanks)
            {
                if (!budget.Cells((long)(bottom - top + 1) * (right - left + 1)))
                    return null;
                for (var r = top; r <= bottom; r++)
                {
                    for (var c = left; c <= right; c++)
                    {
                        if (seen?.Add((r, c)) != false)
                            cells.Add(((r, c), index.Get(r, c)));
                    }
                }
                continue;
            }
            if (!budget.Rows(index.RowsWithCells(top, bottom)))
                return null;
            foreach (var (r, c, cell) in index.Cells(top, bottom, left, right))
            {
                if (cell.Text.Length == 0 && cell.Value is null || seen?.Add((r, c)) == false)
                    continue;
                if (!budget.Cells(1))
                    return null;
                cells.Add(((r, c), cell));
            }
        }
        return cells;
    }

    private static IEnumerable<((int, int) Position, string? Color)> Matches(ConditionalFormat rule, List<((int, int) Position, SheetCell? Cell)> cells)
    {
        switch (rule.Type)
        {
            case "colorScale":
                foreach (var match in ColorScale(rule, cells))
                    yield return match;
                yield break;
            case "top10":
            case "aboveAverage":
            case "duplicateValues":
            case "uniqueValues":
                foreach (var position in Statistical(rule, cells))
                    yield return (position, null);
                yield break;
        }
        foreach (var (position, cell) in cells)
        {
            if (Test(rule, cell))
                yield return (position, null);
        }
    }

    private static bool Test(ConditionalFormat rule, SheetCell? cell)
    {
        var text = cell?.Text ?? "";
        switch (rule.Type)
        {
            case "containsBlanks":
                return text.Trim().Length == 0;
            case "notContainsBlanks":
                return text.Trim().Length > 0;
            case "containsErrors":
                return cell?.IsError == true;
            case "notContainsErrors":
                return cell?.IsError != true;
            case "containsText":
                return rule.Text is { } t && text.Contains(t, StringComparison.OrdinalIgnoreCase);
            case "notContainsText":
                return rule.Text is { } n && !text.Contains(n, StringComparison.OrdinalIgnoreCase);
            case "beginsWith":
                return rule.Text is { } b && text.StartsWith(b, StringComparison.OrdinalIgnoreCase);
            case "endsWith":
                return rule.Text is { } e && text.EndsWith(e, StringComparison.OrdinalIgnoreCase);
            case "cellIs":
                return CellIs(rule, cell);
            default:
                return false;
        }
    }

    private static bool CellIs(ConditionalFormat rule, SheetCell? cell)
    {
        if (cell is null || rule.Formulas.Count == 0)
            return false;
        var a = Constant(rule.Formulas[0]);
        var b = rule.Formulas.Count > 1 ? Constant(rule.Formulas[1]) : null;
        if (a is null)
            return false;
        int Compare(object constant)
        {
            if (constant is double number)
                return cell.Value is { } value && !cell.IsBoolean ? value.CompareTo(number) : 1; // text sorts after numbers
            return cell.Value is not null && !cell.IsBoolean ? -1 : string.Compare(cell.Text, (string)constant, StringComparison.OrdinalIgnoreCase);
        }
        var first = Compare(a);
        return rule.Operator switch
        {
            "equal" => first == 0,
            "notEqual" => first != 0,
            "greaterThan" => first > 0,
            "lessThan" => first < 0,
            "greaterThanOrEqual" => first >= 0,
            "lessThanOrEqual" => first <= 0,
            "between" => b is not null && Between(first, Compare(b), a, b),
            "notBetween" => b is not null && !Between(first, Compare(b), a, b),
            _ => false,
        };
    }

    /// <summary>Between two bounds in either order.</summary>
    private static bool Between(int toFirst, int toSecond, object first, object second)
    {
        var ascending = first is double x && second is double y ? x <= y : string.Compare(first.ToString(), second.ToString(), StringComparison.OrdinalIgnoreCase) <= 0;
        return ascending ? toFirst >= 0 && toSecond <= 0 : toFirst <= 0 && toSecond >= 0;
    }

    /// <summary>A number, or text in double quotes; null for a formula Filee doesn't evaluate.</summary>
    internal static object? Constant(string formula)
    {
        formula = formula.Trim();
        if (formula.Length >= 2 && formula[0] == '"' && formula[^1] == '"')
            return formula[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal);
        return double.TryParse(formula, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    private static IEnumerable<(int, int)> Statistical(ConditionalFormat rule, List<((int, int) Position, SheetCell? Cell)> cells)
    {
        if (rule.Type is "duplicateValues" or "uniqueValues")
        {
            var counts = cells.Where(c => c.Cell is { Text.Length: > 0 }).GroupBy(c => c.Cell!.Text, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            foreach (var (position, cell) in cells)
            {
                if (cell is { Text.Length: > 0 } && counts[cell.Text] > 1 == (rule.Type == "duplicateValues"))
                    yield return position;
            }
            yield break;
        }
        var numbers = cells.Where(c => c.Cell is { Value: not null, IsBoolean: false }).Select(c => (c.Position, Value: c.Cell!.Value!.Value)).ToList();
        if (numbers.Count == 0)
            yield break;
        if (rule.Type == "top10")
        {
            var count = rule.Percent ? Math.Max(1, (int)Math.Floor(numbers.Count * rule.Rank / 100.0)) : rule.Rank;
            var sorted = rule.Bottom ? numbers.OrderBy(n => n.Value).ToList() : numbers.OrderByDescending(n => n.Value).ToList();
            if (count <= 0)
                yield break;
            var limit = sorted[Math.Min(count, sorted.Count) - 1].Value;
            foreach (var (position, value) in numbers)
            {
                if (rule.Bottom ? value <= limit : value >= limit)
                    yield return position;
            }
            yield break;
        }
        var average = numbers.Average(n => n.Value);
        var deviation = rule.StdDev > 0 ? Math.Sqrt(numbers.Sum(n => (n.Value - average) * (n.Value - average)) / Math.Max(1, numbers.Count - 1)) * rule.StdDev : 0;
        foreach (var (position, value) in numbers)
        {
            var bound = rule.AboveAverage ? average + deviation : average - deviation;
            var match = rule.AboveAverage
                ? value > bound || rule.EqualAverage && value == bound
                : value < bound || rule.EqualAverage && value == bound;
            if (match)
                yield return position;
        }
    }

    /// <summary>The cells that hold a number, with it, and all their numbers sorted.</summary>
    private static (List<((int Row, int Column) Position, double Value)> Numbers, double[] Sorted) Numbers(List<((int, int) Position, SheetCell? Cell)> cells)
    {
        var numbers = cells.Where(c => c.Cell is { Value: not null, IsBoolean: false }).Select(c => (c.Position, c.Cell!.Value!.Value)).ToList();
        return (numbers, [.. numbers.Select(n => n.Value).Order()]);
    }

    /// <summary>The number a threshold stands for among <paramref name="sorted"/>, the rule's numbers.</summary>
    private static double Resolve(Threshold threshold, double[] sorted) => threshold.Type switch
    {
        "min" => sorted[0],
        "max" => sorted[^1],
        "autoMin" => Math.Min(0, sorted[0]),
        "autoMax" => Math.Max(0, sorted[^1]),
        "percent" => sorted[0] + (sorted[^1] - sorted[0]) * threshold.Value / 100,
        "percentile" => Percentile(sorted, threshold.Value / 100),
        _ => threshold.Value,
    };

    private static IEnumerable<((int, int), string?)> ColorScale(ConditionalFormat rule, List<((int, int) Position, SheetCell? Cell)> cells)
    {
        var (numbers, sorted) = Numbers(cells);
        if (numbers.Count == 0)
            yield break;
        var thresholds = rule.Scale.Select(p => Resolve(p.Threshold, sorted)).ToArray();
        foreach (var (position, value) in numbers)
        {
            string color;
            if (value <= thresholds[0])
                color = rule.Scale[0].Color;
            else if (value >= thresholds[^1])
                color = rule.Scale[^1].Color;
            else
            {
                var i = 1;
                while (i < thresholds.Length - 1 && value > thresholds[i])
                    i++;
                var span = thresholds[i] - thresholds[i - 1];
                color = Mix(rule.Scale[i - 1].Color, rule.Scale[i].Color, span <= 0 ? 1 : (value - thresholds[i - 1]) / span);
            }
            yield return (position, color);
        }
    }

    /// <summary>
    /// The bar of every number: from the start of the cell between the shortest and the longest length, or, with an
    /// axis, from zero's place to either side.
    /// </summary>
    private static IEnumerable<((int Row, int Column), CellBar)> Bars(DataBar bar, List<((int, int) Position, SheetCell? Cell)> cells)
    {
        var (numbers, sorted) = Numbers(cells);
        if (numbers.Count == 0)
            yield break;
        var (low, high) = (Resolve(bar.Low, sorted), Resolve(bar.High, sorted));
        if (low > high)
            (low, high) = (high, low);
        double? axis = bar.Axis switch
        {
            DataBarAxis.Middle => 0.5,
            // Zero is between the ends, or everything is below it.
            DataBarAxis.Automatic when low < 0 => high <= 0 ? 1 : -low / (high - low),
            _ => null,
        };
        var (shortest, longest) = (Math.Min(bar.MinLength, bar.MaxLength) / 100, bar.MaxLength / 100);
        // A share of the room there is, no shorter and no longer than the rule says.
        double Length(double share) => shortest + (longest - shortest) * (double.IsNaN(share) ? 1 : Math.Clamp(share, 0, 1));
        foreach (var (position, value) in numbers)
        {
            CellBar drawn;
            if (axis is not { } zero)
            {
                drawn = new CellBar(bar, 0, Length(value >= high ? 1 : (value - low) / (high - low)), null, value < 0);
            }
            else
            {
                // Both sides on one scale.
                var reach = bar.Axis == DataBarAxis.Middle ? Math.Max(Math.Abs(low), Math.Abs(high)) : value < 0 ? -low : high;
                var length = value == 0 ? 0 : Length(Math.Abs(value) / reach);
                drawn = new CellBar(bar, zero, value < 0 ? zero - zero * length : zero + (1 - zero) * length, zero, value < 0);
            }
            yield return (position, drawn);
        }
    }

    /// <summary>The icon of every number: that of the last threshold it reaches, the first one's below them all.</summary>
    private static IEnumerable<((int Row, int Column), CellIcon)> Icons(IconSet icons, List<((int, int) Position, SheetCell? Cell)> cells)
    {
        var (numbers, sorted) = Numbers(cells);
        if (numbers.Count == 0)
            yield break;
        var limits = icons.Thresholds.Select(t => (Value: Resolve(t, sorted), t.OrEqual)).ToArray();
        foreach (var (position, value) in numbers)
        {
            var at = limits.Length - 1;
            while (at > 0 && !(value > limits[at].Value || limits[at].OrEqual && value == limits[at].Value))
                at--;
            var icon = icons.Custom is { } custom ? new CellIcon(custom[at].Set, custom[at].Index)
                : new CellIcon(icons.Name, icons.Reverse ? limits.Length - 1 - at : at);
            yield return (position, icon);
        }
    }

    private static double Percentile(double[] sorted, double p)
    {
        var rank = Math.Clamp(p, 0, 1) * (sorted.Length - 1);
        var low = (int)Math.Floor(rank);
        var high = Math.Min(low + 1, sorted.Length - 1);
        return sorted[low] + (sorted[high] - sorted[low]) * (rank - low);
    }

    /// <summary>"#RRGGBB" between two colours.</summary>
    internal static string Mix(string from, string to, double t)
    {
        static (int, int, int) Rgb(string hex) => hex is { Length: 7 } && int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)
            ? (v >> 16 & 0xFF, v >> 8 & 0xFF, v & 0xFF) : (255, 255, 255);
        var (r1, g1, b1) = Rgb(from);
        var (r2, g2, b2) = Rgb(to);
        int Lerp(int a, int b) => (int)Math.Round(a + (b - a) * Math.Clamp(t, 0, 1));
        return $"#{Lerp(r1, r2):X2}{Lerp(g1, g2):X2}{Lerp(b1, b2):X2}";
    }

    /// <summary>What the rules decided for one cell so far (the first rule to set a property wins).</summary>
    private struct Decided
    {
        public bool Stopped;
        private string? _fill, _color;
        private bool? _bold, _italic, _underline, _strike;
        private CellBorder? _left, _right, _top, _bottom;

        public void Apply(DifferentialStyle? style, string? scaleColor)
        {
            _fill ??= scaleColor ?? style?.Fill;
            if (style is null)
                return;
            _color ??= style.Color;
            _bold ??= style.Bold;
            _italic ??= style.Italic;
            _underline ??= style.Underline;
            _strike ??= style.Strike;
            _left ??= style.Left;
            _right ??= style.Right;
            _top ??= style.Top;
            _bottom ??= style.Bottom;
        }

        public readonly CellStyle On(CellStyle style)
        {
            if (_fill is null && _color is null && _bold is null && _italic is null && _underline is null && _strike is null
                && _left is null && _right is null && _top is null && _bottom is null)
                return style;
            return style with
            {
                Fill = _fill ?? style.Fill,
                FillPattern = _fill is null ? style.FillPattern : null,
                Gradient = _fill is null ? style.Gradient : null,
                Color = _color ?? style.Color,
                Bold = _bold ?? style.Bold,
                Italic = _italic ?? style.Italic,
                Underline = _underline ?? style.Underline,
                Strike = _strike ?? style.Strike,
                Left = _left ?? style.Left,
                Right = _right ?? style.Right,
                Top = _top ?? style.Top,
                Bottom = _bottom ?? style.Bottom,
            };
        }
    }
}
