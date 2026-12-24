// The conditional formats of an Excel 97–2003 (BIFF8) worksheet: CONDFMT with its CF records, what Excel 2007 adds to
// those in CFEX records, and the CONDFMT12 / CF12 records for what the older ones can't say (scales, data bars, icon
// sets, ranks). They become the rules XlsbReader reads from the same workbook saved as XLSB. A rule that can't be read
// whole is kept as ConditionalFormat.Unread, so the printer names it as left out.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Filee.Engines.Office.Sheets;

/// <param name="colors">The workbook's palette and theme.</param>
/// <param name="name">The workbook's defined name by its number (from 1); null when there is none.</param>
/// <param name="format">A number format code by its id.</param>
internal sealed class BiffConditionalFormats(XlsColors colors, Func<int, string?> format, Func<uint, string?>? name = null)
{
    private const int CondFmt = 0x01B0;
    private const int Cf = 0x01B1;
    private const int CondFmt12 = 0x0879;
    private const int Cf12 = 0x087A;
    private const int CfEx = 0x087B;

    /// <summary>Whether <see cref="Read"/> has a use for a record.</summary>
    public static bool Takes(int id) => id is CondFmt or Cf or CondFmt12 or Cf12 or CfEx;

    /// <summary>The conditional formats among the records of a worksheet's substream.</summary>
    public List<ConditionalFormat> Read(IEnumerable<(int Id, byte[] Data)> records)
    {
        var rules = new List<ConditionalFormat>();
        List<CellRange> ranges = [];
        // Where the rules of each CONDFMT are in the list, by its number: CFEX records come after all of them.
        var numbered = new Dictionary<int, (List<CellRange> Ranges, List<int> Rules)>();
        List<int> own = [];
        List<CellRange>? extends = null;
        foreach (var (id, data) in records)
        {
            switch (id)
            {
                case CondFmt:
                    ranges = Ranges(data, out var number);
                    own = [];
                    numbered[number] = (ranges, own);
                    break;
                case CondFmt12:
                    ranges = data.Length > 12 ? Ranges(data.AsSpan(12), out _) : []; // after an FrtRefHeaderU
                    break;
                case Cf when ranges.Count > 0:
                    own.Add(rules.Count);
                    rules.Add(Whole(ranges, rules.Count + 1, data, Rule));
                    break;
                case CfEx when data.Length >= 18:
                    var (is12, at) = (BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12)) != 0, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(16)));
                    extends = null;
                    if (!numbered.TryGetValue(at, out var known))
                        break;
                    // The CF12 record that follows is one more rule of those ranges; otherwise the rest is about one they have.
                    if (is12)
                        extends = known.Ranges;
                    else if (data.Length >= 20 && BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(18)) is var index && index < known.Rules.Count)
                        rules[known.Rules[index]] = Whole(rules[known.Rules[index]], data, Extended);
                    break;
                case Cf12 when (extends ?? ranges) is { Count: > 0 } cells:
                    rules.Add(Whole(cells, rules.Count + 1, data, Rule12));
                    extends = null;
                    break;
            }
        }
        return rules;
    }

    private delegate ConditionalFormat Reader(ConditionalFormat rule, ref BiffFields fields);

    private static ConditionalFormat Whole(List<CellRange> ranges, int priority, byte[] data, Reader read) =>
        Whole(new ConditionalFormat(ranges, ConditionalFormat.Unread, priority), data, read);

    /// <summary>The rule as <paramref name="read"/> reads it; unread when its record ends too early.</summary>
    private static ConditionalFormat Whole(ConditionalFormat rule, byte[] data, Reader read)
    {
        var fields = new BiffFields(data);
        var result = read(rule, ref fields);
        return fields.Short ? rule with { Type = ConditionalFormat.Unread } : result;
    }

    /// <summary>A CondFmtStructure's ranges and number: ccf, a flag and the number, the bounds, then an SqRefU.</summary>
    private static List<CellRange> Ranges(ReadOnlySpan<byte> data, out int number)
    {
        var ranges = new List<CellRange>();
        number = -1;
        if (data.Length < 14)
            return ranges;
        number = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]) >> 1;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
        for (var at = 14; ranges.Count < count && at + 8 <= data.Length; at += 8)
        {
            var (top, bottom) = (BinaryPrimitives.ReadUInt16LittleEndian(data[at..]), BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 2)..]));
            var (left, right) = (BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 4)..]), BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 6)..]));
            ranges.Add(new CellRange(Math.Min(top, bottom), Math.Min(left, right), Math.Max(top, bottom), Math.Max(left, right)));
        }
        return ranges;
    }

    // ───────────────────────── Rules ─────────────────────────

    /// <summary>A CF record: a comparison or a formula, and the look.</summary>
    private ConditionalFormat Rule(ConditionalFormat rule, ref BiffFields fields)
    {
        var (type, op) = (fields.U8(), fields.U8());
        var (first, second) = (fields.U16(), fields.U16());
        var style = Differential(ref fields);
        // Excel 2003 stops at the first condition that holds; later ones say so in a CFEX record when they don't.
        return Conditions(rule with { Style = style, StopIfTrue = true }, type, 1, op, 0, fields.Bytes(first), fields.Bytes(second));
    }

    /// <summary>A CFEX record's CFExNonCF12: the priority, what the rule was made from, and the look with later colours.</summary>
    private ConditionalFormat Extended(ConditionalFormat rule, ref BiffFields fields)
    {
        fields.Skip(12 + 4 + 2 + 2 + 1); // FrtRefHeaderU, fIsCF12, nID, icf, cp
        var template = fields.U8();
        var priority = fields.U16();
        var flags = fields.U8();
        if (fields.U8() != 0)
            rule = rule with { Style = Differential12(ref fields) };
        fields.U8(); // cbTemplateParm
        rule = rule with { Priority = priority, StopIfTrue = (flags & 0x02) != 0 };
        return rule.Type == "expression" ? Templated(rule, 2, template, fields.Bytes(16)) : rule;
    }

    /// <summary>A CF12 record.</summary>
    private ConditionalFormat Rule12(ConditionalFormat rule, ref BiffFields fields)
    {
        fields.Skip(12); // FrtRefHeaderU
        var (type, op) = (fields.U8(), fields.U8());
        var (first, second) = (fields.U16(), fields.U16());
        var style = Differential12(ref fields);
        var one = fields.Bytes(first);
        var two = fields.Bytes(second);
        fields.Skip(fields.U16()); // fmlaActive: only the sheet on the screen has it
        var flags = fields.U8();
        rule = rule with { Style = style, Priority = fields.U16(), StopIfTrue = (flags & 0x02) != 0 };
        var template = fields.U16();
        fields.U8(); // cbTemplateParm
        var parameters = fields.Bytes(16);
        switch (type)
        {
            case 1 or 2:
                return Conditions(rule, type, template, op, parameters.Length > 1 ? BinaryPrimitives.ReadUInt16LittleEndian(parameters) : 0, one, two) is { Type: not ConditionalFormat.Unread } read
                    ? Templated(read, type, template, parameters) : rule;
            case 3:
                return Scale(rule, ref fields);
            case 4:
                return Bar(rule, ref fields);
            case 5:
                return Templated(rule, type, template, parameters);
            case 6:
                return Icons(rule, ref fields);
            default:
                return rule;
        }
    }

    private ConditionalFormat Conditions(ConditionalFormat rule, int type, int template, int op, int parameter, ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        var formulas = new List<string?>();
        foreach (var rgce in new[] { first.ToArray(), second.ToArray() })
        {
            if (rgce.Length > 0)
                formulas.Add(Formula(rgce, rule.Base));
        }
        var name = XlsbReader.RuleName((uint)type, (uint)template, (uint)parameter);
        if (name is null || type is not (1 or 2) || name is "cellIs" or "expression" && (formulas.Count == 0 || formulas.Contains(null)))
            return rule with { Type = ConditionalFormat.Unread };
        return rule with
        {
            Type = name,
            Operator = type == 1 && op < XlsbReader.CellOperators.Length ? XlsbReader.CellOperators[op] : null,
            Formulas = [.. formulas.OfType<string>()],
        };
    }

    /// <summary>The rule as the template it was made from: days, averages, ranks, duplicates and so on aren't formulas then.</summary>
    private static ConditionalFormat Templated(ConditionalFormat rule, uint type, int template, ReadOnlySpan<byte> parameters)
    {
        if (parameters.Length < 16)
            return rule;
        var number = BinaryPrimitives.ReadUInt16LittleEndian(parameters);
        // A text rule has its text in its formula only.
        if (type != 5 && (template == 8 || XlsbReader.RuleName(type, (uint)template, number) is null))
            return template == 8 ? rule with { Type = "expression" } : rule;
        return rule with
        {
            Type = XlsbReader.RuleName(type, (uint)template, number)!,
            Period = template is >= 15 and <= 24 ? XlsbReader.TimePeriods[template - 15] : null,
            Rank = type == 5 ? Math.Min((int)BinaryPrimitives.ReadUInt16LittleEndian(parameters[1..]), 1000) : 10,
            Bottom = type == 5 && (parameters[0] & 0x01) == 0,
            Percent = type == 5 && (parameters[0] & 0x02) != 0,
            AboveAverage = template is not (26 or 30),
            EqualAverage = template is 29 or 30,
            StdDev = template is 25 or 26 ? Math.Min((int)number, 3) : 0,
        };
    }

    /// <summary>A formula as SpreadsheetML would write it; null for what <see cref="FormulaTokens"/> doesn't put into words. Rules can't point to other sheets here, but names can.</summary>
    private string? Formula(byte[] rgce, (int Row, int Column) origin) => new FormulaTokens(true, origin, null, name).Text(rgce);

    // ───────────────────────── Scales, bars, icons ─────────────────────────

    /// <summary>A CFVO: the kind, a formula, and a number when there is no formula.</summary>
    private Threshold Threshold(ConditionalFormat rule, ref BiffFields fields)
    {
        var kind = fields.U8();
        var rgce = fields.Bytes(fields.U16());
        double number = 0;
        string? formula = null;
        if (kind is not (2 or 3))
        {
            if (rgce.Length == 0)
                number = fields.F64();
            // A constant is a value like any other.
            else if ((formula = Formula(rgce.ToArray(), rule.Base) ?? "") is { Length: > 0 } text && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var constant))
                (number, formula) = (constant, null);
        }
        return new Threshold(kind switch { 2 => "min", 3 => "max", 4 => "percent", 5 => "percentile", 7 => "formula", _ => "num" }, double.IsFinite(number) ? number : 0) { Formula = formula };
    }

    private ConditionalFormat Scale(ConditionalFormat rule, ref BiffFields fields)
    {
        fields.Skip(3); // unused, reserved1
        var (points, stops) = (fields.U8(), fields.U8());
        fields.U8(); // fClamp, fBackground
        if (points is not (2 or 3) || points != stops)
            return rule;
        var thresholds = new List<Threshold>();
        for (var i = 0; i < points; i++)
        {
            thresholds.Add(Threshold(rule, ref fields));
            fields.F64(); // numDomain
        }
        var scale = new List<ScalePoint>();
        foreach (var threshold in thresholds)
        {
            fields.F64(); // numGrad
            scale.Add(new ScalePoint(threshold.Type, threshold.Value, CfColor(ref fields) ?? "#FFFFFF") { Formula = threshold.Formula });
        }
        return rule with { Type = "colorScale", Scale = scale };
    }

    private ConditionalFormat Bar(ConditionalFormat rule, ref BiffFields fields)
    {
        fields.Skip(3); // unused, reserved1
        var flags = fields.U8();
        var (shortest, longest) = (fields.U8(), fields.U8());
        var fill = CfColor(ref fields);
        var (low, high) = (Threshold(rule, ref fields), Threshold(rule, ref fields));
        return fill is null ? rule : rule with
        {
            Type = "dataBar",
            Bar = new DataBar(low, high, fill)
            {
                MinLength = Math.Min(shortest, (byte)100),
                MaxLength = Math.Min(longest, (byte)100),
                RightToLeft = (flags & 0x01) != 0 ? true : null,
                ShowValue = (flags & 0x02) != 0,
            },
        };
    }

    private ConditionalFormat Icons(ConditionalFormat rule, ref BiffFields fields)
    {
        fields.Skip(3); // unused, reserved1
        var (count, set, flags) = (fields.U8(), fields.U8(), fields.U8());
        if (count is < 3 or > 5 || set >= XlsbReader.IconSetNames.Length)
            return rule;
        var thresholds = new List<Threshold>();
        for (var i = 0; i < count; i++)
        {
            var threshold = Threshold(rule, ref fields);
            thresholds.Add(threshold with { OrEqual = fields.U8() != 0 });
            fields.Skip(4);
        }
        return rule with { Type = "iconSet", Icons = new IconSet(XlsbReader.IconSetNames[set], thresholds) { ShowValue = (flags & 0x01) == 0, Reverse = (flags & 0x04) != 0 } };
    }

    // ───────────────────────── Looks ─────────────────────────

    /// <summary>A DXFN12: a DXFN and the colours it can't hold.</summary>
    private DifferentialStyle? Differential12(ref BiffFields fields)
    {
        var size = fields.U32();
        if (size == 0)
        {
            fields.U16();
            return null;
        }
        var own = new BiffFields(fields.Bytes((int)Math.Min(size, int.MaxValue)));
        var style = Differential(ref own);
        if (own.Left < 8)
            return style;
        own.Skip(6);
        for (var count = own.U16(); count > 0 && own.Left >= 4; count--)
        {
            var (type, length) = (own.U16(), own.U16());
            var data = new BiffFields(own.Bytes(Math.Max(length - 4, 0)));
            switch (type)
            {
                // The foreground of a fill that isn't a pattern doesn't show.
                case 4 when style.Fill is null:
                case 5:
                    style = style with { Fill = colors.FullColor(ref data) ?? style.Fill };
                    break;
                case 6:
                    style = colors.Gradient(style, ref data);
                    break;
                case 7:
                    style = style with { Top = colors.Colored(style.Top, ref data) };
                    break;
                case 8:
                    style = style with { Bottom = colors.Colored(style.Bottom, ref data) };
                    break;
                case 9:
                    style = style with { Left = colors.Colored(style.Left, ref data) };
                    break;
                case 10:
                    style = style with { Right = colors.Colored(style.Right, ref data) };
                    break;
                case 13:
                    style = style with { Color = colors.FullColor(ref data) ?? style.Color };
                    break;
            }
        }
        return style;
    }

    /// <summary>A DXFN: which properties it has, then those.</summary>
    private DifferentialStyle Differential(ref BiffFields fields)
    {
        var flags = fields.U32();
        var more = fields.U16();
        bool Has(int bit) => (flags >> bit & 1) != 0;
        var style = new DifferentialStyle();
        if (Has(25)) // number format
        {
            if ((more & 0x01) != 0)
            {
                var own = new BiffFields(fields.Bytes(Math.Max(fields.U16() - 2, 0)));
                var length = own.U16();
                var wide = (own.U8() & 0x01) != 0;
                style = style with { NumberFormat = (wide ? Encoding.Unicode : Encoding.Latin1).GetString(own.Bytes(length * (wide ? 2 : 1))) };
            }
            else
            {
                fields.U8();
                style = style with { NumberFormat = format(fields.U8()) };
            }
            if (Has(19) || style.NumberFormat is { Length: 0 })
                style = style with { NumberFormat = null };
        }
        if (Has(26)) // font
        {
            var font = new BiffFields(fields.Bytes(118));
            font.Skip(64 + 4); // the font's name, its height
            var attributes = font.U32();
            var weight = font.U16();
            font.U16(); // sub- and superscript
            var underline = font.U8();
            font.Skip(3);
            var icv = font.I32();
            font.U32();
            var ignored = font.U32();
            font.U32();
            var (noUnderline, noWeight) = (font.U32() != 0, font.U32() != 0);
            style = style with
            {
                Bold = noWeight || weight is 0 or 0xFFFF ? null : weight >= 600,
                Italic = (ignored & 0x02) != 0 ? null : (attributes & 0x02) != 0,
                Strike = (ignored & 0x80) != 0 ? null : (attributes & 0x80) != 0,
                Underline = noUnderline || underline == 0xFF ? null : underline != 0,
                Color = icv is >= 0 and < 64 ? colors.Palette(icv) : null,
            };
        }
        if (Has(27)) // alignment, which Excel's rules can't change
            fields.Skip(8);
        if (Has(28)) // borders
        {
            var (sides, ends) = (fields.U32(), fields.U32());
            CellBorder? Side(int ninch, uint line, uint icv) => Has(ninch) || (line & 0xF) is 0 or > 13 ? null : new CellBorder(XlsLayout.BorderStyles[line & 0xF], colors.Palette((int)(icv & 0x7F)));
            style = style with
            {
                Left = Side(10, sides, sides >> 16),
                Right = Side(11, sides >> 4, sides >> 23),
                Top = Side(12, sides >> 8, ends),
                Bottom = Side(13, sides >> 12, ends >> 7),
            };
        }
        if (Has(29)) // fill: a differential one's colour is the background, the foreground only for patterns
        {
            var fill = fields.U32();
            var pattern = fill >> 10 & 0x3F;
            if (Has(16) || pattern != 0)
                style = style with { Fill = (Has(18) ? null : colors.Palette((int)(fill >> 23 & 0x7F))) ?? (Has(17) ? null : colors.Palette((int)(fill >> 16 & 0x7F))) };
        }
        if (Has(30)) // protection
            fields.Skip(2);
        return style;
    }

    /// <summary>A CFColor: the kind, the value, the tint.</summary>
    private string? CfColor(ref BiffFields fields)
    {
        var (type, value) = (fields.U32(), fields.U32());
        return colors.Color(type, value, fields.F64());
    }
}
