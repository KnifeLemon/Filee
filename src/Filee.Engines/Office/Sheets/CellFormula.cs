// A small reader of Excel formulas, for the conditions of conditional formats (ConditionalFormatting evaluates them with
// CellFormulaEvaluator): numbers, text, TRUE and FALSE, error values, references and ranges (relative, absolute, whole
// columns and rows, on other sheets), names that stand for one of these, the operators and the functions such conditions
// use. It is not a calculation engine: cells keep the value the file stores.
//
// A formula with anything else (another function, an array, a reference into another workbook) isn't read at all, so a
// rule is either worked out as Excel does or named as left out, never guessed. Length, nesting and the number of parts
// are bounded: the text comes from the file.

using System.Globalization;

namespace Filee.Engines.Office.Sheets;

/// <summary>One part of a formula.</summary>
internal abstract record FormulaNode
{
    /// <summary>Parts nested below it, itself included.</summary>
    public int Depth { get; protected init; } = 1;
}

internal sealed record NumberNode(double Value) : FormulaNode;

internal sealed record TextNode(string Value) : FormulaNode;

internal sealed record BooleanNode(bool Value) : FormulaNode;

internal sealed record ErrorNode(string Value) : FormulaNode;

/// <summary>An argument left empty: IF(A1,,2).</summary>
internal sealed record MissingNode : FormulaNode;

/// <summary>A row or column of a reference: absolute, or an offset from the cell the formula is worked out for.</summary>
internal readonly record struct ReferencePart(int Value, bool Relative)
{
    /// <summary>The row or column for the cell at <paramref name="at"/>; past the sheet's edge it goes on at the other one, as in Excel.</summary>
    public int At(int at, int count) => Relative ? ((at + Value) % count + count) % count : Value;
}

/// <summary>A cell or a range of cells.</summary>
/// <param name="Sheet">The sheet's name, or null for the sheet the formula is on.</param>
/// <param name="Single">One cell rather than a range.</param>
internal sealed record ReferenceNode(string? Sheet, ReferencePart Top, ReferencePart Left, ReferencePart Bottom, ReferencePart Right, bool Single) : FormulaNode
{
    /// <summary>The same cells wherever the formula is worked out.</summary>
    public bool Absolute => !Top.Relative && !Left.Relative && !Bottom.Relative && !Right.Relative;

    public CellRange At(int row, int column)
    {
        var (top, bottom) = (Top.At(row, SheetPagination.MaxRow + 1), Bottom.At(row, SheetPagination.MaxRow + 1));
        var (left, right) = (Left.At(column, SheetPagination.MaxColumn + 1), Right.At(column, SheetPagination.MaxColumn + 1));
        return new CellRange(Math.Min(top, bottom), Math.Min(left, right), Math.Max(top, bottom), Math.Max(left, right));
    }
}

/// <summary>A sign (+, -) before its operand, or a percent sign (%) after it.</summary>
internal sealed record UnaryNode : FormulaNode
{
    public UnaryNode(char op, FormulaNode operand)
    {
        (Operator, Operand) = (op, operand);
        Depth = operand.Depth + 1;
    }

    public char Operator { get; }
    public FormulaNode Operand { get; }
}

/// <summary>+ - * / ^ &amp; = &lt;&gt; &lt; &gt; &lt;= &gt;= between two operands.</summary>
internal sealed record BinaryNode : FormulaNode
{
    public BinaryNode(string op, FormulaNode left, FormulaNode right)
    {
        (Operator, Left, Right) = (op, left, right);
        Depth = Math.Max(left.Depth, right.Depth) + 1;
    }

    public string Operator { get; }
    public FormulaNode Left { get; }
    public FormulaNode Right { get; }
}

internal sealed record CallNode : FormulaNode
{
    public CallNode(string name, IReadOnlyList<FormulaNode> arguments)
    {
        (Name, Arguments) = (name, arguments);
        Depth = arguments.Count == 0 ? 1 : arguments.Max(a => a.Depth) + 1;
    }

    /// <summary>In capitals.</summary>
    public string Name { get; }
    public IReadOnlyList<FormulaNode> Arguments { get; }
}

internal sealed class CellFormula
{
    /// <summary>Characters of a formula at most: Excel's own limit.</summary>
    public const int MaxLength = 8192;

    /// <summary>Parts nested in each other at most (Excel nests functions 64 deep, and a chain of operators nests too).</summary>
    private const int MaxDepth = 256;

    /// <summary>Brackets and functions open at once at most.</summary>
    private const int MaxOpen = 64;

    /// <summary>Names followed inside each other at most.</summary>
    private const int MaxNames = 8;

