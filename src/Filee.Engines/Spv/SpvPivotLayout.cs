// Lays out a parsed SPSS light table as an editable document table: row and column dimensions with
// grouped labels and spans, layer selection, data cells, notes tables and footnotes.

using Filee.Core.Conversion;
using Filee.Engines.Hwp.Hwpx;

namespace Filee.Engines.Spv;

/// <summary>Builds HTable blocks from a light table's dimensions, axes and cells.</summary>
internal static class SpvPivotLayout
{
    private const string HeaderFill = "#EEF1F6";
    private const string NoteFill = "#F6F8FB";

    /// <summary>The regular pivot table grid.</summary>
    public static HTable? Build(SpvLightTable table)
    {
        var rows = ReversedLayouts(table, table.RowDimensions);
        var columns = ReversedLayouts(table, table.ColumnDimensions);
        if (table.LayerDimensions.Any(i => table.Dimensions[i].Flatten().Count == 0))
            return null;
        var rowLeafCounts = rows.Select(r => r.Leaves.Count).ToArray();
        var columnLeafCounts = columns.Select(c => c.Leaves.Count).ToArray();
        var rowCount = Product(rowLeafCounts);
        var columnCount = columns.Count == 0 ? 1 : Product(columnLeafCounts);
        if (rowCount <= 0 || columnCount <= 0)
            return null;
        var labelColumns = rows.Sum(r => r.MaxDepth);
        var dataColumns = columnCount;
        var totalColumns = labelColumns + dataColumns;
        if (totalColumns > HwpxWriter.MaxTableColumns || (long)totalColumns * ((long)rowCount + 32) > HwpxWriter.MaxTableCells)
            throw new ConversionRefusedException("error.document_too_large", "The SPSS output table is too large to lay out.");
        if (rowCount > 200_000)
            throw new ConversionRefusedException("error.document_too_large", "The SPSS output table has too many rows.");

        var formatting = table.Formatting;
        var headerFormat = table.Area(5) ?? table.Area(7);
        var rowLabelFormat = table.Area(6) ?? table.Area(7);
        var dataFormat = table.Area(7);
        var scale = totalColumns > 10 ? 0.76 : totalColumns > 8 ? 0.88 : 1.0;
        var hTable = new HTable
        {
            ColumnCount = totalColumns,
            Borders = GridBorders(),
            CellMargin = new HInsets(90, 90, 55, 55),
        };
        SetRelativeWidths(hTable, labelColumns, dataColumns);
        var markers = table.FootnoteMarker;

        var layerLeaves = SelectLayers(table);
        var headerRows = new List<HRow>();
        if (rows.Any(r => !r.Dimension.HideDimLabel))
        {
            var row = new HRow { Header = true };
            foreach (var dim in rows)
            {
                var text = dim.Dimension.HideDimLabel ? "" : dim.Name;
                row.Cells.Add(Cell(headerFormat, formatting, text, header: true, colSpan: dim.MaxDepth,
                    fill: HeaderFill, align: HAlign.Center, fontScale: scale));
            }
            row.Cells.Add(Cell(headerFormat, formatting, "", header: true, colSpan: dataColumns, fill: HeaderFill, fontScale: scale));
            headerRows.Add(row);
        }

        var columnHeaderStart = headerRows.Count;
        var columnHeaderCount = BuildColumnHeaderRows(table, columns, columnLeafCounts, dataColumns, headerFormat,
            formatting, headerRows, scale);
        if (labelColumns > 0 && columnHeaderCount > 0)
        {
            var corner = table.Corner?.Render(formatting).Trim() ?? "";
            headerRows[columnHeaderStart].Cells.Insert(0, Cell(headerFormat, formatting, corner, header: true,
                colSpan: labelColumns, rowSpan: columnHeaderCount, fill: HeaderFill, align: HAlign.Center, fontScale: scale));
        }

        for (var r = 0; r < rowCount; r++)
        {
            var row = new HRow();
            var rowIndices = CombinationIndices(r, rowLeafCounts);
            for (var k = 0; k < rows.Count; k++)
            {
                var layout = rows[k];
                var inner = SuffixProduct(rowLeafCounts, k + 1);
                var leafIndex = rowIndices[k];
                var leaf = layout.Leaves[leafIndex];
                for (var depth = 0; depth < layout.MaxDepth; depth++)
                {
                    if (depth < layout.GroupDepth)
                    {
                        var range = layout.RangeAt[depth][leafIndex];
                        if (leafIndex == range.Start)
                        {
                            row.Cells.Add(Cell(rowLabelFormat, formatting, range.Label, header: false,
                                rowSpan: range.Length * inner, fill: null, align: HAlign.Left, markers: markers, fontScale: scale));
                        }
                    }
                    else if (r % inner == 0)
                    {
                        row.Cells.Add(Cell(rowLabelFormat, formatting, leaf.Label, header: false,
                            rowSpan: inner, fill: null, align: HAlign.Left, markers: markers, fontScale: scale));
                    }
                }
            }
            for (var c = 0; c < dataColumns; c++)
            {
                var colIndices = columns.Count == 0 ? [] : CombinationIndices(c, columnLeafCounts);
                var value = ValueAt(table, rows, columns, layerLeaves, rowIndices, colIndices);
                var (text, numeric) = Render(value, table);
                row.Cells.Add(Cell(dataFormat, formatting, text, header: false,
                    fill: null, align: DataAlign(dataFormat, numeric), value: value, numeric: numeric, markers: markers, fontScale: scale));
            }
            hTable.Rows.Add(row);
        }
        var allRows = new List<HRow>(headerRows.Count + hTable.Rows.Count);
        allRows.AddRange(headerRows);
        allRows.AddRange(hTable.Rows);
        hTable.Rows.Clear();
        hTable.Rows.AddRange(allRows);
        return hTable;
    }

