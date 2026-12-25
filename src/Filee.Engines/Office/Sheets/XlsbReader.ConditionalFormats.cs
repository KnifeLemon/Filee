// The conditional formats and sparklines of an XLSB worksheet, as the rules XlsxConditionalFormats makes of the same
// workbook saved as XLSX: BrtBeginConditionalFormatting with its BrtBeginCFRule records (Excel 2007), and the "14" records
// of Excel 2010 in the sheet's future records, which hold what SpreadsheetML keeps in its extension list. A data bar's
// 2007 rule names the 14 rule that completes it by a GUID (BrtCFRuleExt).
//
// A rule that can't be read whole is kept as ConditionalFormat.Unread, so the printer names it as left out.

using System.Globalization;

namespace Filee.Engines.Office.Sheets;

internal sealed partial class XlsbReader
{
    private const int BeginConditionalFormatting = 461;
    private const int EndConditionalFormatting = 462;
    private const int BeginCFRule = 463;
    private const int EndCFRule = 464;
    private const int BeginIconSet = 465;
    private const int BeginDatabar = 467;
    private const int BeginColorScale = 469;
    private const int CFVO = 471;
    private const int ColorRecord = 564;
    private const int BeginSparklineGroup = 1041;
    private const int SparklineRecord = 1043;
    private const int BeginConditionalFormatting14 = 1046;
    private const int EndConditionalFormatting14 = 1047;
    private const int BeginCFRule14 = 1048;
    private const int EndCFRule14 = 1049;
    private const int CFVO14 = 1050;
    private const int BeginDatabar14 = 1051;
    private const int BeginIconSet14 = 1052;
    private const int Color14 = 1055;
    private const int CFIcon = 1112;
    private const int CFRuleExt = 1146;
    private const int BeginColorScale14 = 1157;
    private const int Dxf14 = 1171;

    /// <summary>The icon sets by number (KPISets, and KPISets14 from 17 on).</summary>
    internal static readonly string[] IconSetNames =
    [
        "3Arrows", "3ArrowsGray", "3Flags", "3TrafficLights1", "3TrafficLights2", "3Signs", "3Symbols", "3Symbols2", "4Arrows", "4ArrowsGray",
        "4RedToBlack", "4Rating", "4TrafficLights", "5Arrows", "5ArrowsGray", "5Rating", "5Quarters", "3Stars", "3Triangles", "5Boxes",
    ];

    /// <summary>The comparisons of a cellIs rule by number (CFOper).</summary>
    internal static readonly string?[] CellOperators =
        [null, "between", "notBetween", "equal", "notEqual", "greaterThan", "lessThan", "greaterThanOrEqual", "lessThanOrEqual"];

    /// <summary>The differential formats of the 14 rules (styles.bin's BrtDXF14).</summary>
    private readonly List<DifferentialStyle> _dxfs14 = [];

    /// <summary>Takes the records of one sheet's conditional formats and sparklines, one after the other.</summary>
    private sealed class SheetFormats(XlsbReader reader, Worksheet sheet)
    {
        private readonly List<Threshold> _points = [];
        private readonly List<string?> _colors = [];
        private readonly List<(string, int)> _icons = [];

        /// <summary>Data bars of 2007 rules waiting for the 14 rule that completes them, by GUID: their place in the sheet's rules.</summary>
        private readonly Dictionary<Guid, int> _bars = [];
        private List<CellRange> _ranges = [];
        private SparklineGroup? _sparklines;
        private ConditionalFormat? _rule;
        private DataBar? _bar;
        private IconSet? _set;
        private bool _customIcons;

        /// <summary>The colours that follow a BrtBeginDatabar14, in order.</summary>
        private readonly Queue<BarColor> _barColors = [];
        private Guid? _guid;
        private bool _completes;

        private enum BarColor
        {
            Fill,
            Border,
            Negative,
            NegativeBorder,
            Axis,
        }

