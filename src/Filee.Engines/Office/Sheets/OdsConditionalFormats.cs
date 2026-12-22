// The conditional formats and sparklines of an OpenDocument table. OpenDocument has the conditions in the cells' styles
// (style:map: a condition and the style it applies); LibreOffice also writes them per table with what the format doesn't
// know (calcext:conditional-formats: colour scales, data bars, icon sets, dates), and then the maps say the same again
// and are left alone. For now each condition is only found and kept as ConditionalFormat.Unread, so the printer names it
// as left out.

using System.Xml.Linq;

namespace Filee.Engines.Office.Sheets;

/// <param name="find">A cell style by name.</param>
internal sealed class OdsConditionalFormats(Func<string, XElement?> find)
{
    private static readonly XNamespace Style = OdsNumberStyles.Style;
    private static readonly XNamespace CalcExt = "urn:org:documentfoundation:names:experimental:calc:xmlns:calcext:1.0";

    /// <summary>Styles one cell style is followed up through its parents at most.</summary>
    private const int MaxParents = 20;

    /// <summary>The style:map elements of a style by name, its parents' after its own.</summary>
    private readonly Dictionary<string, List<XElement>> _maps = new(StringComparer.Ordinal);

    /// <summary>The cells of the table being read by the style with maps they have, in the order first seen.</summary>
    private readonly Dictionary<string, List<CellRange>> _cells = new(StringComparer.Ordinal);

    /// <summary>The last range of a style over the same columns, which the next row's makes longer.</summary>
    private readonly Dictionary<(string Style, int Left, int Right), int> _open = [];

    /// <summary>Notes a run of cells of the table being read.</summary>
    public void Cells(string? styleName, int row, int rows, int column, int columns)
    {
        if (styleName is null || Maps(styleName).Count == 0)
            return;
        if (!_cells.TryGetValue(styleName, out var ranges))
            _cells[styleName] = ranges = [];
        var (bottom, right) = (Math.Min(row + rows - 1, SheetPagination.MaxRow), Math.Min(column + columns - 1, SheetPagination.MaxColumn));
        if (_open.TryGetValue((styleName, column, right), out var last) && ranges[last].Bottom + 1 == row)
        {
            ranges[last] = ranges[last] with { Bottom = bottom };
            return;
        }
        _open[(styleName, column, right)] = ranges.Count;
        ranges.Add(new CellRange(row, column, bottom, right));
    }

    /// <summary>Gives <paramref name="sheet"/> the conditional formats and sparklines of its table, whose cells are all noted.</summary>
    public void Finish(XElement table, Worksheet sheet)
    {
        var own = table.Elements(CalcExt + "conditional-formats").Elements(CalcExt + "conditional-format").ToList();
        if (own.Count > 0)
        {
            foreach (var format in own)
            {
                var ranges = OdsReader.PrintRanges((string?)format.Attribute(CalcExt + "target-range-address"));
                if (ranges.Count == 0)
                    continue;
                foreach (var _ in format.Elements())
                    sheet.ConditionalFormats.Add(new ConditionalFormat(ranges, ConditionalFormat.Unread, sheet.ConditionalFormats.Count + 1));
            }
        }
        else
        {
            foreach (var (style, ranges) in _cells)
            {
                foreach (var _ in Maps(style))
                    sheet.ConditionalFormats.Add(new ConditionalFormat(ranges, ConditionalFormat.Unread, sheet.ConditionalFormats.Count + 1));
            }
        }
        _cells.Clear();
        _open.Clear();

        foreach (var sparkline in table.Elements(CalcExt + "sparkline-groups").Elements(CalcExt + "sparkline-group")
                     .Elements(CalcExt + "sparklines").Elements(CalcExt + "sparkline"))
        {
            foreach (var cell in OdsReader.PrintRanges((string?)sparkline.Attribute(CalcExt + "cell-address")))
                sheet.Sparklines.Add(new Sparkline(cell.Top, cell.Left));
        }
    }

    private List<XElement> Maps(string styleName)
    {
        if (_maps.TryGetValue(styleName, out var known))
            return known;
        var maps = new List<XElement>();
        var name = styleName;
        for (var i = 0; i < MaxParents && name is not null && find(name) is { } style; i++)
        {
            maps.AddRange(style.Elements(Style + "map"));
            name = (string?)style.Attribute(Style + "parent-style-name");
        }
        return _maps[styleName] = maps;
    }
}
