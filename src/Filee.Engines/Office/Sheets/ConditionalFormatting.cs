// Works out what a sheet's conditional formats make of its cells, for SheetPrinter: comparisons, conditions that are
// formulas (CellFormula, CellFormulaEvaluator), text contains / begins / ends, blanks, errors, top / bottom N (or %),
// above / below average, duplicate and unique values, days and months, two- and three-colour scales, data bars and icon
// sets. A rule that can't be worked out is never guessed: its cells keep their own look and it is counted, so the
// file's notice names it.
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

    /// <summary>Cells a rule shows in another number format, as they print.</summary>
    public Dictionary<(int Row, int Column), SheetCell> Cells { get; } = [];

    /// <summary>Rules on the printed cells that weren't applied.</summary>
    public int LeftOut { get; set; }
}

/// <param name="book">The workbook, whose other sheets and names formulas may point to; null when there is none.</param>
/// <param name="now">What TODAY is, and the days a rule about dates counts from.</param>
internal sealed class ConditionalFormatting(Worksheet sheet, Workbook? book, DateTime now, SheetIndex? index = null, CancellationToken cancellationToken = default)
{
    /// <summary>Cells one sheet's rules compare with each other or change in all; the rules past it aren't applied.</summary>
    private const int MaxCells = 2_000_000;

    /// <summary>Cells one sheet's rules test one by one in all, empty ones too; one with long text counts as several.</summary>
    private const int MaxTests = 20_000_000;

    /// <summary>
    /// Rows with cells the ranges of one sheet's rules pass over in all (a million ranges over whole columns would
    /// otherwise walk the sheet a million times); past it the remaining rules aren't applied.
    /// </summary>
    private const long MaxRowVisits = 20_000_000;

    private readonly Lazy<SheetIndex> _index = new(() => index ?? new SheetIndex(sheet));
    private readonly Dictionary<(string, (int, int)), FormulaNode?> _formulas = [];
    private Dictionary<string, Worksheet>? _sheets;
    private CellFormulaEvaluator? _evaluator;
    private readonly double _today = Math.Floor(NumberFormatter.ToSerial(now));

    /// <summary>The cells one of the rules of a group (<see cref="ConditionalFormat.Group"/>) held for.</summary>
    private readonly Dictionary<int, HashSet<(int, int)>> _groups = [];

    private int _cells = MaxCells;
    private int _tests = MaxTests;
    private long _rows = MaxRowVisits;

    private CellFormulaEvaluator Evaluator => _evaluator ??= new CellFormulaEvaluator(sheet, _index, OtherSheet, now, cancellationToken);

    private Worksheet? OtherSheet(string name)
    {
        if (_sheets is null)
        {
            _sheets = new Dictionary<string, Worksheet>(StringComparer.OrdinalIgnoreCase);
            foreach (var other in (book?.Sheets ?? []).Concat(book?.FormulaSheets ?? []))
                _sheets.TryAdd(other.Name, other);
        }
        return _sheets.GetValueOrDefault(name);
    }

    // ───────────────────────── What can be applied ─────────────────────────

    /// <summary>The formula, when it can be worked out; null otherwise.</summary>
    private FormulaNode? Formula(string text, (int Row, int Column) origin)
    {
        if (_formulas.TryGetValue((text, origin), out var known))
            return known;
        var node = CellFormula.Parse(text, origin, name => sheet.Names.TryGetValue(name, out var own) ? own : book?.Names.GetValueOrDefault(name));
        return _formulas[(text, origin)] = node is not null && Evaluator.Knows(node) ? node : null;
    }

    /// <summary>The rule's own condition as a formula, when it has one that can be worked out.</summary>
    private FormulaNode? Condition(ConditionalFormat rule) => rule.Formulas.Count > 0 ? Formula(rule.Formulas[0], rule.Base) : null;