        /// <summary>True when the record was one of these.</summary>
        public bool Read(Records records)
        {
            switch (records.Type)
            {
                case BeginConditionalFormatting:
                    var plain = records.Fields();
                    plain.Skip(8); // ccf, fPivot
                    _ranges = Ranges(ref plain);
                    return true;
                case BeginConditionalFormatting14:
                    var future = records.Fields();
                    _ranges = Future(ref future).Ranges;
                    return true;
                case EndConditionalFormatting or EndConditionalFormatting14:
                    _ranges = [];
                    return true;
                case BeginCFRule or BeginCFRule14:
                    Begin(records.Type == BeginCFRule14, records.Fields());
                    return true;
                case BeginDatabar or BeginDatabar14 or BeginIconSet or BeginIconSet14 or CFVO or CFVO14 or ColorRecord or Color14 or CFIcon or CFRuleExt:
                    if (_rule is not null)
                        Part(records.Type, records.Fields());
                    return true;
                case BeginColorScale or BeginColorScale14:
                    return true;
                case EndCFRule or EndCFRule14:
                    End();
                    return true;
                case BeginSparklineGroup:
                    _sparklines = reader.ReadSparklineGroup(records.Fields());
                    return true;
                case SparklineRecord:
                    var sparkline = records.Fields();
                    var (cells, formulas) = Future(ref sparkline);
                    if (cells is [var cell, ..])
                        sheet.Sparklines.Add(new Sparkline(cell.Top, cell.Left, _sparklines, formulas is [var source, ..] ? reader.FormulaText(source.Rgce, (cell.Top, cell.Left)) : null));
                    return true;
                default:
                    return false;
            }
        }

        private void Begin(bool future, Fields fields)
        {
            _points.Clear();
            _colors.Clear();
            _icons.Clear();
            _barColors.Clear();
            _bar = null;
            _set = null;
            _guid = null;
            _customIcons = _completes = false;
            _rule = _ranges.Count > 0 ? reader.ReadRule(fields, _ranges, future, out _guid) : null;
            // Priority -1: not a rule of its own, but what a 2007 data bar rule has beyond 2007.
            _completes = future && _rule?.Priority == -1;
        }

        private void Part(int type, Fields fields)
        {
            switch (type)
            {
                case BeginDatabar:
                    _bar = new DataBar(default, default, "") { MinLength = Math.Min(fields.U8(), (byte)100), MaxLength = Math.Min(fields.U8(), (byte)100), ShowValue = fields.U8() != 0 };
                    break;
                case BeginDatabar14:
                    fields.U32();
                    var (shortest, longest, shown, direction, axis) = (fields.U8(), fields.U8(), fields.U8(), fields.U8(), fields.U8());
                    var flags = fields.U16();
                    _bar = new DataBar(default, default, "")
                    {
                        MinLength = Math.Min(shortest, (byte)100),
                        MaxLength = Math.Min(longest, (byte)100),
                        ShowValue = shown != 0,
                        RightToLeft = direction switch { 1 => false, 2 => true, _ => null },
                        Axis = axis switch { 1 => DataBarAxis.Middle, 2 => DataBarAxis.None, _ => DataBarAxis.Automatic },
                        Gradient = (flags & 0x02) != 0,
                    };
                    if (!_completes)
                        _barColors.Enqueue(BarColor.Fill);
                    if ((flags & 0x01) != 0)
                        _barColors.Enqueue(BarColor.Border);
                    if ((flags & 0x04) != 0)
                        _barColors.Enqueue(BarColor.Negative);
                    if ((flags & 0x09) == 0x09)
                        _barColors.Enqueue(BarColor.NegativeBorder);
                    if (axis != 2)
                        _barColors.Enqueue(BarColor.Axis);
                    break;
                case BeginIconSet or BeginIconSet14:
                    if (type == BeginIconSet14)
                        fields.U32();
                    var number = fields.U32();
                    var options = fields.U16();
                    // The 14 record has the custom flag before the two both have.
                    _customIcons = type == BeginIconSet14 && (options & 0x01) != 0;
                    if (number < IconSetNames.Length)
                        _set = new IconSet(IconSetNames[number], []) { ShowValue = (options & 0x02) == 0, Reverse = (options & 0x04) != 0 };
                    break;
                case CFVO or CFVO14:
                    if (_points.Count < 5)
                        _points.Add(ReadThreshold(type == CFVO14, fields));
                    break;
                case ColorRecord or Color14:
                    if (type == Color14)
                        fields.U32();
                    var color = reader.Color(ref fields);
                    if (_bar is { } bar && _barColors.TryDequeue(out var part))
                    {
                        _bar = part switch
                        {
                            BarColor.Border => bar with { Border = color },
                            BarColor.Negative => bar with { Negative = color },
                            BarColor.NegativeBorder => bar with { NegativeBorder = color },
                            BarColor.Axis => bar with { AxisColor = color },
                            _ => bar with { Color = color ?? "" },
                        };
                    }
                    else if (_colors.Count < 3)
                    {
                        _colors.Add(color);
                    }
                    break;
                case CFIcon:
                    fields.U32();
                    var set = fields.U32();
                    var index = fields.U32();
                    if (_icons.Count < 5)
                        _icons.Add((set < IconSetNames.Length ? IconSetNames[set] : "NoIcons", (int)Math.Min(index, 5)));
                    break;
                case CFRuleExt:
                    fields.U32();
                    _guid = new Guid(fields.Bytes(16));
                    break;
            }
        }

