// Conditional formats and sparklines of an XLSX sheet: conditionalFormatting / cfRule as Excel 2007 has them, and the
// sheet's extension list for what came with Excel 2010 (x14): the ends, borders, axis and negative bars of data bars,
// icon sets put together by hand, rules that point to other sheets, and sparklines. XlsxConditionalFormats reads them.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Office.Sheets;

internal static partial class XlsxWriter
{
    private const string X14 = "http://schemas.microsoft.com/office/spreadsheetml/2009/9/main";
    private const string Xm = "http://schemas.microsoft.com/office/excel/2006/main";

    /// <summary>The icon sets that came with Excel 2010.</summary>
    private static bool IsLaterSet(string set) => set is "3Stars" or "3Triangles" or "5Boxes";

    /// <summary>The rules of a sheet: conditionalFormatting elements, and x14 ones for the extension list.</summary>
    private static (string Rules, string Extended) ConditionalFormats(Workbook book, Worksheet sheet, StyleTable styles, SheetFormulas formulas)
    {
        var (rules, extended) = (new StringBuilder(), new StringBuilder());
        var priority = 0;
        foreach (var rule in SheetRules.InOrder(sheet))
        {
            var ranges = rule.Ranges.Select(Inside).OfType<CellRange>().ToList();
            if (ranges.Count == 0 || !SheetRules.Matters(rule))
                continue;
            if (SheetRules.Written(rule, ranges, book, formulas) is not { } own || Rule(own, styles, priority + 1) is not var (main, later))
            {
                book.LeaveOut(SheetRules.Part);
                continue;
            }
            priority++;
            if (SheetRules.BeyondExcel(rule.Style))
                book.LeaveOut(SheetRules.Part);
            var cells = string.Join(' ', ranges.Select(SheetLinks.Cells));
            if (main is not null)
                rules.Append(CultureInfo.InvariantCulture, $"<conditionalFormatting sqref=\"{cells}\">{main}</conditionalFormatting>");
            if (later is not null)
                extended.Append(CultureInfo.InvariantCulture, $"<x14:conditionalFormatting xmlns:xm=\"{Xm}\">{later}<xm:sqref>{cells}</xm:sqref></x14:conditionalFormatting>");
        }
        return (rules.ToString(), extended.ToString());
    }

