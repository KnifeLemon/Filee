// Works out the formulas CellFormula reads, for the conditions of conditional formats: with Excel's rules for types
// (numbers sort before text and text before TRUE and FALSE, letters in either case are the same, an empty cell is 0 or
// no text) and its errors. The cells keep the values the file stores. TODAY and NOW are the moment the sheet is printed.
//
// What depends on more than the file says (text that Excel would read as a date in the user's language) or needs more
// work than one sheet may cost throws FormulaNotWorkedOutException: the rule is then left out as a whole.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Filee.Engines.Office.Sheets;

/// <summary>A formula can't be worked out the way Excel would; caught by ConditionalFormatting, which leaves its rule out.</summary>
internal sealed class FormulaNotWorkedOutException : Exception;

internal enum CellValueKind
{
    Blank,
    Number,
    Text,
    Boolean,
    Error,
}

/// <summary>A formula's value, or a cell's: a number (also for TRUE and FALSE, 1 and 0), or text (also an error's name).</summary>
internal readonly record struct CellValue(CellValueKind Kind, double Number, string? Text)
{
    public static readonly CellValue NotAvailable = Error("#N/A");
    public static readonly CellValue BadValue = Error("#VALUE!");
    public static readonly CellValue BadNumber = Error("#NUM!");
    public static readonly CellValue DividedByZero = Error("#DIV/0!");

    public static CellValue Of(double number) => double.IsFinite(number) ? new CellValue(CellValueKind.Number, number, null) : BadNumber;
    public static CellValue Of(string text) => new(CellValueKind.Text, 0, text);
    public static CellValue Of(bool value) => new(CellValueKind.Boolean, value ? 1 : 0, null);
    public static CellValue Error(string name) => new(CellValueKind.Error, 0, name);

    /// <summary>The value of a cell, a missing one too.</summary>
    public static CellValue Of(SheetCell? cell) => cell switch
    {
        null => default,
        { IsError: true } => Error(cell.Text),
        { Value: { } value } => cell.IsBoolean ? Of(value != 0) : Of(value),
        { Text.Length: > 0 } => Of(cell.Text),
        _ => default,
    };

    public bool IsError => Kind == CellValueKind.Error;

    /// <summary>Two numbers Excel calls equal: it compares about 15 digits.</summary>
    public static bool Same(double a, double b) => a == b || Math.Abs(a - b) <= Math.Max(Math.Abs(a), Math.Abs(b)) * 1e-15;

    /// <summary>Less than 0, 0 or more than 0 as this value sorts before, with or after another (neither an error).</summary>
    public int CompareTo(CellValue other)
    {
        // An empty cell takes the other one's type.
        if (Kind == CellValueKind.Blank)
            return other.Kind == CellValueKind.Blank ? 0 : (other.Kind == CellValueKind.Text ? Of("") : new CellValue(other.Kind, 0, null)).CompareTo(other);
        if (other.Kind == CellValueKind.Blank)
            return -other.CompareTo(this);
        if (Kind != other.Kind)
            return Kind.CompareTo(other.Kind);
        return Kind == CellValueKind.Text ? string.Compare(Text, other.Text, StringComparison.OrdinalIgnoreCase)
            : Same(Number, other.Number) ? 0 : Number.CompareTo(other.Number);
    }

    /// <summary>As text (&amp;, LEN, SEARCH): a number with up to 15 digits.</summary>
    public string AsText() => Kind switch
    {
        CellValueKind.Number => Math.Abs(Number) is 0 or (>= 1e-9 and < 1e20)
            ? ((decimal)Number).ToString("0.#############################", CultureInfo.InvariantCulture) : Number.ToString("G15", CultureInfo.InvariantCulture),
        CellValueKind.Boolean => Number != 0 ? "TRUE" : "FALSE",
        _ => Text ?? "",
    };
}

/// <param name="sheet">The sheet the formulas are on.</param>
/// <param name="others">The other sheets formulas can point to, by name.</param>
/// <param name="now">What TODAY and NOW give.</param>
internal sealed class CellFormulaEvaluator(Worksheet sheet, Lazy<SheetIndex> index, Func<string, Worksheet?> others, DateTime now, CancellationToken cancellationToken)
{
    /// <summary>
    /// What the formulas of one sheet may cost in all: a part worked out or a cell looked at counts one, and long text
    /// more (<see cref="TextWork"/>).
    /// </summary>
    private const long MaxWork = 60_000_000;

    /// <summary>What the formulas of one rule may cost, so that a dear one doesn't leave the rules after it nothing.</summary>
    private const long MaxRuleWork = 20_000_000;

    /// <summary>Values remembered at most, in <see cref="_sorted"/>, <see cref="_contents"/> and <see cref="_ordered"/> together.</summary>
    private const int MaxHeld = 3_000_000;

    /// <summary>Ranges whose figures or contents are remembered at most.</summary>
    private const int MaxRemembered = 100_000;

    private readonly Dictionary<Worksheet, SheetIndex> _indexes = [];
    private readonly Dictionary<(SheetIndex, CellRange), Figures> _figures = [];
    private readonly Dictionary<(SheetIndex, CellRange), double[]> _sorted = [];

    /// <summary>The contents of ranges looked through for a value more than once: where each value is (null after the first time).</summary>
    private readonly Dictionary<(SheetIndex, CellRange), Dictionary<string, int[]>?> _contents = [];

    /// <summary>The values of one kind in a row or column that is searched for the nearest one, with their places; null when they aren't in order.</summary>
    private readonly Dictionary<(SheetIndex, CellRange, CellValueKind, bool Descending), (int[] Places, CellValue[] Values)?> _ordered = [];
    private readonly double _now = NumberFormatter.ToSerial(now);
    private long _work;
    private long _ruleEnd = MaxRuleWork;
    private int _held;

    // ───────────────────────── What can be worked out ─────────────────────────

