// Cell, title and footnote values of the SPSS light binary format: numbers with SPSS formats, strings,
// variable and value labels, and the localized template strings that combine them.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Spv;

/// <summary>How numeric values and labels are printed in one table.</summary>
internal sealed class SpvFormatting
{
    public Encoding Encoding { get; init; } = Encoding.UTF8;
    public char Decimal { get; init; } = '.';
    public char Grouping { get; init; } = ',';
    public double Small { get; init; } = 0.0001;
    public string Missing { get; init; } = ".";
    public int ShowVariables { get; init; }
    public int ShowValues { get; init; }

    public string FormatNumber(double value, int code) =>
        SpvNumberFormatter.Format(value, code, this);
}

/// <summary>One value in a light detail member.</summary>
internal sealed class SpvValue
{
    private enum KindType
    {
        Number,
        NumberWithLabel,
        Text,
        TextWithLabel,
        Variable,
        TextFixed,
        Template,
    }

    private KindType _kind;
    private SpvText _text;
    private SpvText _extraText;
    private SpvText _variableName;
    private SpvText _variableLabel;
    private SpvText _valueLabel;
    private SpvText _template;
    private double _number;
    private int _format;
    private int _show;
    private List<SpvValue[]>? _arguments;

    public IReadOnlyList<int> FootnoteRefs { get; private set; } = [];

    public IReadOnlyList<SpvText> Subscripts { get; private set; } = [];

    public bool Hidden { get; private set; }

    /// <summary>True for numeric and numeric-with-label values (right aligned in tables).</summary>
    public bool IsNumeric => _kind is KindType.Number or KindType.NumberWithLabel;

    /// <summary>Parses a Value from a light detail member.</summary>
    public static SpvValue Read(SpvBinary r, int version, int depth = 0)
    {
        if (depth > 16)
            throw SpvBinary.Refused("values nested too deeply");
        SkipOptionalZeros(r);
        var tag = r.Byte();
        var value = new SpvValue();
        switch (tag)
        {
            case 1:
                value.ReadModifiers(r, version);
                value._kind = KindType.Number;
                value._format = r.Int32();
                value._number = r.Double();
                break;
            case 2:
                value.ReadModifiers(r, version);
                value._kind = KindType.NumberWithLabel;
                value._format = r.Int32();
                value._number = r.Double();
                value._variableName = r.Text();
                value._valueLabel = r.Text();
                value._show = r.Byte();
                break;
            case 3:
                value._text = r.Text();
                value.ReadModifiers(r, version);
                value._kind = KindType.Text;
                value._template = r.Text();
                value._extraText = r.Text();
                r.Byte();
                break;
            case 4:
                value.ReadModifiers(r, version);
                value._kind = KindType.TextWithLabel;
                value._format = r.Int32();
                value._valueLabel = r.Text();
                value._variableName = r.Text();
                value._show = r.Byte();
                value._text = r.Text();
                break;
            case 5:
                value.ReadModifiers(r, version);
                value._kind = KindType.Variable;
                value._variableName = r.Text();
                value._variableLabel = r.Text();
                value._show = r.Byte();
                break;
            case 6:
                value._text = r.Text();
                value.ReadModifiers(r, version);
                value._kind = KindType.TextFixed;
                value._template = r.Text();
                value._extraText = r.Text();
                break;
            default:
                r.Position--;
                SkipOptionalZeros(r);
                value.ReadModifiers(r, version);
                value._kind = KindType.Template;
                value._template = r.Text();
                var argCount = r.Int32();
                if (argCount < 0 || argCount > r.Remaining / 4)
                    throw SpvBinary.Refused($"invalid template argument count {argCount}");
                value._arguments = new List<SpvValue[]>(argCount);
                for (var i = 0; i < argCount; i++)
                {
                    var count = r.Int32();
                    if (count < 0 || count > r.Remaining / 4)
                        throw SpvBinary.Refused($"invalid template argument size {count}");
                    if (count > 0)
                        r.Int32(); // i0 separator before a list of values
                    var countValues = count == 0 ? 1 : count;
                    var list = new SpvValue[countValues];
                    for (var j = 0; j < countValues; j++)
                        list[j] = Read(r, version, depth + 1);
                    value._arguments.Add(list);
                }
                break;
        }
        return value;
    }

