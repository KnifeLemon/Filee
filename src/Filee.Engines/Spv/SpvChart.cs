// SPSS charts (VizML chart.xml + chartData.bin). Common chart types are drawn to a PNG with SkiaSharp so they
// keep their look in PDF/Word/HWPX; anything unexpected becomes a readable title, description and data table.

using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Filee.Engines.Hwp.Hwpx;

namespace Filee.Engines.Spv;

/// <summary>Reads one SPSS chart detail and turns it into a document picture (or a readable table).</summary>
internal static class SpvChart
{
    public static List<HBlock> Build(XDocument xml, byte[]? data, string mediaFolder, ref int imageIndex)
    {
        var blocks = new List<HBlock>();
        var root = xml.Root;
        if (root is null)
            return blocks;
        var description = Attribute(root, "description") ?? "";
        var source = SpvLegacyData.TryParse(data)?.Sources.FirstOrDefault();
        var variables = SourceVariables(root);
        var spec = ReadSpec(root, description, variables);
        var title = !string.IsNullOrWhiteSpace(spec.Title) ? spec.Title : description;
        if (source is not null && spec.XVariable is not null)
        {
            try
            {
                var file = Path.Combine(mediaFolder, $"spv-chart-{++imageIndex}.png");
                if (SpvChartPainter.TryPaint(spec, source, variables, title, file))
                {
                    var paragraph = new HParagraph { Format = new HParaFormat(Align: HAlign.Center, After: 160) };
                    paragraph.Inlines.Add(new HImage(file));
                    blocks.Add(paragraph);
                    return blocks;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Fall back to the readable chart description and data table below.
            }
        }
        if (blocks.Count == 0)
            AddFallback(blocks, title, spec, source, variables);
        return blocks;
    }

    private static void AddFallback(List<HBlock> blocks, string title, ChartSpec spec, SpvLegacySource? source, List<ChartVariable> variables)
    {
        var shownTitle = string.IsNullOrWhiteSpace(title) ? "Chart" : title!;
        blocks.Add(SpvLightTable.Paragraph(shownTitle, bold: true, size: 1100, after: 80));
        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(spec.Kind))
            details.Add(spec.Kind);
        if (!string.IsNullOrWhiteSpace(spec.XLabel))
            details.Add("X: " + spec.XLabel);
        if (!string.IsNullOrWhiteSpace(spec.YLabel))
            details.Add("Y: " + spec.YLabel);
        if (details.Count > 0)
            blocks.Add(SpvLightTable.Paragraph(string.Join(" · ", details), italic: true, size: 900, after: 80));
        if (source is null || source.Variables.Count == 0)
            return;
        var hTable = new HTable
        {
            ColumnCount = source.Variables.Count,
            Borders = new HBorders(new HBorder(HBorderStyle.Solid, 0.12, "#B8C0CC"), new HBorder(HBorderStyle.Solid, 0.12, "#B8C0CC"),
                new HBorder(HBorderStyle.Solid, 0.12, "#B8C0CC"), new HBorder(HBorderStyle.Solid, 0.12, "#B8C0CC")),
            CellMargin = new HInsets(70, 70, 40, 40),
        };
        var format = new HCharFormat(Size: 900, Bold: true);
        var head = new HRow { Header = true };
        foreach (var variable in source.Variables)
        {
            var label = variables.FirstOrDefault(v => v.SourceName.Equals(variable.Name, StringComparison.OrdinalIgnoreCase))?.Label;
            head.Cells.Add(SimpleCell(string.IsNullOrWhiteSpace(label) ? variable.Name : label!, format, "#EEF1F6"));
        }
        hTable.Rows.Add(head);
        var rows = Math.Min(200, source.Variables.Max(v => v.Count));
        for (var row = 0; row < rows; row++)
        {
            var hRow = new HRow();
            foreach (var variable in source.Variables)
                hRow.Cells.Add(SimpleCell(variable.DisplayAt(row), new HCharFormat(Size: 900), null));
            hTable.Rows.Add(hRow);
        }
        blocks.Add(hTable);
    }

    private static HCell SimpleCell(string text, HCharFormat format, string? fill)
    {
        var cell = new HCell { Fill = fill, VerticalAlign = HVerticalAlign.Top };
        cell.Blocks.Add(SpvLightTable.Paragraph(text, bold: format.Bold == true, size: format.Size ?? 900, after: 0));
        return cell;
    }

