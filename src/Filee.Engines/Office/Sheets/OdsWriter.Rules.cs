// Conditional formats and sparklines of an ODS table, in the elements LibreOffice keeps them in (calcext), as
// OdsConditionalFormats reads them. OpenDocument itself only has conditions in cell styles, which aren't written:
// other programs show the cells without their rules.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Office.Sheets;

internal static partial class OdsWriter
{
    /// <summary>calcext:conditional-formats of a table, or "".</summary>
    /// <param name="name">The sheet's name in the file.</param>
    private static string ConditionalFormats(Workbook book, Worksheet sheet, string name, AutomaticStyles styles, SheetFormulas formulas)
    {
        var sb = new StringBuilder();
        var prefix = SheetLinks.Quote(name) + ".";
        ConditionalFormat? before = null;
        foreach (var rule in SheetRules.InOrder(sheet))
        {
            var ranges = rule.Ranges.Where(r => r.Top >= 0 && r.Left >= 0 && r.Bottom >= r.Top && r.Right >= r.Left && r.Bottom <= SheetPagination.MaxRow && r.Right <= SheetPagination.MaxColumn).ToList();
            if (ranges.Count == 0 || !SheetRules.Matters(rule))
                continue;
            if (SheetRules.Written(rule, ranges, book, formulas) is not { } own || Entry(own, prefix, styles) is not { } entry)
            {
                book.LeaveOut(SheetRules.Part);
                continue;
            }
            // An icon that starts above its value, not at it, isn't something Calc has either.
            if (rule.Style is { Gradient: not null } or { Incomplete: true } || own.Icons?.Thresholds.Skip(1).Any(t => !t.OrEqual) == true)
                book.LeaveOut(SheetRules.Part);
            // Conditions of one list: the first that holds is the only one that counts.
            var together = before is not null && before.Ranges.SequenceEqual(ranges) && (before.StopIfTrue && SheetRules.HasLook(before) || rule.Group != 0 && before.Group == rule.Group);
            if (!together)
            {
                sb.Append(before is null ? "" : "</calcext:conditional-format>").Append("<calcext:conditional-format calcext:target-range-address=\"")
                    .Append(Escape(string.Join(' ', ranges.Select(r => Address(prefix, r))))).Append("\">");
            }
            sb.Append(entry);
            before = own;
        }
        return before is null ? "" : $"<calcext:conditional-formats>{sb}</calcext:conditional-format></calcext:conditional-formats>";
    }

    /// <summary>Cells as an attribute has them: "Sheet1.A1:Sheet1.B2".</summary>
    /// <param name="absolute">"Sheet1.$A$1:Sheet1.$B$2".</param>
    private static string Address(string prefix, CellRange cells, bool absolute = false) => absolute
        ? prefix + SheetLinks.Fixed(cells).Replace(":", ":" + prefix, StringComparison.Ordinal)
        : prefix + SheetComments.CellName(cells.Top, cells.Left) + (cells.Top == cells.Bottom && cells.Left == cells.Right ? "" : ":" + prefix + SheetComments.CellName(cells.Bottom, cells.Right));

