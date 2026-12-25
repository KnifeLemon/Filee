// The conditional formats of a sheet as Excel 97–2003 and the later Excels keep them in an XLS: CONDFMT and CF records for
// what the old ones know (comparisons and formulas), CFEX records with what the later ones add to those, and CONDFMT12 /
// CF12 records, which only the later ones see, for scales, bars, icons and ranks. BiffConditionalFormats reads them.
// Every rule gets ranges of its own, so none depends on being one of the three an old CONDFMT can hold.

using System.Text;

namespace Filee.Engines.Office.Sheets;

/// <param name="color">The palette index (8–63) of a colour, or the nearest.</param>
internal sealed class BiffConditionalFormatWriter(Func<string, int> color)
{
    private const int CondFmt = 0x01B0, Cf = 0x01B1, CondFmt12 = 0x0879, Cf12 = 0x087A, CfEx = 0x087B;

    /// <summary>Ranges of a rule at most, so that they fit a record, and rules of a sheet: their numbers have 15 bits.</summary>
    private const int MaxRanges = 1_000, MaxRules = 0x7FFF;

    /// <summary>The records of a sheet's rules; what BIFF8 has no place for is counted.</summary>
    /// <param name="clip">A range within BIFF8's sheet, or null for one outside.</param>
    public List<(int Id, byte[] Data)> Records(Workbook book, Worksheet sheet, SheetFormulas formulas, Func<CellRange, CellRange?> clip)
    {
        var records = new List<(int, byte[])>();
        var extensions = new List<(int, byte[])>(); // they come after all of the others
        var number = 0;
        foreach (var rule in SheetRules.InOrder(sheet))
        {
            var ranges = rule.Ranges.Select(clip).OfType<CellRange>().ToList();
            if (ranges.Count == 0 || !SheetRules.Matters(rule))
                continue;
            if (number == MaxRules || ranges.Count > MaxRanges || SheetRules.Written(rule, ranges, book, formulas) is not { } own || !Rule(own, number + 1, records, extensions))
            {
                book.LeaveOut(SheetRules.Part);
                continue;
            }
            number++;
            if (SheetRules.BeyondExcel(rule.Style) || rule.Style?.Gradient is not null || rule.Bar is { } bar && !Plain(bar))
                book.LeaveOut(SheetRules.Part);
        }
        records.AddRange(extensions);
        return records;
    }

    /// <summary>A data bar as Excel 2007 has them.</summary>
    private static bool Plain(DataBar bar) => bar is { Gradient: true, Border: null, Negative: null, Axis: DataBarAxis.None } && bar.Low.Type != "autoMin" && bar.High.Type != "autoMax"
        && bar.RightToLeft != false;

    private static byte[] U16(int value) => [(byte)value, (byte)(value >> 8)];

    private static byte[] U32(long value) => [(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)];

    private static byte[] Ref(CellRange range) => [.. U16(range.Top), .. U16(range.Bottom), .. U16(range.Left), .. U16(range.Right)];