    private static void SkipOptionalZeros(SpvBinary r)
    {
        for (var i = 0; i < 4 && !r.AtEnd && r.PeekByte() == 0; i++)
            r.Position++;
    }

    private void ReadModifiers(SpvBinary r, int version)
    {
        var tag = r.Byte();
        if (tag == 0x58)
            return;
        if (tag != 0x31)
            throw SpvBinary.Refused($"unknown value modifier 0x{tag:x2} at offset {r.Position - 1}");
        var refCount = r.Count("footnote reference", 100_000);
        var refs = new int[refCount];
        for (var i = 0; i < refCount; i++)
            refs[i] = r.Int16();
        var subscriptCount = r.Count("subscript", 100_000);
        var subs = new SpvText[subscriptCount];
        for (var i = 0; i < subscriptCount; i++)
            subs[i] = r.Text();
        if (version == 1)
        {
            r.Expect(0, "version 1 value modifier");
            r.Int32();
            if (!r.AtEnd && r.PeekByte() == 0)
                r.Position++;
            if (!r.AtEnd && r.PeekByte() == 0)
                r.Position++;
            r.Int32();
            if (!r.AtEnd && r.PeekByte() == 0)
                r.Position++;
            if (!r.AtEnd && r.PeekByte() == 0)
                r.Position++;
        }
        else
        {
            var styles = r.Int32();
            if (styles < 0 || styles > r.Remaining)
                throw SpvBinary.Truncated();
            r.Skip(styles);
        }
        FootnoteRefs = refs;
        Subscripts = subs;
    }

    /// <summary>The value as plain text, using the table's format and labels.</summary>
    public string Render(SpvFormatting formatting)
    {
        switch (_kind)
        {
            case KindType.Number:
                return formatting.FormatNumber(_number, _format);
            case KindType.NumberWithLabel:
                {
                    var label = _valueLabel.Decode(formatting.Encoding);
                    var number = formatting.FormatNumber(_number, _format);
                    var mode = _show != 0 ? _show : formatting.ShowValues;
                    return mode switch
                    {
                        2 when label.Length > 0 => label,
                        3 when label.Length > 0 => $"{number} {label}",
                        _ => number,
                    };
                }
            case KindType.Text:
                {
                    var local = _text.Decode(formatting.Encoding);
                    if (local.Length > 0)
                        return local;
                    return _extraText.Decode(formatting.Encoding);
                }
            case KindType.TextWithLabel:
                {
                    var text = _text.Decode(formatting.Encoding);
                    var label = _valueLabel.Decode(formatting.Encoding);
                    var mode = _show != 0 ? _show : formatting.ShowValues;
                    return mode switch
                    {
                        2 when label.Length > 0 => label,
                        3 when label.Length > 0 => $"{text} {label}",
                        _ => text,
                    };
                }
            case KindType.Variable:
                {
                    var name = _variableName.Decode(formatting.Encoding);
                    var label = _variableLabel.Decode(formatting.Encoding);
                    var mode = _show != 0 ? _show : formatting.ShowVariables;
                    return mode switch
                    {
                        2 when label.Length > 0 => label,
                        3 when label.Length > 0 => $"{name} {label}",
                        _ => name,
                    };
                }
            case KindType.TextFixed:
                {
                    var local = _text.Decode(formatting.Encoding);
                    return local.Length > 0 ? local : _extraText.Decode(formatting.Encoding);
                }
            case KindType.Template:
                return RenderTemplate(formatting);
            default:
                return "";
        }
    }

    private string RenderTemplate(SpvFormatting formatting)
    {
        var template = _template.Decode(formatting.Encoding);
        var args = _arguments ?? [];
        return ExpandTemplate(template, args, formatting);
    }

