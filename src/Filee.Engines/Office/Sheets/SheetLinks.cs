// The hyperlinks on cells, for spreadsheet → spreadsheet conversions: XLSX's hyperlink elements, XLSB's BrtHLink, XLS's
// HLINK records and OpenDocument's text:a, and what a HYPERLINK formula with a written-out address stands for. A link
// goes to an address (the web, mail, a file) or to a place in the workbook; an address of any other kind (javascript:,
// a program's own scheme) is left out, as the documents' readers do (MindMapReader.Link), and counted.
//
// An address is kept as a URI: files as "file:///C:/folder/a.xlsx" or "file://server/share/a.xlsx", a file next to the
// workbook by its relative path, with "%20" for spaces. A place is kept in Excel's notation ('My sheet'!A1:B2, a cell of
// the same sheet or a defined name) and looked up when it is written, as sheets may get another name on the way.

using System.Text.RegularExpressions;

namespace Filee.Engines.Office.Sheets;

/// <summary>A hyperlink on a cell or a range.</summary>
/// <param name="Address">Where it goes outside the workbook, or null for a place in it.</param>
/// <param name="Location">The place in the workbook, or the part of the document at <paramref name="Address"/> ("#…"); may be null with an address.</param>
internal sealed record SheetLink(CellRange Range, string? Address, string? Location)
{
    /// <summary>The text shown when the pointer is over the link, or null.</summary>
    public string? Tooltip { get; init; }
}

internal static partial class SheetLinks
{
    /// <summary>Links on one sheet at most (Excel's limit).</summary>
    public const int MaxLinks = 65_530;

    /// <summary>Characters of an address, and of a place, at most (Excel's limit).</summary>
    private const int MaxAddress = 2_083;

    /// <summary>Characters of a tooltip at most (Excel's limit).</summary>
    private const int MaxTooltip = 255;

    /// <summary>What <see cref="Workbook.LeaveOut"/> counts links under.</summary>
    public const string Part = "links";

    /// <summary>Puts a link on <paramref name="range"/> of the sheet; one that goes where links don't is counted as left out.</summary>
    /// <param name="address">A URI, a path or "#place"; null for a place in the workbook.</param>
    public static void Add(Workbook book, Worksheet sheet, CellRange range, string? address, string? location, string? tooltip)
    {
        if (range.Bottom > SheetPagination.MaxRow || range.Right > SheetPagination.MaxColumn)
            return;
        if (sheet.Links.Count >= MaxLinks || Create(range, address, location) is not { } link)
        {
            book.LeaveOut(Part);
            return;
        }
        sheet.Links.Add(string.IsNullOrWhiteSpace(tooltip) ? link : link with { Tooltip = tooltip.Length > MaxTooltip ? tooltip[..MaxTooltip] : tooltip });
    }

    /// <summary>The link of a formula like HYPERLINK("https://filee.sh","Filee"), or null when its address isn't written out in it.</summary>
    /// <param name="formula">The formula in A1 notation, without its "=".</param>
    public static string? OfFormula(string? formula) =>
        formula is not null && HyperlinkCall().Match(formula) is { Success: true } call ? call.Groups[1].Value.Replace("\"\"", "\"", StringComparison.Ordinal) : null;