    /// <summary>Adds the records of one rule, or none when it can't be said.</summary>
    /// <param name="number">The rule's priority and the number of its ranges.</param>
    private bool Rule(ConditionalFormat rule, int number, List<(int, byte[])> records, List<(int, byte[])> extensions)
    {
        var bound = Ref(new CellRange(rule.Ranges.Min(r => r.Top), rule.Ranges.Min(r => r.Left), rule.Ranges.Max(r => r.Bottom), rule.Ranges.Max(r => r.Right)));
        byte[] ranges = [.. U16(1), .. U16(number << 1), .. bound, .. U16(rule.Ranges.Count), .. rule.Ranges.SelectMany(Ref)];
        byte[] header = [.. U16(1), .. bound]; // of the later records: the cells they are about
        var (template, parameters) = Template(rule);
        if (template < 0)
            return false;
        parameters = [.. parameters, .. new byte[16 - parameters.Length]];

        if (rule.Type is "colorScale" or "dataBar" or "iconSet" or "top10")
        {
            byte[]? content = rule.Type switch { "colorScale" => Scale(rule), "dataBar" => Bar(rule), "iconSet" => Icons(rule), _ => [.. U16(4), 0, .. parameters[..3]] };
            if (content is null)
                return false;
            var kind = rule.Type switch { "colorScale" => 3, "dataBar" => 4, "iconSet" => 6, _ => 5 };
            var stop = kind == 5 && rule.StopIfTrue ? 0x02 : 0;
            records.Add((CondFmt12, [.. U16(CondFmt12), .. header, .. ranges]));
            // Type, no comparison, no formulas, the look, no condition of its own, then the priority and what it was made from.
            records.Add((Cf12, [.. U16(Cf12), .. new byte[10], (byte)kind, 0, .. U16(0), .. U16(0), .. kind == 5 ? Look12(rule.Style) : new byte[6], .. U16(0),
                (byte)stop, .. U16(number), .. U16(template), 16, .. parameters, .. content]));
            return true;
        }

        var cell = SheetComments.CellName(rule.Base.Row, rule.Base.Column);
        var formulas = rule.Type switch
        {
            "cellIs" or "expression" => rule.Formulas,
            // What an old Excel works out; the later ones look at the kind of rule.
            "aboveAverage" => [$"{cell}{(rule.AboveAverage ? ">" : "<")}{(rule.EqualAverage ? "=" : "")}AVERAGE({string.Join(',', rule.Ranges.Select(SheetLinks.Fixed))})"],
            "duplicateValues" => [$"AND({Count(rule, cell)}>1,NOT(ISBLANK({cell})))"],
            "uniqueValues" => [$"AND({Count(rule, cell)}=1,NOT(ISBLANK({cell})))"],
            _ => SheetRules.Condition(rule, cell, early: true) is { } condition ? [condition] : (IReadOnlyList<string>)[],
        };
        var tokens = formulas.Select(f => FormulaTokenWriter.Write(f, rule.Base)).ToList();
        if (tokens.Count is not (1 or 2) || tokens.Contains(null))
            return false;
        var comparison = rule.Type == "cellIs" ? Array.IndexOf(XlsbReader.CellOperators, rule.Operator) : 0;
        if (comparison < 0)
            return false;
        records.Add((CondFmt, ranges));
        records.Add((Cf, [(byte)(rule.Type == "cellIs" ? 1 : 2), (byte)comparison, .. U16(tokens[0]!.Length), .. U16(tokens.Count > 1 ? tokens[1]!.Length : 0),
            .. Look(rule.Style, whole: false), .. tokens.SelectMany(t => t!)]));
        // Which rule of the ranges, the comparison again, the kind, the priority, active, the look in full.
        extensions.Add((CfEx, [.. U16(CfEx), .. header, .. U32(0), .. U16(number), .. U16(0), (byte)comparison, (byte)template, .. U16(number), (byte)(0x01 | (rule.StopIfTrue ? 0x02 : 0)),
            1, .. Look12(rule.Style), 16, .. parameters]));
        return true;
    }

    private static string Count(ConditionalFormat rule, string cell) => string.Join('+', rule.Ranges.Select(r => $"COUNTIF({SheetLinks.Fixed(r)},{cell})"));

    /// <summary>The kind of a rule (CF12's icfTemplate) and its parameters; -1 for one BIFF8 doesn't have.</summary>
    private static (int Kind, byte[] Parameters) Template(ConditionalFormat rule) => rule.Type switch
    {
        "cellIs" => (0x00, []),
        "expression" => (0x01, []),
        "colorScale" => (0x02, []),
        "dataBar" => (0x03, []),
        "iconSet" => (0x04, []),
        "top10" => (0x05, [(byte)((rule.Bottom ? 0 : 0x01) | (rule.Percent ? 0x02 : 0)), .. U16(Math.Clamp(rule.Rank, 1, rule.Percent ? 100 : 1000))]),
        "uniqueValues" => (0x07, []),
        "containsText" => (0x08, U16(0)),
        "notContainsText" => (0x08, U16(1)),
        "beginsWith" => (0x08, U16(2)),
        "endsWith" => (0x08, U16(3)),
        "containsBlanks" => (0x09, []),
        "notContainsBlanks" => (0x0A, []),
        "containsErrors" => (0x0B, []),
        "notContainsErrors" => (0x0C, []),
        "timePeriod" when Array.IndexOf(XlsbReader.TimePeriods, rule.Period) is >= 0 and var period => (0x0F + period, []),
        // Years aren't among the later Excels' kinds either: a formula.
        "timePeriod" when rule.Period is "lastYear" or "thisYear" or "nextYear" => (0x01, []),
        // The old Excels have no function for this among those written here.
        "aboveAverage" when rule.StdDev == 0 => (rule.EqualAverage ? rule.AboveAverage ? 0x1D : 0x1E : rule.AboveAverage ? 0x19 : 0x1A, []),
        "duplicateValues" => (0x1B, []),
        _ => (-1, []),
    };

