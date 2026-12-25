// The data validations of sheets for spreadsheet → spreadsheet conversions: which values cells take (numbers, dates,
// times and lengths by a comparison, a list, a formula), the note shown at the cell and the message for a wrong value.
// Their formulas are written as cells' formulas are (SheetFormulas); a validation with one that can't be written is left
// out and counted.

using System.Globalization;

namespace Filee.Engines.Office.Sheets;

/// <summary>A data validation.</summary>
/// <param name="Type">As SpreadsheetML names it: "none", "whole", "decimal", "list", "date", "time", "textLength", "custom".</param>
/// <param name="Operator">"between", "notBetween", "equal", "notEqual", "greaterThan", "lessThan", "greaterThanOrEqual", "lessThanOrEqual"; for the types that compare.</param>
/// <param name="First">In A1 notation without "="; the entries of a list written out are one text, "\"red,green\"".</param>
/// <param name="From">The cell relative references are written for.</param>
internal sealed record SheetValidation(IReadOnlyList<CellRange> Ranges, string Type, string Operator, string? First, string? Second, (int Row, int Column) From)
{
    public bool AllowBlank { get; init; }

    /// <summary>A list has a button that opens it.</summary>
    public bool Dropdown { get; init; } = true;

    public bool ShowPrompt { get; init; }
    public string? PromptTitle { get; init; }
    public string? Prompt { get; init; }
    public bool ShowError { get; init; }
    public string? ErrorTitle { get; init; }
    public string? Error { get; init; }

    /// <summary>"stop", "warning" or "information".</summary>
    public string ErrorStyle { get; init; } = "stop";

    /// <summary>The input method for East Asian text as SpreadsheetML names it, or null.</summary>
    public string? InputMethod { get; init; }
}

internal static class SheetValidations
{
    /// <summary>Validations of a sheet at most (Excel's limit).</summary>
    public const int Max = 65_534;

    /// <summary>Ranges of all validations of a sheet at most.</summary>
    public const int MaxRanges = 100_000;

    /// <summary>The kinds, comparisons, messages and input methods by their numbers in Excel's binary formats.</summary>
    public static readonly string[] Types = ["none", "whole", "decimal", "list", "date", "time", "textLength", "custom"];

    public static readonly string[] Operators = ["between", "notBetween", "equal", "notEqual", "greaterThan", "lessThan", "greaterThanOrEqual", "lessThanOrEqual"];

    public static readonly string[] ErrorStyles = ["stop", "warning", "information"];

    public static readonly string?[] InputMethods = [null, "on", "off", "disabled", "hiragana", "fullKatakana", "halfKatakana", "fullAlpha", "halfAlpha", "fullHangul", "halfHangul"];

    /// <summary>Characters of the titles, the prompt and the message at most (Excel's limits).</summary>
    public const int MaxTitle = 32, MaxPrompt = 255, MaxError = 225;

    public static bool Compares(string type) => type is not ("none" or "list" or "custom");

    public static bool Two(SheetValidation validation) => Compares(validation.Type) && validation.Operator is "between" or "notBetween";

    /// <summary>Puts a validation on the sheet; null, too many and ones that say nothing understood are counted.</summary>
    public static void Add(Workbook book, Worksheet sheet, SheetValidation? validation)
    {
        if (validation is not null)
            validation = validation with { Ranges = [.. validation.Ranges.Where(SheetFilters.OnSheet)] };
        if (validation is null || validation.Ranges.Count == 0 || sheet.Validations.Count >= Max || sheet.ValidationRanges + validation.Ranges.Count > MaxRanges
            || Array.IndexOf(Types, validation.Type) < 0 || validation.Type != "none" && validation.First is null
            || Compares(validation.Type) && Array.IndexOf(Operators, validation.Operator) < 0 || Two(validation) && validation.Second is null)
        {
            book.LeaveOut(SpreadsheetConverter.ValidationPart);
            return;
        }
        // One that neither limits nor says anything.
        if (validation.Type == "none" && !(validation.ShowPrompt && (validation.Prompt ?? validation.PromptTitle) is { Length: > 0 }))
            return;
        sheet.Validations.Add(validation);
        sheet.ValidationRanges += validation.Ranges.Count;
    }