    private static ChartSpec ReadSpec(XElement root, string description, List<ChartVariable> variables)
    {
        var labels = AxisLabels(root);
        var spec = new ChartSpec
        {
            Title = description,
            XLabel = labels.Count > 0 ? labels[0] : "",
            YLabel = labels.Count > 1 ? labels[1] : "",
        };
        var graph = root.Descendants().FirstOrDefault(e => Name(e) == "graph") ?? root;
        var elements = graph.Descendants().Where(e => Name(e) is "interval" or "schema" or "line" or "point" or "pie" or "bar" or "area" or "boxplot").ToList();
        XElement? element = null;
        var lower = description.ToLowerInvariant();
        if (lower.Contains("q-q", StringComparison.Ordinal) || lower.Contains("qq", StringComparison.Ordinal))
            element = elements.FirstOrDefault(e => Name(e) == "point") ?? elements.FirstOrDefault();
        element ??= elements.FirstOrDefault(e => e.Attribute("name")?.Value.Contains("histogram", StringComparison.OrdinalIgnoreCase) == true)
            ?? elements.FirstOrDefault(e => Name(e) == "schema")
            ?? elements.FirstOrDefault();
        var kind = DetermineKind(description, element, elements);
        spec.Kind = kind;
        if (element is not null)
        {
            spec.XVariable = element.Elements().FirstOrDefault(e => Name(e) == "x")?.Attribute("variable")?.Value;
            spec.YVariable = element.Elements().FirstOrDefault(e => Name(e) == "y")?.Attribute("variable")?.Value;
            spec.WeightVariable = variables.FirstOrDefault(v => v.Weight)?.Id;
        }
        spec.ClusterVariable = graph.Descendants()
            .Select(e => e.Attribute("clusterVariable")?.Value)
            .FirstOrDefault(v => !string.IsNullOrEmpty(v))
            ?? element?.Descendants().FirstOrDefault(e => Name(e) == "styleby")?.Attribute("variable")?.Value;
        if (spec.WeightVariable == spec.YVariable)
            spec.WeightVariable = null;
        var weightVar = variables.FirstOrDefault(v => v.Weight);
        if (weightVar is not null && spec.WeightVariable is null && spec.YVariable is null)
            spec.WeightVariable = weightVar.Id;
        if (spec.ClusterVariable == spec.XVariable)
            spec.ClusterVariable = null;
        return spec;
    }

    private static string DetermineKind(string description, XElement? element, List<XElement> elements)
    {
        var text = (description + " " + (element?.Attribute("name")?.Value ?? "") + " " +
            string.Join(" ", elements.Select(e => e.Attribute("name")?.Value ?? ""))).ToLowerInvariant();
        if (text.Contains("boxplot", StringComparison.Ordinal))
            return "boxplot";
        if (text.Contains("histogram", StringComparison.Ordinal))
            return "histogram";
        if (text.Contains("pie", StringComparison.Ordinal))
            return "pie";
        if (text.Contains("q-q", StringComparison.Ordinal) || text.Contains("qq", StringComparison.Ordinal) || element is not null && Name(element) == "point")
            return "scatter";
        if (text.Contains("bar", StringComparison.Ordinal) || element is not null && Name(element) is "interval" or "bar")
            return "bar";
        if (text.Contains("line", StringComparison.Ordinal))
            return "line";
        return "scatter";
    }

    private static List<string> AxisLabels(XElement root)
    {
        var labels = new List<string>();
        foreach (var axis in root.Descendants().Where(e => Name(e) == "axis"))
        {
            if (axis.Attribute("opposite")?.Value == "true")
                continue;
            var label = axis.Descendants().FirstOrDefault(e => Name(e) == "label");
            var text = label?.Descendants().FirstOrDefault(e => Name(e) == "text")?.Value?.Trim();
            if (!string.IsNullOrEmpty(text))
                labels.Add(text);
            if (labels.Count == 2)
                break;
        }
        return labels;
    }

    private static List<ChartVariable> SourceVariables(XElement root)
    {
        var list = new List<ChartVariable>();
        foreach (var element in root.Descendants().Where(e => Name(e) == "sourcevariable"))
        {
            var id = element.Attribute("id")?.Value;
            var sourceName = element.Attribute("sourceName")?.Value;
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(sourceName))
                continue;
            var relabels = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var relabel in element.Descendants().Where(e => Name(e) == "relabel"))
            {
                var from = relabel.Attribute("from")?.Value;
                var to = relabel.Attribute("to")?.Value;
                if (from is not null && to is not null)
                    relabels[from] = to;
            }
            list.Add(new ChartVariable(
                id,
                sourceName,
                element.Attribute("label")?.Value ?? element.Attribute("shortLabel")?.Value ?? sourceName,
                string.Equals(element.Attribute("weight")?.Value, "true", StringComparison.OrdinalIgnoreCase),
                relabels));
        }
        return list;
    }

    private static string Name(XElement element) => element.Name.LocalName.ToLowerInvariant();

    private static string? Attribute(XElement element, string name) => element.Attribute(name)?.Value;
}

internal sealed record ChartVariable(string Id, string SourceName, string Label, bool Weight, Dictionary<string, string> Relabels);

internal sealed class ChartSpec
{
    public string? Title { get; set; }
    public string? Kind { get; set; }
    public string? XLabel { get; set; }
    public string? YLabel { get; set; }
    public string? XVariable { get; set; }
    public string? YVariable { get; set; }
    public string? WeightVariable { get; set; }
    public string? ClusterVariable { get; set; }
}