    /// <summary>The functions worked out, with the fewest and most arguments.</summary>
    private static readonly (string Name, int Min, int Max)[] Known =
    [
        ("AND", 1, 255), ("OR", 1, 255), ("NOT", 1, 1), ("IF", 2, 3), ("IFERROR", 2, 2), ("TRUE", 0, 0), ("FALSE", 0, 0),
        ("ISBLANK", 1, 1), ("ISNUMBER", 1, 1), ("ISTEXT", 1, 1), ("ISNONTEXT", 1, 1), ("ISLOGICAL", 1, 1), ("ISERROR", 1, 1),
        ("ISERR", 1, 1), ("ISNA", 1, 1), ("ISEVEN", 1, 1), ("ISODD", 1, 1),
        ("LEN", 1, 1), ("LEFT", 1, 2), ("RIGHT", 1, 2), ("MID", 3, 3), ("SEARCH", 2, 3), ("FIND", 2, 3), ("UPPER", 1, 1),
        ("LOWER", 1, 1), ("TRIM", 1, 1), ("EXACT", 2, 2),
        ("MOD", 2, 2), ("ABS", 1, 1), ("INT", 1, 1), ("ROUND", 2, 2), ("ROUNDUP", 2, 2), ("ROUNDDOWN", 2, 2), ("FLOOR", 2, 2),
        ("ROW", 0, 1), ("COLUMN", 0, 1),
        ("SUM", 1, 255), ("AVERAGE", 1, 255), ("MIN", 1, 255), ("MAX", 1, 255), ("COUNT", 1, 255), ("COUNTA", 1, 255),
        ("COUNTBLANK", 1, 1), ("COUNTIF", 2, 2), ("COUNTIFS", 2, 254), ("LARGE", 2, 2), ("SMALL", 2, 2),
        ("MATCH", 2, 3), ("VLOOKUP", 3, 4), ("HLOOKUP", 3, 4), ("INDEX", 2, 3),
        ("TODAY", 0, 0), ("NOW", 0, 0), ("DATE", 3, 3), ("YEAR", 1, 1), ("MONTH", 1, 1), ("DAY", 1, 1), ("WEEKDAY", 1, 2),
        ("EDATE", 2, 2), ("EOMONTH", 2, 2),
    ];

    private static readonly Dictionary<string, (int Min, int Max)> Functions = Known.ToDictionary(f => f.Name, f => (f.Min, f.Max), StringComparer.Ordinal);

    private static readonly string[] Errors = ["#NULL!", "#DIV/0!", "#VALUE!", "#REF!", "#NAME?", "#NUM!", "#N/A"];

    private readonly string _text;
    private readonly (int Row, int Column) _origin;
    private readonly Func<string, string?>? _names;
    private readonly int _named;
    private int _at;
    private int _open;

    private CellFormula(string text, (int Row, int Column) origin, Func<string, string?>? names, int named) =>
        (_text, _origin, _names, _named) = (text, origin, names, named);

    /// <summary>The formula <paramref name="text"/>, or null when it isn't one <see cref="CellFormulaEvaluator"/> works out.</summary>
    /// <param name="origin">The cell the relative references are written for.</param>
    /// <param name="names">What a defined name stands for (a formula), or null when there is no such name.</param>
    public static FormulaNode? Parse(string text, (int Row, int Column) origin, Func<string, string?>? names = null) => Parse(text, origin, names, 0);

    private static FormulaNode? Parse(string text, (int Row, int Column) origin, Func<string, string?>? names, int named)
    {
        text = text.Trim();
        if (text.StartsWith('='))
            text = text[1..];
        if (text.Length is 0 or > MaxLength)
            return null;
        var formula = new CellFormula(text, origin, names, named);
        var node = formula.Comparison();
        formula.Space();
        return node is not null && formula._at == text.Length ? node : null;
    }