    /// <summary>A validation from the flags Excel's binary formats share ([MS-XLS] Dv, [MS-XLSB] BrtDVal).</summary>
    public static SheetValidation? Create(uint flags, IReadOnlyList<CellRange> ranges, string? first, string? second, (int Row, int Column) from,
        (string? Title, string? Text) prompt, (string? Title, string? Text) error)
    {
        static string? Named(string?[] names, uint number) => number < names.Length ? names[number] : null;
        if (Named(Types, flags & 0x0F) is not { } type)
            return null;
        return new SheetValidation(ranges, type, Named(Operators, flags >> 20 & 0x0F) ?? "between", type == "list" ? first?.Replace('\0', ',') : first, second, from)
        {
            ErrorStyle = Named(ErrorStyles, flags >> 4 & 0x07) ?? "stop",
            AllowBlank = (flags & 0x100) != 0,
            Dropdown = (flags & 0x200) == 0,
            InputMethod = Named(InputMethods, flags >> 10 & 0xFF),
            ShowPrompt = (flags & 0x40000) != 0,
            ShowError = (flags & 0x80000) != 0,
            PromptTitle = Cut(prompt.Title, MaxTitle),
            Prompt = Cut(prompt.Text, MaxPrompt),
            ErrorTitle = Cut(error.Title, MaxTitle),
            Error = Cut(error.Text, MaxPrompt),
        };
    }

    /// <summary>The flags <see cref="Create"/> reads.</summary>
    public static uint Flags(SheetValidation validation) => (uint)(Index(Types, validation.Type) | Index(ErrorStyles, validation.ErrorStyle) << 4
        | (Entries(validation) is not null ? 0x80 : 0) | (validation.AllowBlank ? 0x100 : 0) | (validation.Dropdown ? 0 : 0x200) | Index(InputMethods, validation.InputMethod) << 10
        | (validation.ShowPrompt ? 0x40000 : 0) | (validation.ShowError ? 0x80000 : 0) | (Compares(validation.Type) ? Index(Operators, validation.Operator) << 20 : 0));

    /// <summary>The entries of a list written out, or null for a list from cells or a formula.</summary>
    public static List<string>? Entries(SheetValidation validation)
    {
        if (validation is not { Type: "list", First: { Length: > 1 } first } || first[0] != '"' || first[^1] != '"')
            return null;
        var text = first[1..^1];
        // "a""b" is one text; "a"&"b" is a formula.
        if (text.Replace("\"\"", "", StringComparison.Ordinal).Contains('"', StringComparison.Ordinal))
            return null;
        return [.. text.Replace("\"\"", "\"", StringComparison.Ordinal).Split(',', '\0').Select(entry => entry.Trim(' '))];
    }

    /// <summary>
    /// Validations of the sheet the formulas are of, with their own in the grammar of the output, for the first cell of their ranges
    /// (<see cref="SheetValidation.From"/>); the ones that can't be written are counted.
    /// </summary>
    public static List<SheetValidation> Written(Workbook book, IEnumerable<SheetValidation> validations, SheetFormulas formulas, bool ods)
    {
        var written = new List<SheetValidation>();
        foreach (var validation in validations)
        {
            var at = SheetRules.Corner(validation.Ranges);
            string? Rewrite(string? formula) => formula is null ? null : formulas.Rewrite(formula, validation.From, at);
            var own = validation with { From = at };
            // Days and times are numbers of the workbook's own calendar.
            var lost = !book.KeepsFormulas && validation.Type is "date" or "custom";
            if (validation.Type == "none")
            {
                own = own with { First = null, Second = null };
            }
            else if (Entries(validation) is { } entries)
            {
                lost = entries.Exists(e => e.Any(char.IsControl) || e.Length > 255) || !ods && entries.Sum(e => e.Length + 1) - 1 > 255;
                own = own with { First = '"' + string.Join(',', entries).Replace("\"", "\"\"", StringComparison.Ordinal) + '"', Second = null };
            }
            else
            {
                own = own with { First = Rewrite(validation.First), Second = Two(validation) ? Rewrite(validation.Second) : null };
                lost |= own.First is null || Two(validation) && own.Second is null;
            }
            if (lost)
                book.LeaveOut(SpreadsheetConverter.ValidationPart);
            else
                written.Add(own);
        }
        return written;
    }

    /// <summary>A text as long as Excel takes it, without what can't be in a file; null for none.</summary>
    public static string? Cut(string? text, int most)
    {
        text = text?.Replace("\0", "", StringComparison.Ordinal);
        if (string.IsNullOrEmpty(text))
            return null;
        if (text.Length <= most)
            return text;
        return text[..(char.IsHighSurrogate(text[most - 1]) ? most - 1 : most)];
    }

    // ───────────────────────── OpenDocument ─────────────────────────