    [GeneratedRegex("""^\s*HYPERLINK\(\s*"((?:[^"]|"")*)"\s*(?:\)|,\s*(?:"(?:[^"]|"")*"|[-+.$A-Z0-9]*)\s*\))\s*$""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HyperlinkCall();

    private static SheetLink? Create(CellRange range, string? address, string? location)
    {
        location = location?.Trim().TrimStart('#');
        if (string.IsNullOrEmpty(location))
            location = null;
        address = address?.Trim();
        // "https://filee.sh/docs#links": the part after "#" is kept on its own, as Excel does.
        if (address is not null && !address.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && address.IndexOf('#', StringComparison.Ordinal) is >= 0 and var hash)
        {
            location ??= address[(hash + 1)..] is { Length: > 0 } fragment ? fragment : null;
            address = address[..hash];
        }
        if (location is { Length: > MaxAddress } || location?.Any(char.IsControl) == true)
            return null;
        if (string.IsNullOrEmpty(address))
            return location is null ? null : new SheetLink(range, null, location);
        return Safe(address) is { } safe ? new SheetLink(range, safe, location) : null;
    }

    /// <summary>An address a link may have, as a URI: the web, mail, a file, or a file by its relative path; null for others.</summary>
    internal static string? Safe(string address)
    {
        if (address.Length is 0 or > MaxAddress || address.Any(char.IsControl))
            return null;
        if (address.StartsWith(@"\\", StringComparison.Ordinal))
            address = "file:" + address;
        else if (address.Length > 2 && address[1] == ':' && char.IsAsciiLetter(address[0]) && address[2] is '\\' or '/')
            address = "file:///" + address;
        var scheme = Scheme().Match(address);
        if (scheme.Success)
        {
            switch (scheme.Groups[1].Value.ToLowerInvariant())
            {
                case "http" or "https" or "mailto":
                    address = address.Replace(" ", "%20", StringComparison.Ordinal);
                    break;
                case "file":
                    var path = address[5..].Replace('\\', '/').Replace(" ", "%20", StringComparison.Ordinal);
                    var rest = path.TrimStart('/');
                    if (rest.Length == 0)
                        return null;
                    // Two slashes, or four and more ("file:///\\server\share"): a server's name follows.
                    address = (path.Length - rest.Length is 2 or >= 4 && !IsDrive(rest) ? "file://" : "file:///") + rest;
                    break;
                default:
                    return null;
            }
            return Uri.TryCreate(address, UriKind.Absolute, out _) ? address : null;
        }
        // A path from the folder of the workbook on. Anything with a colon might be a scheme after all.
        address = address.Replace('\\', '/').Replace(" ", "%20", StringComparison.Ordinal);
        return address.StartsWith('/') || address.Contains(':', StringComparison.Ordinal) || !Uri.TryCreate(address, UriKind.Relative, out _) ? null : address;
    }

    private static bool IsDrive(string path) => path.Length > 1 && char.IsAsciiLetter(path[0]) && path[1] is ':' or '|';

    [GeneratedRegex("^([A-Za-z][A-Za-z0-9+.-]*):", RegexOptions.CultureInvariant)]
    private static partial Regex Scheme();

    /// <summary>Whether the address is a path from the workbook's folder on.</summary>
    public static bool IsRelative(string address) => !Scheme().IsMatch(address);

    /// <summary>The path of a file address or a relative one as Windows writes it, or null for other addresses.</summary>
    public static string? WindowsPath(string address)
    {
        string path;
        if (IsRelative(address))
            path = address;
        else if (address.StartsWith("file:///", StringComparison.OrdinalIgnoreCase) && IsDrive(address[8..]))
            path = address[8..];
        else if (address.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && address.Length > 7 && address[7] != '/')
            path = address[5..];
        else
            return null;
        return Uri.UnescapeDataString(path).Replace('/', '\\');
    }

    /// <summary>The sheets' names as they are written, by the names the workbook gave them (the first of equal ones).</summary>
    public static Dictionary<string, string> Names(IEnumerable<Worksheet> sheets, IEnumerable<string> written)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (sheet, name) in sheets.Zip(written))
            names.TryAdd(sheet.Name, name);
        return names;
    }

    /// <summary>
    /// The sheet and cells a place in the workbook means, the sheet by the name it is written with; null when the output
    /// has no such sheet or name.
    /// </summary>
    /// <param name="names">From <see cref="Names"/>.</param>
    public static (string Sheet, CellRange Cells)? Place(Workbook book, Worksheet sheet, string location, IReadOnlyDictionary<string, string> names)
    {
        for (var step = 0; step < 4; step++)
        {
            var (target, reference) = SplitSheet(location);
            string? written;
            if (XlsxReader.References(reference) is [var cells, ..])
                return names.TryGetValue(target ?? sheet.Name, out written) ? (written, cells) : null;
            // A defined name stands for a place, or for another name.
            if (!sheet.Names.TryGetValue(reference, out var formula) && !book.Names.TryGetValue(reference, out formula))
                return target is null && names.TryGetValue(reference, out written) ? (written, new CellRange(0, 0, 0, 0)) : null;
            location = formula.TrimStart('=');
        }
        return null;
    }

    /// <summary>"'My sheet'!A1" as the sheet's name (null without one) and what follows it.</summary>
    public static (string? Sheet, string Reference) SplitSheet(string location)
    {
        var at = location.LastIndexOf('!');
        if (at < 0)
            return (null, location);
        var name = location[..at];
        if (name.Length > 1 && name[0] == '\'' && name[^1] == '\'')
            name = name[1..^1].Replace("''", "'", StringComparison.Ordinal);
        return (name, location[(at + 1)..]);
    }

    /// <summary>A sheet's name as formulas and links write it: in quotes unless it is letters and digits that can't be taken for a cell.</summary>
    public static string Quote(string sheet) =>
        PlainName().IsMatch(sheet) && !CellLike().IsMatch(sheet) ? sheet : "'" + sheet.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>Whether a name reads as a cell, a row or a truth value ("AB12", "R1C1", "TRUE").</summary>
    public static bool IsCellLike(string name) => CellLike().IsMatch(name);

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainName();

    [GeneratedRegex("^([A-Za-z]{1,3}[0-9]+|[Rr][0-9]*([Cc][0-9]*)?|[Cc][0-9]*|TRUE|FALSE)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CellLike();

    /// <summary>Cells in A1 notation: "B2", "A1:C3".</summary>
    public static string Cells(CellRange range)
    {
        var first = SheetComments.CellName(range.Top, range.Left);
        return range.Top == range.Bottom && range.Left == range.Right ? first : first + ":" + SheetComments.CellName(range.Bottom, range.Right);
    }

    /// <summary>Cells in A1 notation that stay where they are when a formula moves: "$B$2", "$A$1:$C$3".</summary>
    public static string Fixed(CellRange range)
    {
        static string Cell(int row, int column) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"${XlsxWriter.ColumnName(column)}${row + 1}");
        var first = Cell(range.Top, range.Left);
        return range.Top == range.Bottom && range.Left == range.Right ? first : first + ":" + Cell(range.Bottom, range.Right);
    }

    /// <summary>
    /// The link of each cell with something in it, for a format that has links in cells instead of on ranges; the first
    /// one where several meet. Links on no such cell are left out of it and counted.
    /// </summary>
    public static Dictionary<(int Row, int Column), SheetLink> ByCell(Workbook book, Worksheet sheet)
    {
        var links = new Dictionary<(int, int), SheetLink>();
        // shortcut: links on ranges walk the sheet's rows; past this many steps the ranges left are counted as left out.
        var steps = 20_000_000L;
        foreach (var link in sheet.Links)
        {
            var found = false;
            void Take(int row, int column, SheetCell cell)
            {
                if (cell.Text.Length > 0 && cell.Picture is null)
                    found |= links.TryAdd((row, column), link);
            }
            var range = link.Range;
            if (range.Top == range.Bottom && range.Left == range.Right)
            {
                if (sheet.Get(range.Top, range.Left) is { } only)
                    Take(range.Top, range.Left, only);
            }
            else if (steps > 0)
            {
                foreach (var (row, cells) in sheet.Rows)
                {
                    steps--;
                    if (row < range.Top)
                        continue;
                    if (row > range.Bottom)
                        break;
                    foreach (var (column, cell) in cells)
                    {
                        steps--;
                        if (column > range.Right)
                            break;
                        if (column >= range.Left)
                            Take(row, column, cell);
                    }
                }
            }
            if (!found)
                book.LeaveOut(Part);
        }
        return links;
    }
}