    /// <summary>Whether the rule can be applied; one that can't is named as left out, never guessed.</summary>
    public bool CanApply(ConditionalFormat rule) => rule.Type switch
    {
        "cellIs" => rule.Operator is "equal" or "notEqual" or "greaterThan" or "lessThan" or "greaterThanOrEqual" or "lessThanOrEqual" or "between" or "notBetween"
            && rule.Formulas.Count >= (rule.Operator is "between" or "notBetween" ? 2 : 1) && rule.Formulas.Take(2).All(f => Formula(f, rule.Base) is not null),
        "expression" => Condition(rule) is not null,
        "containsText" or "notContainsText" or "beginsWith" or "endsWith" => rule.Text is not null || Condition(rule) is not null,
        "containsBlanks" or "notContainsBlanks" or "containsErrors" or "notContainsErrors" or "top10" or "aboveAverage"
            or "duplicateValues" or "uniqueValues" => true,
        "timePeriod" => InPeriod(rule.Period, _today) is not null,
        "colorScale" => rule.Scale.Count >= 2 && rule.Scale.All(p => CanResolve(p.Threshold, rule)),
        "dataBar" => rule.Bar is { } bar && CanResolve(bar.Low, rule) && CanResolve(bar.High, rule),
        "iconSet" => rule.Icons is { } icons && CanDraw(icons) && icons.Thresholds.All(t => CanResolve(t, rule)),
        _ => false,
    };

    private bool CanResolve(Threshold threshold, ConditionalFormat rule) => threshold.Formula is { } formula ? Formula(formula, rule.Base) is not null
        : threshold.Type is "min" or "max" or "num" or "percent" or "percentile" or "autoMin" or "autoMax";

    /// <summary>Whether the set has as many icons as thresholds, all of them ones ConditionalIcons draws.</summary>
    private static bool CanDraw(IconSet icons) => icons.Custom is { } custom
        ? custom.Count == icons.Thresholds.Count && custom.All(icon => icon.Set == ConditionalIcons.None || icon.Index < ConditionalIcons.Count(icon.Set))
        : ConditionalIcons.Count(icons.Name) == icons.Thresholds.Count;

    /// <summary>
    /// The rules whose ranges reach the cells of <paramref name="area"/> and that can't be applied, or not all of. A rule without a
    /// look of its own that doesn't keep others from its cells changes nothing and isn't counted.
    /// </summary>
    public int CountLeftOut(CellRange area) => sheet.ConditionalFormats.Count(rule => Counts(rule, area) && (!CanApply(rule) || rule.Style is { Incomplete: true }));

    private static bool Counts(ConditionalFormat rule, CellRange area) =>
        (rule.Type is "dataBar" or "iconSet" or "colorScale" or ConditionalFormat.Unread || rule.StopIfTrue || rule.Style is not null && rule.Style != new DifferentialStyle())
        && rule.Ranges.Any(range => range.Overlaps(area));

