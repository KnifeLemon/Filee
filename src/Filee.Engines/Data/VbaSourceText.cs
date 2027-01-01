// VBA class and standard module source as a table and data tree: one row per source line, with its line number.

using System.Globalization;

namespace Filee.Engines.Data;

internal static class VbaSourceText
{
    /// <summary>The header row and one row per source line; a trailing line break ends the last line, not a new one.</summary>
    public static IEnumerable<IEnumerable<string>> Rows(string source)
    {
        yield return ["Line", "Text"];
        foreach (var (number, line) in Lines(source))
            yield return [number.ToString(CultureInfo.InvariantCulture), line];
    }

    /// <summary>The same table as a data tree: an array of records keyed <c>Line</c> and <c>Text</c>.</summary>
    public static List<object?> Tree(string source) =>
        [.. Lines(source).Select(item => new DataMap { ["Line"] = (long)item.Number, ["Text"] = item.Line })];

    private static IEnumerable<(int Number, string Line)> Lines(string source)
    {
        using var reader = new StringReader(source);
        var number = 0;
        while (reader.ReadLine() is { } line)
            yield return (++number, line);
    }
}