    /// <summary>Whether the formula can be worked out: its sheets are there, and ranges stand only where a function takes them.</summary>
    public bool Knows(FormulaNode node) => node switch
    {
        ReferenceNode reference => IsCell(reference) && Find(reference.Sheet) is not null,
        UnaryNode unary => Knows(unary.Operand),
        BinaryNode binary => Knows(binary.Left) && Knows(binary.Right),
        CallNode call => KnowsCall(call),
        _ => true,
    };

    private static bool IsCell(ReferenceNode reference) => reference.Single || reference.Top == reference.Bottom && reference.Left == reference.Right;

    private bool KnowsCall(CallNode call)
    {
        for (var i = 0; i < call.Arguments.Count; i++)
        {
            var argument = call.Arguments[i];
            var takes = call.Name switch
            {
                // INDEX gives them a cell, whose text they pass over: not the same as its value.
                "AND" or "OR" or "SUM" or "AVERAGE" or "MIN" or "MAX" or "COUNT" or "COUNTA" =>
                    argument is ReferenceNode || argument is not CallNode { Name: "INDEX" } && Knows(argument),
                "COUNTBLANK" => argument is ReferenceNode,
                "COUNTIF" or "COUNTIFS" when i % 2 == 0 => argument is ReferenceNode,
                "LARGE" or "SMALL" or "INDEX" when i == 0 => argument is ReferenceNode,
                "MATCH" or "VLOOKUP" or "HLOOKUP" when i == 1 => argument is ReferenceNode,
                "ROW" or "COLUMN" => argument is ReferenceNode reference && IsCell(reference),
                _ => Knows(argument),
            };
            if (!takes || argument is ReferenceNode other && Find(other.Sheet) is null)
                return false;
        }
        return call.Name != "COUNTIFS" || call.Arguments.Count % 2 == 0;
    }

    private Worksheet? Find(string? name) => name is null || name.Equals(sheet.Name, StringComparison.OrdinalIgnoreCase) ? sheet : others(name);

    /// <summary>The sheet a reference is to, with its cells: one <see cref="Knows"/> has found.</summary>
    private (Worksheet Sheet, SheetIndex Index) Sheet(ReferenceNode reference)
    {
        var at = Find(reference.Sheet) ?? throw new FormulaNotWorkedOutException();
        if (ReferenceEquals(at, sheet))
            return (sheet, index.Value);
        if (!_indexes.TryGetValue(at, out var cells))
            _indexes[at] = cells = new SheetIndex(at);
        return (at, cells);
    }

    // ───────────────────────── Values ─────────────────────────

    /// <summary>What is worked out from here on is for another rule.</summary>
    public void NextRule() => _ruleEnd = Math.Min(_work + MaxRuleWork, MaxWork);

