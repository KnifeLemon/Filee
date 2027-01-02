// Normalises Mermaid source text into a diagram kind, direction, title and statement lines. Comments, YAML front
// matter and init directives are ignored; unknown diagram kinds are reported so callers can refuse them clearly.

using System.Text;
using Filee.Core.Conversion;

namespace Filee.Engines.Vector.Mermaid;

internal enum MermaidKind
{
    Flowchart,
    Sequence,
    Class,
    State,
    Er,
    Pie,
    Gantt,
}

internal sealed record MermaidSource(
    MermaidKind Kind,
    string KindName,
    string? Direction,
    string? Title,
    IReadOnlyList<string> Lines);

internal static class MermaidParser
{
    public const int MaxInputBytes = 4 * 1024 * 1024;
    public const int MaxLines = 20_000;

    /// <summary>Parses the header and statement lines, or refuses with a specific error key.</summary>
    public static MermaidSource Parse(string text, CancellationToken ct = default)
    {
        if (text.Length > MaxInputBytes)
            throw new ConversionRefusedException("error.mermaid_too_large", "4 MB");
        var rawLines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (rawLines.Length > MaxLines)
            throw new ConversionRefusedException("error.mermaid_too_large", MaxLines.ToString(System.Globalization.CultureInfo.InvariantCulture));

        var lines = new List<string>(rawLines.Length);
        var frontMatter = false;
        foreach (var raw in rawLines)
        {
            ct.ThrowIfCancellationRequested();
            var line = raw.Trim();
            if (line.Length == 0)
                continue;
            if (line == "---" && lines.Count == 0)
            {
                frontMatter = !frontMatter;
                continue;
            }
            if (frontMatter)
                continue;
            if (line.StartsWith("%%", StringComparison.Ordinal))
                continue; // comments and %%{init: ...}%% directives
            var clean = StripTrailingComment(line);
            if (clean.Length > 0)
                lines.Add(clean);
        }
        if (lines.Count == 0)
            throw new ConversionRefusedException("error.mermaid_empty");

        var header = lines[0];
        var body = lines.Skip(1).ToList();
        var word = HeaderWord(header);
        var (kind, name) = Detect(header)
            ?? (KnownUnsupported.Contains(word.ToLowerInvariant())
                ? throw Unsupported(word)
                : throw new ConversionRefusedException("error.mermaid_not_mermaid"));
        if (kind == MermaidKind.Flowchart)
            body = NormalizeFlowchart(body, ct);

        var direction = (string?)null;
        string? title = null;
        if (kind == MermaidKind.Flowchart)
        {
            var parts = header.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            direction = parts.Length > 1 ? parts[1].ToLowerInvariant() : "tb";
            if (direction is not ("tb" or "td" or "bt" or "lr" or "rl"))
                direction = "tb";
        }
        else if (kind == MermaidKind.Class)
        {
            var parts = header.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 1 && parts[1].Equals("direction", StringComparison.OrdinalIgnoreCase) && parts.Length > 2)
                direction = parts[2].ToLowerInvariant();
        }
        else if (kind is MermaidKind.Pie or MermaidKind.Gantt or MermaidKind.Sequence)
        {
            for (var i = 0; i < body.Count; i++)
            {
                if (TryTitle(body[i], out var found))
                {
                    title = found;
                    body.RemoveAt(i);
                    break;
                }
            }
        }

        return new MermaidSource(kind, name, direction, title, body);
    }

    /// <summary>Joins labels split across lines and drops accessibility prose, which isn't drawn.</summary>
    private static List<string> NormalizeFlowchart(List<string> lines, CancellationToken ct)
    {
        var result = new List<string>(lines.Count);
        var skipDescription = false;
        var pending = "";
        var depth = 0;
        foreach (var line in lines)
        {
            ct.ThrowIfCancellationRequested();
            if (skipDescription)
            {
                if (line == "}")
                    skipDescription = false;
                continue;
            }
            if (line.StartsWith("accTitle", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("accDescr", StringComparison.OrdinalIgnoreCase))
            {
                if (line.EndsWith('{') || line == "accDescr")
                    skipDescription = true;
                continue;
            }
            var combined = pending.Length == 0 ? line : pending + " " + line;
            depth = BracketDepth(combined);
            if (depth > 0)
            {
                pending = combined;
                continue;
            }
            pending = "";
            if (combined.Length > 0)
                result.Add(combined);
        }
        if (pending.Length > 0)
            result.Add(pending);
        return result;
    }

    private static int BracketDepth(string s)
    {
        var depth = 0;
        var quoted = false;
        foreach (var c in s)
        {
            if (c == '"')
                quoted = !quoted;
            if (quoted)
                continue;
            if (c is '[' or '(' or '{')
                depth++;
            else if (c is ']' or ')' or '}')
                depth = Math.Max(0, depth - 1);
        }
        return depth;
    }

    private static (MermaidKind Kind, string Name)? Detect(string header)
    {
        var word = HeaderWord(header).ToLowerInvariant();
        return word switch
        {
            "flowchart" or "graph" or "flowchart-elk" or "graph-elk" => (MermaidKind.Flowchart, word),
            "sequencediagram" => (MermaidKind.Sequence, "sequenceDiagram"),
            "classdiagram" => (MermaidKind.Class, "classDiagram"),
            "statediagram" or "statediagram-v2" => (MermaidKind.State, "stateDiagram-v2"),
            "erdiagram" => (MermaidKind.Er, "erDiagram"),
            "pie" => (MermaidKind.Pie, "pie"),
            "gantt" => (MermaidKind.Gantt, "gantt"),
            _ => null,
        };
    }

    private static string HeaderWord(string header)
    {
        var i = 0;
        while (i < header.Length && (char.IsLetterOrDigit(header[i]) || header[i] is '-' or '_'))
            i++;
        return header[..i];
    }

    /// <summary>Mermaid diagram kinds outside this engine's supported set, told apart from non-Mermaid text.</summary>
    private static readonly HashSet<string> KnownUnsupported = new(StringComparer.OrdinalIgnoreCase)
    {
        "mindmap", "gitGraph", "journey", "quadrantChart", "requirementDiagram", "sankey-beta",
        "timeline", "C4Context", "C4Container", "C4Component", "C4Dynamic", "C4Deployment",
        "zenuml", "block-beta", "packet-beta", "architecture-beta", "treemap-beta",
    };

    private static ConversionRefusedException Unsupported(string kind) =>
        new("error.mermaid_unsupported", kind.Length > 0 ? kind : "unknown");

    /// <summary>A comment starts with %% outside quotes.</summary>
    public static string StripTrailingComment(string line)
    {
        var quoted = false;
        for (var i = 0; i + 1 < line.Length; i++)
        {
            if (line[i] == '"' && (i == 0 || line[i - 1] != '\\'))
                quoted = !quoted;
            if (!quoted && line[i] == '%' && line[i + 1] == '%')
                return line[..i].TrimEnd();
        }
        return line;
    }

    private static bool TryTitle(string line, out string? title)
    {
        title = null;
        if (line.StartsWith("title ", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("title\t", StringComparison.OrdinalIgnoreCase))
        {
            title = MermaidText.Decode(line["title ".Length..].Trim());
            return true;
        }
        return false;
    }

    /// <summary>Removes a UTF-8 BOM from the start of decoded text.</summary>
    public static string StripBom(string text) => text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;

    public static string ReadText(string path) =>
        StripBom(new UTF8Encoding(false, throwOnInvalidBytes: false).GetString(File.ReadAllBytes(path)));
}