        private Threshold ReadThreshold(bool future, Fields fields)
        {
            var formulas = future ? Future(ref fields).Formulas : [];
            var kind = fields.U32();
            var number = fields.F64();
            fields.U32(); // fSaveGTE
            var orEqual = fields.U32() != 0;
            string? formula = null;
            if (fields.U32() is > 0 and var length && kind is not (2 or 3))
            {
                formula = future ? formulas is [var only] ? reader.FormulaText(only.Rgce, _rule!.Base) : null
                    : length <= fields.Left && Formula(ref fields) is { } own ? reader.FormulaText(own.Rgce, _rule!.Base) : null;
                // A constant is a value like any other.
                if (formula is not null && double.TryParse(formula, NumberStyles.Float, CultureInfo.InvariantCulture, out var constant))
                    (number, formula) = (constant, null);
                else
                    formula ??= "";
            }
            var name = kind switch
            {
                2 => "min",
                3 => "max",
                4 => "percent",
                5 => "percentile",
                7 => "formula",
                8 when future => "autoMin",
                9 when future => "autoMax",
                _ => "num",
            };
            return new Threshold(name, double.IsFinite(number) && name is not ("min" or "max" or "autoMin" or "autoMax") ? number : 0) { Formula = formula, OrEqual = orEqual };
        }

        private void End()
        {
            if (_rule is not { } rule)
                return;
            _rule = null;
            if (rule.Type == "dataBar")
            {
                var bar = _bar is not null && _points.Count >= 2 ? _bar with { Low = _points[0], High = _points[1] } : null;
                if (_completes)
                {
                    if (bar is not null && _guid is { } id && _bars.Remove(id, out var at) && sheet.ConditionalFormats[at] is { Bar: { } first } started)
                        sheet.ConditionalFormats[at] = started with { Bar = bar with { Color = first.Color, ShowValue = bar.ShowValue && first.ShowValue } };
                    return;
                }
                if (bar is { Color: "" } && _colors is [{ } fill, ..])
                    bar = bar with { Color = fill };
                rule = bar is { Color.Length: > 0 } ? rule with { Bar = bar } : rule with { Type = ConditionalFormat.Unread };
                if (_guid is { } guid)
                    _bars[guid] = sheet.ConditionalFormats.Count;
            }
            else if (_completes)
            {
                return;
            }
            else if (rule.Type == "iconSet")
            {
                rule = _set is not null && _points.Count >= 2
                    ? rule with { Icons = _set with { Thresholds = [.. _points], Custom = _customIcons && _icons.Count == _points.Count ? [.. _icons] : null } }
                    : rule with { Type = ConditionalFormat.Unread };
            }
            else if (rule.Type == "colorScale")
            {
                rule = rule with
                {
                    Scale = [.. _points.Zip(_colors, (point, color) => new ScalePoint(point.Type, point.Value, color ?? "#FFFFFF") { Formula = point.Formula }).Take(3)],
                };
            }
            sheet.ConditionalFormats.Add(rule);
        }
    }