    /// <summary>An entry of a conditional format; null for a rule Calc doesn't have.</summary>
    /// <param name="rule">With its formulas in OpenFormula.</param>
    private static string? Entry(ConditionalFormat rule, string prefix, AutomaticStyles styles)
    {
        switch (rule.Type)
        {
            case "timePeriod":
                if (rule.Period is not ("today" or "yesterday" or "tomorrow" or "last7Days" or "thisWeek" or "lastWeek" or "nextWeek" or "thisMonth" or "lastMonth" or "nextMonth" or "thisYear" or "lastYear" or "nextYear"))
                    return null;
                var period = rule.Period == "last7Days" ? "last-7-days" : string.Concat(rule.Period.Select(ch => char.IsUpper(ch) ? "-" + char.ToLowerInvariant(ch) : ch.ToString()));
                return $"<calcext:date-is calcext:style=\"{styles.Conditional(rule.Style)}\" calcext:date=\"{period}\"/>";
            case "colorScale":
                return $"<calcext:color-scale>{string.Concat(rule.Scale.Select(p => $"<calcext:color-scale-entry{Point(p.Threshold)} calcext:color=\"{p.Color.ToLowerInvariant()}\"/>"))}</calcext:color-scale>";
            case "dataBar":
                var bar = rule.Bar!;
                var axis = bar.Axis switch { DataBarAxis.None => "none", DataBarAxis.Middle => "middle", _ => "automatic" };
                return string.Create(CultureInfo.InvariantCulture, $"<calcext:data-bar calcext:max-length=\"{Length(bar.MaxLength)}\" calcext:min-length=\"{Length(bar.MinLength)}\" calcext:gradient=\"{(bar.Gradient ? "true" : "false")}\"") +
                    $" calcext:show-value=\"{(bar.ShowValue ? "true" : "false")}\" calcext:negative-color=\"{(bar.Negative ?? bar.Color).ToLowerInvariant()}\" calcext:axis-position=\"{axis}\" calcext:positive-color=\"{bar.Color.ToLowerInvariant()}\" calcext:axis-color=\"{(bar.AxisColor ?? "#000000").ToLowerInvariant()}\">" +
                    $"<calcext:formatting-entry{Point(bar.Low)}/><calcext:formatting-entry{Point(bar.High)}/></calcext:data-bar>";
            case "iconSet":
                return Icons(rule.Icons!);
        }
        if (Value(rule) is not { } value)
            return null;
        return $"<calcext:condition calcext:apply-style-name=\"{styles.Conditional(rule.Style)}\" calcext:value=\"{Escape(value)}\" calcext:base-cell-address=\"{Escape(prefix + SheetComments.CellName(rule.Base.Row, rule.Base.Column))}\"/>";

        static int Length(double percent) => (int)Math.Clamp(double.IsFinite(percent) ? Math.Round(percent) : 0, 0, 100);
    }

    /// <summary>A condition's value; null for a rule Calc doesn't have.</summary>
    private static string? Value(ConditionalFormat rule)
    {
        var cell = $"[.{SheetComments.CellName(rule.Base.Row, rule.Base.Column)}]";
        string? Text(string name) => rule.Text is { Length: > 0 and <= 255 } text && !text.Any(char.IsControl) ? $"{name}({Quoted(text)})" : null;
        string Rank(string name) => string.Create(CultureInfo.InvariantCulture, $"{name}({Math.Clamp(rule.Rank, 1, 1000)})");
        return rule.Type switch
        {
            "expression" => $"formula-is({rule.Formulas[0]})",
            "cellIs" => rule.Operator switch
            {
                "between" => $"between({rule.Formulas[0]},{rule.Formulas[1]})",
                "notBetween" => $"not-between({rule.Formulas[0]},{rule.Formulas[1]})",
                "equal" => "=" + rule.Formulas[0],
                "notEqual" => "!=" + rule.Formulas[0],
                "greaterThan" => ">" + rule.Formulas[0],
                "lessThan" => "<" + rule.Formulas[0],
                "greaterThanOrEqual" => ">=" + rule.Formulas[0],
                "lessThanOrEqual" => "<=" + rule.Formulas[0],
                _ => null,
            },
            "containsText" => Text("contains-text"),
            "notContainsText" => Text("not-contains-text"),
            "beginsWith" => Text("begins-with"),
            "endsWith" => Text("ends-with"),
            "containsBlanks" => $"formula-is(LEN(TRIM({cell}))=0)",
            "notContainsBlanks" => $"formula-is(LEN(TRIM({cell}))>0)",
            "containsErrors" => "is-error",
            "notContainsErrors" => "is-no-error",
            "duplicateValues" => "duplicate",
            "uniqueValues" => "unique",
            "top10" => Rank((rule.Bottom ? "bottom-" : "top-") + (rule.Percent ? "percent" : "elements")),
            // Calc has no averages with standard deviations.
            "aboveAverage" when rule.StdDev == 0 => (rule.AboveAverage ? "above-" : "below-") + (rule.EqualAverage ? "equal-" : "") + "average",
            _ => null,
        };
    }

    /// <summary>A threshold's attributes.</summary>
    private static string Point(Threshold threshold)
    {
        var type = threshold.Type switch { "min" => "minimum", "max" => "maximum", "autoMin" => "auto-minimum", "autoMax" => "auto-maximum", "num" => "number", var known => known };
        // A formula in place of any other value is one that gives a number.
        return threshold.Formula is { } formula ? $" calcext:value=\"{Escape("=" + formula)}\" calcext:type=\"formula\"" : $" calcext:value=\"{SheetRules.Value(threshold) ?? "0"}\" calcext:type=\"{type}\"";
    }

    private static string? Icons(IconSet icons)
    {
        // A percent worked out by a formula would become the number itself.
        if (icons.Thresholds.Any(t => t.Formula is not null && t.Type is "percent" or "percentile"))
            return null;
        var entries = new StringBuilder();
        for (var i = 0; i < icons.Thresholds.Count; i++)
        {
            var own = "";
            if (icons.Custom?[i] is var (set, index))
            {
                if (set != ConditionalIcons.None && (index < 0 || index >= ConditionalIcons.Count(set)))
                    return null;
                own = set == ConditionalIcons.None ? " calcext:custom-iconset=\"NoIcons\" calcext:custom-iconset-index=\"-1\"" : string.Create(CultureInfo.InvariantCulture, $" calcext:custom-iconset=\"{set}\" calcext:custom-iconset-index=\"{index}\"");
            }
            entries.Append(CultureInfo.InvariantCulture, $"<calcext:formatting-entry{Point(icons.Thresholds[i])}{own}/>");
        }
        var count = icons.Thresholds.Count;
        if (icons.Custom is null && ConditionalIcons.Count(icons.Name) != count)
            return null;
        var name = ConditionalIcons.Count(icons.Name) == count ? icons.Name : count + "Arrows";
        return $"<calcext:icon-set calcext:icon-set-type=\"{name}\"{(icons.Custom is null ? "" : " calcext:custom=\"true\"")}{(icons.ShowValue ? "" : " calcext:show-value=\"false\"")}{(icons.Reverse ? " calcext:reverse=\"true\"" : "")}>{entries}</calcext:icon-set>";
    }

    /// <summary>calcext:sparkline-groups of a table, or "".</summary>
    private static string Sparklines(Workbook book, Worksheet sheet, string name, IReadOnlyDictionary<string, string> names)
    {
        var sb = new StringBuilder();
        var number = 0;
        foreach (var (group, _, lines) in SheetRules.Sparklines(book, sheet, names, dates: false))
        {
            void Set(string attribute, string? value) => sb.Append(value is null ? "" : $" calcext:{attribute}=\"{value}\"");
            void Mark(string point, string? color)
            {
                Set(point, color is null ? "false" : "true");
                Set("color-" + point, (color ?? group.Color).ToLowerInvariant());
            }
            static string End(SparklineEnd end) => end switch { SparklineEnd.Group => "group", SparklineEnd.Custom => "custom", _ => "individual" };
            static string Number(double value) => (double.IsFinite(value) ? value : 0).ToString("R", CultureInfo.InvariantCulture);
            sb.Append(CultureInfo.InvariantCulture, $"<calcext:sparkline-group calcext:id=\"{{F11EE001-0000-4000-8000-{++number:X12}}}\"");
            Set("type", group.Type switch { SparklineType.Column => "column", SparklineType.WinLoss => "stacked", _ => "line" });
            Set("line-width", string.Create(CultureInfo.InvariantCulture, $"{(group.Weight is > 0 and <= 1584 ? group.Weight : 0.75):0.##}pt"));
            Set("date-axis", "false");
            Set("display-empty-cells-as", group.Blanks switch { SparklineBlanks.Gap => "gap", SparklineBlanks.Span => "span", _ => "zero" });
            Mark("markers", group.Markers);
            Mark("high", group.High);
            Mark("low", group.Low);
            Mark("first", group.First);
            Mark("last", group.Last);
            Mark("negative", group.Negative);
            Set("display-x-axis", group.Axis is null ? "false" : "true");
            Set("color-axis", (group.Axis ?? "#000000").ToLowerInvariant());
            Set("display-hidden", group.Hidden ? "true" : "false");
            Set("min-axis-type", End(group.MinType));
            Set("max-axis-type", End(group.MaxType));
            Set("right-to-left", group.RightToLeft ? "true" : "false");
            Set("manual-min", group.MinType == SparklineEnd.Custom ? Number(group.Min) : null);
            Set("manual-max", group.MaxType == SparklineEnd.Custom ? Number(group.Max) : null);
            Set("color-series", group.Color.ToLowerInvariant());
            sb.Append("><calcext:sparklines>");
            foreach (var line in lines)
            {
                sb.Append("<calcext:sparkline calcext:cell-address=\"").Append(Escape(SheetLinks.Quote(name) + "." + SheetComments.CellName(line.Row, line.Column)))
                    .Append("\" calcext:data-range=\"").Append(Escape(Address(SheetLinks.Quote(line.Sheet) + ".", line.Cells))).Append("\"/>");
            }
            sb.Append("</calcext:sparklines></calcext:sparkline-group>");
        }
        return sb.Length == 0 ? "" : $"<calcext:sparkline-groups>{sb}</calcext:sparkline-groups>";
    }
}