    /// <summary>
    /// The names of the sheets the rules, sparklines and charts without values of the workbook point to, also through defined names: the readers
    /// bring in the hidden ones among them (<see cref="Workbook.FormulaSheets"/>).
    /// </summary>
    public static HashSet<string> SheetsPointedTo(Workbook book)
    {
        var sheets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in book.Sheets.SelectMany(s => s.ConditionalFormats))
        {
            var formulas = rule.Formulas.Concat(rule.Scale.Select(p => p.Formula)).Concat(rule.Icons?.Thresholds.Select(t => t.Formula) ?? [])
                .Append(rule.Bar?.Low.Formula).Append(rule.Bar?.High.Formula);
            foreach (var formula in formulas.OfType<string>())
                CellFormula.Mentions(formula, sheets, words);
        }
        foreach (var source in book.Sheets.SelectMany(s => s.Sparklines).SelectMany(s => new[] { s.Source, s.Group?.Dates }).OfType<string>().Distinct())
            CellFormula.Mentions(source, sheets, words);
        var charts = book.Sheets.SelectMany(s => s.Drawings).OfType<SheetChart>().Select(c => c.Uncached).Concat(book.ChartSheets.Select(c => c.Sheet.UncachedChart));
        foreach (var source in charts.SelectMany(c => c?.References ?? []).Distinct())
            CellFormula.Mentions(source, sheets, words);
        foreach (var names in book.Sheets.Select(s => s.Names).Append(book.Names).Where(names => names.Count > 0 && words.Count > 0))
        {
            foreach (var (_, formula) in names.Where(name => words.Contains(name.Key)))
                CellFormula.Mentions(formula, sheets, []);
        }
        return sheets;
    }

    // ───────────────────────── Applying the rules ─────────────────────────

    /// <summary>The styles of the cells the rules change, without what formulas on other sheets and names give.</summary>
    public static Dictionary<(int Row, int Column), CellStyle> Apply(Worksheet sheet, CellRange area, SheetIndex? index = null) =>
        new ConditionalFormatting(sheet, null, DateTime.Now, index).Evaluate(area).Styles;

    /// <summary>What the rules make of the cells of <paramref name="area"/>.</summary>
    /// <param name="area">The cells that are printed: nothing outside is worked out (blank cells especially), though
    /// averages, ranks and scales look at the rule's whole range, as Excel's do.</param>
    public ConditionalLook Evaluate(CellRange area)
    {
        var look = new ConditionalLook();
        if (sheet.ConditionalFormats.Count == 0)
            return look;
        var decided = new Dictionary<(int, int), Decided>();
        foreach (var rule in sheet.ConditionalFormats.OrderBy(r => r.Priority))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Counts(rule, area))
                continue;
            var applied = false;
            _evaluator?.NextRule();
            try
            {
                applied = CanApply(rule) && Apply(rule, area, decided, look);
            }
            catch (FormulaNotWorkedOutException)
            {
                // Left out as a whole: nothing of it was applied yet.
            }
            if (!applied || rule.Style is { Incomplete: true })
                look.LeftOut++;
        }
        foreach (var (position, state) in decided)
        {
            var cell = sheet.Get(position.Item1, position.Item2);
            var style = cell?.Style ?? CellStyle.Default;
            var changed = state.On(style);
            if (!ReferenceEquals(changed, style))
                look.Styles[position] = changed;
            if (state.NumberFormat is { } format && cell is { IsBoolean: false, IsError: false, Picture: null } && Formatted(cell, format) is { } shown)
                look.Cells[position] = shown;
        }
        return look;
    }

    /// <summary>The cell in another number format; null for text the format leaves as it is.</summary>
    private SheetCell? Formatted(SheetCell cell, string format)
    {
        if (cell.Value is { } value)
            return cell with { Text = (book?.Formatter ?? new NumberFormatter()).Format(value, format), NumberFormat = NumberFormatter.IsGeneral(format) ? null : format };
        // A fourth part that is empty hides text (";;;").
        var parts = 0;
        var quoted = false;
        for (var i = 0; i < format.Length; i++)
        {
            if (format[i] == '"')
                quoted = !quoted;
            else if (format[i] == '\\' && !quoted)
                i++;
            else if (format[i] == ';' && !quoted)
                parts++;
        }
        return parts == 3 && format[^1] == ';' ? cell with { Text = "", Runs = null } : null;
    }

    /// <summary>Applies the rule; false, with nothing changed, when that would cost more than one sheet may.</summary>
    private bool Apply(ConditionalFormat rule, CellRange area, Dictionary<(int, int), Decided> decided, ConditionalLook look)
    {
        bool Reaches((int Row, int Column) position) => area.Contains(position.Row, position.Column)
            && !(decided.TryGetValue(position, out var state) && state.Stopped);
        List<((int Row, int Column) Position, string? Color)> matches;
        if (LooksAtAll(rule))
        {
            if (Gather(rule) is not { } cells)
                return false;
            switch (rule.Type)
            {
                case "dataBar":
                    foreach (var (position, bar) in Bars(rule, cells))
                    {
                        if (Reaches(position) && look.Bars.TryAdd(position, bar) && !rule.Bar!.ShowValue)
                            look.WithoutValue.Add(position);
                    }
                    return true;
                case "iconSet":
                    foreach (var (position, icon) in Icons(rule, cells))
                    {
                        if (Reaches(position) && look.Icons.TryAdd(position, icon) && !rule.Icons!.ShowValue)
                            look.WithoutValue.Add(position);
                    }
                    return true;
                case "colorScale":
                    matches = ColorScale(rule, cells);
                    break;
                default:
                    matches = [.. Statistical(rule, cells).Select(position => (position, (string?)null))];
                    break;
            }
        }
        else if (Matching(rule, area) is { } tested)
        {
            matches = tested;
        }
        else
        {
            return false;
        }
        HashSet<(int, int)>? taken = null;
        if (rule.Group != 0 && !_groups.TryGetValue(rule.Group, out taken))
            _groups[rule.Group] = taken = [];
        foreach (var (position, color) in matches)
        {
            if (!Reaches(position) || taken?.Add(position) == false)
                continue;
            ref var state = ref CollectionsMarshal.GetValueRefOrAddDefault(decided, position, out _);
            state.Apply(rule.Style, color);
            if (rule.StopIfTrue)
                state.Stopped = true;
        }
        return true;
    }

    /// <summary>Rules that compare a cell with the others: they look at their whole range, printed or not.</summary>
    private static bool LooksAtAll(ConditionalFormat rule) =>
        rule.Type is "top10" or "aboveAverage" or "duplicateValues" or "uniqueValues" or "colorScale" or "dataBar" or "iconSet";

    /// <summary>
    /// The cells with a value in the rule's ranges, each once (looked up in the index, so a range costs the rows with
    /// cells it covers). Null past the budget.
    /// </summary>
    private List<((int Row, int Column) Position, SheetCell Cell)>? Gather(ConditionalFormat rule)
    {
        var cells = new List<((int, int), SheetCell)>();
        var ranges = rule.Ranges.Distinct().ToList();
        var seen = ranges.Count > 1 ? new HashSet<(int, int)>() : null;
        foreach (var range in ranges)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((_rows -= 1 + _index.Value.RowsWithCells(range.Top, range.Bottom)) < 0)
                return null;
            foreach (var (r, c, cell) in _index.Value.Cells(range.Top, range.Bottom, range.Left, range.Right))
            {
                if (cell.Text.Length == 0 && cell.Value is null || seen?.Add((r, c)) == false)
                    continue;
                if (--_cells < 0)
                    return null;
                cells.Add(((r, c), cell));
            }
        }
        return cells;
    }

    /// <summary>The printed cells the rule's condition holds for. Null past the budget.</summary>
    /// <exception cref="FormulaNotWorkedOutException">A formula can't be worked out for one of them.</exception>
    private List<((int Row, int Column) Position, string? Color)>? Matching(ConditionalFormat rule, CellRange area)
    {
        var holds = Test(rule);
        var blanks = MeetsBlanks(rule, holds);
        var matches = new List<((int, int), string?)>();
        var ranges = rule.Ranges.Distinct().ToList();
        var seen = ranges.Count > 1 ? new HashSet<(int, int)>() : null;
        foreach (var range in ranges)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (top, bottom) = (Math.Max(range.Top, area.Top), Math.Min(range.Bottom, area.Bottom));
            var (left, right) = (Math.Max(range.Left, area.Left), Math.Min(range.Right, area.Right));
            if (top > bottom || left > right)
                continue;
            if (blanks)
            {
                if ((long)(bottom - top + 1) * (right - left + 1) is var count && count > _tests)
                    return null;
                _tests -= (int)count;
                for (var r = top; r <= bottom; r++)
                {
                    if ((r & 0x3FF) == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    for (var c = left; c <= right; c++)
                    {
                        var cell = _index.Value.Get(r, c);
                        if ((_tests -= (cell?.Text.Length ?? 0) / 256) < 0)
                            return null;
                        if (!holds(r, c, cell) || seen?.Add((r, c)) == false)
                            continue;
                        if (--_cells < 0)
                            return null;
                        matches.Add(((r, c), null));
                    }
                }
                continue;
            }
            if ((_rows -= 1 + _index.Value.RowsWithCells(top, bottom)) < 0)
                return null;
            foreach (var (r, c, cell) in _index.Value.Cells(top, bottom, left, right))
            {
                if ((_tests -= 1 + cell.Text.Length / 256) < 0)
                    return null;
                if (cell.Text.Length == 0 && cell.Value is null || !holds(r, c, cell) || seen?.Add((r, c)) == false)
                    continue;
                if (--_cells < 0)
                    return null;
                matches.Add(((r, c), null));
            }
        }
        return matches;
    }

    /// <summary>Whether empty cells must be tested too.</summary>
    private bool MeetsBlanks(ConditionalFormat rule, Func<int, int, SheetCell?, bool> holds)
    {
        switch (rule.Type)
        {
            case "expression" or "containsBlanks" or "notContainsErrors" or "notContainsText":
                return true;
            case "cellIs":
                // Compared with the same value everywhere: either every empty cell meets it (as 0 or no text) or none does.
                return !rule.Formulas.Take(2).All(f => Constant(Formula(f, rule.Base)!)) || holds(rule.Base.Row, rule.Base.Column, null);
            default:
                return false;
        }

        static bool Constant(FormulaNode node) => node switch
        {
            NumberNode or TextNode or BooleanNode or ErrorNode => true,
            UnaryNode unary => Constant(unary.Operand),
            BinaryNode binary => Constant(binary.Left) && Constant(binary.Right),
            CallNode call => call.Arguments.All(Constant) && (call.Name is not ("ROW" or "COLUMN")),
            ReferenceNode reference => reference.Absolute,
            _ => false,
        };
    }

    /// <summary>The rule's condition for a cell, by its row, column and what it holds.</summary>
    private Func<int, int, SheetCell?, bool> Test(ConditionalFormat rule)
    {
        switch (rule.Type)
        {
            case "expression":
            // Excel writes the condition of a text rule as a formula too, and goes by that.
            case "containsText" or "notContainsText" or "beginsWith" or "endsWith" when Condition(rule) is not null:
                var condition = Condition(rule)!;
                return (row, column, _) => Evaluator.Holds(condition, row, column);
            case "containsText":
                return (_, _, cell) => CellValue.Of(cell).AsText().Contains(rule.Text!, StringComparison.OrdinalIgnoreCase);
            case "notContainsText":
                return (_, _, cell) => !CellValue.Of(cell).AsText().Contains(rule.Text!, StringComparison.OrdinalIgnoreCase);
            case "beginsWith":
                return (_, _, cell) => CellValue.Of(cell).AsText().StartsWith(rule.Text!, StringComparison.OrdinalIgnoreCase);
            case "endsWith":
                return (_, _, cell) => CellValue.Of(cell).AsText().EndsWith(rule.Text!, StringComparison.OrdinalIgnoreCase);
            case "containsBlanks":
                return (_, _, cell) => cell is null || cell.Picture is null && cell.Text.Trim().Length == 0 && cell.Value is null;
            case "notContainsBlanks":
                return (_, _, cell) => cell is { IsError: false } && (cell.Value is not null || cell.Text.Trim().Length > 0);
            case "containsErrors":
                return (_, _, cell) => cell?.IsError == true;
            case "notContainsErrors":
                return (_, _, cell) => cell?.IsError != true;
            case "timePeriod":
                var (first, last) = InPeriod(rule.Period, _today)!.Value;
                return (_, _, cell) => cell is { Value: { } day, IsBoolean: false } && Math.Floor(day) >= first && Math.Floor(day) <= last;
            default:
                var bounds = rule.Formulas.Take(rule.Operator is "between" or "notBetween" ? 2 : 1).Select(f => Formula(f, rule.Base)!).ToArray();
                return (row, column, cell) => CellIs(rule.Operator, CellValue.Of(cell), Evaluator.Evaluate(bounds[0], row, column),
                    bounds.Length > 1 ? Evaluator.Evaluate(bounds[1], row, column) : default);
        }
    }

    /// <summary>The first and last day of a period around today; null for a name that isn't one. Weeks start on Sunday.</summary>
    private static (double First, double Last)? InPeriod(string? period, double today)
    {
        var week = today - (today + 6) % 7;
        var year = NumberFormatter.FromSerial(today).Year;
        (double, double) Year(int years) =>
            (NumberFormatter.ToSerial(new DateTime(year + years, 1, 1)), NumberFormatter.ToSerial(new DateTime(year + years + 1, 1, 1)) - 1);
        (double, double) Month(int months)
        {
            var first = NumberFormatter.FromSerial(today);
            first = new DateTime(first.Year, first.Month, 1).AddMonths(months);
            return (NumberFormatter.ToSerial(first), NumberFormatter.ToSerial(first.AddMonths(1)) - 1);
        }
        return period switch
        {
            "today" => (today, today),
            "yesterday" => (today - 1, today - 1),
            "tomorrow" => (today + 1, today + 1),
            "last7Days" => (today - 6, today),
            "thisWeek" => (week, week + 6),
            "lastWeek" => (week - 7, week - 1),
            "nextWeek" => (week + 7, week + 13),
            "thisMonth" => Month(0),
            "lastMonth" => Month(-1),
            "nextMonth" => Month(1),
            "thisYear" => Year(0),
            "lastYear" => Year(-1),
            "nextYear" => Year(1),
            _ => null,
        };
    }

    private static bool CellIs(string? op, CellValue value, CellValue first, CellValue second)
    {
        if (value.IsError || first.IsError || second.IsError)
            return false;
        var order = value.CompareTo(first);
        return op switch
        {
            "equal" => order == 0,
            "notEqual" => order != 0,
            "greaterThan" => order > 0,
            "lessThan" => order < 0,
            "greaterThanOrEqual" => order >= 0,
            "lessThanOrEqual" => order <= 0,
            "between" => Between(),
            "notBetween" => !Between(),
            _ => false,
        };

        // Between two bounds in either order.
        bool Between() => first.CompareTo(second) <= 0 ? order >= 0 && value.CompareTo(second) <= 0 : order <= 0 && value.CompareTo(second) >= 0;
    }

    private static IEnumerable<(int, int)> Statistical(ConditionalFormat rule, List<((int, int) Position, SheetCell Cell)> cells)
    {
        if (rule.Type is "duplicateValues" or "uniqueValues")
        {
            // Equal as COUNTIF counts: letters in either case, a number also when it is text.
            static string? Key(SheetCell cell) => CellFormulaEvaluator.Key(CellValue.Of(cell)) ?? (cell.IsError ? cell.Text : null);
            var counts = cells.Select(c => Key(c.Cell)).OfType<string>().CountBy(key => key, StringComparer.Ordinal).ToDictionary(StringComparer.Ordinal);
            foreach (var (position, cell) in cells)
            {
                if (Key(cell) is { } key && counts[key] > 1 == (rule.Type == "duplicateValues"))
                    yield return position;
            }
            yield break;
        }
        var numbers = Numbers(cells).Numbers;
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
    private static (List<((int Row, int Column) Position, double Value)> Numbers, double[] Sorted) Numbers(List<((int, int) Position, SheetCell Cell)> cells)
    {
        var numbers = cells.Where(c => c.Cell is { Value: not null, IsBoolean: false }).Select(c => (c.Position, c.Cell.Value!.Value)).ToList();
        return (numbers, [.. numbers.Select(n => n.Value).Order()]);
    }

    /// <summary>The number a threshold stands for among <paramref name="sorted"/>, the rule's numbers.</summary>
    /// <exception cref="FormulaNotWorkedOutException">Its formula gives no number.</exception>
    private double Resolve(Threshold threshold, ConditionalFormat rule, double[] sorted)
    {
        var value = threshold.Value;
        if (threshold.Formula is { } formula)
        {
            value = Evaluator.Evaluate(Formula(formula, rule.Base)!, rule.Base.Row, rule.Base.Column) is { Kind: CellValueKind.Number or CellValueKind.Blank } given
                ? given.Number : throw new FormulaNotWorkedOutException();
        }
        return threshold.Type switch
        {
            "min" => sorted[0],
            "max" => sorted[^1],
            "autoMin" => Math.Min(0, sorted[0]),
            "autoMax" => Math.Max(0, sorted[^1]),
            "percent" => sorted[0] + (sorted[^1] - sorted[0]) * value / 100,
            "percentile" => Percentile(sorted, value / 100),
            _ => value,
        };
    }

    private List<((int Row, int Column) Position, string? Color)> ColorScale(ConditionalFormat rule, List<((int, int) Position, SheetCell Cell)> cells)
    {
        var (numbers, sorted) = Numbers(cells);
        var colors = new List<((int, int), string?)>(numbers.Count);
        if (numbers.Count == 0)
            return colors;
        var thresholds = rule.Scale.Select(p => Resolve(p.Threshold, rule, sorted)).ToArray();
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
            colors.Add((position, color));
        }
        return colors;
    }

    /// <summary>
    /// The bar of every number: from the start of the cell between the shortest and the longest length, or, with an
    /// axis, from zero's place to either side.
    /// </summary>
    private IEnumerable<((int Row, int Column), CellBar)> Bars(ConditionalFormat rule, List<((int, int) Position, SheetCell Cell)> cells)
    {
        var bar = rule.Bar!;
        var (numbers, sorted) = Numbers(cells);
        if (numbers.Count == 0)
            yield break;
        var (low, high) = (Resolve(bar.Low, rule, sorted), Resolve(bar.High, rule, sorted));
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
    private IEnumerable<((int Row, int Column), CellIcon)> Icons(ConditionalFormat rule, List<((int, int) Position, SheetCell Cell)> cells)
    {
        var icons = rule.Icons!;
        var (numbers, sorted) = Numbers(cells);
        if (numbers.Count == 0)
            yield break;
        var limits = icons.Thresholds.Select(t => (Value: Resolve(t, rule, sorted), t.OrEqual)).ToArray();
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
        public string? NumberFormat;
        private string? _fill, _color;
        private CellGradient? _gradient;
        private bool? _bold, _italic, _underline, _strike;
        private CellBorder? _left, _right, _top, _bottom;

        /// <summary>The look with the font and alignment only OpenDocument's rules change; null without one.</summary>
        private DifferentialStyle? _text;

        public void Apply(DifferentialStyle? style, string? scaleColor)
        {
            if (_fill is null)
            {
                _fill = scaleColor ?? style?.Fill;
                _gradient = scaleColor is null ? style?.Gradient : null;
            }
            if (style is null)
                return;
            NumberFormat ??= style.NumberFormat;
            _color ??= style.Color;
            _bold ??= style.Bold;
            _italic ??= style.Italic;
            _underline ??= style.Underline;
            _strike ??= style.Strike;
            _left ??= style.Left;
            _right ??= style.Right;
            _top ??= style.Top;
            _bottom ??= style.Bottom;
            if (HasText(style))
            {
                _text = _text is not { } first ? style : first with
                {
                    FontName = first.FontName ?? style.FontName,
                    FontSize = first.FontSize ?? style.FontSize,
                    DoubleUnderline = first.DoubleUnderline ?? style.DoubleUnderline,
                    Script = first.Script ?? style.Script,
                    Align = first.Align ?? style.Align,
                    SpecialAlign = first.SpecialAlign ?? style.SpecialAlign,
                    VerticalAlign = first.VerticalAlign ?? style.VerticalAlign,
                    Wrap = first.Wrap ?? style.Wrap,
                    Shrink = first.Shrink ?? style.Shrink,
                    Indent = first.Indent ?? style.Indent,
                    Rotation = first.Rotation ?? style.Rotation,
                    DiagonalUp = first.DiagonalUp ?? style.DiagonalUp,
                    DiagonalDown = first.DiagonalDown ?? style.DiagonalDown,
                };
            }
        }

        private static bool HasText(DifferentialStyle style) => style is not
        {
            FontName: null, FontSize: null, DoubleUnderline: null, Script: null, Align: null, SpecialAlign: null, VerticalAlign: null,
            Wrap: null, Shrink: null, Indent: null, Rotation: null, DiagonalUp: null, DiagonalDown: null,
        };

        public readonly CellStyle On(CellStyle style)
        {
            if (_text is { } text)
            {
                style = style with
                {
                    FontName = text.FontName ?? style.FontName,
                    FontSize = text.FontSize ?? style.FontSize,
                    DoubleUnderline = text.DoubleUnderline ?? style.DoubleUnderline,
                    Script = text.Script ?? style.Script,
                    Align = text.Align ?? style.Align,
                    SpecialAlign = text.SpecialAlign ?? style.SpecialAlign,
                    VerticalAlign = text.VerticalAlign ?? style.VerticalAlign,
                    Wrap = text.Wrap ?? style.Wrap,
                    Shrink = text.Shrink ?? style.Shrink,
                    Indent = text.Indent ?? style.Indent,
                    Rotation = text.Rotation ?? style.Rotation,
                    DiagonalUp = text.DiagonalUp ?? style.DiagonalUp,
                    DiagonalDown = text.DiagonalDown ?? style.DiagonalDown,
                };
            }
            if (_fill is null && _color is null && _bold is null && _italic is null && _underline is null && _strike is null
                && _left is null && _right is null && _top is null && _bottom is null)
                return style;
            return style with
            {
                Fill = _fill ?? style.Fill,
                FillPattern = _fill is null ? style.FillPattern : null,
                Gradient = _fill is null ? style.Gradient : _gradient,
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