    // ───────────────────────── Scales, bars, icons ─────────────────────────

    /// <summary>A CFVO: the kind, a formula, and a number when there is no formula.</summary>
    private static byte[]? Point(Threshold threshold, (int Row, int Column) origin)
    {
        var kind = threshold.Type switch { "min" or "autoMin" => 2, "max" or "autoMax" => 3, "percent" => 4, "percentile" => 5, "formula" => 7, _ => 1 };
        if (kind is 2 or 3)
            return [(byte)kind, .. U16(0)];
        if (threshold.Formula is not { } formula)
            return [(byte)kind, .. U16(0), .. BitConverter.GetBytes(double.IsFinite(threshold.Value) ? threshold.Value : 0)];
        return FormulaTokenWriter.Write(formula, origin, absolute: true) is { } tokens ? [(byte)kind, .. U16(tokens.Length), .. tokens] : null;
    }

    /// <summary>A CFColor: red, green and blue, no tint.</summary>
    private static byte[] Color(string color) => [.. U32(2), .. Rgb(color), .. new byte[8]];

    private static byte[] Rgb(string color)
    {
        var value = Convert.ToInt32(XlsWriter.HexColor(color) ?? "000000", 16);
        return [(byte)(value >> 16), (byte)(value >> 8), (byte)value, 0xFF];
    }

    private static byte[]? Scale(ConditionalFormat rule)
    {
        var count = rule.Scale.Count;
        var data = new List<byte> { 0, 0, 0, (byte)count, (byte)count, 0x03 };
        double Place(int at) => at / (double)(count - 1);
        for (var i = 0; i < count; i++)
        {
            if (Point(rule.Scale[i].Threshold, rule.Base) is not { } point)
                return null;
            data.AddRange(point);
            data.AddRange(BitConverter.GetBytes(Place(i)));
        }
        for (var i = 0; i < count; i++)
        {
            data.AddRange(BitConverter.GetBytes(Place(i)));
            data.AddRange(Color(rule.Scale[i].Color));
        }
        return [.. data];
    }

    private static byte[]? Bar(ConditionalFormat rule)
    {
        var bar = rule.Bar!;
        static int Length(double percent) => (int)Math.Clamp(double.IsFinite(percent) ? Math.Round(percent) : 0, 0, 100);
        var shortest = Math.Min(Length(bar.MinLength), 99);
        return Point(bar.Low, rule.Base) is { } low && Point(bar.High, rule.Base) is { } high
            ? [0, 0, 0, (byte)((bar.RightToLeft == true ? 0x01 : 0) | (bar.ShowValue ? 0x02 : 0)), (byte)shortest, (byte)Math.Max(Length(bar.MaxLength), shortest + 1), .. Color(bar.Color), .. low, .. high]
            : null;
    }

    private static byte[]? Icons(ConditionalFormat rule)
    {
        var icons = rule.Icons!;
        var set = Array.IndexOf(XlsbReader.IconSetNames, icons.Name);
        if (set is < 0 or > 0x10 || icons.Custom is not null || ConditionalIcons.Count(icons.Name) != icons.Thresholds.Count)
            return null;
        var data = new List<byte> { 0, 0, 0, (byte)icons.Thresholds.Count, (byte)set, (byte)((icons.ShowValue ? 0 : 0x01) | (icons.Reverse ? 0x04 : 0)) };
        foreach (var threshold in icons.Thresholds)
        {
            if (Point(threshold, rule.Base) is not { } point)
                return null;
            data.AddRange(point);
            data.AddRange([(byte)(threshold.OrEqual ? 1 : 0), 0, 0, 0, 0]);
        }
        return [.. data];
    }

    // ───────────────────────── Looks ─────────────────────────

