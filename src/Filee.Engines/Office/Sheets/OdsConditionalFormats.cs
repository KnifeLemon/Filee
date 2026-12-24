// The conditional formats and sparklines of an OpenDocument table. OpenDocument has the conditions in the cells' styles
// (style:map: a condition and the style it applies); LibreOffice also writes them per table with what the format doesn't
// know (calcext:conditional-formats: colour scales, data bars, icon sets, dates), and then the maps say the same again
// and are left alone. Both become the rules XlsxReader reads from Excel's workbooks; what can't be read is kept as
// ConditionalFormat.Unread, so the printer names it as left out.

using System.Globalization;
using System.Xml.Linq;

namespace Filee.Engines.Office.Sheets;

/// <param name="find">A cell style by name.</param>
/// <param name="differential">What a cell style changes, by its name; null when there is none of that name.</param>
internal sealed class OdsConditionalFormats(Func<string, XElement?> find, Func<string, DifferentialStyle?> differential)
{
    private static readonly XNamespace Style = OdsNumberStyles.Style;
    internal static readonly XNamespace CalcExt = "urn:org:documentfoundation:names:experimental:calc:xmlns:calcext:1.0";

    /// <summary>Styles one cell style is followed up through its parents at most.</summary>
    private const int MaxParents = 20;

    /// <summary>The style:map elements of a style by name, its parents' after its own.</summary>
    private readonly Dictionary<string, List<XElement>> _maps = new(StringComparer.Ordinal);

    /// <summary>The cells of the table being read by the style with maps they have, in the order first seen.</summary>
    private readonly Dictionary<string, List<CellRange>> _cells = new(StringComparer.Ordinal);

    /// <summary>The last range of a style over the same columns, which the next row's makes longer.</summary>
    private readonly Dictionary<(string Style, int Left, int Right), int> _open = [];

    /// <summary>Cells of the table being read with a formula that gives no text.</summary>
    private readonly List<(int Row, int Column)> _emptyTexts = [];

    /// <summary>Cells kept in <see cref="_emptyTexts"/> at most.</summary>
    private const int MaxEmptyTexts = 200_000;

    /// <summary>Conditions with the first of a group that holds for a cell deciding its look: the groups are numbered.</summary>
    private int _groups;

    /// <summary>Notes a run of cells that hold text of no characters.</summary>
    public void EmptyTexts(int row, int rows, int column, int columns)
    {
        for (var r = row; r < row + rows; r++)
        {
            for (var c = column; c < column + columns && _emptyTexts.Count < MaxEmptyTexts; c++)
                _emptyTexts.Add((r, c));
            if (_emptyTexts.Count >= MaxEmptyTexts)
                return;
        }
    }

    /// <summary>Notes a run of cells of the table being read.</summary>
    public void Cells(string? styleName, int row, int rows, int column, int columns)
    {
        if (styleName is null || Maps(styleName).Count == 0)
            return;
        if (!_cells.TryGetValue(styleName, out var ranges))
            _cells[styleName] = ranges = [];
        var (bottom, right) = (Math.Min(row + rows - 1, SheetPagination.MaxRow), Math.Min(column + columns - 1, SheetPagination.MaxColumn));
        if (_open.TryGetValue((styleName, column, right), out var last) && ranges[last].Bottom + 1 == row)
        {
            ranges[last] = ranges[last] with { Bottom = bottom };
            return;
        }
        _open[(styleName, column, right)] = ranges.Count;
        ranges.Add(new CellRange(row, column, bottom, right));
    }