    /// <summary>A notes or warning table: labels in the left column, values in the right, groups as section rows.</summary>
    public static HTable? BuildKeyValue(SpvLightTable table, bool includeHeader)
    {
        if (table.RowDimensions.Count != 1 && table.ColumnDimensions.Count != 1)
            return null;
        var dimIndex = table.RowDimensions.Count == 1 ? table.RowDimensions[0] : table.ColumnDimensions[0];
        var dim = table.Dimensions[dimIndex];
        var formatting = table.Formatting;
        var valueFormat = table.Area(7);
        var labelFormat = table.Area(6) ?? valueFormat;
        var markers = table.FootnoteMarker;
        var hTable = new HTable
        {
            ColumnCount = 2,
            Borders = GridBorders(),
            CellMargin = new HInsets(90, 90, 50, 50),
            RelativeWidths = [0.28, 0.72],
        };
        if (includeHeader)
        {
            var head = new HRow { Header = true };
            head.Cells.Add(Cell(valueFormat, formatting, "Item", header: true, fill: HeaderFill, align: HAlign.Left));
            head.Cells.Add(Cell(valueFormat, formatting, "Value", header: true, fill: HeaderFill, align: HAlign.Left));
            hTable.Rows.Add(head);
        }
        var count = 0;
        void AddCategory(SpvCategory category, int depth)
        {
            if (count++ > 20_000)
                throw new ConversionRefusedException("error.document_too_large", "The SPSS output notes table has too many rows.");
            var name = category.Name.Render(formatting).Trim();
            if (!category.IsLeaf && !category.Merge)
            {
                var group = new HRow();
                group.Cells.Add(Cell(labelFormat, formatting, name, header: false, colSpan: 2,
                    fill: NoteFill, align: HAlign.Left, bold: true));
                hTable.Rows.Add(group);
                foreach (var child in category.Children)
                    AddCategory(child, depth + 1);
                return;
            }
            if (!category.IsLeaf && category.Merge)
            {
                foreach (var child in category.Children)
                    AddCategory(child, depth);
                return;
            }
            var row = new HRow();
            row.Cells.Add(Cell(labelFormat, formatting, name, header: false, fill: NoteFill, align: HAlign.Left,
                indent: depth));
            var index = CellIndex(table, dimIndex, category.LeafIndex);
            table.Cells.TryGetValue(index, out var value);
            var (text, numeric) = Render(value, table);
            row.Cells.Add(Cell(valueFormat, formatting, text, header: false, value: value,
                align: DataAlign(valueFormat, numeric), numeric: numeric, markers: markers));
            hTable.Rows.Add(row);
        }
        foreach (var root in dim.Roots)
            AddCategory(root, 0);
        return hTable.Rows.Count > 0 ? hTable : null;
    }

