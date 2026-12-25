// The conditional formats and sparklines of a sheet as the writers of spreadsheets take them: in the order they count,
// with the conditions Excel keeps as formulas written out, and with the places sparklines show. Every formula goes
// through SheetFormulas, so a rule with one that isn't known for certain is counted as left out instead of written.

using System.Globalization;

namespace Filee.Engines.Office.Sheets;

internal static class SheetRules
{
    /// <summary>What <see cref="Workbook.LeaveOut"/> counts rules and sparklines under that aren't kept, or not whole.</summary>
    public const string Part = "conditional_formats", SparklinesPart = "sparklines";

    /// <summary>Characters of the text of a rule about texts at most: Excel's limit for a text in a formula.</summary>
    private const int MaxText = 255;

    /// <summary>
    /// The rules in the order they count. OpenDocument's lists of conditions, of which the first that holds gives the
    /// look, become Excel's: a rule stops the ones after it where these would add something, and scales, bars and
    /// icons, which every cell gets, come before the rules that could stop them.
    /// </summary>
    public static List<ConditionalFormat> InOrder(Worksheet sheet)
    {
        var rules = new List<ConditionalFormat>();
        var ordered = sheet.ConditionalFormats.Select((rule, at) => (Rule: rule, At: at)).OrderBy(r => r.Rule.Priority).ThenBy(r => r.At).Select(r => r.Rule).ToList();
        var groups = ordered.Where(rule => rule.Group != 0).GroupBy(rule => rule.Group).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var rule in ordered)
        {
            if (rule.Group == 0)
            {
                rules.Add(rule);
                continue;
            }
            // The whole list where its first rule is.
            if (!groups.Remove(rule.Group, out var group))
                continue;
            rules.AddRange(group.Where(r => !HasLook(r)));
            var looks = group.Where(HasLook).ToList();
            // What the rules after a rule change, one property a bit.
            var later = 0;
            var stops = new bool[looks.Count];
            for (var i = looks.Count - 1; i >= 0; i--)
            {
                var own = Changed(looks[i].Style);
                stops[i] = (later & ~own) != 0;
                later |= own;
            }
            rules.AddRange(looks.Select((r, i) => stops[i] ? r with { StopIfTrue = true } : r));
        }
        return rules;
    }

    /// <summary>The rule gives a look (a style) rather than a scale, bars or icons.</summary>
    public static bool HasLook(ConditionalFormat rule) => rule.Type is not ("colorScale" or "dataBar" or "iconSet");

    /// <summary>The rule does something: Excel keeps rules without a format, which only matter when they stop others.</summary>
    public static bool Matters(ConditionalFormat rule) =>
        !HasLook(rule) || rule.Type == ConditionalFormat.Unread || rule.StopIfTrue || rule.Style is { Incomplete: true } || Changed(rule.Style) != 0;

    /// <summary>The properties a look changes, one a bit.</summary>
    private static int Changed(DifferentialStyle? style)
    {
        if (style is null)
            return 0;
        object?[] properties =
        [
            style.Fill ?? (object?)style.Gradient, style.Color, style.NumberFormat, style.Bold, style.Italic, style.Underline, style.Strike, style.Left, style.Right, style.Top, style.Bottom,
            style.FontName, style.FontSize, style.DoubleUnderline, style.Script, style.Align, style.VerticalAlign, style.SpecialAlign, style.Wrap, style.Shrink, style.Indent, style.Rotation,
            style.DiagonalUp, style.DiagonalDown,
        ];
        var changed = 0;
        for (var i = 0; i < properties.Length; i++)
            changed |= properties[i] is null ? 0 : 1 << i;
        return changed;
    }

    /// <summary>Whether the look has something Excel's rules can't change (OpenDocument's give whole cell styles).</summary>
    public static bool BeyondExcel(DifferentialStyle? style) => style is not null
        && (style.Incomplete || style.FontName is not null || style.FontSize is not null || style.Script is not null and not 0 || style.Align is not null and not CellAlign.General
            || style.VerticalAlign is not null and not CellVerticalAlign.Bottom || style.SpecialAlign is not null and not CellSpecialAlign.None || style.Wrap == true || style.Shrink == true || style.Indent > 0
            || style.Rotation is not null and not 0 || style.DiagonalUp is { IsVisible: true } || style.DiagonalDown is { IsVisible: true });

    /// <summary>The top-left cell of a rule's ranges, which the output's relative references are written for.</summary>
    public static (int Row, int Column) Corner(IReadOnlyList<CellRange> ranges) => (ranges.Min(r => r.Top), ranges.Min(r => r.Left));

    /// <summary>
    /// The condition of a rule about texts, blanks, errors or days as a formula about its first cell, as Excel writes it
    /// next to the rule and works it out; null for other rules and for a text that is too long.
    /// </summary>
    /// <param name="cell">The first cell, "A1".</param>
    /// <param name="early">With the functions Excel had before 2007 only.</param>
    public static string? Condition(ConditionalFormat rule, string cell, bool early = false)
    {
        string Month(int from) => early ? $"DATE(YEAR(TODAY()),MONTH(TODAY()){from:+0;-0},1)" : $"EDATE(TODAY(),{from})";
        var text = rule.Text is { Length: > 0 and <= MaxText } words && !words.Any(char.IsControl) ? "\"" + words.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : null;
        return rule.Type switch
        {
            "containsText" or "notContainsText" or "beginsWith" or "endsWith" when text is null => null,
            "containsText" => $"NOT(ISERROR(SEARCH({text},{cell})))",
            "notContainsText" => $"ISERROR(SEARCH({text},{cell}))",
            "beginsWith" => $"LEFT({cell},LEN({text}))={text}",
            "endsWith" => $"RIGHT({cell},LEN({text}))={text}",
            "containsBlanks" => $"LEN(TRIM({cell}))=0",
            "notContainsBlanks" => $"LEN(TRIM({cell}))>0",
            "containsErrors" => $"ISERROR({cell})",
            "notContainsErrors" => $"NOT(ISERROR({cell}))",
            "timePeriod" => rule.Period switch
            {
                "today" => $"FLOOR({cell},1)=TODAY()",
                "yesterday" => $"FLOOR({cell},1)=TODAY()-1",
                "tomorrow" => $"FLOOR({cell},1)=TODAY()+1",
                "last7Days" => $"AND(TODAY()-FLOOR({cell},1)<=6,FLOOR({cell},1)<=TODAY())",
                "lastWeek" => $"AND(TODAY()-ROUNDDOWN({cell},0)>=WEEKDAY(TODAY()),TODAY()-ROUNDDOWN({cell},0)<WEEKDAY(TODAY())+7)",
                "thisWeek" => $"AND(TODAY()-ROUNDDOWN({cell},0)<=WEEKDAY(TODAY())-1,ROUNDDOWN({cell},0)-TODAY()<=7-WEEKDAY(TODAY()))",
                "nextWeek" => $"AND(ROUNDDOWN({cell},0)-TODAY()>7-WEEKDAY(TODAY()),ROUNDDOWN({cell},0)-TODAY()<=14-WEEKDAY(TODAY()))",
                "lastMonth" => $"AND(MONTH({cell})=MONTH({Month(-1)}),YEAR({cell})=YEAR({Month(-1)}))",
                "thisMonth" => $"AND(MONTH({cell})=MONTH(TODAY()),YEAR({cell})=YEAR(TODAY()))",
                "nextMonth" => $"AND(MONTH({cell})=MONTH({Month(1)}),YEAR({cell})=YEAR({Month(1)}))",
                "lastYear" => $"YEAR({cell})=YEAR(TODAY())-1",
                "thisYear" => $"YEAR({cell})=YEAR(TODAY())",
                "nextYear" => $"YEAR({cell})=YEAR(TODAY())+1",
                _ => null,
            },
            _ => null,
        };
    }

    /// <summary>
    /// The rule with its own formulas and thresholds in the output's grammar, written for the corner of its ranges; null
    /// when one of them can't be written.
    /// </summary>
    public static ConditionalFormat? Written(ConditionalFormat rule, IReadOnlyList<CellRange> ranges, Workbook book, SheetFormulas formulas)
    {
        var corner = Corner(ranges);
        var failed = false;
        string? Formula(string? text)
        {
            if (text is null)
                return null;
            var written = book.KeepsFormulas ? formulas.Rewrite(text, rule.Base, corner) : null;
            failed |= written is null;
            return written;
        }
        Threshold Threshold(Threshold threshold)
        {
            failed |= threshold.Type is not ("min" or "max" or "num" or "percent" or "percentile" or "formula" or "autoMin" or "autoMax") || threshold.Type == "formula" && threshold.Formula is null;
            return threshold with { Formula = Formula(threshold.Formula) };
        }
        var needed = rule.Type switch
        {
            "expression" => 1,
            "cellIs" => rule.Operator switch
            {
                "between" or "notBetween" => 2,
                "equal" or "notEqual" or "greaterThan" or "lessThan" or "greaterThanOrEqual" or "lessThanOrEqual" => 1,
                _ => -1,
            },
            // A text that isn't written out is in the condition Excel keeps with the rule.
            "containsText" or "notContainsText" or "beginsWith" or "endsWith" when rule.Text is null => 1,
            _ => 0,
        };
        if (needed < 0 || rule.Formulas.Count < needed)
            return null;
        var own = rule with
        {
            Ranges = ranges,
            Base = corner,
            Type = needed == 1 && rule.Type != "cellIs" ? "expression" : rule.Type,
            Formulas = [.. rule.Formulas.Take(needed).Select(f => Formula(f) ?? "")],
            Scale = [.. rule.Scale.Select(p => Threshold(p.Threshold) is var at ? p with { Formula = at.Formula } : p)],
            Bar = rule.Bar is { } bar ? bar with { Low = Threshold(bar.Low), High = Threshold(bar.High) } : null,
            Icons = rule.Icons is { } icons ? icons with { Thresholds = [.. icons.Thresholds.Select(Threshold)] } : null,
        };
        return failed || own.Type switch
        {
            "colorScale" => own.Scale.Count is not (2 or 3),
            "dataBar" => own.Bar is null,
            "iconSet" => own.Icons is not { } set || set.Thresholds.Count is < 3 or > 5 || set.Custom is { } custom && custom.Count != set.Thresholds.Count,
            _ => false,
        } ? null : own;
    }

    /// <summary>A threshold's value as the files have it: its formula, its number, or null for the kinds without one.</summary>
    public static string? Value(Threshold threshold) => threshold.Type is "min" or "max" or "autoMin" or "autoMax" ? null
        : threshold.Formula ?? (double.IsFinite(threshold.Value) ? threshold.Value : 0).ToString("R", CultureInfo.InvariantCulture);

    /// <summary>A sparkline as it is written: its cell and the cells it shows, on a sheet by its name in the file.</summary>
    public sealed record Line(int Row, int Column, string Sheet, CellRange Cells);

    /// <summary>
    /// The sparklines of a sheet by group, with the dates that space them (null for none). Ones whose cells the output
    /// doesn't have are counted, as are those that lose their dates.
    /// </summary>
    /// <param name="names">The sheets' names in the file by the workbook's.</param>
    /// <param name="dates">The format has a place for dates.</param>
    public static List<(SparklineGroup Group, (string Sheet, CellRange Cells)? Dates, List<Line> Lines)> Sparklines(Workbook book, Worksheet sheet, IReadOnlyDictionary<string, string> names, bool dates)
    {
        var groups = new List<(SparklineGroup, (string, CellRange)?, List<Line>)>();
        foreach (var group in sheet.Sparklines.GroupBy(s => s.Group, ReferenceEqualityComparer.Instance))
        {
            var lines = new List<Line>();
            foreach (var sparkline in group)
            {
                if (group.Key is not null && sparkline.Row is >= 0 and <= SheetPagination.MaxRow && sparkline.Column is >= 0 and <= SheetPagination.MaxColumn
                    && sparkline.Source is { } source && SheetLinks.Place(book, sheet, source, names) is var (target, cells))
                    lines.Add(new Line(sparkline.Row, sparkline.Column, target, cells));
                else
                    book.LeaveOut(SparklinesPart);
            }
            if (lines.Count == 0 || group.Key is not SparklineGroup of)
                continue;
            var days = of.ByDate && dates && of.Dates is { } place ? SheetLinks.Place(book, sheet, place, names) : null;
            if (of.ByDate && days is null)
                book.LeaveOut(SparklinesPart, lines.Count);
            groups.Add((of, days, lines));
        }
        return groups;
    }
}