    /// <summary>Gives <paramref name="sheet"/> the conditional formats and sparklines of its table, whose cells are all noted.</summary>
    public void Finish(XElement table, Worksheet sheet)
    {
        var own = table.Elements(CalcExt + "conditional-formats").Elements(CalcExt + "conditional-format").ToList();
        if (own.Count > 0)
        {
            foreach (var format in own)
            {
                var ranges = OdsReader.PrintRanges((string?)format.Attribute(CalcExt + "target-range-address"));
                if (ranges.Count == 0)
                    continue;
                _groups++;
                foreach (var entry in format.Elements())
                    sheet.ConditionalFormats.Add(Entry(entry, ranges, sheet.ConditionalFormats.Count + 1) with { Group = _groups });
            }
        }
        else
        {
            foreach (var (style, ranges) in _cells)
            {
                _groups++;
                foreach (var map in Maps(style))
                    sheet.ConditionalFormats.Add(Map(map, ranges, sheet.ConditionalFormats.Count + 1) with { Group = _groups });
            }
        }
        sheet.EmptyTexts.UnionWith(_emptyTexts);
        _emptyTexts.Clear();
        _cells.Clear();
        _open.Clear();

        foreach (var element in table.Elements(CalcExt + "sparkline-groups").Elements(CalcExt + "sparkline-group"))
        {
            var group = Sparklines(element);
            foreach (var sparkline in element.Elements(CalcExt + "sparklines").Elements(CalcExt + "sparkline"))
            {
                var source = (string?)sparkline.Attribute(CalcExt + "data-range") is { } range ? OdsFormula.Reference(range) : null;
                foreach (var cell in OdsReader.PrintRanges((string?)sparkline.Attribute(CalcExt + "cell-address")))
                    sheet.Sparklines.Add(new Sparkline(cell.Top, cell.Left, group, source));
            }
        }
    }