    private static int BuildColumnHeaderRows(SpvLightTable table, List<DimLayout> columns, int[] leafCounts, int dataColumns,
        SpvArea? headerFormat, SpvFormatting formatting, List<HRow> headerRows, double scale)
    {
        _ = table;
        var start = headerRows.Count;
        if (columns.Count == 0)
            return 0;
        foreach (var dim in columns.Where(d => !d.Dimension.HideDimLabel))
        {
            var row = new HRow { Header = true };
            row.Cells.Add(Cell(headerFormat, formatting, dim.Name, header: true, colSpan: dataColumns,
                fill: HeaderFill, align: HAlign.Center, fontScale: scale));
            headerRows.Add(row);
        }
        for (var k = 0; k < columns.Count; k++)
        {
            var layout = columns[k];
            var prefixCount = Product(leafCounts[..k]);
            var inner = SuffixProduct(leafCounts, k + 1);
            for (var depth = 0; depth < layout.MaxDepth; depth++)
            {
                var row = new HRow { Header = true };
                var ranges = depth < layout.GroupDepth ? layout.Segments[depth] : LeafRanges(layout);
                for (var prefix = 0; prefix < prefixCount; prefix++)
                {
                    foreach (var range in ranges)
                    {
                        row.Cells.Add(Cell(headerFormat, formatting, range.Label, header: true,
                            colSpan: range.Length * inner, fill: HeaderFill, align: HAlign.Center, fontScale: scale));
                    }
                }
                headerRows.Add(row);
            }
        }
        return headerRows.Count - start;
    }

    private static List<GroupRange> LeafRanges(DimLayout layout) =>
        [.. layout.Leaves.Select((leaf, i) => new GroupRange(i, 1, leaf.Label))];

    private static List<DimLayout> ReversedLayouts(SpvLightTable table, List<int> dimensions)
    {
        var list = new List<DimLayout>();
        for (var i = dimensions.Count - 1; i >= 0; i--)
            list.Add(DimLayout.Build(table.Dimensions[dimensions[i]], table.Formatting));
        return list;
    }

    private static List<SpvCategory> SelectLayers(SpvLightTable table)
    {
        var layers = table.LayerDimensions.Select(i => table.Dimensions[i]).ToList();
        var leaves = new List<SpvCategory>();
        if (layers.Count == 0)
            return leaves;
        var counts = layers.Select(l => Math.Max(1, l.Flatten().Count)).ToArray();
        var remaining = table.CurrentLayer;
        var selected = new int[layers.Count];
        for (var i = layers.Count - 1; i >= 0; i--)
        {
            selected[i] = remaining % counts[i];
            remaining /= counts[i];
        }
        for (var i = 0; i < layers.Count; i++)
        {
            var flattened = layers[i].Flatten();
            leaves.Add(flattened[Math.Clamp(selected[i], 0, flattened.Count - 1)]);
        }
        return leaves;
    }

    private static long CellIndex(SpvLightTable table, int dimIndex, int leafIndex)
    {
        long index = 0;
        for (var i = 0; i < table.Dimensions.Count; i++)
        {
            var count = table.Dimensions[i].Flatten().Count;
            var x = i == dimIndex ? leafIndex : 0;
            index = count * index + x;
        }
        return index;
    }