    /// <summary>A DXFN12: the DXFN with the number format, and the colours the palette may only have something near to.</summary>
    private byte[] Look12(DifferentialStyle? style)
    {
        var look = Look(style, whole: true);
        var colors = new List<byte>();
        var count = 0;
        void Add(int property, string? value)
        {
            if (XlsWriter.HexColor(value) is null)
                return;
            colors.AddRange([.. U16(property), .. U16(20), .. U16(2), .. U16(0), .. Rgb(value!), .. new byte[8]]);
            count++;
        }
        if (style is not null)
        {
            Add(4, style.Fill);
            Add(5, style.Fill);
            Add(7, style.Top?.Color);
            Add(8, style.Bottom?.Color);
            Add(9, style.Left?.Color);
            Add(10, style.Right?.Color);
            Add(13, style.Color);
        }
        byte[] more = count == 0 ? [] : [.. U16(0), .. U16(0xFFFF), .. U16(0), .. U16(count), .. colors];
        return [.. U32(look.Length + more.Length), .. look, .. more];
    }

    /// <summary>A DXFN: bits for what stays as the cell has it, bits for the parts that follow, then those.</summary>
    /// <param name="whole">With the number format, which Excel 97–2003's own rules don't change.</param>
    private byte[] Look(DifferentialStyle? style, bool whole)
    {
        style ??= new DifferentialStyle();
        var flags = 0x803FFFFFL; // nothing changes, reading order included
        var format = whole && style.NumberFormat is { Length: > 0 and <= 255 } code ? code : null;
        byte[] number = [], font = [], borders = [], fill = [];
        if (format is not null)
        {
            var wide = format.Any(ch => ch > 0xFF);
            var text = (wide ? Encoding.Unicode : Encoding.Latin1).GetBytes(format);
            number = [.. U16(5 + text.Length), .. U16(format.Length), (byte)(wide ? 1 : 0), .. text];
            flags = flags & ~(1L << 19) | 1L << 25;
        }
        if (style.Bold is not null || style.Italic is not null || style.Strike is not null || style.Underline is not null || XlsWriter.HexColor(style.Color) is not null)
        {
            // No name (64 bytes) and no height; then what isn't meant: italic (2) and struck out (0x80), super- and subscript, underline, weight.
            var attributes = (style.Italic == true ? 0x02 : 0) | (style.Strike == true ? 0x80 : 0);
            var kept = (style.Italic is null ? 0x02 : 0) | (style.Strike is null ? 0x80 : 0);
            font =
            [
                .. new byte[64], .. U32(-1), .. U32(attributes), .. U16(style.Bold == true ? 700 : 400), .. U16(0),
                (byte)(style.Underline == true ? style.DoubleUnderline == true ? 2 : 1 : 0), 0, 0, 0, .. U32(XlsWriter.HexColor(style.Color) is null ? -1 : color(style.Color!)), .. U32(0),
                .. U32(kept), .. U32(1), .. U32(style.Underline is null ? 1 : 0), .. U32(style.Bold is null ? 1 : 0), .. U32(0), .. U32(-1), .. U32(-1), .. U16(1),
            ];
            flags |= 1L << 26;
        }
        if (style.Left is not null || style.Right is not null || style.Top is not null || style.Bottom is not null)
        {
            long lines = 0, ends = 0;
            void Side(CellBorder? side, int line, int bit, ref long colors, int at)
            {
                if (side is not { } border)
                    return;
                flags &= ~(1L << bit);
                if (!border.IsVisible)
                    return;
                lines |= (long)XlsWriter.BorderStyles.GetValueOrDefault(border.Style, 1) << line;
                colors |= (long)(XlsWriter.HexColor(border.Color) is null ? 64 : color(border.Color!)) << at;
            }
            Side(style.Left, 0, 10, ref lines, 16);
            Side(style.Right, 4, 11, ref lines, 23);
            Side(style.Top, 8, 12, ref ends, 0);
            Side(style.Bottom, 12, 13, ref ends, 7);
            borders = [.. U32(lines), .. U32(ends)];
            flags |= 1L << 28;
        }
        if (XlsWriter.HexColor(style.Fill) is not null)
        {
            // Solid: a differential fill shows its background.
            var index = (long)color(style.Fill!);
            fill = U32(1 << 10 | index << 16 | index << 23);
            flags = flags & ~(7L << 16) | 1L << 29;
        }
        return [.. U32(flags), .. U16(format is null ? 0 : 1), .. number, .. font, .. borders, .. fill];
    }
}