    private static readonly (string Type, string Condition)[] Kinds =
    [
        ("whole", "cell-content-is-whole-number()"), ("decimal", "cell-content-is-decimal-number()"), ("date", "cell-content-is-date()"), ("time", "cell-content-is-time()"),
    ];

    /// <summary>The condition of OpenDocument's table:condition for a validation with its formulas in OpenFormula; "" for any value.</summary>
    public static string Condition(SheetValidation validation)
    {
        if (validation.Type == "none")
            return "";
        if (Entries(validation) is { } entries)
            return $"cell-content-is-in-list({string.Join(';', entries.Select(e => '"' + e.Replace("\"", "\"\"", StringComparison.Ordinal) + '"'))})";
        if (validation.Type == "list")
            return $"cell-content-is-in-list({validation.First})";
        if (validation.Type == "custom")
            return $"is-true-formula({validation.First})";
        var length = validation.Type == "textLength";
        var content = length ? "cell-content-text-length" : "cell-content";
        var test = validation.Operator switch
        {
            "between" => $"{content}-is-between({validation.First},{validation.Second})",
            "notBetween" => $"{content}-is-not-between({validation.First},{validation.Second})",
            _ => $"{content}(){Signs.First(s => s.Name == validation.Operator).Sign}{validation.First}",
        };
        return length ? test : Kinds.First(k => k.Type == validation.Type).Condition + " and " + test;
    }

    private static readonly (string Name, string Sign)[] Signs =
        [("equal", "="), ("notEqual", "!="), ("lessThan", "<"), ("greaterThan", ">"), ("lessThanOrEqual", "<="), ("greaterThanOrEqual", ">=")];

    /// <summary>What a table:condition says, in A1 notation; null for one that isn't known.</summary>
    public static (string Type, string Operator, string? First, string? Second)? Parse(string? condition)
    {
        var text = condition?.Trim() ?? "";
        foreach (var prefix in new[] { "of:", "oooc:" })
        {
            if (text.StartsWith(prefix, StringComparison.Ordinal))
                text = text[prefix.Length..].Trim();
        }
        if (text.Length == 0)
            return ("none", "between", null, null);
        if (text.Length > CellFormula.MaxLength)
            return null;
        if (Inside("cell-content-is-in-list(") is { } list)
        {
            var entries = OdsFormula.Arguments(list).ConvertAll(e => e.Trim());
            if (entries is [var cells] && !cells.StartsWith('"'))
                return OdsFormula.ToA1(cells) is { Length: > 0 } source ? ("list", "between", source, null) : null;
            // A comma separates the entries of a list in Excel: one in an entry can't be said there.
            return entries.TrueForAll(e => e.Length > 1 && e[0] == '"' && e[^1] == '"' && !e.Contains(',', StringComparison.Ordinal))
                ? ("list", "between", '"' + string.Join(',', entries.Select(e => e[1..^1])) + '"', null) : null;
        }
        if (Inside("is-true-formula(") is { } formula)
            return OdsFormula.ToA1(formula) is { Length: > 0 } custom ? ("custom", "between", custom, null) : null;
        var type = "textLength";
        var content = "cell-content-text-length";
        foreach (var (name, start) in Kinds)
        {
            if (!text.StartsWith(start, StringComparison.Ordinal))
                continue;
            type = name;
            content = "cell-content";
            text = text[start.Length..].Trim();
            if (!text.StartsWith("and ", StringComparison.Ordinal))
                return null; // any whole number: Excel compares always
            text = text[4..].Trim();
            break;
        }
        foreach (var (name, call) in new[] { ("between", "-is-between("), ("notBetween", "-is-not-between(") })
        {
            if (Inside(content + call) is { } bounds)
                return OdsFormula.Arguments(bounds) is [var low, var high] && OdsFormula.ToA1(low) is { Length: > 0 } first && OdsFormula.ToA1(high) is { Length: > 0 } second ? (type, name, first, second) : null;
        }
        return text.StartsWith(content + "()", StringComparison.Ordinal) && OdsFormula.Comparison(text[(content.Length + 2)..]) is var (sign, value) && OdsFormula.ToA1(value) is { Length: > 0 } only
            ? (type, sign, only, null) : null;

        string? Inside(string start) => text.StartsWith(start, StringComparison.Ordinal) && text.EndsWith(')') ? text[start.Length..^1] : null;
    }

    /// <summary>The number of an entry of one of the lists above, or 0.</summary>
    private static int Index(string?[] names, string? name) => Math.Max(0, Array.IndexOf(names, name));

    internal static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