    /// <summary>Adds the sheets a formula points to, and every other word in it (functions, cells, names), without reading it.</summary>
    public static void Mentions(string text, HashSet<string> sheets, HashSet<string> words)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '"' or '\'')
            {
                var quoted = new CellFormula(text, default, null, 0) { _at = i };
                if (quoted.Quoted(text[i]) is not { } inside)
                    return;
                if (text[i] == '\'' && quoted._at < text.Length && text[quoted._at] == '!')
                    sheets.Add(inside);
                i = quoted._at - 1;
            }
            else if (IsWord(text[i]))
            {
                var start = i;
                while (i + 1 < text.Length && IsWord(text[i + 1]))
                    i++;
                (i + 1 < text.Length && text[i + 1] == '!' ? sheets : words).Add(text[start..(i + 1)]);
            }
        }
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '\\' or '?' || char.IsSurrogate(c);

    // ───────────────────────── Operators, the loosest first ─────────────────────────

    private FormulaNode? Comparison() => Chain(Joined, "<>", "<=", ">=", "<", ">", "=");

    private FormulaNode? Joined() => Chain(Sum, "&");

    private FormulaNode? Sum() => Chain(Product, "+", "-");

    private FormulaNode? Product() => Chain(Power, "*", "/");

    private FormulaNode? Power() => Chain(Signed, "^");

    private FormulaNode? Chain(Func<FormulaNode?> operand, params ReadOnlySpan<string> operators)
    {
        var left = operand();
        while (left is not null)
        {
            Space();
            string? found = null;
            foreach (var op in operators)
            {
                if (string.CompareOrdinal(_text, _at, op, 0, op.Length) == 0)
                {
                    found = op;
                    break;
                }
            }
            if (found is null)
                return left;
            _at += found.Length;
            left = operand() is { } right ? Bounded(new BinaryNode(found, left, right)) : null;
        }
        return null;
    }

    private static FormulaNode? Bounded(FormulaNode node) => node.Depth <= MaxDepth ? node : null;

    /// <summary>An operand with its signs before and its percent signs after it; a sign binds closer than ^ (-2^2 is 4).</summary>
    private FormulaNode? Signed()
    {
        var signs = 0;
        var negative = false;
        for (Space(); _at < _text.Length && _text[_at] is '-' or '+'; Space())
        {
            negative ^= _text[_at++] == '-';
            signs++;
        }
        var node = Operand();
        while (node is not null)
        {
            Space();
            if (_at >= _text.Length || _text[_at] != '%')
                break;
            _at++;
            node = Bounded(new UnaryNode('%', node));
        }
        return node is null || signs == 0 ? node : Bounded(new UnaryNode(negative ? '-' : '+', node));
    }

    // ───────────────────────── Operands ─────────────────────────

    private FormulaNode? Operand()
    {
        Space();
        if (_at >= _text.Length)
            return null;
        var c = _text[_at];
        if (c == '(')
        {
            _at++;
            if (++_open > MaxOpen)
                return null;
            var inner = Comparison();
            _open--;
            return Take(')') ? inner : null;
        }
        if (c == '"')
            return Quoted('"') is { } text ? new TextNode(text) : null;
        if (c == '#')
        {
            foreach (var error in Errors)
            {
                if (string.Compare(_text, _at, error, 0, error.Length, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    _at += error.Length;
                    return new ErrorNode(error);
                }
            }
            return null;
        }
        if (c == '\'')
            return Quoted('\'') is { Length: > 0 } sheet && Take('!') ? Reference(sheet) : null;
        // A number, unless it is the first row of whole rows (1:3).
        if (char.IsAsciiDigit(c) || c == '.')
            return (FormulaNode?)Reference(null) ?? Number();
        if (c == '$')
            return Reference(null);
        return Word();
    }

    private NumberNode? Number()
    {
        var start = _at;
        while (_at < _text.Length && (char.IsAsciiDigit(_text[_at]) || _text[_at] == '.'))
            _at++;
        if (_at < _text.Length && _text[_at] is 'e' or 'E')
        {
            var exponent = _at + 1;
            if (exponent < _text.Length && _text[exponent] is '+' or '-')
                exponent++;
            if (exponent < _text.Length && char.IsAsciiDigit(_text[exponent]))
            {
                for (_at = exponent; _at < _text.Length && char.IsAsciiDigit(_text[_at]);)
                    _at++;
            }
        }
        return double.TryParse(_text.AsSpan(start, _at - start), NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) ? new NumberNode(value) : null;
    }

    /// <summary>Something that starts with a letter: a function, a sheet's name, a reference, TRUE or FALSE, a defined name.</summary>
    private FormulaNode? Word()
    {
        if (Reference(null) is { } plain)
            return plain;
        var start = _at;
        while (_at < _text.Length && IsWord(_text[_at]))
            _at++;
        if (_at == start)
            return null;
        var word = _text[start.._at];
        if (_at < _text.Length && _text[_at] == '!')
        {
            _at++;
            return Reference(word);
        }
        if (_at < _text.Length && _text[_at] == '(')
        {
            _at++;
            return Call(word.ToUpperInvariant());
        }
        if (word.Equals("TRUE", StringComparison.OrdinalIgnoreCase) || word.Equals("FALSE", StringComparison.OrdinalIgnoreCase))
            return new BooleanNode(word.Length == 4);
        // A name stands for a formula; its own relative references would count from another cell, so only fixed ones are taken.
        return _named < MaxNames && _names?.Invoke(word) is { } meaning && Parse(meaning, _origin, _names, _named + 1) is { } node && Fixed(node) ? node : null;
    }

    private static bool Fixed(FormulaNode node) => node switch
    {
        ReferenceNode reference => reference.Absolute && reference.Sheet is not null,
        UnaryNode unary => Fixed(unary.Operand),
        BinaryNode binary => Fixed(binary.Left) && Fixed(binary.Right),
        CallNode call => call.Arguments.All(Fixed) && (call.Name is not ("ROW" or "COLUMN") || call.Arguments.Count > 0),
        _ => true,
    };

    private CallNode? Call(string name)
    {
        if (!Functions.TryGetValue(name, out var count) || ++_open > MaxOpen)
            return null;
        var arguments = new List<FormulaNode>();
        Space();
        if (_at < _text.Length && _text[_at] == ')')
        {
            _at++;
        }
        else
        {
            while (true)
            {
                Space();
                if (_at < _text.Length && _text[_at] is ',' or ')')
                    arguments.Add(new MissingNode());
                else if (Comparison() is { } argument)
                    arguments.Add(argument);
                else
                    return null;
                if (Take(','))
                    continue;
                if (!Take(')'))
                    return null;
                break;
            }
        }
        _open--;
        if (arguments.Count < count.Min || arguments.Count > count.Max)
            return null;
        var call = new CallNode(name, arguments);
        return call.Depth <= MaxDepth ? call : null;
    }

    // ───────────────────────── References ─────────────────────────

    /// <summary>A reference at the current place (A1, $A$1:B2, A:C, 1:3); null, with nothing taken, for anything else.</summary>
    private ReferenceNode? Reference(string? sheet)
    {
        var start = _at;
        if (Corner() is { } first && (first.Row is null || first.Column is null || !Follows('(', '!')))
        {
            var afterFirst = _at;
            if (_at < _text.Length && _text[_at] == ':')
            {
                _at++;
                if (Corner() is { } second && first.Row is null == second.Row is null && first.Column is null == second.Column is null)
                {
                    return new ReferenceNode(sheet, first.Row ?? new ReferencePart(0, false), first.Column ?? new ReferencePart(0, false),
                        second.Row ?? new ReferencePart(SheetPagination.MaxRow, false), second.Column ?? new ReferencePart(SheetPagination.MaxColumn, false), false);
                }
                _at = afterFirst;
            }
            // One cell; a lone column or row isn't a reference.
            else if (first is { Row: { } row, Column: { } column })
            {
                return new ReferenceNode(sheet, row, column, row, column, true);
            }
        }
        _at = start;
        return null;
    }

    private bool Follows(char a, char b) => _at < _text.Length && (_text[_at] == a || _text[_at] == b);

    /// <summary>A1 with its dollar signs, or a column or a row alone.</summary>
    private (ReferencePart? Row, ReferencePart? Column)? Corner()
    {
        ReferencePart? column = null, row = null;
        var at = _at;
        var absolute = at < _text.Length && _text[at] == '$';
        if (absolute)
            at++;
        var letters = 0;
        var value = 0;
        while (at < _text.Length && char.IsAsciiLetter(_text[at]) && letters < 4)
        {
            value = value * 26 + (char.ToUpperInvariant(_text[at++]) - 'A' + 1);
            letters++;
        }
        if (letters > 0)
        {
            if (letters > 3 || value > SheetPagination.MaxColumn + 1)
                return null;
            column = Part(value - 1, absolute, _origin.Column);
            absolute = at < _text.Length && _text[at] == '$';
            if (absolute)
                at++;
        }
        var digits = 0;
        value = 0;
        while (at < _text.Length && char.IsAsciiDigit(_text[at]) && digits < 8)
        {
            value = value * 10 + (_text[at++] - '0');
            digits++;
        }
        if (digits > 0)
        {
            if (value < 1 || value > SheetPagination.MaxRow + 1)
                return null;
            row = Part(value - 1, absolute, _origin.Row);
        }
        else if (absolute || letters == 0)
        {
            return null;
        }
        // "A1B" or "Total" aren't references but words.
        if (at < _text.Length && (char.IsLetterOrDigit(_text[at]) || _text[at] is '_' or '.' or '\\' or '$'))
            return null;
        _at = at;
        return (row, column);

        static ReferencePart Part(int index, bool absolute, int origin) => new(absolute ? index : index - origin, !absolute);
    }

    // ───────────────────────── Characters ─────────────────────────

    private void Space()
    {
        while (_at < _text.Length && char.IsWhiteSpace(_text[_at]))
            _at++;
    }

    private bool Take(char c)
    {
        Space();
        if (_at >= _text.Length || _text[_at] != c)
            return false;
        _at++;
        return true;
    }

    /// <summary>Text in quotes, a quote inside it doubled; null when it never ends.</summary>
    private string? Quoted(char quote)
    {
        var text = new System.Text.StringBuilder();
        for (_at++; _at < _text.Length; _at++)
        {
            if (_text[_at] != quote)
                text.Append(_text[_at]);
            else if (_at + 1 < _text.Length && _text[_at + 1] == quote)
                text.Append(_text[_at++]);
            else
            {
                _at++;
                return text.ToString();
            }
        }
        return null;
    }
}