    /// <summary>What the sparklines of a group have in common; null for a type that isn't one.</summary>
    private static SparklineGroup? Sparklines(XElement group)
    {
        string? Value(string name) => (string?)group.Attribute(CalcExt + name);
        SparklineType? type = Value("type") switch { null or "line" => SparklineType.Line, "column" => SparklineType.Column, "stacked" => SparklineType.WinLoss, _ => null };
        if (type is not { } kind)
            return null;
        bool On(string name) => Value(name) == "true";
        string? Marked(string name) => On(name) ? Color(Value("color-" + name)) : null;
        static SparklineEnd End(string? end) => end switch { "group" => SparklineEnd.Group, "custom" => SparklineEnd.Custom, _ => SparklineEnd.Individual };
        double Number(string name) => double.TryParse(Value(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : 0;
        return new SparklineGroup(kind)
        {
            Blanks = Value("display-empty-cells-as") switch { "gap" => SparklineBlanks.Gap, "span" => SparklineBlanks.Span, _ => SparklineBlanks.Zero },
            Color = Color(Value("color-series")) ?? "#000000",
            Markers = Marked("markers"),
            Negative = Marked("negative"),
            First = Marked("first"),
            Last = Marked("last"),
            High = Marked("high"),
            Low = Marked("low"),
            Axis = On("display-x-axis") ? Color(Value("color-axis")) ?? "#000000" : null,
            MinType = End(Value("min-axis-type")),
            MaxType = End(Value("max-axis-type")),
            Min = Number("manual-min"),
            Max = Number("manual-max"),
            Weight = OdsReader.Points(Value("line-width")) ?? 0.75,
            Hidden = On("display-hidden"),
            RightToLeft = On("right-to-left"),
            ByDate = On("date-axis"),
        };
    }

    // ───────────────────────── Conditions ─────────────────────────

    /// <summary>A style:map as a rule.</summary>
    private ConditionalFormat Map(XElement map, List<CellRange> ranges, int priority)
    {
        var rule = new ConditionalFormat(ranges, ConditionalFormat.Unread, priority) { Style = StyleOf((string?)map.Attribute(Style + "apply-style-name")) };
        rule = At(rule, (string?)map.Attribute(Style + "base-cell-address"));
        var condition = ((string?)map.Attribute(Style + "condition") ?? "").Trim();
        if (condition.StartsWith("of:", StringComparison.Ordinal))
            condition = condition[3..].TrimStart('=');
        const string content = "cell-content()";
        if (condition.StartsWith(content, StringComparison.Ordinal))
            return Compared(rule, condition[content.Length..]);
        return OdsFormula.Call(condition) switch
        {
            ("is-true-formula", { } formula) => With(rule, "expression", null, formula),
            ("cell-content-is-between", { } bounds) => Between(rule, "between", bounds),
            ("cell-content-is-not-between", { } bounds) => Between(rule, "notBetween", bounds),
            _ => rule,
        };
    }

    /// <summary>One entry of a calcext:conditional-format as a rule.</summary>
    private ConditionalFormat Entry(XElement entry, List<CellRange> ranges, int priority)
    {
        var rule = new ConditionalFormat(ranges, ConditionalFormat.Unread, priority);
        string? Value(string name) => (string?)entry.Attribute(CalcExt + name);
        switch (entry.Name.Namespace == CalcExt ? entry.Name.LocalName : "")
        {
            case "condition":
                return Condition(At(rule with { Style = StyleOf(Value("apply-style-name")) }, Value("base-cell-address")), (Value("value") ?? "").Trim());
            case "date-is":
                return rule with
                {
                    Type = "timePeriod",
                    Style = StyleOf(Value("style")),
                    Period = Value("date") switch
                    {
                        "last-7-days" => "last7Days",
                        { } name when name.IndexOf('-', StringComparison.Ordinal) is > 0 and var dash && dash + 1 < name.Length => name[..dash] + char.ToUpperInvariant(name[dash + 1]) + name[(dash + 2)..],
                        var name => name,
                    },
                };
            case "color-scale":
                var points = entry.Elements(CalcExt + "color-scale-entry").Select(e => (Threshold: Threshold(e), Color: Color((string?)e.Attribute(CalcExt + "color")))).ToList();
                return points.Count is 2 or 3 && points.All(p => p is { Threshold: not null, Color: not null })
                    ? rule with { Type = "colorScale", Scale = [.. points.Select(p => new ScalePoint(p.Threshold!.Value.Type, p.Threshold.Value.Value, p.Color!) { Formula = p.Threshold.Value.Formula })] }
                    : rule;
            case "data-bar":
                return Thresholds(entry) is [{ } low, { } high] && Color(Value("positive-color")) is { } color
                    ? rule with
                    {
                        Type = "dataBar",
                        Bar = new DataBar(low, high, color)
                        {
                            MinLength = Percent(Value("min-length")) ?? 0,
                            MaxLength = Percent(Value("max-length")) ?? 100,
                            Gradient = Value("gradient") != "false",
                            Negative = Color(Value("negative-color")),
                            Axis = Value("axis-position") switch { "none" => DataBarAxis.None, "middle" => DataBarAxis.Middle, _ => DataBarAxis.Automatic },
                            AxisColor = Color(Value("axis-color")) ?? "#000000",
                            RightToLeft = false,
                            ShowValue = Value("show-value") != "false",
                        },
                    }
                    : rule;
            case "icon-set":
                var thresholds = Thresholds(entry);
                if (thresholds.Count is < 3 or > 5 || thresholds.Contains(null))
                    return rule;
                var icons = new IconSet(Value("icon-set-type") ?? "", [.. thresholds.Select(t => t!.Value)]) { ShowValue = Value("show-value") != "false", Reverse = Value("reverse") == "true" };
                if (Value("custom") == "true")
                {
                    var custom = new List<(string, int)>();
                    foreach (var e in entry.Elements(CalcExt + "formatting-entry"))
                    {
                        if (!int.TryParse((string?)e.Attribute(CalcExt + "custom-iconset-index"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var index))
                            return rule;
                        custom.Add(index < 0 ? (ConditionalIcons.None, 0) : ((string?)e.Attribute(CalcExt + "custom-iconset") ?? "", index));
                    }
                    icons = icons with { Custom = custom };
                }
                return rule with { Type = "iconSet", Icons = icons };
            default:
                return rule;
        }
    }

    /// <summary>A calcext:condition's value: a comparison, "between(1,5)", "duplicate", "top-elements(3)", "formula-is(...)", ...</summary>
    private static ConditionalFormat Condition(ConditionalFormat rule, string value)
    {
        if (OdsFormula.Comparison(value) is not null)
            return Compared(rule, value);
        var (name, inside) = OdsFormula.Call(value);
        switch (name)
        {
            case "formula-is" when inside is not null:
                return With(rule, "expression", null, inside);
            case "between" or "not-between" when inside is not null:
                return Between(rule, name == "between" ? name : "notBetween", inside);
            case "duplicate" or "unique":
                return rule with { Type = name + "Values" };
            case "above-average" or "below-average" or "above-equal-average" or "below-equal-average":
                return rule with { Type = "aboveAverage", AboveAverage = name.StartsWith('a'), EqualAverage = name.Contains("equal", StringComparison.Ordinal) };
            case "is-error":
                return rule with { Type = "containsErrors" };
            case "is-no-error":
                return rule with { Type = "notContainsErrors" };
            case "top-elements" or "bottom-elements" or "top-percent" or "bottom-percent"
                when int.TryParse(inside, NumberStyles.None, CultureInfo.InvariantCulture, out var rank):
                return rule with { Type = "top10", Rank = rank, Bottom = name.StartsWith('b'), Percent = name.EndsWith("percent", StringComparison.Ordinal) };
            case "begins-with" or "ends-with" or "contains-text" or "not-contains-text"
                when inside is ['"', .., '"'] && inside.Length > 2:
                return rule with
                {
                    Type = name switch { "begins-with" => "beginsWith", "ends-with" => "endsWith", "contains-text" => "containsText", _ => "notContainsText" },
                    Text = inside[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal),
                };
            default:
                return rule;
        }
    }

    private static ConditionalFormat Compared(ConditionalFormat rule, string comparison) =>
        OdsFormula.Comparison(comparison) is var (op, value) ? With(rule, "cellIs", op, value) : rule;

    private static ConditionalFormat Between(ConditionalFormat rule, string op, string bounds) =>
        OdsFormula.Arguments(bounds) is [var low, var high] ? With(rule, "cellIs", op, low, high) : rule;

    /// <summary>The rule with its formulas, or as it is (unread) when one of them can't be put into A1 notation.</summary>
    private static ConditionalFormat With(ConditionalFormat rule, string type, string? op, params string[] formulas)
    {
        var read = formulas.Select(OdsFormula.ToA1).OfType<string>().ToList();
        return read.Count == formulas.Length ? rule with { Type = type, Operator = op, Formulas = read } : rule;
    }

    /// <summary>The rule with the cell its references are written for, when the file names one.</summary>
    private static ConditionalFormat At(ConditionalFormat rule, string? address) =>
        OdsReader.PrintRanges(address) is [var cell] ? rule with { Base = (cell.Top, cell.Left) } : rule;

    private DifferentialStyle? StyleOf(string? name) => name is null ? null : differential(name);

    private static List<Threshold?> Thresholds(XElement entry) => [.. entry.Elements(CalcExt + "formatting-entry").Select(Threshold)];

    /// <summary>Where a bar or colour ends or an icon begins; null for a kind Excel doesn't have.</summary>
    private static Threshold? Threshold(XElement entry)
    {
        var value = (string?)entry.Attribute(CalcExt + "value");
        var type = (string?)entry.Attribute(CalcExt + "type") switch
        {
            "minimum" => "min",
            "maximum" => "max",
            "auto-minimum" => "autoMin",
            "auto-maximum" => "autoMax",
            "number" => "num",
            "percent" => "percent",
            "percentile" => "percentile",
            "formula" => "formula",
            _ => null,
        };
        if (type is null)
            return null;
        var threshold = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? new Threshold(type == "formula" ? "num" : type, number) : new Threshold(type, 0);
        if (type != "formula" || threshold.Type == "num")
            return threshold;
        return value is not null && OdsFormula.ToA1(value.TrimStart('=')) is { } formula ? threshold with { Formula = formula } : null;
    }

    private static double? Percent(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number is >= 0 and <= 100 ? number : null;

    private static string? Color(string? value) =>
        value is ['#', ..] && value.Length == 7 && value.Skip(1).All(char.IsAsciiHexDigit) ? value.ToUpperInvariant() : null;

    // ───────────────────────── Styles ─────────────────────────

    private List<XElement> Maps(string styleName)
    {
        if (_maps.TryGetValue(styleName, out var known))
            return known;
        var maps = new List<XElement>();
        var name = styleName;
        for (var i = 0; i < MaxParents && name is not null && find(name) is { } style; i++)
        {
            maps.AddRange(style.Elements(Style + "map"));
            name = (string?)style.Attribute(Style + "parent-style-name");
        }
        return _maps[styleName] = maps;
    }
}