    private static SpvValue? ValueAt(SpvLightTable table, List<DimLayout> rows, List<DimLayout> columns,
        List<SpvCategory> layerLeaves, int[] rowIndices, int[] colIndices)
    {
        var coordinates = new int[table.Dimensions.Count];
        for (var i = 0; i < table.LayerDimensions.Count && i < layerLeaves.Count; i++)
            coordinates[table.LayerDimensions[i]] = layerLeaves[i].LeafIndex;
        for (var k = 0; k < rows.Count; k++)
            coordinates[table.RowDimensions[table.RowDimensions.Count - 1 - k]] = rows[k].Leaves[rowIndices[k]].LeafIndex;
        for (var k = 0; k < columns.Count; k++)
            coordinates[table.ColumnDimensions[table.ColumnDimensions.Count - 1 - k]] = columns[k].Leaves[colIndices[k]].LeafIndex;
        long index = 0;
        for (var i = 0; i < table.Dimensions.Count; i++)
        {
            var count = table.Dimensions[i].Flatten().Count;
            index = count * index + coordinates[i];
        }
        return table.Cells.GetValueOrDefault(index);
    }

    private static int[] CombinationIndices(int position, int[] counts)
    {
        var indices = new int[counts.Length];
        for (var i = counts.Length - 1; i >= 0; i--)
        {
            var divisor = SuffixProduct(counts, i + 1);
            indices[i] = (position / divisor) % counts[i];
        }
        return indices;
    }

    private static int Product(int[] values)
    {
        long product = 1;
        foreach (var value in values)
        {
            if (value <= 0)
                return 0;
            product *= value;
            if (product > int.MaxValue)
                return int.MaxValue;
        }
        return (int)product;
    }

    private static int SuffixProduct(int[] values, int start)
    {
        var product = 1;
        for (var i = start; i < values.Length; i++)
            product = checked(product * values[i]);
        return product;
    }

    private static (string Text, bool Numeric) Render(SpvValue? value, SpvLightTable table)
    {
        if (value is null)
            return ("", false);
        return (value.Render(table.Formatting), value.IsNumeric);
    }

    private static HAlign DataAlign(SpvArea? area, bool numeric)
    {
        if (area is null)
            return numeric ? HAlign.Right : HAlign.Left;
        return area.HAlign switch
        {
            0 => HAlign.Center,
            2 => HAlign.Left,
            4 or 61453 => HAlign.Right,
            _ => numeric ? HAlign.Right : HAlign.Left,
        };
    }

    private static HBorders GridBorders()
    {
        var line = new HBorder(HBorderStyle.Solid, 0.12, "#B8C0CC");
        return new HBorders(line, line, line, line);
    }

    private static void SetRelativeWidths(HTable table, int labelColumns, int dataColumns)
    {
        var widths = new List<double>();
        for (var i = 0; i < labelColumns; i++)
            widths.Add(1.35);
        for (var i = 0; i < dataColumns; i++)
            widths.Add(1.0);
        var total = widths.Sum();
        if (total > 0)
            table.RelativeWidths = [.. widths.Select(w => w / total)];
    }

    private static HCell Cell(SpvArea? area, SpvFormatting formatting, string text, bool header, int colSpan = 1,
        int rowSpan = 1, string? fill = null, HAlign align = HAlign.Left, SpvValue? value = null, bool numeric = false,
        bool bold = false, int indent = 0, Func<int, string>? markers = null, double fontScale = 1.0)
    {
        _ = numeric;
        var format = area?.Format(formatting.Encoding) ?? new HCharFormat(Size: 900);
        if (header || bold)
            format = format with { Bold = true };
        if (fontScale < 1.0 && format.Size is int size)
            format = format with { Size = Math.Max(650, (int)Math.Round(size * fontScale)) };
        var cell = new HCell
        {
            ColSpan = Math.Max(1, colSpan),
            RowSpan = Math.Max(1, rowSpan),
            Fill = fill,
            VerticalAlign = HVerticalAlign.Center,
        };
        var paragraph = new HParagraph
        {
            Format = new HParaFormat(Align: align, Left: indent > 0 ? indent * 260 : null, After: 0),
        };
        AddText(paragraph, text, format);
        if (value is not null)
        {
            foreach (var subscript in value.Subscripts)
            {
                var sub = subscript.Decode(formatting.Encoding);
                if (sub.Length > 0)
                    paragraph.Inlines.Add(new HText(sub, format with { Subscript = true, Size = Math.Max(600, (format.Size ?? 900) - 150) }));
            }
            if (markers is not null)
            {
                foreach (var reference in value.FootnoteRefs)
                {
                    var marker = markers(reference);
                    if (marker.Length > 0)
                        paragraph.Inlines.Add(new HText(marker, format with { Superscript = true, Size = Math.Max(600, (format.Size ?? 900) - 150) }));
                }
            }
        }
        cell.Blocks.Add(paragraph);
        return cell;
    }