    /// <summary>Expands an SPSS template string with its arguments (see the SPV format description).</summary>
    private static string ExpandTemplate(string template, List<SpvValue[]> args, SpvFormatting formatting)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < template.Length; i++)
        {
            var ch = template[i];
            if (ch == '\\' && i + 1 < template.Length)
            {
                i++;
                sb.Append(template[i] == 'n' ? '\n' : template[i]);
                continue;
            }
            if (ch == '^' && TryNumber(template, i + 1, out var number, out var end))
            {
                if (number >= 1 && number <= args.Count)
                {
                    var values = args[number - 1];
                    sb.Append(string.Join(" ", values.Select(v => v.Render(formatting))));
                }
                i = end - 1;
                continue;
            }
            if (ch == '[')
            {
                var close = FindCloseBracket(template, i + 1);
                if (close > i && close + 1 < template.Length && TryNumber(template, close + 1, out var argNumber, out var after))
                {
                    var content = template[(i + 1)..close];
                    if (argNumber >= 1 && argNumber <= args.Count)
                        ExpandList(sb, content, args[argNumber - 1], formatting);
                    i = after - 1;
                    continue;
                }
            }
            sb.Append(ch);
        }
        return sb.ToString();
    }

    private static void ExpandList(StringBuilder sb, string content, SpvValue[] values, SpvFormatting formatting)
    {
        string first;
        string? later = null;
        if (content.StartsWith(':') && content.EndsWith(':') && content.Length >= 2)
        {
            first = content[1..^1];
        }
        else
        {
            var colon = content.IndexOf(':');
            if (colon >= 0 && content.EndsWith(':'))
            {
                first = content[..colon];
                later = content[(colon + 1)..^1];
            }
            else
            {
                first = content;
            }
        }
        var size = Math.Max(1, GroupSize(first, later));
        var position = 0;
        var firstGroup = true;
        while (position < values.Length)
        {
            var take = Math.Min(size, values.Length - position);
            var group = new string[take];
            for (var j = 0; j < take; j++)
                group[j] = values[position + j].Render(formatting);
            if (firstGroup || later is null)
                AppendPart(sb, first, group);
            else
                AppendPart(sb, later, group);
            firstGroup = false;
            position += size;
        }
    }

    private static int GroupSize(string first, string? later)
    {
        var max = 1;
        max = Math.Max(max, MaxReference(first));
        if (later is not null)
            max = Math.Max(max, MaxReference(later));
        return max;
    }

    private static int MaxReference(string part)
    {
        var max = 0;
        for (var i = 0; i < part.Length - 1; i++)
        {
            if ((part[i] == '%' || part[i] == '^') && TryNumber(part, i + 1, out var n, out _))
                max = Math.Max(max, n);
        }
        return max;
    }

    private static void AppendPart(StringBuilder sb, string part, string[] group)
    {
        for (var i = 0; i < part.Length; i++)
        {
            var ch = part[i];
            if (ch == '\\' && i + 1 < part.Length)
            {
                i++;
                sb.Append(part[i] == 'n' ? '\n' : part[i]);
                continue;
            }
            if ((ch == '%' || ch == '^') && TryNumber(part, i + 1, out var number, out var end))
            {
                if (number >= 1 && number <= group.Length)
                    sb.Append(group[number - 1]);
                i = end - 1;
                continue;
            }
            sb.Append(ch);
        }
    }

    private static int FindCloseBracket(string template, int start)
    {
        for (var i = start; i < template.Length; i++)
        {
            if (template[i] == ']')
                return i;
        }
        return -1;
    }

    private static bool TryNumber(string text, int start, out int number, out int end)
    {
        end = start;
        var value = 0;
        while (end < text.Length && char.IsAsciiDigit(text[end]))
        {
            value = value * 10 + (text[end] - '0');
            if (value > 100_000)
                break;
            end++;
        }
        number = value;
        return end > start;
    }
}

/// <summary>SPSS numeric output formats (F, COMMA, DOLLAR, PCT, E, dates and times).</summary>
internal static class SpvNumberFormatter
{
    private static readonly DateTime Epoch = new(1582, 10, 14, 0, 0, 0, DateTimeKind.Unspecified);

