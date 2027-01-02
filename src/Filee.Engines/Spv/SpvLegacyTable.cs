// Older SPSS tables store their cells in tableData.bin (legacy binary sources) and their structure in
// table.xml (VizML). Light members are preferred; for legacy members the title and raw data variables are kept
// as a table so no numbers or labels are lost.

using System.Xml.Linq;
using Filee.Engines.Hwp.Hwpx;

namespace Filee.Engines.Spv;

/// <summary>Reads a legacy (pre-light) SPSS table XML and binary member into readable document blocks.</summary>
internal static class SpvLegacyTable
{
    private const int MaxDisplayedRows = 5_000;

    public static List<HBlock> Build(XDocument xml, byte[]? dataBytes, string subtype, string type)
    {
        var blocks = new List<HBlock>();
        var root = xml.Root;
        var title = ReadTitle(root, subtype);
        if (title.Length > 0)
            blocks.Add(SpvLightTable.Paragraph(title, bold: true, size: 1100, after: 120));
        var legacy = SpvLegacyData.TryParse(dataBytes);
        var source = legacy?.Sources.FirstOrDefault();
        if (source is null || source.Variables.Count == 0)
        {
            if (string.Equals(type, "note", StringComparison.OrdinalIgnoreCase))
                blocks.Add(SpvLightTable.Paragraph(subtype, size: 950, after: 80));
            return blocks;
        }
        var labels = VariableLabels(root);
        var columnCount = source.Variables.Count;
        var hTable = new HTable
        {
            ColumnCount = columnCount,
            Borders = new HBorders(new HBorder(HBorderStyle.Solid, 0.12, "#B8C0CC"), new HBorder(HBorderStyle.Solid, 0.12, "#B8C0CC"),
                new HBorder(HBorderStyle.Solid, 0.12, "#B8C0CC"), new HBorder(HBorderStyle.Solid, 0.12, "#B8C0CC")),
            CellMargin = new HInsets(70, 70, 40, 40),
        };
        var header = new HRow { Header = true };
        foreach (var variable in source.Variables)
        {
            var text = labels.TryGetValue(variable.Name, out var label) && label.Length > 0 ? label : variable.Name;
            header.Cells.Add(MakeCell(text, header: true, fill: "#EEF1F6"));
        }
        hTable.Rows.Add(header);
        var rows = Math.Min(MaxDisplayedRows, source.Variables.Max(v => v.Count));
        for (var i = 0; i < rows; i++)
        {
            var row = new HRow();
            foreach (var variable in source.Variables)
                row.Cells.Add(MakeCell(variable.DisplayAt(i), header: false, fill: null));
            hTable.Rows.Add(row);
        }
        blocks.Add(hTable);
        return blocks;
    }

    private static HCell MakeCell(string text, bool header, string? fill)
    {
        var cell = new HCell { Fill = fill, VerticalAlign = HVerticalAlign.Top };
        cell.Blocks.Add(SpvLightTable.Paragraph(text, bold: header, size: 900, after: 0));
        return cell;
    }

    private static string ReadTitle(XElement? root, string subtype)
    {
        if (root is null)
            return subtype;
        var name = root.Attribute("name")?.Value ?? "";
        if (!string.IsNullOrWhiteSpace(name))
            return name.Trim();
        foreach (var label in root.Descendants().Where(e => e.Name.LocalName == "label"))
        {
            if (label.Attribute("purpose")?.Value is "title" or "subTitle" && label.Value.Trim() is { Length: > 0 } text)
                return text;
        }
        return subtype;
    }

    private static Dictionary<string, string> VariableLabels(XElement? root)
    {
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root is null)
            return labels;
        foreach (var element in root.Descendants())
        {
            var local = element.Name.LocalName;
            if (local is not ("sourceVariable" or "derivedVariable"))
                continue;
            var id = element.Attribute("id")?.Value;
            if (string.IsNullOrEmpty(id))
                continue;
            var label = element.Attribute("label")?.Value ?? element.Attribute("sourceName")?.Value ?? "";
            labels[id] = label;
            if (element.Attribute("sourceName")?.Value is { Length: > 0 } sourceName)
                labels.TryAdd(sourceName, label);
        }
        return labels;
    }
}