    private void Charge(long work)
    {
        var before = _work;
        if ((_work += work) > _ruleEnd)
        {
            _work = Math.Min(_work, _ruleEnd);
            throw new FormulaNotWorkedOutException();
        }
        if (before >> 16 != _work >> 16)
            cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>What copying, comparing or looking through a text costs: Excel's longest one as much as 2,000 cells.</summary>
    private static int TextWork(CellValue value) => value.Text is { } text ? text.Length / 16 : 0;

    /// <summary>The formula's value for a cell.</summary>
    /// <exception cref="FormulaNotWorkedOutException">It can't be worked out for this cell.</exception>
    public CellValue Evaluate(FormulaNode node, int row, int column)
    {
        // Whatever takes the value as text goes through all of it, so its length is charged here, once for every part.
        var value = Part(node, row, column);
        Charge(1 + TextWork(value));
        return value;
    }

    private CellValue Part(FormulaNode node, int row, int column)
    {
        switch (node)
        {
            case NumberNode number:
                return CellValue.Of(number.Value);
            case TextNode text:
                return CellValue.Of(text.Value);
            case BooleanNode boolean:
                return CellValue.Of(boolean.Value);
            case ErrorNode error:
                return CellValue.Error(error.Value);
            case ReferenceNode reference:
                var place = reference.At(row, column);
                return Cell(Sheet(reference), place.Top, place.Left);
            case UnaryNode unary:
                var operand = Evaluate(unary.Operand, row, column);
                if (unary.Operator == '+')
                    return operand;
                return Number(operand, out var value) ?? CellValue.Of(unary.Operator == '%' ? value / 100 : -value);
            case BinaryNode binary:
                return Combine(binary.Operator, Evaluate(binary.Left, row, column), Evaluate(binary.Right, row, column));
            case CallNode call:
                return Call(call, row, column);
            default:
                return default; // an argument left empty
        }
    }

    /// <summary>Whether the formula's value counts as true for a rule: TRUE or a number other than 0.</summary>
    public bool Holds(FormulaNode node, int row, int column) =>
        Evaluate(node, row, column) is { Kind: CellValueKind.Boolean or CellValueKind.Number, Number: not 0 };

    private static CellValue Cell((Worksheet Sheet, SheetIndex Index) at, int row, int column)
    {
        var cell = at.Index.Get(row, column);
        if (cell?.Picture is not null)
            throw new FormulaNotWorkedOutException();
        var value = CellValue.Of(cell);
        // A formula that gives no text: not an empty cell.
        return value.Kind == CellValueKind.Blank && at.Sheet.EmptyTexts.Contains((row, column)) ? CellValue.Of("") : value;
    }

    private static CellValue Combine(string op, CellValue left, CellValue right)
    {
        if (left.IsError)
            return left;
        if (right.IsError)
            return right;
        switch (op)
        {
            case "&":
                var (a, b) = (left.AsText(), right.AsText());
                return a.Length + b.Length > MaxText ? CellValue.BadValue : CellValue.Of(a + b);
            case "=":
                return CellValue.Of(left.CompareTo(right) == 0);
            case "<>":
                return CellValue.Of(left.CompareTo(right) != 0);
            case "<":
                return CellValue.Of(left.CompareTo(right) < 0);
            case ">":
                return CellValue.Of(left.CompareTo(right) > 0);
            case "<=":
                return CellValue.Of(left.CompareTo(right) <= 0);
            case ">=":
                return CellValue.Of(left.CompareTo(right) >= 0);
        }
        if (Number(left, out var x) is { } wrongLeft)
            return wrongLeft;
        if (Number(right, out var y) is { } wrongRight)
            return wrongRight;
        switch (op)
        {
            case "+":
                return CellValue.Of(CellValue.Same(x, -y) ? 0 : x + y);
            case "-":
                return CellValue.Of(CellValue.Same(x, y) ? 0 : x - y);
            case "*":
                return CellValue.Of(x * y);
            case "/":
                return y == 0 ? CellValue.DividedByZero : CellValue.Of(x / y);
            default:
                return x == 0 && y <= 0 ? y == 0 ? CellValue.BadNumber : CellValue.DividedByZero : CellValue.Of(Math.Pow(x, y));
        }
    }

    /// <summary>Characters a text may have (Excel's limit).</summary>
    private const int MaxText = 32_767;

    /// <summary>The value as a number; the error it is or gives when it can't be one.</summary>
    private static CellValue? Number(CellValue value, out double number)
    {
        number = value.Number;
        if (value.IsError)
            return value;
        if (value.Kind != CellValueKind.Text)
            return null;
        if (Numeric(value.Text!) is { } parsed)
        {
            number = parsed;
            return null;
        }
        // "3/4" or "1,5" is a number or a date in some languages and none in others.
        return value.Text!.Any(char.IsDigit) ? throw new FormulaNotWorkedOutException() : CellValue.BadValue;
    }

    /// <summary>The number a text is in every language (digits, one point, an exponent), or null.</summary>
    private static double? Numeric(string text) =>
        double.TryParse(text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var number)
        && double.IsFinite(number) && text.Any(char.IsAsciiDigit) ? number : null;

    /// <summary>The value as a condition; the error it is or gives when it isn't one.</summary>
    private static CellValue? Condition(CellValue value, out bool holds)
    {
        holds = value.Number != 0;
        if (value.Kind != CellValueKind.Text)
            return value.IsError ? value : null;
        holds = value.Text!.Equals("TRUE", StringComparison.OrdinalIgnoreCase);
        return holds || value.Text.Equals("FALSE", StringComparison.OrdinalIgnoreCase) ? null : CellValue.BadValue;
    }

    // ───────────────────────── Functions ─────────────────────────

    private CellValue Call(CallNode call, int row, int column)
    {
        var arguments = call.Arguments;
        CellValue Argument(int i) => Evaluate(arguments[i], row, column);
        switch (call.Name)
        {
            case "TRUE":
                return CellValue.Of(true);
            case "FALSE":
                return CellValue.Of(false);
            case "TODAY":
                return CellValue.Of(Math.Floor(_now));
            case "NOW":
                return CellValue.Of(_now);
            case "IF":
                if (Condition(Argument(0), out var chosen) is { } wrong)
                    return wrong;
                return chosen ? Argument(1) : arguments.Count > 2 ? Argument(2) : CellValue.Of(false);
            case "IFERROR":
                return Argument(0) is { IsError: false } fine ? fine : Argument(1);
            case "AND" or "OR":
                return Logic(call, row, column);
            case "ISBLANK":
                return CellValue.Of(arguments[0] is ReferenceNode or CallNode { Name: "VLOOKUP" or "HLOOKUP" or "INDEX" } && Argument(0).Kind == CellValueKind.Blank);
            case "ISNUMBER":
                return CellValue.Of(Argument(0).Kind == CellValueKind.Number);
            case "ISTEXT":
                return CellValue.Of(Argument(0).Kind == CellValueKind.Text);
            case "ISNONTEXT":
                return CellValue.Of(Argument(0).Kind != CellValueKind.Text);
            case "ISLOGICAL":
                return CellValue.Of(Argument(0).Kind == CellValueKind.Boolean);
            case "ISERROR":
                return CellValue.Of(Argument(0).IsError);
            case "ISERR":
                return CellValue.Of(Argument(0) is { IsError: true, Text: not "#N/A" });
            case "ISNA":
                return CellValue.Of(Argument(0) is { IsError: true, Text: "#N/A" });
            case "ROW" or "COLUMN":
                var place = arguments.Count > 0 ? ((ReferenceNode)arguments[0]).At(row, column) : new CellRange(row, column, row, column);
                return CellValue.Of((call.Name == "ROW" ? place.Top : place.Left) + 1);
            case "SUM" or "AVERAGE" or "MIN" or "MAX" or "COUNT" or "COUNTA":
                return Aggregate(call, row, column);
            case "COUNTBLANK":
                var (blankSheet, blankRange) = Range(arguments[0], row, column);
                return CellValue.Of(Size(blankRange) - FiguresOf(blankSheet, blankRange).NotEmpty);
            case "LARGE" or "SMALL":
                return Ranked(call, row, column);
            case "COUNTIF" or "COUNTIFS":
                return CountIf(call, row, column);
            case "MATCH":
                return Match(call, row, column);
            case "VLOOKUP" or "HLOOKUP":
                return Lookup(call, row, column);
            case "INDEX":
                return Index(call, row, column);
        }
        // The rest works on plain values: the first error is the result.
        var values = new CellValue[arguments.Count];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = Argument(i);
            if (values[i].IsError)
                return values[i];
        }
        return call.Name switch
        {
            "NOT" => Condition(values[0], out var holds) ?? CellValue.Of(!holds),
            "LEN" or "LEFT" or "RIGHT" or "MID" or "SEARCH" or "FIND" or "UPPER" or "LOWER" or "TRIM" or "EXACT" => TextFunction(call.Name, values),
            _ => NumberFunction(call.Name, values),
        };
    }