    /// <summary>A BrtBeginSparklineGroup: what its sparklines have in common; null for a type that isn't one.</summary>
    private SparklineGroup? ReadSparklineGroup(Fields fields)
    {
        var (_, formulas) = Future(ref fields);
        var flags = fields.U16();
        bool On(int bit) => (flags >> bit & 1) != 0;
        var colors = new string?[8]; // series, negative, axis, markers, first, last, high, low
        for (var i = 0; i < colors.Length; i++)
            colors[i] = Color(ref fields);
        double Number(ref Fields from) => from.F64() is var value && double.IsFinite(value) ? value : 0;
        var (max, min, weight) = (Number(ref fields), Number(ref fields), Number(ref fields));
        var type = fields.U32();
        if (type > 2)
            return null;
        return new SparklineGroup((SparklineType)type)
        {
            Blanks = (flags >> 1 & 3) switch { 1 => SparklineBlanks.Gap, 2 => SparklineBlanks.Span, _ => SparklineBlanks.Zero },
            Color = colors[0] ?? "#000000",
            Markers = On(3) ? colors[3] : null,
            High = On(4) ? colors[6] : null,
            Low = On(5) ? colors[7] : null,
            First = On(6) ? colors[4] : null,
            Last = On(7) ? colors[5] : null,
            Negative = On(8) ? colors[1] : null,
            Axis = On(9) ? colors[2] ?? "#000000" : null,
            MaxType = On(13) ? SparklineEnd.Group : On(11) ? SparklineEnd.Individual : SparklineEnd.Custom,
            MinType = On(14) ? SparklineEnd.Group : On(12) ? SparklineEnd.Individual : SparklineEnd.Custom,
            Min = min,
            Max = max,
            Weight = weight,
            Hidden = On(10),
            RightToLeft = On(15),
            ByDate = On(0),
            Dates = formulas is [var dates, ..] ? FormulaText(dates.Rgce, default) : null,
        };
    }

    /// <summary>An UncheckedSqRfX: a count and that many ranges.</summary>
    private static List<CellRange> Ranges(ref Fields fields)
    {
        var count = fields.U32();
        var ranges = new List<CellRange>();
        for (var i = 0u; i < count && fields.Left >= 16; i++)
        {
            var (top, bottom, left, right) = (fields.U32(), fields.U32(), fields.U32(), fields.U32());
            if (top <= bottom && left <= right && bottom <= SheetPagination.MaxRow && right <= SheetPagination.MaxColumn)
                ranges.Add(new CellRange((int)top, (int)left, (int)bottom, (int)right));
        }
        return ranges;
    }

    /// <summary>An FRTHeader: the ranges and the formulas a record of a later Excel carries.</summary>
    private static (List<CellRange> Ranges, List<(byte[] Rgce, byte[] Extra)> Formulas) Future(ref Fields fields)
    {
        var flags = fields.U32();
        var ranges = new List<CellRange>();
        var formulas = new List<(byte[], byte[])>();
        if ((flags & 0x01) != 0)
        {
            var count = fields.U32();
            for (var i = 0u; i < count && fields.Left >= 20; i++)
            {
                fields.U32();
                fields.Skip(16);
            }
        }
        if ((flags & 0x02) != 0)
        {
            var count = fields.U32();
            for (var i = 0u; i < count && fields.Left >= 8; i++)
            {
                fields.U32();
                ranges.AddRange(Ranges(ref fields));
            }
        }
        if ((flags & 0x04) != 0)
        {
            var count = fields.U32();
            for (var i = 0u; i < count && fields.Left >= 12; i++)
            {
                fields.U32();
                var (cce, cb) = (fields.U32(), fields.U32());
                if (cce > int.MaxValue || cb > int.MaxValue)
                    break;
                var rgce = fields.Bytes((int)cce).ToArray();
                formulas.Add((rgce, fields.Bytes((int)cb).ToArray()));
            }
        }
        return (ranges, formulas);
    }

    /// <summary>A CFParsedFormula (cce, rgce, cb, rgcb), or null when it claims more than its record holds.</summary>
    private static (byte[] Rgce, byte[] Extra)? Formula(ref Fields fields)
    {
        if (fields.Left < 4)
            return null;
        var cce = fields.U32();
        if (cce > fields.Left)
            return null;
        var rgce = fields.Bytes((int)cce).ToArray();
        var cb = fields.Left >= 4 ? fields.U32() : 0;
        return cb > fields.Left ? null : (rgce, fields.Bytes((int)cb).ToArray());
    }

