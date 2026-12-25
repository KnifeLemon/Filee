// The defined names of a workbook for spreadsheet → spreadsheet conversions: names of cells, constants and formulas,
// for the whole workbook or one sheet. What a name stands for is written in the output's grammar as cells' formulas are
// (SheetFormulas); the cells' own formulas have the places of the names in them instead of the names.
//
// A name that stands for something that can't be written (cells of another workbook, a macro, a function outside the
// table) is left out and counted; names nobody sees (hidden ones, those Excel makes for itself) without a word.

using System.Globalization;
using System.Text.RegularExpressions;

namespace Filee.Engines.Office.Sheets;

internal static partial class SheetNames
{
    /// <summary>What <see cref="Workbook.LeaveOut"/> counts names under.</summary>
    public const string Part = "names";

    /// <summary>Names written at most; Excel has no limit of its own.</summary>
    private const int MaxNames = 100_000;

    /// <summary>A name as it is written.</summary>
    /// <param name="Sheet">The place of the sheet the name is for, or null for the whole workbook.</param>
    /// <param name="Formula">In the grammar of the output, without "=".</param>
    /// <param name="Moves">It has relative references, which count from the first cell of a sheet.</param>
    internal sealed record Written(string Name, int? Sheet, string Formula, bool Moves);

    /// <summary>The names an output can have, the workbook's first; the others are counted.</summary>
    /// <param name="links">The sheets' names in the file by the workbook's (<see cref="SheetLinks.Names"/>).</param>
    /// <param name="ods">In OpenFormula; otherwise as Excel writes it.</param>
    public static List<Written> Of(Workbook book, IReadOnlyList<Worksheet> sheets, IReadOnlyDictionary<string, string> links, bool ods)
    {
        var written = new List<Written>();
        Add(book.Names, book.HiddenNames, null, sheets[0]);
        for (var i = 0; i < sheets.Count; i++)
            Add(sheets[i].Names, sheets[i].HiddenNames, i, sheets[i]);
        return written;

        void Add(Dictionary<string, string> names, HashSet<string> hidden, int? at, Worksheet sheet)
        {
            if (names.Count == 0)
                return;
            var formulas = new SheetFormulas(book, sheet, links, ods);
            foreach (var (name, formula) in names)
            {
                if (hidden.Contains(name) || IsOwn(name))
                    continue;
                // One that reads the same from another cell has fixed references only.
                if (written.Count < MaxNames && IsValid(name, ods) && !Runs().IsMatch(name) && formulas.Rewrite(formula, default, default) is { } text
                    && (formulas.Rewrite(formula, default, (1, 1)) != text) is var moves && !(moves && ods) && (book.KeepsFormulas || Area(text) is not null))
                    written.Add(new Written(name, at, text, moves));
                else
                    book.LeaveOut(Part);
            }
        }
    }

    /// <summary>The sheet and the one range a name written for Excel stands for ("Sheet1!$A$1:$B$2"), or null for anything else.</summary>
    public static (string Sheet, CellRange Cells)? Area(string formula)
    {
        var (sheet, reference) = SheetLinks.SplitSheet(formula);
        return sheet is not null && IsFixed(formula) && XlsxReader.References(reference) is [var cells] ? (sheet, cells) : null;
    }

    /// <summary>Whether a formula is a place that is the same from every cell.</summary>
    public static bool IsFixed(string formula) => FixedArea().IsMatch(SheetLinks.SplitSheet(formula).Reference);

    /// <summary>A name Excel makes for itself: print areas and titles (written as such), filters, functions of later versions.</summary>
    internal static bool IsOwn(string name) => name.StartsWith("_xl", StringComparison.OrdinalIgnoreCase)
        && !(name.StartsWith("_xlnm.", StringComparison.OrdinalIgnoreCase) && name[6..].ToLowerInvariant() is not ("print_area" or "print_titles" or "_filterdatabase"));

    /// <summary>Whether a name may be called so: letters, digits and a few signs, and nothing that reads as a cell.</summary>
    public static bool IsValid(string name, bool ods) => name.Length is > 0 and <= 255 && !name.StartsWith("_xl", StringComparison.OrdinalIgnoreCase)
        && (char.IsLetter(name[0]) || name[0] == '_' || name[0] == '\\' && !ods) && !SheetLinks.IsCellLike(name)
        && name.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '.' || ch is '\\' or '?' && !ods || char.GetUnicodeCategory(ch) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark);

    /// <summary>Names that start a macro when the workbook opens or closes.</summary>
    [GeneratedRegex("^Auto_(Open|Close|Activate|Deactivate)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Runs();

    [GeneratedRegex(@"^(\$[A-Z]{1,3}\$[0-9]{1,7}(:\$[A-Z]{1,3}\$[0-9]{1,7})?|\$[A-Z]{1,3}:\$[A-Z]{1,3}|\$[0-9]{1,7}:\$[0-9]{1,7})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FixedArea();
}