    private CellValue Logic(CallNode call, int row, int column)
    {
        var and = call.Name == "AND";
        var result = and;
        var any = false;
        foreach (var argument in call.Arguments)
        {
            if (argument is ReferenceNode)
            {
                // Text and empty cells in ranges don't take part.
                var (at, range) = Range(argument, row, column);
                foreach (var (_, _, cell) in Cells(at.Index, range))
                {
                    var value = CellValue.Of(cell);
                    if (value.IsError)
                        return value;
                    if (value.Kind is CellValueKind.Text or CellValueKind.Blank)
                        continue;
                    any = true;
                    result = and ? result && value.Number != 0 : result || value.Number != 0;
                }
                continue;
            }
            if (Condition(Evaluate(argument, row, column), out var holds) is { } wrong)
                return wrong;
            any = true;
            result = and ? result && holds : result || holds;
        }
        return any ? CellValue.Of(result) : CellValue.BadValue;
    }

    private CellValue TextFunction(string name, CellValue[] values)
    {
        var text = values[0].AsText();
        var numbers = new double[values.Length];
        // The arguments that are numbers: how many characters, from which one.
        for (var i = name is "SEARCH" or "FIND" ? 2 : 1; i < values.Length && name != "EXACT"; i++)
        {
            if (Number(values[i], out numbers[i]) is { } wrong)
                return wrong;
            numbers[i] = Math.Truncate(numbers[i]);
        }
        switch (name)
        {
            case "LEN":
                return CellValue.Of(text.Length);
            case "UPPER":
                return CellValue.Of(text.ToUpperInvariant());
            case "LOWER":
                return CellValue.Of(text.ToLowerInvariant());
            case "TRIM":
                return CellValue.Of(string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
            case "EXACT":
                return CellValue.Of(string.Equals(text, values[1].AsText(), StringComparison.Ordinal));
            case "LEFT" or "RIGHT":
                var count = values.Length > 1 ? numbers[1] : 1;
                if (count < 0)
                    return CellValue.BadValue;
                var taken = (int)Math.Min(count, text.Length);
                return CellValue.Of(name == "LEFT" ? text[..taken] : text[^taken..]);
            case "MID":
                if (numbers[1] < 1 || numbers[2] < 0)
                    return CellValue.BadValue;
                var from = (int)Math.Min(numbers[1] - 1, text.Length);
                return CellValue.Of(text.Substring(from, (int)Math.Min(numbers[2], text.Length - from)));
            default:
                var within = values[1].AsText();
                var start = values.Length > 2 ? numbers[2] : 1;
                if (start < 1 || start > within.Length + 1)
                    return CellValue.BadValue;
                Charge(within.Length / 16);
                var found = name == "FIND" ? within.IndexOf(text, (int)start - 1, StringComparison.Ordinal) : Search(text, within, (int)start - 1);
                return found < 0 ? CellValue.BadValue : CellValue.Of(found + 1);
        }
    }

    private static CellValue NumberFunction(string name, CellValue[] values)
    {
        var numbers = new double[Math.Max(3, values.Length)];
        for (var i = 0; i < values.Length; i++)
        {
            if (Number(values[i], out numbers[i]) is { } wrong)
                return wrong;
        }
        var (x, y) = (numbers[0], numbers[1]);
        switch (name)
        {
            case "ABS":
                return CellValue.Of(Math.Abs(x));
            case "INT":
                return CellValue.Of(Math.Floor(x));
            case "ISEVEN" or "ISODD":
                return CellValue.Of(Math.Truncate(x) % 2 == 0 == (name == "ISEVEN"));
            case "MOD":
                return y == 0 ? CellValue.DividedByZero : CellValue.Of(x - y * Math.Floor(x / y));
            case "FLOOR":
                if (x == 0)
                    return CellValue.Of(0);
                if (y == 0)
                    return CellValue.DividedByZero;
                return x > 0 && y < 0 ? CellValue.BadNumber : CellValue.Of(Exact(x / y, Math.Floor) * y);
            case "ROUND" or "ROUNDUP" or "ROUNDDOWN":
                return Round(name, x, (int)Math.Clamp(Math.Truncate(y), -300, 300));
            case "DATE":
                return Date(Math.Truncate(x), Math.Truncate(y), Math.Truncate(numbers[2]));
            case "WEEKDAY":
                var type = values.Length > 1 ? Math.Truncate(y) : 1;
                if (x is < 0 or >= MaxSerial || type is not (1 or 2 or 3 or (>= 11 and <= 17)))
                    return CellValue.BadNumber;
                // Days since the week's first day; serial 1 is a Sunday for Excel.
                var first = type switch { 1 or 17 => 0, 2 or 3 or 11 => 1, _ => (int)type - 10 };
                var day = ((int)Math.Floor(x) + 6 - first + 7) % 7;
                return CellValue.Of(type == 3 ? day : day + 1);
        }
        if (x is < 0 or >= MaxSerial)
            return CellValue.BadNumber;
        // The day before 1 January 1900 is "0 January 1900".
        var date = Math.Floor(x) == 0 ? new DateTime(1900, 1, 1) : NumberFormatter.FromSerial(Math.Floor(x));
        switch (name)
        {
            case "YEAR":
                return CellValue.Of(date.Year);
            case "MONTH":
                return CellValue.Of(date.Month);
            case "DAY":
                return CellValue.Of(Math.Floor(x) == 0 ? 0 : date.Day);
            default: // EDATE, EOMONTH
                var months = Math.Truncate(y);
                if (Math.Abs(months) > 100_000)
                    return CellValue.BadNumber;
                var month = date.Year * 12 + date.Month - 1 + (int)months;
                if (month is < 1900 * 12 or >= 10_000 * 12)
                    return CellValue.BadNumber;
                var last = DateTime.DaysInMonth(month / 12, month % 12 + 1);
                return CellValue.Of(NumberFormatter.ToSerial(new DateTime(month / 12, month % 12 + 1, name == "EOMONTH" ? last : Math.Min(date.Day, last))));
        }
    }

    /// <summary>The serial after 31 December 9999, the last day Excel knows.</summary>
    private const double MaxSerial = 2_958_466;

    /// <summary>A day by year, month and day, where months and days past their end run on into the next.</summary>
    private static CellValue Date(double year, double month, double day)
    {
        if (year is < 0 or >= 10_000 || Math.Abs(month) > 200_000 || Math.Abs(day) > 4_000_000)
            return CellValue.BadNumber;
        if (year < 1900)
            year += 1900;
        var months = (int)(year * 12 + month - 1);
        if (months is < 1900 * 12 - 12_000 or >= 10_000 * 12)
            return CellValue.BadNumber;
        // From a month Excel's calendar holds, so only the days can reach before it.
        if (months < 1900 * 12)
            throw new FormulaNotWorkedOutException();
        var serial = NumberFormatter.ToSerial(new DateTime(months / 12, months % 12 + 1, 1)) + day - 1;
        return serial is < 0 or >= MaxSerial ? CellValue.BadNumber : CellValue.Of(serial);
    }

    /// <summary>A rounding of a number as it reads in 15 digits, so 0.3 / 0.1 counts as 3.</summary>
    private static double Exact(double x, Func<double, double> round) => Math.Abs(x) < 1e15 ? round((double)(decimal)x) : x;

    private static CellValue Round(string name, double x, int digits)
    {
        if (digits > 15)
            return CellValue.Of(x);
        var scale = Math.Pow(10, Math.Abs(digits));
        var scaled = digits >= 0 ? x * scale : x / scale;
        var rounded = Exact(Math.Abs(scaled), name switch
        {
            "ROUNDUP" => Math.Ceiling,
            "ROUNDDOWN" => Math.Floor,
            _ => v => Math.Floor(v + 0.5),
        }) * Math.Sign(scaled);
        return CellValue.Of(digits >= 0 ? rounded / scale : rounded * scale);
    }

    // ───────────────────────── Ranges ─────────────────────────

    /// <summary>What a range holds in all.</summary>
    private readonly record struct Figures(long Numbers, double Sum, double Min, double Max, long NotEmpty, CellValue? Error);

    private ((Worksheet Sheet, SheetIndex Index) At, CellRange Range) Range(FormulaNode argument, int row, int column)
    {
        var reference = (ReferenceNode)argument;
        return (Sheet(reference), reference.At(row, column));
    }

    private static long Size(CellRange range) => (long)(range.Bottom - range.Top + 1) * (range.Right - range.Left + 1);

    private IEnumerable<(int Row, int Column, SheetCell Cell)> Cells(SheetIndex at, CellRange range)
    {
        Charge(1 + at.RowsWithCells(range.Top, range.Bottom));
        foreach (var found in at.Cells(range.Top, range.Bottom, range.Left, range.Right))
        {
            Charge(1);
            yield return found;
        }
    }

    private Figures FiguresOf((Worksheet Sheet, SheetIndex Index) at, CellRange range)
    {
        if (_figures.TryGetValue((at.Index, range), out var known))
            return known;
        long numbers = 0, notEmpty = 0;
        double sum = 0, min = double.PositiveInfinity, max = double.NegativeInfinity;
        CellValue? error = null;
        foreach (var (_, _, cell) in Cells(at.Index, range))
        {
            var value = CellValue.Of(cell);
            if (value.Kind == CellValueKind.Blank)
                continue;
            notEmpty++;
            if (value.IsError)
                error ??= value;
            if (value.Kind != CellValueKind.Number)
                continue;
            numbers++;
            sum += value.Number;
            min = Math.Min(min, value.Number);
            max = Math.Max(max, value.Number);
        }
        var figures = new Figures(numbers, sum, min, max, notEmpty, error);
        if (_figures.Count < MaxRemembered)
            _figures[(at.Index, range)] = figures;
        return figures;
    }

    private CellValue Aggregate(CallNode call, int row, int column)
    {
        long numbers = 0, notEmpty = 0;
        double sum = 0, min = double.PositiveInfinity, max = double.NegativeInfinity;
        var counts = call.Name is "COUNT" or "COUNTA";
        foreach (var argument in call.Arguments)
        {
            if (argument is ReferenceNode)
            {
                var (at, range) = Range(argument, row, column);
                var figures = FiguresOf(at, range);
                if (figures.Error is { } error && !counts)
                    return error;
                notEmpty += figures.NotEmpty;
                if (call.Name == "COUNTA" && at.Sheet.EmptyTexts.Count > 0)
                {
                    Charge(at.Sheet.EmptyTexts.Count);
                    notEmpty += at.Sheet.EmptyTexts.Count(cell => range.Contains(cell.Row, cell.Column));
                }
                numbers += figures.Numbers;
                sum += figures.Sum;
                min = Math.Min(min, figures.Min);
                max = Math.Max(max, figures.Max);
                continue;
            }
            var value = Evaluate(argument, row, column);
            notEmpty++;
            if (counts && (value.IsError || value.Kind == CellValueKind.Text && call.Name == "COUNTA"))
                continue;
            if (Number(value, out var number) is { } wrong)
            {
                if (counts)
                    continue;
                return wrong;
            }
            numbers++;
            sum += number;
            min = Math.Min(min, number);
            max = Math.Max(max, number);
        }
        return call.Name switch
        {
            "COUNT" => CellValue.Of(numbers),
            "COUNTA" => CellValue.Of(notEmpty),
            "SUM" => CellValue.Of(sum),
            "AVERAGE" => numbers == 0 ? CellValue.DividedByZero : CellValue.Of(sum / numbers),
            _ => CellValue.Of(numbers == 0 ? 0 : call.Name == "MIN" ? min : max),
        };
    }

    private CellValue Ranked(CallNode call, int row, int column)
    {
        var (at, range) = Range(call.Arguments[0], row, column);
        if (Number(Evaluate(call.Arguments[1], row, column), out var rank) is { } wrong)
            return wrong;
        if (FiguresOf(at, range).Error is { } error)
            return error;
        if (!_sorted.TryGetValue((at.Index, range), out var sorted))
        {
            sorted = [.. Cells(at.Index, range).Select(c => CellValue.Of(c.Cell)).Where(v => v.Kind == CellValueKind.Number).Select(v => v.Number).Order()];
            Charge(sorted.Length);
            Hold(sorted.Length);
            _sorted[(at.Index, range)] = sorted;
        }
        rank = Math.Ceiling(rank);
        if (rank < 1 || rank > sorted.Length)
            return CellValue.BadNumber;
        return CellValue.Of(call.Name == "SMALL" ? sorted[(int)rank - 1] : sorted[^(int)rank]);
    }

    /// <summary>Makes room for values to remember: past the limit what was there is forgotten (and made again, for its price).</summary>
    private void Hold(int count)
    {
        if ((_held += count) <= MaxHeld)
            return;
        _sorted.Clear();
        _contents.Clear();
        _ordered.Clear();
        _held = count;
    }

    // ───────────────────────── Looking for values ─────────────────────────

    /// <summary>What COUNTIF counts: cells that compare so with a value.</summary>
    /// <param name="Blank">"=" and "": empty cells (and, for "", empty text); "&lt;&gt;" with them the others.</param>
    /// <param name="Pattern">The text has the wildcards * ? ~.</param>
    private readonly record struct Criterion(string Operator, CellValue Value, bool Blank = false, bool Pattern = false)
    {
        /// <summary>Whether empty cells count.</summary>
        public bool TakesEmpty => Blank ? Operator == "=" : Operator == "<>";
    }

    private static Criterion CriterionOf(CellValue value)
    {
        if (value.Kind == CellValueKind.Blank)
            return new Criterion("=", CellValue.Of(0));
        if (value.Kind != CellValueKind.Text)
            return new Criterion("=", value);
        var text = value.Text!;
        var op = text switch
        {
            ['<', '>', ..] => "<>",
            ['<', '=', ..] => "<=",
            ['>', '=', ..] => ">=",
            ['<', ..] => "<",
            ['>', ..] => ">",
            ['=', ..] => "=",
            _ => "",
        };
        text = text[op.Length..];
        if (op.Length == 0)
            op = "=";
        if (text.Length == 0)
            return op is "=" or "<>" ? new Criterion(op, CellValue.Of(""), Blank: true) : throw new FormulaNotWorkedOutException();
        if (Numeric(text) is { } number)
            return new Criterion(op, CellValue.Of(number));
        if (text.Equals("TRUE", StringComparison.OrdinalIgnoreCase) || text.Equals("FALSE", StringComparison.OrdinalIgnoreCase))
            return new Criterion(op, CellValue.Of(text.Length == 4));
        // "1/2" and "50%" are numbers or dates to Excel, depending on the language.
        if (text.Any(char.IsAsciiDigit) && text.All(c => char.IsAsciiDigit(c) || "/-:.,% $€£¥+".Contains(c)))
            throw new FormulaNotWorkedOutException();
        return new Criterion(op, CellValue.Of(text), Pattern: op is "=" or "<>" && text.AsSpan().ContainsAny('*', '?', '~'));
    }

    private bool Meets(Criterion criterion, CellValue value)
    {
        Charge(Math.Min(TextWork(criterion.Value), TextWork(value)));
        if (criterion.Blank)
            return value.Kind == CellValueKind.Blank || value is { Kind: CellValueKind.Text, Text: "" } ? criterion.Operator == "=" : criterion.Operator == "<>";
        if (criterion.Operator is "=" or "<>")
            return Equal(criterion, value) == (criterion.Operator == "=");
        if (value.Kind != criterion.Value.Kind)
            return false;
        var order = value.CompareTo(criterion.Value);
        return criterion.Operator switch { "<" => order < 0, ">" => order > 0, "<=" => order <= 0, _ => order >= 0 };
    }

    private bool Equal(Criterion criterion, CellValue value)
    {
        var wanted = criterion.Value;
        // Text that is a number counts as that number.
        if (wanted.Kind == CellValueKind.Number && value.Kind == CellValueKind.Text)
            return Numeric(value.Text!) is { } number && CellValue.Same(number, wanted.Number);
        if (wanted.Kind != value.Kind)
            return false;
        if (wanted.Kind is CellValueKind.Error)
            return string.Equals(wanted.Text, value.Text, StringComparison.Ordinal);
        return criterion.Pattern ? Matches(wanted.Text!, value.Text!) : value.CompareTo(wanted) == 0;
    }

    /// <summary>
    /// Where a range holds each value, by its place (row by row, in order): made when it is looked through for the
    /// second time (a rule over a column asks once per cell). Null the first time.
    /// </summary>
    private Dictionary<string, int[]>? Contents((Worksheet Sheet, SheetIndex Index) at, CellRange range)
    {
        if (Size(range) > int.MaxValue)
            return null;
        if (!_contents.TryGetValue((at.Index, range), out var known))
        {
            Hold(1);
            _contents[(at.Index, range)] = null;
            return null;
        }
        if (known is not null)
            return known;
        var held = 0;
        var contents = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var width = range.Right - range.Left + 1;
        foreach (var (row, column, cell) in Cells(at.Index, range))
        {
            if (Key(CellValue.Of(cell)) is not { } key)
                continue;
            if (!contents.TryGetValue(key, out var places))
                contents[key] = places = [];
            places.Add((row - range.Top) * width + column - range.Left);
            held++;
        }
        Hold(held);
        return _contents[(at.Index, range)] = contents.ToDictionary(c => c.Key, c => c.Value.ToArray(), StringComparer.Ordinal);
    }

    /// <summary>
    /// The places in a range that hold a value: from the whole column's for a part of a column, as the range grows from
    /// cell to cell in formulas that number equal values. Null when the range has to be looked through.
    /// </summary>
    private ArraySegment<int>? Places((Worksheet Sheet, SheetIndex Index) at, CellRange range, CellValue wanted, out int first)
    {
        var column = range.Left == range.Right;
        first = column ? range.Top : 0;
        if (Contents(at, column ? new CellRange(0, range.Left, 1_048_575, range.Right) : range) is not { } contents)
            return null;
        if (!contents.TryGetValue(Key(wanted)!, out var places))
            return ArraySegment<int>.Empty;
        if (!column)
            return places;
        var (start, end) = (Array.BinarySearch(places, range.Top), Array.BinarySearch(places, range.Bottom + 1));
        (start, end) = (start < 0 ? ~start : start, end < 0 ? ~end : end);
        return new ArraySegment<int>(places, start, end - start);
    }

    /// <summary>What equal values have in common: a number (also as text) in 15 digits, or text in capitals; null for an empty cell or an error.</summary>
    internal static string? Key(CellValue value) => value.Kind switch
    {
        CellValueKind.Number => "n" + value.Number.ToString("G15", CultureInfo.InvariantCulture),
        CellValueKind.Text => Numeric(value.Text!) is { } number ? "n" + number.ToString("G15", CultureInfo.InvariantCulture) : "t" + value.Text!.ToUpperInvariant(),
        CellValueKind.Boolean => value.Number != 0 ? "TRUE" : "FALSE",
        _ => null,
    };

    private CellValue CountIf(CallNode call, int row, int column)
    {
        var parts = new List<((Worksheet Sheet, SheetIndex Index) At, CellRange Range, Criterion Criterion)>();
        for (var i = 0; i + 1 < call.Arguments.Count; i += 2)
        {
            var (at, range) = Range(call.Arguments[i], row, column);
            parts.Add((at, range, CriterionOf(Evaluate(call.Arguments[i + 1], row, column))));
        }
        var (height, width) = (parts[0].Range.Bottom - parts[0].Range.Top, parts[0].Range.Right - parts[0].Range.Left);
        if (parts.Any(p => p.Range.Bottom - p.Range.Top != height || p.Range.Right - p.Range.Left != width))
            return CellValue.BadValue;

        // The cells the first criterion that empty cells don't meet finds, looked at one by one for the others.
        var leading = parts.FindIndex(p => !p.Criterion.TakesEmpty);
        if (leading < 0)
        {
            if (parts.Count > 1)
                throw new FormulaNotWorkedOutException();
            var (at, range, criterion) = parts[0];
            // Everything but the cells that don't meet it.
            return CellValue.Of(Size(range) - Cells(at.Index, range).Count(c => CellValue.Of(c.Cell) is { Kind: not CellValueKind.Blank } value && !Meets(criterion, value)));
        }
        var lead = parts[leading];
        parts.RemoveAt(leading);
        bool Others(int down, int across)
        {
            foreach (var (at, range, criterion) in parts)
            {
                Charge(1);
                if (!Meets(criterion, CellValue.Of(at.Index.Get(range.Top + down, range.Left + across))))
                    return false;
            }
            return true;
        }
        if (lead.Criterion is { Operator: "=", Pattern: false, Blank: false, Value.Kind: not CellValueKind.Error }
            && Places(lead.At, lead.Range, lead.Criterion.Value, out var first) is { } places)
        {
            if (parts.Count == 0)
                return CellValue.Of(places.Count);
            Charge(places.Count);
            return CellValue.Of(places.Count(place => Others((place - first) / (width + 1), (place - first) % (width + 1))));
        }
        long count = 0;
        foreach (var (r, c, cell) in Cells(lead.At.Index, lead.Range))
        {
            if (CellValue.Of(cell) is { Kind: not CellValueKind.Blank } value && Meets(lead.Criterion, value) && Others(r - lead.Range.Top, c - lead.Range.Left))
                count++;
        }
        return CellValue.Of(count);
    }

    /// <summary>MATCH: a value's place in a row or column of cells, or #N/A.</summary>
    private CellValue Match(CallNode call, int row, int column)
    {
        var wanted = Evaluate(call.Arguments[0], row, column);
        if (wanted.IsError)
            return wanted;
        double kind = 1;
        if (call.Arguments.Count > 2 && Number(Evaluate(call.Arguments[2], row, column), out kind) is { } wrong)
            return wrong;
        var (at, range) = Range(call.Arguments[1], row, column);
        if (range.Top != range.Bottom && range.Left != range.Right || wanted.Kind == CellValueKind.Blank)
            return CellValue.NotAvailable;
        return (kind == 0 ? Place(at, range, wanted) : Nearest(at, range, wanted, kind < 0)) is { } place ? CellValue.Of(place + 1) : CellValue.NotAvailable;
    }

    /// <summary>VLOOKUP and HLOOKUP: the cell beside a value found in the first column (row) of a table.</summary>
    private CellValue Lookup(CallNode call, int row, int column)
    {
        var wanted = Evaluate(call.Arguments[0], row, column);
        if (wanted.IsError)
            return wanted;
        if (wanted.Kind == CellValueKind.Blank)
            wanted = CellValue.Of(0);
        if (Number(Evaluate(call.Arguments[2], row, column), out var number) is { } wrong)
            return wrong;
        var nearest = true;
        if (call.Arguments.Count > 3 && Condition(Evaluate(call.Arguments[3], row, column), out nearest) is { } unclear)
            return unclear;
        var (at, table) = Range(call.Arguments[1], row, column);
        var down = call.Name == "VLOOKUP";
        number = Math.Truncate(number);
        if (number < 1)
            return CellValue.BadValue;
        if (number > (down ? table.Right - table.Left : table.Bottom - table.Top) + 1)
            return CellValue.Error("#REF!");
        var line = down ? table with { Right = table.Left } : table with { Bottom = table.Top };
        if ((nearest ? Nearest(at, line, wanted, descending: false) : Place(at, line, wanted)) is not { } place)
            return CellValue.NotAvailable;
        var beside = (int)number - 1;
        return down ? Cell(at, table.Top + place, table.Left + beside) : Cell(at, table.Top + beside, table.Left + place);
    }

    /// <summary>INDEX: a cell of a range by its row and column, or by its place in a single row or column.</summary>
    private CellValue Index(CallNode call, int row, int column)
    {
        var (at, range) = Range(call.Arguments[0], row, column);
        if (Number(Evaluate(call.Arguments[1], row, column), out var down) is { } wrong)
            return wrong;
        double across = 0;
        if (call.Arguments.Count > 2)
        {
            if (Number(Evaluate(call.Arguments[2], row, column), out across) is { } unclear)
                return unclear;
        }
        else if (range.Top == range.Bottom)
        {
            (down, across) = (1, down);
        }
        (down, across) = (Math.Truncate(down), Math.Truncate(across));
        if (down < 0 || across < 0)
            return CellValue.BadValue;
        var (height, width) = (range.Bottom - range.Top + 1, range.Right - range.Left + 1);
        if (down > height || across > width)
            return CellValue.Error("#REF!");
        // 0 is the whole column or row: one cell only where there is just one.
        if (down == 0 && height > 1 || across == 0 && width > 1)
            throw new FormulaNotWorkedOutException();
        return Cell(at, range.Top + Math.Max((int)down - 1, 0), range.Left + Math.Max((int)across - 1, 0));
    }

    /// <summary>Which cell of a row or column holds the last value that isn't past the wanted one, as Excel finds it in sorted cells; null when all are past it.</summary>
    /// <exception cref="FormulaNotWorkedOutException">The cells aren't sorted: what Excel finds then follows from how it searches.</exception>
    private int? Nearest((Worksheet Sheet, SheetIndex Index) at, CellRange line, CellValue wanted, bool descending)
    {
        var key = (at.Index, line, wanted.Kind, descending);
        if (!_ordered.TryGetValue(key, out var ordered))
        {
            ordered = Ordered(at, line, wanted.Kind, descending);
            Hold(1 + (ordered?.Places.Length ?? 0) * 3);
            _ordered[key] = ordered;
        }
        if (ordered is not var (places, values))
            throw new FormulaNotWorkedOutException();
        Charge(20 * (1 + TextWork(wanted)));
        var (low, high) = (0, values.Length);
        while (low < high)
        {
            var middle = (low + high) / 2;
            var order = values[middle].CompareTo(wanted);
            if (descending ? order >= 0 : order <= 0)
                low = middle + 1;
            else
                high = middle;
        }
        if (low == 0)
            return null;
        // Of equal values in falling order it isn't said which one counts.
        if (descending && low > 1 && values[low - 1].CompareTo(values[low - 2]) == 0)
            throw new FormulaNotWorkedOutException();
        return places[low - 1];
    }

    /// <summary>The values of one kind in a row or column (the others are passed over); null when they aren't sorted.</summary>
    private (int[] Places, CellValue[] Values)? Ordered((Worksheet Sheet, SheetIndex Index) at, CellRange line, CellValueKind kind, bool descending)
    {
        // Formulas that give no text are cells of text too, and kept apart from the others.
        if (kind == CellValueKind.Text && at.Sheet.EmptyTexts.Count > 0)
        {
            Charge(at.Sheet.EmptyTexts.Count);
            if (at.Sheet.EmptyTexts.Any(cell => line.Contains(cell.Row, cell.Column)))
                return null;
        }
        var places = new List<int>();
        var values = new List<CellValue>();
        foreach (var (r, c, cell) in Cells(at.Index, line))
        {
            var value = CellValue.Of(cell);
            if (value.Kind != kind)
                continue;
            Charge(TextWork(value));
            if (values.Count > 0 && (descending ? -1 : 1) * values[^1].CompareTo(value) > 0)
                return null;
            places.Add(r - line.Top + c - line.Left);
            values.Add(value);
        }
        return ([.. places], [.. values]);
    }

    /// <summary>Which cell of a row or column first holds the very value (or fits its wildcards), or null.</summary>
    private int? Place((Worksheet Sheet, SheetIndex Index) at, CellRange range, CellValue wanted)
    {
        var pattern = wanted.Kind == CellValueKind.Text && wanted.Text!.AsSpan().ContainsAny('*', '?', '~');
        // Unlike COUNTIF, a number isn't found in text.
        bool Found(CellValue value) => value.Kind == wanted.Kind && (pattern ? Matches(wanted.Text!, value.Text!) : value.CompareTo(wanted) == 0);
        if (!pattern && Places(at, range, wanted, out var first) is { } places)
        {
            foreach (var held in places)
            {
                Charge(1);
                var place = held - first;
                var (down, across) = range.Left == range.Right ? (place, 0) : (0, place);
                if (Found(CellValue.Of(at.Index.Get(range.Top + down, range.Left + across))))
                    return place;
            }
            return null;
        }
        foreach (var (r, c, cell) in Cells(at.Index, range))
        {
            if (Found(CellValue.Of(cell)))
                return r - range.Top + c - range.Left;
        }
        return null;
    }

    // ───────────────────────── Wildcards ─────────────────────────

    /// <summary>Where <paramref name="pattern"/> (with * ? ~) first begins in <paramref name="text"/>, from <paramref name="start"/> on; -1 when nowhere.</summary>
    private int Search(string pattern, string text, int start)
    {
        if (!pattern.AsSpan().ContainsAny('*', '?', '~'))
            return text.IndexOf(pattern, start, StringComparison.OrdinalIgnoreCase);
        for (var i = start; i <= text.Length; i++)
        {
            if (Matches(pattern + "*", text.AsSpan(i)))
                return i;
        }
        return -1;
    }

    /// <summary>Whether the whole text is what the pattern says: * any characters, ? one, ~ before a wildcard the character itself.</summary>
    private bool Matches(string pattern, ReadOnlySpan<char> text)
    {
        // The last * takes as little as it can and one more each time the rest doesn't fit.
        Charge(1 + (long)pattern.Length * text.Length / 64);
        int p = 0, t = 0, star = -1, taken = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                taken = t;
                continue;
            }
            if (p < pattern.Length)
            {
                var literal = pattern[p] == '~' && p + 1 < pattern.Length && pattern[p + 1] is '*' or '?' or '~';
                var c = literal ? pattern[p + 1] : pattern[p];
                if (!literal && c == '?' || Alike(c, text[t]))
                {
                    p += literal ? 2 : 1;
                    t++;
                    continue;
                }
            }
            if (star < 0)
                return false;
            p = star + 1;
            t = ++taken;
        }
        while (p < pattern.Length && pattern[p] == '*')
            p++;
        return p == pattern.Length;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool Alike(char a, char b) => a == b || char.ToUpperInvariant(a) == char.ToUpperInvariant(b);
    }
}
