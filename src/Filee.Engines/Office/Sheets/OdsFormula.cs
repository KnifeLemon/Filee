// The formulas and conditions of OpenDocument, as conditional formats have them: OpenFormula put into the A1 notation
// CellFormula reads ([.A1] becomes A1, [$Sheet1.A1:.B2] becomes Sheet1!A1:B2, the semicolons between arguments become
// commas), and conditions like "cell-content-is-between(1;5)" taken apart.

using System.Text;

namespace Filee.Engines.Office.Sheets;

internal static class OdsFormula
{
    /// <summary>The formula in A1 notation; null for what that can't say (several sheets, cells in another file).</summary>
    public static string? ToA1(string formula)
    {
        if (formula.Length > CellFormula.MaxLength)
            return null;
        var text = formula.Trim();
        foreach (var prefix in new[] { "of:", "oooc:" })
        {
            if (text.StartsWith(prefix, StringComparison.Ordinal))
                text = text[prefix.Length..];
        }
        var result = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '"')
            {
                var end = text.IndexOf('"', i + 1);
                if (end < 0)
                    return null;
                result.Append(text, i, end - i + 1);
                i = end;
            }
            else if (text[i] == '[')
            {
                var end = End(text, i, ']');
                if (end < 0 || Reference(text[(i + 1)..end]) is not { } reference)
                    return null;
                result.Append(reference);
                i = end;
            }
            // "~" joins ranges and "!" cuts them: neither is read.
            else if (text[i] is '~' or '!')
            {
                return null;
            }
            else
            {
                result.Append(text[i] == ';' ? ',' : text[i]);
            }
        }
        return result.ToString();
    }

    /// <summary>".A1", "$Sheet1.$A$1:.$B$2" in A1 notation, or null.</summary>
    public static string? Reference(string reference)
    {
        string? sheet = null;
        var cells = new List<string>();
        for (var start = 0; start <= reference.Length;)
        {
            var end = End(reference, start - 1, ':');
            if (end < 0)
                end = reference.Length;
            var part = reference[start..end];
            var dot = End(part, -1, '.');
            if (dot < 0 || cells.Count == 2)
                return null;
            var name = part[..dot].TrimStart('$');
            if (name.StartsWith('\'') && name.EndsWith('\'') && name.Length > 1)
                name = name[1..^1].Replace("''", "'", StringComparison.Ordinal);
            if (name.Length > 0)
            {
                // "'file:///a.ods'#$Sheet1.A1" is in another file; a second sheet would be a range over several.
                if (name.Contains('#', StringComparison.Ordinal) || cells.Count == 1 && !name.Equals(sheet, StringComparison.OrdinalIgnoreCase))
                    return null;
                sheet = name;
            }
            cells.Add(part[(dot + 1)..]);
            start = end + 1;
        }
        var text = string.Join(':', cells);
        return sheet is null ? text : $"'{sheet.Replace("'", "''", StringComparison.Ordinal)}'!{text}";
    }

    /// <summary>The first <paramref name="wanted"/> after position <paramref name="from"/> outside quotes, or -1.</summary>
    private static int End(string text, int from, char wanted)
    {
        var quoted = false;
        for (var i = from + 1; i < text.Length; i++)
        {
            if (text[i] == '\'')
                quoted = !quoted;
            else if (text[i] == wanted && !quoted)
                return i;
        }
        return -1;
    }

    /// <summary>"name(a;b)" as its name and what is between the brackets; the whole text and null when it isn't like that.</summary>
    public static (string Name, string? Inside) Call(string text)
    {
        var open = text.IndexOf('(', StringComparison.Ordinal);
        return open > 0 && text.EndsWith(')') && text.AsSpan(0, open).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyz-") < 0
            ? (text[..open], text[(open + 1)..^1]) : (text, null);
    }

    /// <summary>The arguments of a condition ("1;5" or "1,5"), split where nothing is open.</summary>
    public static List<string> Arguments(string text)
    {
        var arguments = new List<string>();
        var (start, depth) = (0, 0);
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '"' or '\'':
                    var end = text.IndexOf(text[i], i + 1);
                    i = end < 0 ? text.Length : end;
                    break;
                case '(' or '[' or '{':
                    depth++;
                    break;
                case ')' or ']' or '}':
                    depth--;
                    break;
                case ';' or ',' when depth == 0:
                    arguments.Add(text[start..i]);
                    start = i + 1;
                    break;
            }
        }
        arguments.Add(text[start..]);
        return arguments;
    }

    /// <summary>"&gt;=5" as the operator's name in cellIs rules and what follows it; null when there is none.</summary>
    public static (string Operator, string Value)? Comparison(string text)
    {
        text = text.Trim();
        foreach (var (sign, name) in new[]
                 {
                     ("<=", "lessThanOrEqual"), (">=", "greaterThanOrEqual"), ("!=", "notEqual"), ("<>", "notEqual"),
                     ("=", "equal"), ("<", "lessThan"), (">", "greaterThan"),
                 })
        {
            if (text.StartsWith(sign, StringComparison.Ordinal))
                return (name, text[sign.Length..]);
        }
        return null;
    }
}