    public static string Format(double value, int code, SpvFormatting formatting)
    {
        if (double.IsNaN(value) || value == -double.MaxValue)
            return formatting.Missing;

        var type = (code >> 16) & 0xFF;
        var width = (code >> 8) & 0xFF;
        var decimals = Math.Clamp(code & 0xFF, 0, 12);
        _ = width;

        switch (type)
        {
            case 1: // A numeric-looking string format
            case 2:
                return Fixed(value, decimals, formatting, grouping: false);
            case 5: // F
            case 15: // Z
            case 16: // N
            case 32: // DOT
                return Fixed(value, decimals, formatting, grouping: false);
            case 3: // COMMA
                return Fixed(value, decimals, formatting, grouping: true);
            case 4: // DOLLAR
                return "$" + Fixed(value, decimals, formatting, grouping: true);
            case 33: // CCA
            case 34: // CCB
            case 35: // CCC
            case 36: // CCD
            case 37: // CCE
                return Fixed(value, decimals, formatting, grouping: true);
            case 31: // PCT
                return Fixed(value, decimals, formatting, grouping: false) + "%";
            case 17: // E
                return Scientific(value, decimals, formatting);
            case 40: // F with a small-number scientific notation threshold
                if (value != 0 && Math.Abs(value) < formatting.Small)
                    return Scientific(value, decimals, formatting);
                return Fixed(value, decimals, formatting, grouping: false);
            case 22: // DATETIME
            case 20: // DATE
            case 23: // ADATE
            case 24: // JDATE
            case 38: // EDATE
            case 39: // SDATE
                return FormatDate(value, type);
            case 21: // TIME
            case 25: // DTIME
                return FormatTime(value, type, decimals);
            default:
                return Fixed(value, decimals, formatting, grouping: false);
        }
    }

    private static string Fixed(double value, int decimals, SpvFormatting formatting, bool grouping)
    {
        var format = grouping && formatting.Grouping != '\0'
            ? "N" + decimals.ToString(CultureInfo.InvariantCulture)
            : "F" + decimals.ToString(CultureInfo.InvariantCulture);
        var text = value.ToString(format, CultureInfo.InvariantCulture);
        if (grouping && formatting.Grouping != ',' && formatting.Grouping != '\0')
            text = text.Replace(",", formatting.Grouping.ToString(), StringComparison.Ordinal);
        if (formatting.Decimal != '.')
            text = text.Replace('.', formatting.Decimal);
        return text;
    }

    private static string Scientific(double value, int decimals, SpvFormatting formatting)
    {
        var text = value.ToString("0." + new string('0', decimals) + "E+00", CultureInfo.InvariantCulture);
        if (formatting.Decimal != '.')
            text = text.Replace('.', formatting.Decimal);
        return text;
    }

    private static string FormatDate(double value, int type)
    {
        if (!TryDate(value, out var date))
            return Fixed(value, 0, new SpvFormatting(), grouping: false);
        return type switch
        {
            20 => date.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture),
            23 => date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture),
            24 => date.DayOfYear.ToString(CultureInfo.InvariantCulture),
            38 => date.ToString("MM/dd/yy", CultureInfo.InvariantCulture),
            39 => date.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture),
            _ => date.ToString("dd-MMM-yyyy HH:mm:ss", CultureInfo.InvariantCulture),
        };
    }

    private static string FormatTime(double value, int type, int decimals)
    {
        if (type == 21)
        {
            var clock = TimeSpan.FromSeconds(Math.Clamp(value, 0, 86_399.999));
            return $"{(int)clock.TotalHours:00}:{clock.Minutes:00}:{clock.Seconds:00}";
        }
        var negative = value < 0;
        var digits = Math.Clamp(decimals, 0, 9);
        var scale = 1L;
        for (var i = 0; i < digits; i++)
            scale *= 10;
        var totalUnits = Math.Round(Math.Abs(value) * scale, MidpointRounding.AwayFromZero);
        var unitsPerDay = 86_400.0 * scale;
        var days = (long)(totalUnits / unitsPerDay);
        var restUnits = totalUnits - days * unitsPerDay;
        var wholeSeconds = (long)(restUnits / scale);
        var hours = wholeSeconds / 3600;
        var minutes = wholeSeconds / 60 % 60;
        var secs = wholeSeconds % 60;
        var fraction = "";
        if (digits > 0)
        {
            var part = (long)(restUnits - wholeSeconds * scale);
            fraction = "." + part.ToString("D" + digits, CultureInfo.InvariantCulture);
        }
        var text = (days > 0 ? days.ToString(CultureInfo.InvariantCulture) + " " : "") +
            $"{hours:00}:{minutes:00}:{secs:00}{fraction}";
        return negative ? "-" + text : text;
    }

    private static bool TryDate(double seconds, out DateTime date)
    {
        try
        {
            if (double.IsFinite(seconds) && seconds > -1e11 && seconds < 1e11)
            {
                date = Epoch.AddSeconds(seconds);
                return true;
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            // Falls through to the numeric representation.
        }
        date = default;
        return false;
    }
}
