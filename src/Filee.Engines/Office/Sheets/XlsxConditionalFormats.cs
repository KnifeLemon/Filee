// The conditional formats and sparklines of an XLSX worksheet: conditionalFormatting / cfRule as Excel 2007 writes them,
// and Excel 2010's in the sheet's extension list (x14). A data bar is written twice: the 2007 rule with its colour, and
// an x14 rule with the same id for what 2007 didn't know (solid fill, border, negative bars, axis). Rules that need
// Excel 2010 (icon sets put together by hand, references to other sheets) are in the extension list only.
//
// A rule that can't be read whole is kept as ConditionalFormat.Unread, so the printer names it as left out.

using System.Xml.Linq;
using Filee.Engines.Office.Ooxml;

namespace Filee.Engines.Office.Sheets;

/// <param name="styles">The workbook's differential formats (styles.xml dxfs).</param>
/// <param name="differential">Reads the dxf an extension rule carries itself.</param>
internal sealed class XlsxConditionalFormats(OoxmlColors colors, IReadOnlyList<DifferentialStyle> styles, Func<XElement, DifferentialStyle> differential)
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace X14 = "http://schemas.microsoft.com/office/spreadsheetml/2009/9/main";
    private static readonly XNamespace Xm = "http://schemas.microsoft.com/office/excel/2006/main";

    /// <summary>Adds what <paramref name="worksheet"/> holds to <paramref name="sheet"/>.</summary>
    public void Read(XElement worksheet, Worksheet sheet)
    {
        var extensions = worksheet.Elements(S + "extLst").Elements(S + "ext").ToList();
        var formattings = extensions.Elements(X14 + "conditionalFormattings").Elements(X14 + "conditionalFormatting").ToList();
        var linked = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in formattings.Elements(X14 + "cfRule"))
        {
            if ((string?)rule.Attribute("id") is { } id && (string?)rule.Attribute("type") == "dataBar")
                linked.TryAdd(id, rule);
        }

        var used = new HashSet<XElement>();
        foreach (var formatting in worksheet.Elements(S + "conditionalFormatting"))
        {
            var ranges = Ranges((string?)formatting.Attribute("sqref"));
            if (ranges.Count == 0)
                continue;
            foreach (var rule in formatting.Elements(S + "cfRule"))
            {
                var id = rule.Elements(S + "extLst").Elements(S + "ext").Elements(X14 + "id").FirstOrDefault()?.Value.Trim();
                var extension = id is not null ? linked.GetValueOrDefault(id) : null;
                if (extension is not null)
                    used.Add(extension);
                if (Rule(rule, ranges, S, extension) is { } read)
                    sheet.ConditionalFormats.Add(read);
            }
        }
        foreach (var formatting in formattings)
        {
            var ranges = Ranges(formatting.Element(Xm + "sqref")?.Value);
            if (ranges.Count == 0)
                continue;
            foreach (var rule in formatting.Elements(X14 + "cfRule"))
            {
                if (!used.Contains(rule) && Rule(rule, ranges, X14, null) is { } read)
                    sheet.ConditionalFormats.Add(read);
            }
        }

        foreach (var element in extensions.Elements(X14 + "sparklineGroups").Elements(X14 + "sparklineGroup"))
        {
            var group = Group(element);
            foreach (var sparkline in element.Elements(X14 + "sparklines").Elements(X14 + "sparkline"))
            {
                foreach (var cell in Ranges(sparkline.Element(Xm + "sqref")?.Value))
                    sheet.Sparklines.Add(new Sparkline(cell.Top, cell.Left, group, sparkline.Element(Xm + "f")?.Value));
            }
        }
    }

    /// <summary>What the sparklines of a group have in common; null for a type that isn't one.</summary>
    private SparklineGroup? Group(XElement group)
    {
        SparklineType? type = (string?)group.Attribute("type") switch { null or "line" => SparklineType.Line, "column" => SparklineType.Column, "stacked" => SparklineType.WinLoss, _ => null };
        if (type is not { } kind)
            return null;
        bool On(string name) => (string?)group.Attribute(name) is "1" or "true";
        string? Color(string name, bool shown = true) => shown ? colors.Spreadsheet(group.Element(X14 + name)) : null;
        static SparklineEnd End(XAttribute? end) => (string?)end switch { "group" => SparklineEnd.Group, "custom" => SparklineEnd.Custom, _ => SparklineEnd.Individual };
        var series = Color("colorSeries") ?? "#000000";
        return new SparklineGroup(kind)
        {
            Blanks = (string?)group.Attribute("displayEmptyCellsAs") switch { "gap" => SparklineBlanks.Gap, "span" => SparklineBlanks.Span, _ => SparklineBlanks.Zero },
            Color = series,
            Markers = Color("colorMarkers", On("markers")),
            Negative = Color("colorNegative", On("negative")),
            First = Color("colorFirst", On("first")),
            Last = Color("colorLast", On("last")),
            High = Color("colorHigh", On("high")),
            Low = Color("colorLow", On("low")),
            Axis = On("displayXAxis") ? Color("colorAxis") ?? "#000000" : null,
            MinType = End(group.Attribute("minAxisType")),
            MaxType = End(group.Attribute("maxAxisType")),
            Min = XlsxReader.Number(group.Attribute("manualMin")) ?? 0,
            Max = XlsxReader.Number(group.Attribute("manualMax")) ?? 0,
            Weight = XlsxReader.Number(group.Attribute("lineWeight")) ?? 0.75,
            Hidden = On("displayHidden"),
            RightToLeft = On("rightToLeft"),
            ByDate = On("dateAxis"),
            Dates = group.Element(Xm + "f")?.Value,
        };
    }

    private static List<CellRange> Ranges(string? sqref) =>
        [.. (sqref ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(CellRange.Parse).OfType<CellRange>()];

    /// <param name="x">The namespace of the rule's elements: SpreadsheetML's or x14's.</param>
    /// <param name="extension">The x14 rule that completes a data bar.</param>
    private ConditionalFormat? Rule(XElement rule, List<CellRange> ranges, XNamespace x, XElement? extension)
    {
        if ((string?)rule.Attribute("type") is not { } type)
            return null;
        var style = rule.Element(x + "dxf") is { } own ? differential(own)
            : rule.Attribute("dxfId") is not null && XlsxReader.Index(rule, "dxfId") is var dxf && dxf < styles.Count ? styles[dxf] : null;
        var bar = type == "dataBar" ? Bar(rule.Element(x + "dataBar"), x, extension?.Element(X14 + "dataBar")) : null;
        var icons = type == "iconSet" ? Icons(rule.Element(x + "iconSet"), x) : null;
        if (type == "dataBar" && bar is null || type == "iconSet" && icons is null)
            type = ConditionalFormat.Unread;
        return new ConditionalFormat(ranges, type, (int)Math.Clamp(XlsxReader.Number(rule.Attribute("priority")) ?? int.MaxValue, 0, int.MaxValue))
        {
            Operator = (string?)rule.Attribute("operator"),
            Formulas = [.. rule.Elements(x == S ? S + "formula" : Xm + "f").Select(f => f.Value).Take(3)],
            Text = (string?)rule.Attribute("text"),
            Period = (string?)rule.Attribute("timePeriod"),
            Rank = (int)Math.Clamp(XlsxReader.Number(rule.Attribute("rank")) ?? 10, 0, 1_000_000),
            Percent = XlsxReader.On(rule.Attribute("percent")),
            Bottom = XlsxReader.On(rule.Attribute("bottom")),
            AboveAverage = rule.Attribute("aboveAverage") is not { } above || XlsxReader.On(above),
            EqualAverage = XlsxReader.On(rule.Attribute("equalAverage")),
            StdDev = (int)Math.Clamp(XlsxReader.Number(rule.Attribute("stdDev")) ?? 0, 0, 3),
            StopIfTrue = XlsxReader.On(rule.Attribute("stopIfTrue")),
            Style = style,
            Scale = Scale(rule.Element(x + "colorScale"), x),
            Bar = bar,
            Icons = icons,
        };
    }

    private List<ScalePoint> Scale(XElement? scale, XNamespace x)
    {
        var points = scale?.Elements(x + "cfvo").Select(cfvo => Threshold(cfvo, x)).ToList() ?? [];
        var fills = scale?.Elements(x + "color").Select(c => colors.Spreadsheet(c) ?? "#FFFFFF").ToList() ?? [];
        return [.. points.Zip(fills, (point, color) => new ScalePoint(point.Type, point.Value, color) { Formula = point.Formula }).Take(3)];
    }

    /// <summary>A cfvo: its value is an attribute (2007) or an xm:f (x14), a number or a formula.</summary>
    private static Threshold Threshold(XElement cfvo, XNamespace x)
    {
        var type = (string?)cfvo.Attribute("type") ?? "num";
        var text = x == S ? (string?)cfvo.Attribute("val") : cfvo.Element(Xm + "f")?.Value;
        double? number = double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) ? value : null;
        return new Threshold(type, number ?? 0)
        {
            Formula = number is null && !string.IsNullOrWhiteSpace(text) && type is not ("min" or "max" or "autoMin" or "autoMax") ? text : null,
            OrEqual = cfvo.Attribute("gte") is not { } gte || XlsxReader.On(gte),
        };
    }

    /// <param name="bar">The rule's own dataBar, whose defaults differ between 2007 and x14.</param>
    /// <param name="extended">The dataBar of the x14 rule that completes it.</param>
    private DataBar? Bar(XElement? bar, XNamespace x, XElement? extended)
    {
        if (bar is null)
            return null;
        var color = colors.Spreadsheet(bar.Element(x == S ? S + "color" : X14 + "fillColor"));
        if (x == X14)
            extended = bar;
        var ends = (extended?.Elements(X14 + "cfvo") ?? bar.Elements(x + "cfvo")).Take(2).Select(cfvo => Threshold(cfvo, extended is null ? x : X14)).ToList();
        color = colors.Spreadsheet(extended?.Element(X14 + "fillColor")) ?? color;
        if (ends.Count < 2 || color is null)
            return null;
        double Length(XElement element, string name, double normal) => Math.Clamp(XlsxReader.Number(element.Attribute(name)) ?? normal, 0, 100);
        if (extended is null)
        {
            return new DataBar(ends[0], ends[1], color)
            {
                MinLength = Length(bar, "minLength", 10),
                MaxLength = Length(bar, "maxLength", 90),
                ShowValue = bar.Attribute("showValue") is not { } shown || XlsxReader.On(shown),
            };
        }
        bool Flag(string name, bool normal) => extended.Attribute(name) is { } flag ? XlsxReader.On(flag) : normal;
        var border = Flag("border", false) ? colors.Spreadsheet(extended.Element(X14 + "borderColor")) ?? color : null;
        return new DataBar(ends[0], ends[1], color)
        {
            MinLength = Length(extended, "minLength", 0),
            MaxLength = Length(extended, "maxLength", 100),
            Gradient = Flag("gradient", true),
            Border = border,
            Negative = Flag("negativeBarColorSameAsPositive", false) ? null : colors.Spreadsheet(extended.Element(X14 + "negativeFillColor")),
            NegativeBorder = border is null || Flag("negativeBarBorderColorSameAsPositive", true) ? null : colors.Spreadsheet(extended.Element(X14 + "negativeBorderColor")),
            Axis = (string?)extended.Attribute("axisPosition") switch { "none" => DataBarAxis.None, "middle" => DataBarAxis.Middle, _ => DataBarAxis.Automatic },
            AxisColor = colors.Spreadsheet(extended.Element(X14 + "axisColor")),
            RightToLeft = (string?)extended.Attribute("direction") switch { "rightToLeft" => true, "leftToRight" => false, _ => null },
            ShowValue = Flag("showValue", true) && (x == X14 || bar.Attribute("showValue") is not { } hidden || XlsxReader.On(hidden)),
        };
    }

    private static IconSet? Icons(XElement? set, XNamespace x)
    {
        var thresholds = set?.Elements(x + "cfvo").Take(5).Select(cfvo => Threshold(cfvo, x)).ToList() ?? [];
        if (thresholds.Count < 2)
            return null;
        var custom = set!.Elements(X14 + "cfIcon").Take(5)
            .Select(icon => ((string?)icon.Attribute("iconSet") ?? "NoIcons", XlsxReader.Index(icon, "iconId"))).ToList();
        return new IconSet((string?)set.Attribute("iconSet") ?? "3TrafficLights1", thresholds)
        {
            Custom = custom.Count == thresholds.Count && XlsxReader.On(set.Attribute("custom")) ? custom : null,
            Reverse = XlsxReader.On(set.Attribute("reverse")),
            ShowValue = set.Attribute("showValue") is not { } shown || XlsxReader.On(shown),
        };
    }
}