    private static void AddText(HParagraph paragraph, string text, HCharFormat format)
    {
        if (text.Length == 0)
            return;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
                paragraph.Inlines.Add(new HLineBreak(format));
            if (lines[i].Length > 0)
                paragraph.Inlines.Add(new HText(lines[i], format));
        }
    }
}

internal sealed class DimLayout
{
    public required SpvDimension Dimension { get; init; }
    public required string Name { get; init; }
    public required List<LeafInfo> Leaves { get; init; }
    public required int GroupDepth { get; init; }
    public required List<GroupRange>[] Segments { get; init; }
    public required GroupRange[][] RangeAt { get; init; }
    public int MaxDepth => GroupDepth + 1;

    public static DimLayout Build(SpvDimension dimension, SpvFormatting formatting)
    {
        var name = dimension.Name.Render(formatting).Trim();
        var leaves = new List<LeafInfo>();
        var maxDepth = 0;
        void Walk(IEnumerable<SpvCategory> categories, List<(object Node, string Label)> groups)
        {
            foreach (var category in categories)
            {
                if (category.IsLeaf)
                {
                    var label = category.Name.Render(formatting).TrimEnd();
                    leaves.Add(new LeafInfo(category, label, [.. groups]));
                    maxDepth = Math.Max(maxDepth, groups.Count);
                }
                else if (category.Merge)
                {
                    Walk(category.Children, groups);
                }
                else
                {
                    groups.Add((category, category.Name.Render(formatting).Trim()));
                    Walk(category.Children, groups);
                    groups.RemoveAt(groups.Count - 1);
                }
            }
        }
        Walk(dimension.Roots, []);
        var segments = new List<GroupRange>[maxDepth];
        var rangeAt = new GroupRange[maxDepth][];
        for (var depth = 0; depth < maxDepth; depth++)
        {
            segments[depth] = [.. BuildRanges(leaves, depth)];
            rangeAt[depth] = new GroupRange[leaves.Count];
            foreach (var range in segments[depth])
            {
                for (var i = range.Start; i < range.Start + range.Length && i < leaves.Count; i++)
                    rangeAt[depth][i] = range;
            }
        }
        return new DimLayout
        {
            Dimension = dimension,
            Name = name,
            Leaves = leaves,
            GroupDepth = maxDepth,
            Segments = segments,
            RangeAt = rangeAt,
        };
    }

    private static IEnumerable<GroupRange> BuildRanges(List<LeafInfo> leaves, int depth)
    {
        var index = 0;
        while (index < leaves.Count)
        {
            var start = index;
            if (depth < leaves[index].Groups.Count)
            {
                var node = leaves[index].Groups[depth].Node;
                var label = leaves[index].Groups[depth].Label;
                while (index < leaves.Count && depth < leaves[index].Groups.Count &&
                       ReferenceEquals(leaves[index].Groups[depth].Node, node))
                    index++;
                yield return new GroupRange(start, index - start, label);
            }
            else
            {
                while (index < leaves.Count && depth >= leaves[index].Groups.Count)
                    index++;
                yield return new GroupRange(start, index - start, "");
            }
        }
        if (leaves.Count == 0)
            yield return new GroupRange(0, 1, "");
    }
}

internal sealed class LeafInfo(SpvCategory category, string label, List<(object Node, string Label)> groups)
{
    public SpvCategory Category { get; } = category;
    public int LeafIndex => Category.LeafIndex;
    public string Label { get; } = label;
    public List<(object Node, string Label)> Groups { get; } = groups;
}

internal sealed record GroupRange(int Start, int Length, string Label);