    /// <summary>A BrtBeginCFRule or BrtBeginCFRule14 as the rule the XLSX reader makes of a cfRule; its bars, icons and scale follow.</summary>
    private ConditionalFormat ReadRule(Fields fields, List<CellRange> ranges, bool future, out Guid? guid)
    {
        guid = null;
        var parsed = future ? Future(ref fields).Formulas : [];
        var type = fields.U32();
        var template = fields.U32();
        var dxf = fields.U32();
        var priority = fields.I32();
        var parameter = fields.U32();
        fields.Skip(8); // reserved1, reserved2
        var flags = fields.U16();
        var lengths = new[] { fields.U32(), fields.U32(), fields.U32() };
        if (future)
        {
            fields.U32(); // unused1
            var id = new Guid(fields.Bytes(16));
            guid = fields.U32() != 0 ? id : null;
        }
        var text = fields.String(nullable: true);
        var whole = true;
        if (!future)
        {
            foreach (var length in lengths.TakeWhile(l => l != 0))
            {
                if (Formula(ref fields) is not { } formula)
                {
                    whole = false;
                    break;
                }
                parsed.Add(formula);
            }
        }
        var origin = (ranges.Min(r => r.Top), ranges.Min(r => r.Left));
        var formulas = parsed.Take(3).Select(f => FormulaText(f.Rgce, origin)).ToList();
        var name = RuleName(type, template, parameter);
        if (name is null || !whole || name is "cellIs" or "expression" && formulas.Contains(null))
            name = ConditionalFormat.Unread;
        var styles = future ? _dxfs14 : _dxfs;
        return new ConditionalFormat(ranges, name, priority)
        {
            Operator = type == 1 && parameter < CellOperators.Length ? CellOperators[parameter] : null,
            Formulas = [.. formulas.OfType<string>()],
            Text = text,
            Period = name == "timePeriod" ? TimePeriods[template - 15] : null,
            Rank = type == 5 ? (int)Math.Min(parameter, 1000) : 10,
            Percent = (flags & 0x10) != 0,
            Bottom = (flags & 0x08) != 0,
            AboveAverage = template is not (26 or 30),
            EqualAverage = template is 29 or 30,
            StdDev = template is 25 or 26 ? (int)Math.Min(parameter, 3) : 0,
            StopIfTrue = (flags & 0x02) != 0,
            Style = type is 3 or 4 or 6 || dxf >= styles.Count ? null : styles[(int)dxf],
        };
    }

    /// <summary>What XLSX calls a rule by its CFType and CFTemp (the same numbers in XLS), and for text rules the kind of comparison; null for others.</summary>
    internal static string? RuleName(uint type, uint template, uint parameter) => (type, template) switch
    {
        (1, _) => "cellIs",
        (3, _) => "colorScale",
        (4, _) => "dataBar",
        (5, _) => "top10",
        (6, _) => "iconSet",
        (2, 1) => "expression",
        (2, 7) => "uniqueValues",
        (2, 8) => parameter switch { 0 => "containsText", 1 => "notContainsText", 2 => "beginsWith", 3 => "endsWith", _ => null },
        (2, 9) => "containsBlanks",
        (2, 10) => "notContainsBlanks",
        (2, 11) => "containsErrors",
        (2, 12) => "notContainsErrors",
        (2, >= 15 and <= 24) => "timePeriod",
        (2, 25 or 26 or 29 or 30) => "aboveAverage",
        (2, 27) => "duplicateValues",
        _ => null,
    };

    /// <summary>The time periods by template (CFTemp) from 15 on.</summary>
    internal static readonly string[] TimePeriods =
        ["today", "tomorrow", "yesterday", "last7Days", "lastMonth", "nextMonth", "thisWeek", "nextWeek", "lastWeek", "thisMonth"];

    /// <summary>What the workbook part holds, for the sheets and names formulas point to.</summary>
    private WorkbookPart? _part;

    /// <summary>A formula as SpreadsheetML would write it; null for one <see cref="FormulaTokens"/> doesn't put into words.</summary>
    /// <param name="origin">The cell the formula's relative references are written for.</param>
    /// <param name="cells">For a cell's formula: see <see cref="FormulaTokens"/>.</param>
    private string? FormulaText(byte[] rgce, (int Row, int Column) origin, bool cells = false) => new FormulaTokens(false, origin,
        // A single sheet of this workbook.
        index => _part is { } part && index < part.References.Count && part.References[index] is var (link, first, last)
            && link < part.Links.Count && part.Links[(int)link] && first == last && first >= 0 && first < part.Sheets.Count ? part.Sheets[first].Name : null,
        // Names are numbered from 1.
        number => _part is { } part && number >= 1 && number <= part.Names.Count ? part.Names[(int)number - 1].Name : null, cells).Text(rgce);
}
