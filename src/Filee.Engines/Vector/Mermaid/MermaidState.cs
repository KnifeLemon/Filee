// Mermaid stateDiagram-v2: start / end markers, state descriptions, choice states and labelled transitions, laid out
// with the flowchart engine. Composite state bodies are flattened into their own transitions.

using Filee.Core.Conversion;

namespace Filee.Engines.Vector.Mermaid;

internal static class MermaidState
{
    public static MermaidFlowchart.Diagram Build(MermaidSource source, CancellationToken ct)
    {
        var lines = new List<string>();
        var usedStart = false;
        var usedEnd = false;
        foreach (var raw in source.Lines)
        {
            ct.ThrowIfCancellationRequested();
            var line = raw.Trim();
            if (line.StartsWith("direction ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("note ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("classDef ", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("}", StringComparison.Ordinal))
                continue;
            if (line.EndsWith('{'))
                continue; // composite state container: inner transitions stay in the same diagram

            if (line.StartsWith("state ", StringComparison.OrdinalIgnoreCase))
            {
                var rest = line["state ".Length..].Trim();
                var colon = rest.IndexOf(':');
                if (colon >= 0)
                {
                    lines.Add($"{Clean(rest[..colon])}[\"{MermaidText.Label(rest[(colon + 1)..])}\"]");
                    continue;
                }
                var asIndex = rest.IndexOf(" as ", StringComparison.OrdinalIgnoreCase);
                if (asIndex >= 0)
                {
                    lines.Add($"{Clean(rest[..asIndex])}[\"{MermaidText.Label(rest[(asIndex + 4)..])}\"]");
                    continue;
                }
                if (rest.Contains("<<choice>>", StringComparison.OrdinalIgnoreCase))
                {
                    lines.Add($"{Clean(rest.Replace("<<choice>>", "", StringComparison.OrdinalIgnoreCase).Trim())}" + "{}");
                    continue;
                }
                lines.Add(Clean(rest));
                continue;
            }

            var arrow = line.IndexOf("-->", StringComparison.Ordinal);
            if (arrow > 0)
            {
                var left = Clean(line[..arrow].Trim(), start: true);
                var rest = line[(arrow + 3)..].Trim();
                var label = "";
                var colon = rest.IndexOf(':');
                if (colon >= 0)
                {
                    label = MermaidText.Label(rest[(colon + 1)..]);
                    rest = rest[..colon].Trim();
                }
                var right = Clean(rest, end: true);
                lines.Add(label.Length > 0 ? $"{left} -->|{label}| {right}" : $"{left} --> {right}");
                continue;
            }
            if (line.Length > 0)
                lines.Add(Clean(line));
        }
        if (usedStart)
            lines.Add("__mermaid_start__(( ))");
        if (usedEnd)
            lines.Add("__mermaid_end__((( )))");
        if (lines.Count == 0)
            throw new ConversionRefusedException("error.mermaid_empty");

        var direction = source.Direction is "lr" or "rl" ? source.Direction : "tb";
        return MermaidFlowchart.Build(new MermaidSource(MermaidKind.Flowchart, "flowchart", direction, null, lines), ct);

        string Clean(string id, bool start = false, bool end = false)
        {
            id = MermaidText.CleanId(id);
            if (id == "[*]")
            {
                if (end) { usedEnd = true; return "__mermaid_end__"; }
                usedStart = true;
                return "__mermaid_start__";
            }
            return id;
        }
    }
}