    /// <summary>A rule as Excel 2007's cfRule, as x14's or (a data bar) as both; null for one Excel doesn't have.</summary>
    /// <param name="rule">With its formulas in the file's grammar.</param>
    private static (string? Main, string? Extended)? Rule(ConditionalFormat rule, StyleTable styles, int priority)
    {
        // The id that links the two halves of a data bar need only be the rule's own on its sheet.
        var id = string.Create(CultureInfo.InvariantCulture, $"{{F11EE000-0000-4000-8000-{priority:X12}}}");
        var cell = SheetComments.CellName(rule.Base.Row, rule.Base.Column);
        var condition = SheetRules.Condition(rule, cell);
        var formulas = condition is not null ? [condition] : rule.Formulas;
        var type = rule.Type == "timePeriod" && rule.Period is "lastYear" or "thisYear" or "nextYear" ? "expression" : rule.Type;
        string? attributes = type switch
        {
            "cellIs" => $" operator=\"{rule.Operator}\"",
            "expression" or "duplicateValues" or "uniqueValues" or "containsBlanks" or "notContainsBlanks" or "containsErrors" or "notContainsErrors" => "",
            "containsText" or "notContainsText" or "beginsWith" or "endsWith" when condition is not null =>
                $" operator=\"{(type == "notContainsText" ? "notContains" : type)}\" text=\"{Escape(rule.Text!)}\"",
            "timePeriod" when condition is not null => $" timePeriod=\"{rule.Period}\"",
            "top10" => string.Create(CultureInfo.InvariantCulture, $"{Flag("percent", rule.Percent)}{Flag("bottom", rule.Bottom)} rank=\"{Math.Clamp(rule.Rank, 1, 1000)}\""),
            "aboveAverage" => (rule.AboveAverage ? "" : " aboveAverage=\"0\"") + Flag("equalAverage", rule.EqualAverage)
                + (rule.StdDev > 0 ? string.Create(CultureInfo.InvariantCulture, $" stdDev=\"{Math.Min(rule.StdDev, 3)}\"") : ""),
            "colorScale" or "dataBar" or "iconSet" => "",
            _ => null,
        };
        if (attributes is null)
            return null;
        var thresholds = rule.Scale.Select(p => p.Threshold).Concat(rule.Icons?.Thresholds ?? []).ToList();
        // Excel 2007 has no rules that point to other sheets.
        var later = formulas.Concat(thresholds.Select(t => t.Formula).OfType<string>()).Any(f => f.Contains('!', StringComparison.Ordinal))
            || rule.Icons is { } icons && (icons.Custom is not null || IsLaterSet(icons.Name));
        var prefix = later ? "x14:" : "";
        string inside;
        string? extended = null;
        switch (type)
        {
            case "colorScale":
                inside = $"<{prefix}colorScale>{string.Concat(thresholds.Select(t => Point(t, later)))}{string.Concat(rule.Scale.Select(p => $"<{prefix}color rgb=\"{StyleTable.Argb(p.Color)}\"/>"))}</{prefix}colorScale>";
                break;
            case "iconSet":
                if (Icons(rule.Icons!, thresholds, later) is not { } set)
                    return null;
                inside = set;
                break;
            case "dataBar":
                (inside, extended) = Bar(rule.Bar!, priority, id);
                break;
            default:
                inside = string.Concat(formulas.Select(f => later ? $"<xm:f>{Escape(f)}</xm:f>" : $"<formula>{Escape(f)}</formula>"));
                break;
        }
        var stop = Flag("stopIfTrue", rule.StopIfTrue && SheetRules.HasLook(rule));
        if (later)
        {
            var look = SheetRules.HasLook(rule) && styles.Differential(rule.Style) is { Length: > 0 } own ? $"<x14:dxf>{own}</x14:dxf>" : "";
            return (null, string.Create(CultureInfo.InvariantCulture, $"<x14:cfRule type=\"{type}\"{attributes} priority=\"{priority}\"{stop} id=\"{id}\">{inside}{look}</x14:cfRule>"));
        }
        var dxf = SheetRules.HasLook(rule) && styles.DifferentialIndex(rule.Style) is { } index ? string.Create(CultureInfo.InvariantCulture, $" dxfId=\"{index}\"") : "";
        return (string.Create(CultureInfo.InvariantCulture, $"<cfRule type=\"{type}\"{dxf} priority=\"{priority}\"{stop}{attributes}>{inside}</cfRule>"), extended);
    }

    /// <summary>A cfvo.</summary>
    /// <param name="later">In x14's words.</param>
    private static string Point(Threshold threshold, bool later, bool icon = false)
    {
        var type = later ? threshold.Type : threshold.Type switch { "autoMin" => "min", "autoMax" => "max", var known => known };
        var value = SheetRules.Value(threshold);
        var above = icon && !threshold.OrEqual ? " gte=\"0\"" : "";
        return later ? $"<x14:cfvo type=\"{type}\"{above}{(value is null ? "/>" : $"><xm:f>{Escape(value)}</xm:f></x14:cfvo>")}"
            : $"<cfvo type=\"{type}\"{(value is null ? "" : $" val=\"{Escape(value)}\"")}{above}/>";
    }

    private static string? Icons(IconSet icons, List<Threshold> thresholds, bool later)
    {
        var prefix = later ? "x14:" : "";
        var custom = "";
        if (icons.Custom is { } own)
        {
            foreach (var (set, index) in own)
            {
                if (set != ConditionalIcons.None && (index < 0 || index >= ConditionalIcons.Count(set)))
                    return null;
                custom += string.Create(CultureInfo.InvariantCulture, $"<x14:cfIcon iconSet=\"{set}\" iconId=\"{(set == ConditionalIcons.None ? 0 : index)}\"/>");
            }
        }
        else if (ConditionalIcons.Count(icons.Name) != thresholds.Count)
        {
            return null; // one of Calc's own sets
        }
        var name = ConditionalIcons.Count(icons.Name) == thresholds.Count ? icons.Name : thresholds.Count switch { 3 => "3Arrows", 4 => "4Arrows", _ => "5Arrows" };
        return $"<{prefix}iconSet iconSet=\"{name}\"{(icons.ShowValue ? "" : " showValue=\"0\"")}{Flag("reverse", icons.Reverse)}{Flag("custom", custom.Length > 0)}>" +
            string.Concat(thresholds.Select(t => Point(t, later, icon: true))) + custom + $"</{prefix}iconSet>";
    }

    /// <summary>A data bar: Excel 2007's rule, and x14's for one that isn't like those.</summary>
    private static (string Main, string? Extended) Bar(DataBar bar, int priority, string id)
    {
        static int Length(double percent) => (int)Math.Clamp(double.IsFinite(percent) ? Math.Round(percent) : 0, 0, 100);
        static string Tint(string name, string? color) => color is null ? "" : $"<x14:{name} rgb=\"{StyleTable.Argb(color)}\"/>";
        var plain = bar is { Axis: DataBarAxis.None, Gradient: true, Border: null, RightToLeft: null } && bar.Negative is null
            && bar.Low.Type != "autoMin" && bar.High.Type != "autoMax" && !(bar.Low.Formula + bar.High.Formula).Contains('!', StringComparison.Ordinal);
        // Excel 2007 leaves out a bar whose ends point to another sheet: it gets the lowest and the highest value.
        Threshold Known(Threshold end, string standard) => end.Formula?.Contains('!', StringComparison.Ordinal) == true ? new Threshold(standard, 0) : end;
        var main = string.Create(CultureInfo.InvariantCulture,
            $"<dataBar{(plain && Length(bar.MinLength) != 10 ? $" minLength=\"{Length(bar.MinLength)}\"" : "")}{(plain && Length(bar.MaxLength) != 90 ? $" maxLength=\"{Length(bar.MaxLength)}\"" : "")}{(bar.ShowValue ? "" : " showValue=\"0\"")}>") +
            Point(Known(bar.Low, "min"), false) + Point(Known(bar.High, "max"), false) + $"<color rgb=\"{StyleTable.Argb(bar.Color)}\"/></dataBar>";
        if (plain)
            return (main, null);
        main += $"<extLst><ext xmlns:x14=\"{X14}\" uri=\"{{B025F937-C7B1-47D3-B67F-A62EFF666E3E}}\"><x14:id>{id}</x14:id></ext></extLst>";
        var axis = bar.Axis switch { DataBarAxis.None => " axisPosition=\"none\"", DataBarAxis.Middle => " axisPosition=\"middle\"", _ => "" };
        var direction = bar.RightToLeft switch { true => " direction=\"rightToLeft\"", false => " direction=\"leftToRight\"", _ => "" };
        var inside = string.Create(CultureInfo.InvariantCulture, $"<x14:dataBar minLength=\"{Length(bar.MinLength)}\" maxLength=\"{Length(bar.MaxLength)}\"") + (bar.ShowValue ? "" : " showValue=\"0\"") +
            Flag("border", bar.Border is not null) + (bar.Gradient ? "" : " gradient=\"0\"") + direction + Flag("negativeBarColorSameAsPositive", bar.Negative is null) +
            (bar.NegativeBorder is null ? "" : " negativeBarBorderColorSameAsPositive=\"0\"") + axis + ">" +
            Point(bar.Low, true) + Point(bar.High, true) + Tint("borderColor", bar.Border) + Tint("negativeFillColor", bar.Negative) + Tint("negativeBorderColor", bar.NegativeBorder) + Tint("axisColor", bar.AxisColor) +
            "</x14:dataBar>";
        return (main, $"<x14:cfRule type=\"dataBar\" id=\"{id}\">{inside}</x14:cfRule>");
    }

    /// <summary>The x14:sparklineGroup elements of a sheet.</summary>
    private static string Sparklines(Workbook book, Worksheet sheet, IReadOnlyDictionary<string, string> names)
    {
        var sb = new StringBuilder();
        foreach (var (group, dates, lines) in SheetRules.Sparklines(book, sheet, names, dates: true))
        {
            static string End(string name, SparklineEnd end) => end switch { SparklineEnd.Group => $" {name}=\"group\"", SparklineEnd.Custom => $" {name}=\"custom\"", _ => "" };
            static double Number(double value) => double.IsFinite(value) ? value : 0;
            static string Tint(string name, string? color) => color is null ? "" : $"<x14:{name} rgb=\"{StyleTable.Argb(color)}\"/>";
            static string Place(string target, CellRange cells) => Escape(SheetLinks.Quote(target) + "!" + SheetLinks.Cells(cells));
            sb.Append("<x14:sparklineGroup");
            if (group.MaxType == SparklineEnd.Custom)
                sb.Append(CultureInfo.InvariantCulture, $" manualMax=\"{Number(group.Max):R}\"");
            if (group.MinType == SparklineEnd.Custom)
                sb.Append(CultureInfo.InvariantCulture, $" manualMin=\"{Number(group.Min):R}\"");
            if (group.Weight is > 0 and <= 1584 and not 0.75)
                sb.Append(CultureInfo.InvariantCulture, $" lineWeight=\"{group.Weight:0.##}\"");
            sb.Append(group.Type switch { SparklineType.Column => " type=\"column\"", SparklineType.WinLoss => " type=\"stacked\"", _ => "" });
            sb.Append(Flag("dateAxis", dates is not null)).Append(group.Blanks switch { SparklineBlanks.Gap => " displayEmptyCellsAs=\"gap\"", SparklineBlanks.Span => " displayEmptyCellsAs=\"span\"", _ => " displayEmptyCellsAs=\"zero\"" });
            sb.Append(Flag("markers", group.Markers is not null)).Append(Flag("high", group.High is not null)).Append(Flag("low", group.Low is not null)).Append(Flag("first", group.First is not null))
                .Append(Flag("last", group.Last is not null)).Append(Flag("negative", group.Negative is not null)).Append(Flag("displayXAxis", group.Axis is not null)).Append(Flag("displayHidden", group.Hidden))
                .Append(End("minAxisType", group.MinType)).Append(End("maxAxisType", group.MaxType)).Append(Flag("rightToLeft", group.RightToLeft)).Append('>');
            sb.Append(Tint("colorSeries", group.Color)).Append(Tint("colorNegative", group.Negative)).Append(Tint("colorAxis", group.Axis)).Append(Tint("colorMarkers", group.Markers))
                .Append(Tint("colorFirst", group.First)).Append(Tint("colorLast", group.Last)).Append(Tint("colorHigh", group.High)).Append(Tint("colorLow", group.Low));
            if (dates is var (days, where))
                sb.Append("<xm:f>").Append(Place(days, where)).Append("</xm:f>");
            sb.Append("<x14:sparklines>");
            foreach (var line in lines)
                sb.Append("<x14:sparkline><xm:f>").Append(Place(line.Sheet, line.Cells)).Append("</xm:f><xm:sqref>").Append(SheetComments.CellName(line.Row, line.Column)).Append("</xm:sqref></x14:sparkline>");
            sb.Append("</x14:sparklines></x14:sparklineGroup>");
        }
        return sb.ToString();
    }

    /// <summary>A sheet's extension list, or "".</summary>
    private static string Extensions(string rules, string sparklines)
    {
        static string Extension(string uri, string content) => content.Length == 0 ? "" : $"<ext uri=\"{uri}\" xmlns:x14=\"{X14}\">{content}</ext>";
        var all = Extension("{78C0D931-6437-407d-A8EE-F0AAD7539E65}", rules.Length == 0 ? "" : $"<x14:conditionalFormattings>{rules}</x14:conditionalFormattings>")
            + Extension("{05C60535-1F16-4fd2-B633-F4F36F0B64E0}", sparklines.Length == 0 ? "" : $"<x14:sparklineGroups xmlns:xm=\"{Xm}\">{sparklines}</x14:sparklineGroups>");
        return all.Length == 0 ? "" : $"<extLst>{all}</extLst>";
    }
}
